using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Rules;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.People;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Builds and takes down balloon fields and airship masts (issue #222).
    /// Every change bumps <see cref="AirTourNetwork.Version"/>.
    /// </summary>
    public static class AirTourEditor
    {
        /// <summary>The feature a scenario locks pleasure flights with.</summary>
        public const string Feature = Features.TransportPrefix + "air_tours";

        public static Entity GetOrCreateNetwork(EntityManager em)
        {
            using var query = em.CreateEntityQuery(typeof(AirTourNetwork));
            if (query.TryGetSingletonEntity<AirTourNetwork>(out Entity e))
            {
                return e;
            }

            e = em.CreateEntity(typeof(AirTourNetwork));
            em.SetComponentData(e, new AirTourNetwork { NextNumber = 1 });
            em.SetName(e, "AirTourNetwork"); // i18n-ignore: entity name for the debugger
            return e;
        }

        public static AirTourNetwork GetNetwork(EntityManager em) => em.GetComponentData<AirTourNetwork>(GetOrCreateNetwork(em));

        /// <summary>The version of the launch sites; 0 before any exist.</summary>
        public static uint Version(EntityManager em)
        {
            using var query = em.CreateEntityQuery(typeof(AirTourNetwork));
            return query.TryGetSingleton(out AirTourNetwork n) ? n.Version : 0u;
        }

        static void Bump(EntityManager em)
        {
            Entity e = GetOrCreateNetwork(em);
            AirTourNetwork n = em.GetComponentData<AirTourNetwork>(e);
            n.Version++;
            em.SetComponentData(e, n);
        }

        /// <summary>Every launch site, by number.</summary>
        public static List<(Entity entity, AirTourSite site)> Sites(EntityManager em)
        {
            var list = new List<(Entity, AirTourSite)>();
            using (var query = em.CreateEntityQuery(typeof(AirTourSite)))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    list.Add((e, em.GetComponentData<AirTourSite>(e)));
                }
            }

            list.Sort((a, b) => a.Item2.Number.CompareTo(b.Item2.Number));
            return list;
        }

        /// <summary>The craft of a site in the air (or just landed, until the next tick clears them).</summary>
        public static List<AirTourFlight> Flights(EntityManager em, Entity site)
        {
            var list = new List<AirTourFlight>();
            if (!em.HasBuffer<AirTourFlightElement>(site))
            {
                return list;
            }

            foreach (AirTourFlightElement f in em.GetBuffer<AirTourFlightElement>(site, true))
            {
                list.Add(f.Flight);
            }

            return list;
        }

        /// <summary>A site's footprint: its long side along <paramref name="heading"/>.</summary>
        public static Rect2 Footprint(AirTourType type, float3 position, float heading) =>
            new Rect2(position.xz, new float2(math.sin(heading), math.cos(heading)), new float2(type.Width, type.Length) * 0.5f);

        /// <summary>
        /// Why a site of <paramref name="type"/> cannot be built here (English,
        /// marked for translation), or null.
        /// </summary>
        public static string Check(EntityManager em, AirTourType type, float3 position, float heading, bool editor)
        {
            if (type == null)
            {
                return Translations.Mark("Unknown launch site type.");
            }

            if (!editor && !RulesStateAccess.IsUnlocked(em, Feature))
            {
                return Translations.Mark("Not unlocked yet in this scenario.");
            }

            if (!editor)
            {
                using EntityQuery clock = em.CreateEntityQuery(typeof(SimClock));
                if (clock.TryGetSingleton(out SimClock c) && GameCalendar.YearOf(c.CalendarMs) < type.AvailableYear)
                {
                    return Translations.Mark("Nobody flies these for tourists yet.");
                }
            }

            Rect2 footprint = Footprint(type, position, heading);
            if (MapSession.HasMap)
            {
                string refusal = Core.Terrain.Layers.ProtectedAreas.BuildingRefusal(MapSession.Current, position.xz, Core.Terrain.Layers.ProtectedBuilding.Transport, editor);
                if (refusal != null)
                {
                    return refusal;
                }

                float2 forward = new float2(math.sin(heading), math.cos(heading)), across = new float2(forward.y, -forward.x);
                for (int i = -1; i <= 1; i++)
                {
                    for (int j = -1; j <= 1; j++)
                    {
                        float2 p = position.xz + forward * (i * type.Length * 0.45f) + across * (j * type.Width * 0.45f);
                        if (MapSession.Current.IsWater(p))
                        {
                            return Translations.Mark("A launch site cannot stand in water.");
                        }
                    }
                }
            }

            if (TransportEditor.OverlapsRoad(em, footprint) || TransportEditor.OverlapsBuilding(em, footprint) || TransportEditor.OverlapsUtility(em, footprint))
            {
                return Translations.Mark("Something is in the way of the launch site.");
            }

            foreach ((Entity _, AirTourSite other) in Sites(em))
            {
                AirTourType otherType = AirTourCatalog.Type(other.TypeId);
                if (otherType != null && Rect2.Overlap(footprint, Footprint(otherType, other.Position, other.Heading)))
                {
                    return Translations.Mark("Something is in the way of the launch site.");
                }
            }

            return HeightRefusal(type, footprint);
        }

        /// <summary>
        /// How tall what stands on a launch site is, metres (issue #573): an
        /// airship's hangar and mooring mast (their models, or the boxes the
        /// view draws), a helicopter waiting on its pad; 0 for a balloon field.
        /// </summary>
        public static float StandingHeight(AirTourType type) => type?.Kind switch
        {
            AirTourKind.Airship => math.max(OpenSkylines.Simulation.Roads.OverheadStructures.ModelHeight(type.HangarAsset, 25f),
                OpenSkylines.Simulation.Roads.OverheadStructures.ModelHeight(type.MastAsset, 13.8f)),
            AirTourKind.Helicopter => OpenSkylines.Simulation.Roads.OverheadStructures.ModelHeight(type.VehicleAsset, 4f),
            _ => 0f,
        };

        /// <summary>Why a launch site may not stand on a footprint under the height limits (issue #573), with the service tool's wording, or null.</summary>
        public static string HeightRefusal(AirTourType type, in Rect2 footprint)
        {
            float height = StandingHeight(type);
            return height <= 0f ? null : OpenSkylines.Simulation.Roads.OverheadStructures.FootprintHeightLimitRefusal(footprint, height);
        }

        /// <summary>
        /// Builds a launch site; returns it, or Entity.Null with the reason.
        /// <paramref name="costCents"/> is what it cost (0 in the scenario editor).
        /// </summary>
        public static Entity AddSite(EntityManager em, string typeId, float3 position, float heading, bool editor, out string reason, out long costCents)
        {
            costCents = 0;
            AirTourType type = AirTourCatalog.Type(typeId);
            reason = Check(em, type, position, heading, editor);
            if (reason != null)
            {
                return Entity.Null;
            }

            Entity networkEntity = GetOrCreateNetwork(em);
            AirTourNetwork network = em.GetComponentData<AirTourNetwork>(networkEntity);
            int number = math.max(1, network.NextNumber);
            network.NextNumber = number + 1;
            em.SetComponentData(networkEntity, network);

            if (MapSession.HasMap)
            {
                position.y = MapSession.GroundHeight(position.x, position.z);
            }

            costCents = editor ? 0 : type.BuildCents;
            Entity e = em.CreateEntity(typeof(AirTourSite));
            PersistentIds.Assign(em, e);
            em.SetComponentData(e, new AirTourSite
            {
                Number = number,
                Type = new FixedString32Bytes(type.Id),
                Position = position,
                Heading = heading,
                CostCents = costCents,
                TouristsSeen = TourismSystem.Log(em).Of(Attraction.AirTourKey(number)).Visitors,
            });
            em.AddBuffer<AirTourFlightElement>(e);
            Bump(em);
            return e;
        }

        public static Entity FindSite(EntityManager em, int number)
        {
            foreach ((Entity e, AirTourSite site) in Sites(em))
            {
                if (site.Number == number)
                {
                    return e;
                }
            }

            return Entity.Null;
        }

        /// <summary>The site whose footprint is within <paramref name="radius"/> of a point (the nearest), or 0.</summary>
        public static int SiteNear(EntityManager em, float3 p, float radius)
        {
            int best = 0;
            float bestDistance = float.MaxValue;
            foreach ((Entity _, AirTourSite site) in Sites(em))
            {
                AirTourType type = AirTourCatalog.Type(site.TypeId);
                float reach = radius + (type == null ? 0f : 0.5f * math.max(type.Width, type.Length));
                float d = math.distance(p.xz, site.Position.xz);
                if (d < reach && d < bestDistance)
                {
                    bestDistance = d;
                    best = site.Number;
                }
            }

            return best;
        }

        /// <summary>Takes a site down (its craft in the air are landed at once). Returns whether there was one.</summary>
        public static bool RemoveSite(EntityManager em, int number)
        {
            Entity e = FindSite(em, number);
            if (e == Entity.Null)
            {
                return false;
            }

            em.DestroyEntity(e);
            TourismSystem.Log(em).Forget(Attraction.AirTourKey(number));
            Bump(em);
            return true;
        }

        /// <summary>What the city pays a month to run every launch site, cents.</summary>
        public static long MonthlyUpkeepCents(EntityManager em)
        {
            long total = 0;
            foreach ((Entity _, AirTourSite site) in Sites(em))
            {
                AirTourType type = AirTourCatalog.Type(site.TypeId);
                if (type != null)
                {
                    total += type.UpkeepYearCents / 12;
                }
            }

            return total;
        }

        /// <summary>The launch sites as tourist attractions, by number (<see cref="AttractionSource.AirTour"/>).</summary>
        public static void AddAttractions(EntityManager em, List<Attraction> into)
        {
            foreach ((Entity _, AirTourSite site) in Sites(em))
            {
                AirTourType type = AirTourCatalog.Type(site.TypeId);
                if (type == null)
                {
                    continue;
                }

                into.Add(new Attraction
                {
                    Source = AttractionSource.AirTour,
                    Id = site.Number,
                    Position = new MapPoint((int)math.round(site.Position.x), (int)math.round(site.Position.z)),
                    Spec = type.Attraction(),
                });
            }
        }
    }
}
