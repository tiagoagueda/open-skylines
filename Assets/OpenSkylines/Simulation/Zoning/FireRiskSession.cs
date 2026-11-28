using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Assets;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Zoning
{
    /// <summary>
    /// Keeps the map's fire spread risk and fire fuel layers
    /// (<see cref="FireRisk"/>, issue #125) worked out from the city: the tree
    /// cover and green space (#115), every building's roof, the roads on the
    /// ground (firebreaks), the water, and the ground wildfires burnt (#347,
    /// <see cref="WildfireSession"/>). Derived, never saved: rebuilt the first
    /// time it is read after the roads, the buildings, the greenery, the
    /// terrain or the burnt ground change, a new calendar month starts (water
    /// levels) or another map opens. Also today's fire danger from the
    /// weather and the drought (#351). Main thread.
    /// </summary>
    public static class FireRiskSession
    {
        static World s_World;
        static TerrainMap s_Map;
        static NumberLayer s_Risk, s_Fuel;
        static uint s_Roads, s_Buildings, s_Green, s_Terrain, s_Scars;
        static long s_Month = long.MinValue;
        static long s_Day = long.MinValue;
        static Wildfires s_Fires;
        static bool s_Built;

        /// <summary>Changes every time the layers are rebuilt.</summary>
        public static uint Revision { get; private set; }

        /// <summary>The fire spread risk layer, brought up to date; null without a map.</summary>
        public static NumberLayer Layer(EntityManager em)
        {
            Update(em);
            return s_Built && MapSession.HasMap ? s_Risk : null;
        }

        /// <summary>The vegetation fuel layer (what wildfires burn), brought up to date; null without a map.</summary>
        public static NumberLayer Fuel(EntityManager em)
        {
            Update(em);
            return s_Built && MapSession.HasMap ? s_Fuel : null;
        }

        /// <summary>The risk at a point, 0 to 1 (0 without a map).</summary>
        public static float RiskAt(EntityManager em, float x, float z)
        {
            NumberLayer risk = Layer(em);
            return risk == null || risk.IsEmpty ? 0f : risk.Sample(x, z);
        }

        /// <summary>Fire danger now, 0 to 1: the weather (<see cref="WeatherNow"/>) and the drought; a middling 0.3 before the weather starts.</summary>
        public static float DangerNow(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<WeatherNow>());
            if (!q.TryGetSingleton(out WeatherNow w)) return 0.3f;
            return FireRisk.Danger(w.State, WildfireSession.DroughtShare);
        }

        /// <summary>The weather a wildfire burns in now.</summary>
        public static WildfireWeather WildfireWeatherNow(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<WeatherNow>());
            if (!q.TryGetSingleton(out WeatherNow w)) return new WildfireWeather { Danger = 0.3f };
            return WildfireWeather.Of(w.State, WildfireSession.DroughtShare);
        }

        static void Update(EntityManager em)
        {
            if (!MapSession.HasMap) return;
            TerrainMap map = MapSession.Current;
            GreenCoverSession.Update(em);
            uint roads = RoadVersion(em);
            uint buildings = BuildingPlacement.Version(em);
            uint green = GreenCoverSession.Revision;
            uint terrain = map.DeltaRevision;
            long month = Month(em, out long day);
            Wildfires fires = WildfireSession.Current;
            uint scars = fires.ScarRevision;
            NumberLayer risk = FireRisk.Layer(map.NumberLayers);
            NumberLayer fuel = FireRisk.Fuel(map.NumberLayers);
            if (s_Built && s_World == em.World && s_Map == map && risk == s_Risk && fuel == s_Fuel && roads == s_Roads && buildings == s_Buildings
                && green == s_Green && terrain == s_Terrain && month == s_Month && fires == s_Fires)
            {
                // Burnt ground (a wildfire burning, ground growing back) is taken in once a day, not at every
                // step of a fire: the fire counts its own scars, the risk is for the map and building fires.
                if (day == s_Day || (scars == s_Scars && fires.ScarCount == 0)) return;
            }

            s_World = em.World;
            s_Map = map;
            s_Risk = risk;
            s_Fuel = fuel;
            s_Roads = roads;
            s_Buildings = buildings;
            s_Green = green;
            s_Terrain = terrain;
            s_Month = month;
            s_Day = day;
            s_Fires = fires;
            s_Scars = scars;
            s_Built = true;

            var roofs = new List<HeatIsland.Surface>();
            Roofs(em, roofs);
            var breaks = new List<HeatIsland.Surface>();
            Roads(em, map, breaks);
            FireRisk.Rebuild(risk, fuel, GreenCover.TreeCover(map.NumberLayers), GreenCover.GreenSpace(map.NumberLayers), roofs, breaks,
                (x, z) => map.IsWater(new float2(x, z)),
                fires.ScarCount == 0 ? (System.Func<float, float, float>)null : (x, z) => fires.FuelLeftAt(fuel, x, z, day));
            Revision++;
        }

        /// <summary>Every standing building's footprint (the query's order does not matter: the rebuild sorts them).</summary>
        static void Roofs(EntityManager em, List<HeatIsland.Surface> roofs)
        {
            var standing = new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>() },
                None = new[] { ComponentType.ReadOnly<UnderDemolition>() },
            };
            using EntityQuery query = em.CreateEntityQuery(standing);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            for (int i = 0; i < buildings.Length; i++)
            {
                Rect2 roof = buildings[i].Footprint;
                if (!(roof.HalfSize.x > 0f) || !(roof.HalfSize.y > 0f)) continue;
                roofs.Add(new HeatIsland.Surface(roof.Centre.x, roof.Centre.y, roof.Forward.x, roof.Forward.y, roof.HalfSize.x, roof.HalfSize.y, 1f));
            }
        }

        /// <summary>Roads on the ground in straight pieces of up to 40 m (as the heat island counts them): not in tunnels, not on viaducts.</summary>
        static void Roads(EntityManager em, TerrainMap map, List<HeatIsland.Surface> surfaces)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = q.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            for (int i = 0; i < segments.Length; i++)
            {
                RoadSegment s = segments[i];
                float half = SegmentCrossSection.HalfWidth(em, entities[i]);
                int pieces = math.clamp((int)math.ceil(s.Length / 40f), 1, 64);
                float3 from = s.Curve.Position(0f);
                for (int p = 1; p <= pieces; p++)
                {
                    float3 to = s.Curve.Position(p / (float)pieces);
                    float3 mid = s.Curve.Position((p - 0.5f) / pieces);
                    if (math.abs(mid.y - map.HeightAt(mid.xz)) <= 6f) surfaces.Add(HeatIsland.Surface.Strip(from.x, from.z, to.x, to.z, half));
                    from = to;
                }
            }
        }

        static uint RoadVersion(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(RoadNetwork));
            return q.TryGetSingleton(out RoadNetwork n) ? n.Version : 0u;
        }

        static long Month(EntityManager em, out long day)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(SimClock));
            if (!q.TryGetSingleton(out SimClock clock))
            {
                day = 0;
                return 0L;
            }

            day = clock.DayNumber;
            return GameCalendar.MonthNumber(clock.CalendarMs);
        }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_World = null;
            s_Map = null;
            s_Risk = null;
            s_Fuel = null;
            s_Fires = null;
            s_Built = false;
            s_Month = long.MinValue;
            s_Day = long.MinValue;
        }
    }

    /// <summary>Brings the fire spread risk up to date each tick after the greenery, so the map mode, the fires and wildfires find it current.</summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(GreenCoverSystem))]
    public partial class FireRiskSystem : SystemBase
    {
        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            if (!MapSession.HasMap) return;
            CompleteDependency();
            FireRiskSession.Layer(EntityManager);
        }
    }
}
