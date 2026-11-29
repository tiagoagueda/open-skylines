using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Zoning
{
    /// <summary>
    /// Buildings level up by redevelopment (issue #259; docs/design/LAND.md,
    /// "Redevelopment"). Once a calendar day, developers look at every finished
    /// zoned building, in persistent-id order: where the zone on its plot now
    /// allows a good deal more floor area than it has (the zone was raised, or
    /// it went up small), it is old enough, the city is short of the space the
    /// zone's main use needs (few vacant homes, or few vacant premises) and the
    /// land is not blighted, it has a small chance (<see cref="Redevelopment"/>)
    /// of being bought, pulled down through an ordinary demolition site and
    /// replaced on the same plot by the biggest building the zone allows,
    /// started as soon as the site is clear (<see cref="Rebuild"/>, from
    /// <see cref="ConstructionSystem"/>). Households living there lose their
    /// homes as with any demolition (<see cref="People.ZonedHousingMarket"/>),
    /// and firms their premises. At most <see cref="Redevelopment.MaxStartsPerDay"/>
    /// a day. Deterministic: one random number per building from a stream of
    /// its own, whatever is decided. Nothing of its own is saved: the
    /// demolition site carries the plan (<see cref="UnderDemolition.RedevelopZone"/>).
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(DevelopmentSystem))]
    public partial class RedevelopmentSystem : SystemBase
    {
        /// <summary>Random stream id for redevelopment decisions. Never reuse it for something else.</summary>
        public const uint Stream = 0x7A0E1259u;

        /// <summary>Random stream id for working out the building a redevelopment would put up. Never reuse it.</summary>
        public const uint EstimateStream = 0x7A0E125Au;

        /// <summary>Lets tests stop redevelopment; the console's <c>growth off</c> stops it too (<see cref="DevelopmentSystem.Enabled"/>).</summary>
        public static bool Enabled = true;

        /// <summary>Multiplies every daily chance, for tests (1 in a game).</summary>
        public static float ChanceScale = 1f;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!Enabled || !DevelopmentSystem.Enabled || !clock.StartedNewDay || !MapSession.HasMap || ZoneCatalog.Zones.Count == 0)
            {
                return;
            }

            CompleteDependency();
            Run(EntityManager, clock, MapSession.Current);
        }

        /// <summary>One day of redevelopment. Returns how many redevelopments started.</summary>
        public static int Run(EntityManager em, in SimClock clock, TerrainMap map)
        {
            if (map == null) return 0;
            var finished = new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PersistentId>() },
                None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
            };
            using EntityQuery query = em.CreateEntityQuery(finished);
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            if (entities.Length == 0) return 0;

            var order = new List<int>(entities.Length);
            for (int i = 0; i < entities.Length; i++) order.Add(i);
            order.Sort((a, b) => ids[a].Value.CompareTo(ids[b].Value));

            Demand(em, entities, buildings, out int housingDemand, out int businessDemand);
            int year = GameCalendar.YearOf(clock.CalendarMs);
            BroadbandMap broadband = DevelopmentSystem.Broadband(em);
            long expected = Utilities.UtilityStatus.Telecom.ExpectedKbps;
            Random random = SimRandom.ForTick(clock.WorldSeed, Stream, clock.Tick);
            PlotLayout layout = null;
            // Developers weigh what each plot is worth (issue #109; with sewage problems and floods).
            Core.Terrain.Layers.NumberLayer landValue = LandValueSession.Layer(em);
            var chosen = new List<(Entity entity, Plot plot, float floorArea)>();
            foreach (int i in order)
            {
                if (chosen.Count >= Redevelopment.MaxStartsPerDay) break;
                float roll = random.NextFloat();
                Building b = buildings[i];
                if (b.Zone == 0) continue; // a real place's standing buildings (#150) are not developers' to replace
                byte zoneValue = ZoneOn(map, b.Plot);
                ZoneRules zone = ZoneCatalog.FromValue(zoneValue);
                if (zone == null || !zone.AllowsBuildings) continue;
                // Protected heritage (issue #277) is not the developers' to replace: listed, or in a heritage area.
                if (HeritageProtection.IsProtected(em, entities[i], map)) continue;

                int demand = zone.MainUse == BuildingUse.Housing ? housingDemand : businessDemand;
                // An abandoned building (issue #269) is old enough whatever its age.
                int age = b.BuiltYear <= 0 || BuildingCondition.IsAbandoned(em, entities[i]) ? -1 : year - b.BuiltYear;
                int land = LandValueSession.PlotPermille(landValue, b.Footprint);
                if (!Redevelopment.Eligible(age, demand, land)) continue;
                float2 c = b.Footprint.Centre;
                int quality = broadband == null ? 1000 : broadband.FactorPermille(c.x, c.y, DevelopmentSystem.BroadbandSensitivity(zone), expected);
                if (roll >= Redevelopment.UpperChance(demand, land, quality) * ChanceScale) continue;

                // Only now work out what the zone would let a developer put up there.
                layout ??= PlotService.Get(em, map);
                Plot plot = PlotOf(layout, b, zoneValue);
                Random estimate = SimRandom.ForEntity(clock.WorldSeed, EstimateStream, clock.Tick, (int)(plot.Key ^ (plot.Key >> 32)));
                if (!BuildingGenerator.TryGenerate(plot, zone, ZoneCatalog.Construction, ref estimate, out Building bigger, true)) continue;
                var weighed = new RedevelopmentCase
                {
                    FloorArea = b.FloorArea,
                    NewFloorArea = bigger.FloorArea,
                    AgeYears = age,
                    DemandPermille = demand,
                    LandValuePermille = land,
                    QualityPermille = quality,
                };
                if (roll < Redevelopment.DailyChance(weighed) * ChanceScale) chosen.Add((entities[i], plot, b.FloorArea));
            }

            foreach ((Entity e, Plot plot, float floorArea) in chosen) Start(em, e, plot.Zone, floorArea, clock);
            return chosen.Count;
        }

        /// <summary>
        /// Starts pulling a building down for a bigger one under the given
        /// zone: an ordinary demolition site (emptied now, its firm premises
        /// gone) whose plot is built on again as soon as it is clear. With the
        /// instant-construction cheat the site clears on the next check.
        /// </summary>
        public static void Start(EntityManager em, Entity e, byte zone, float floorArea, in SimClock clock)
        {
            Building b = em.GetComponentData<Building>(e);
            long days = GameSetup.Current.Has(Cheats.InstantConstruction)
                ? 0
                : ConstructionSpeeds.Days(ZoneCatalog.Construction.DemolitionDays(b.Floors, b.BasementLevels, b.FloorArea + b.BasementArea),
                    GameSetup.Current.ConstructionSpeed);
            Disasters.DisasterDamage.BuildingGoing(em, e); // nobody repairs what is coming down
            em.AddComponentData(e, new UnderDemolition
            {
                StartMs = clock.CalendarMs,
                EndMs = clock.CalendarMs + days * GameCalendar.MsPerDay,
                StandingHeight = b.WallHeight,
                RedevelopZone = zone,
                RedevelopFromFloorArea = floorArea,
            });
            if (em.HasComponent<FirmSiteSlot>(e)) em.RemoveComponent<FirmSiteSlot>(e);
            BuildingPlacement.Bump(em);
        }

        /// <summary>
        /// Clears redevelopments' sites and starts the bigger buildings on
        /// their plots, in persistent-id order (the new buildings take ids in
        /// that order). A plot whose zoning changed meanwhile is left free for
        /// ordinary development.
        /// </summary>
        public static void Rebuild(EntityManager em, List<Entity> sites, in SimClock clock, TerrainMap map)
        {
            sites.Sort((a, b) => PersistentIds.Of(em, a).CompareTo(PersistentIds.Of(em, b)));
            // The plots, with their open ends, while the old buildings still hold them.
            PlotLayout layout = map != null ? PlotService.Get(em, map) : null;
            var plans = new List<(Plot plot, float floorArea)>(sites.Count);
            foreach (Entity e in sites)
            {
                UnderDemolition work = em.GetComponentData<UnderDemolition>(e);
                plans.Add((PlotOf(layout, em.GetComponentData<Building>(e), work.RedevelopZone), work.RedevelopFromFloorArea));
            }

            for (int i = 0; i < sites.Count; i++)
            {
                BuildingPlacement.Cleared(em, sites[i]);
                Plot plot = plans[i].plot;
                if (map != null && ZoneOn(map, plot.Area) != plot.Zone) continue;
                BuildingPlacement.Place(em, plot, clock, map, math.max(1f, plans[i].floorArea));
            }
        }

        /// <summary>
        /// The building a redevelopment puts up: a package model that fits and
        /// is worth the trouble (<see cref="Redevelopment.MinGain"/> times what
        /// it replaces), else the biggest the zone's rules allow (a few tries,
        /// as footprints vary: the first worth it, or the biggest).
        /// </summary>
        public static bool Bigger(in Plot plot, ZoneRules zone, IReadOnlyList<Core.Assets.CatalogAsset> growables, float replacesFloorArea,
            ref Random random, out Building building)
        {
            building = default;
            if (zone == null) return false;
            float worth = replacesFloorArea * Redevelopment.MinGain;
            if (growables != null && PackBuildings.TryPick(plot, zone, ZoneCatalog.Construction, growables, ref random, out Building model) &&
                model.FloorArea >= worth)
            {
                building = model;
                return true;
            }

            bool any = false;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (!BuildingGenerator.TryGenerate(plot, zone, ZoneCatalog.Construction, ref random, out Building b, true)) continue;
                if (!any || b.FloorArea > building.FloorArea)
                {
                    building = b;
                    any = true;
                }

                if (b.FloorArea >= worth) return true;
            }

            return any;
        }

        /// <summary>
        /// Demand for homes and for business premises, thousandths, from how
        /// many of those in finished buildings stand empty
        /// (<see cref="Redevelopment.DemandFromVacancy"/>).
        /// </summary>
        public static void Demand(EntityManager em, NativeArray<Entity> finished, NativeArray<Building> buildings, out int housing, out int business)
        {
            var homes = new Dictionary<Entity, int>(finished.Length);
            int totalHomes = 0;
            for (int i = 0; i < finished.Length; i++)
            {
                // An abandoned building's homes are not on offer (issue #269).
                if (buildings[i].Homes <= 0 || BuildingCondition.IsAbandoned(em, finished[i])) continue;
                homes[finished[i]] = buildings[i].Homes;
                totalHomes += buildings[i].Homes;
            }

            int occupied = 0;
            using (EntityQuery households = em.CreateEntityQuery(ComponentType.ReadOnly<Household>()))
            using (NativeArray<Household> data = households.ToComponentDataArray<Household>(Allocator.Temp))
            {
                foreach (Household h in data)
                {
                    if (h.HomeBuilding == Entity.Null || !homes.TryGetValue(h.HomeBuilding, out int left) || left <= 0) continue;
                    homes[h.HomeBuilding] = left - 1;
                    occupied++;
                }
            }

            housing = Redevelopment.DemandFromVacancy(totalHomes - occupied, totalHomes);

            int premises = 0, empty = 0;
            using (EntityQuery slots = em.CreateEntityQuery(ComponentType.ReadOnly<FirmSiteSlot>(), ComponentType.ReadOnly<Building>(),
                       ComponentType.Exclude<UnderConstruction>(), ComponentType.Exclude<UnderDemolition>()))
            using (NativeArray<FirmSiteSlot> data = slots.ToComponentDataArray<FirmSiteSlot>(Allocator.Temp))
            {
                foreach (FirmSiteSlot s in data)
                {
                    premises++;
                    if (s.FirmId < 0) empty++;
                }
            }

            business = Redevelopment.DemandFromVacancy(empty, premises);
        }

        /// <summary>The zone the whole plot lies in now (centre and corners, a metre inside), or 0 when it lies in none or several.</summary>
        public static byte ZoneOn(TerrainMap map, in Rect2 area)
        {
            byte zone = map.Zoning.At(area.Centre);
            System.Span<float2> corners = stackalloc float2[4];
            area.Corners(corners);
            foreach (float2 corner in corners)
            {
                float2 inside = corner + math.normalizesafe(area.Centre - corner) * 1f;
                if (map.Zoning.At(inside) != zone) return 0;
            }

            return zone;
        }

        /// <summary>The building's plot as laid out (with its open ends), else as the building remembers it; under the given zone.</summary>
        static Plot PlotOf(PlotLayout layout, in Building b, byte zone)
        {
            var plot = new Plot { Area = b.Plot, Key = b.PlotKey };
            if (layout != null)
            {
                IReadOnlyList<Plot> plots = layout.Plots;
                int occupied = math.min(PlotService.OccupiedCount, plots.Count);
                for (int i = 0; i < occupied; i++)
                {
                    if (plots[i].Key == b.PlotKey && math.all(math.abs(plots[i].Area.Centre - b.Plot.Centre) < 0.01f))
                    {
                        plot = plots[i];
                        break;
                    }
                }
            }

            plot.Zone = zone;
            return plot;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Enabled = true;
            ChanceScale = 1f;
        }
    }
}
