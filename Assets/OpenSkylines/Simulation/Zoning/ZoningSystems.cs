using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Roads;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Zoning
{
    /// <summary>The road network's segments as frontage for plots.</summary>
    public sealed class EcsRoadFrontage : IRoadFrontageSource
    {
        readonly EntityManager m_EntityManager;

        public EcsRoadFrontage(EntityManager entityManager) => m_EntityManager = entityManager;

        public uint Version => RoadNetworkEditor.GetVersion(m_EntityManager);

        public void CollectEdges(List<RoadEdge> edges)
        {
            using EntityQuery query = m_EntityManager.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < segments.Length; i++)
            {
                // Each road's own width, pavements included, so plots start at its pavement's edge.
                // Railways and tram track of their own have no frontage: buildings face roads.
                RoadSegment s = segments[i];
                if (SegmentCrossSection.Read(m_EntityManager, entities[i])?.Network is TrackNetwork network && network != TrackNetwork.Road)
                {
                    continue;
                }

                edges.Add(new RoadEdge(s.Curve, SegmentCrossSection.HalfWidth(m_EntityManager, entities[i]), s.StartT, s.EndT));
            }
        }
    }

    /// <summary>
    /// The plots of the current map, rebuilt lazily when the roads, the
    /// zoning, the zone rules or the buildings change. Derived data: never
    /// saved, the same on every machine for the same city.
    /// </summary>
    public static class PlotService
    {
        /// <summary>
        /// Where roads come from. Null means the ECS road network; tests and
        /// tools may set a <see cref="RoadEdgeList"/> instead.
        /// </summary>
        public static IRoadFrontageSource RoadsOverride;

        static readonly PlotLayout s_Layout = new PlotLayout();
        static readonly List<Plot> s_Occupied = new List<Plot>();
        static (TerrainMap map, uint roads, uint zoning, uint buildings, object zones, uint seed, int roadsSource, int catalog) s_Built;

        /// <summary>How many times the plots were rebuilt, for tests.</summary>
        public static int Rebuilds { get; private set; }

        public static PlotLayout Get(EntityManager em, TerrainMap map)
        {
            if (map == null)
            {
                return null;
            }

            IRoadFrontageSource roads = RoadsOverride ?? new EcsRoadFrontage(em);
            uint seed = TryGetClock(em, out SimClock clock) ? clock.WorldSeed : 0u;
            var key = (map, roads.Version, map.Zoning.Revision, BuildingPlacement.Version(em), (object)ZoneCatalog.Zones, seed,
                RoadsOverride == null ? 0 : RoadsOverride.GetHashCode(), Core.Assets.AssetCatalog.Generation);
            if (s_Built.Equals(key) && Rebuilds > 0)
            {
                return s_Layout;
            }

            s_Occupied.Clear();
            using (EntityQuery query = em.CreateEntityQuery(typeof(Building)))
            using (NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp))
            {
                foreach (Building b in buildings)
                {
                    s_Occupied.Add(new Plot { Area = b.Plot, Zone = b.Zone, Key = b.PlotKey });
                }
            }

            s_Occupied.Sort((a, b) => a.Key.CompareTo(b.Key));
            MapDefinition d = map.Definition;
            s_Widths.Clear();
            s_Layout.Build(roads, p => map.Zoning.At(p), ZoneCatalog.FromValue, s_Occupied, new float4(d.Min, d.Max), seed, WidthsFor);
            s_Built = key;
            Rebuilds++;
            return s_Layout;
        }

        static readonly Dictionary<ZoneRules, PlotWidths> s_Widths = new Dictionary<ZoneRules, PlotWidths>();

        /// <summary>
        /// The widths of the package models that can grow in a zone, by where
        /// they go in a row, so plots are cut to fit them (see
        /// <see cref="PlotWidths"/>): models of the zone's group, no taller than
        /// it allows and shallow enough for its deepest plot.
        /// </summary>
        public static PlotWidths WidthsFor(ZoneRules zone)
        {
            if (zone == null) return null;
            if (s_Widths.TryGetValue(zone, out PlotWidths cached)) return cached;
            var any = new SortedSet<float>();
            var endLeft = new SortedSet<float>();
            var endRight = new SortedSet<float>();
            var cornerLeft = new SortedSet<float>();
            var cornerRight = new SortedSet<float>();
            bool attached = zone.SideSetback < 0.5f;
            Core.Assets.AssetCatalog catalog = Core.Assets.AssetCatalog.Current;
            if (catalog != null)
            {
                foreach (Core.Assets.CatalogAsset a in catalog.Growables)
                {
                    Core.Assets.AssetDefinition d = a.Definition;
                    if (!d.Zones.Contains(zone.Group) || d.HeightMetres > zone.MaxHeight + 0.01 ||
                        d.DepthMetres > zone.MaxDepth - zone.FrontSetback - zone.RearSetback + 0.01 || d.WidthMetres <= 0)
                    {
                        continue;
                    }

                    float w = (float)System.Math.Round(d.WidthMetres, 2);
                    switch (d.Placement)
                    {
                        case "": any.Add(w); break;
                        case "middle": if (attached) any.Add(w); break;
                        case "end-left": if (attached) endLeft.Add(w); break;
                        case "end-right": if (attached) endRight.Add(w); break;
                        case "corner-left": if (attached) cornerLeft.Add(w); break;
                        case "corner-right": if (attached) cornerRight.Add(w); break;
                    }
                }
            }

            var widths = new PlotWidths
            {
                Any = new List<float>(any).ToArray(),
                EndLeft = new List<float>(endLeft).ToArray(),
                EndRight = new List<float>(endRight).ToArray(),
                CornerLeft = new List<float>(cornerLeft).ToArray(),
                CornerRight = new List<float>(cornerRight).ToArray(),
            };
            s_Widths[zone] = widths;
            return widths;
        }

        /// <summary>Number of plots at the start of the layout that hold buildings.</summary>
        public static int OccupiedCount => s_Occupied.Count;

        public static void Clear()
        {
            RoadsOverride = null;
            s_Built = default;
            s_Occupied.Clear();
            s_Widths.Clear();
            Rebuilds = 0;
        }

        static bool TryGetClock(EntityManager em, out SimClock clock)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(SimClock));
            return query.TryGetSingleton(out clock);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Clear();
    }

    /// <summary>Creates and removes buildings.</summary>
    public static class BuildingPlacement
    {
        /// <summary>Random stream id for generating buildings. Never reuse it for something else.</summary>
        public const uint GenerateStream = 0x7A0E1001u;

        public static uint Version(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(BuildingRegistry));
            return query.TryGetSingleton(out BuildingRegistry r) ? r.Version : 0u;
        }

        /// <summary>Smallest floor area for business that makes premises a firm can rent.</summary>
        public const float MinFirmFloorArea = 20f;

        /// <summary>Changes the registry version; returns a new firm site id when asked for one, else 0.</summary>
        static int Bump(EntityManager em, bool newSite = false)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(BuildingRegistry));
            if (!query.TryGetSingletonEntity<BuildingRegistry>(out Entity e))
            {
                e = em.CreateEntity(typeof(BuildingRegistry));
                em.SetName(e, "BuildingRegistry");
            }

            BuildingRegistry r = em.GetComponentData<BuildingRegistry>(e);
            r.Version++;
            int id = 0;
            if (newSite)
            {
                if (r.NextSiteId <= 0) r.NextSiteId = 1;
                id = r.NextSiteId++;
            }

            em.SetComponentData(e, r);
            return id;
        }

        /// <summary>
        /// Grows a building on a free plot (a package model that fits it, or a
        /// generated one) and starts its construction
        /// now. Placing is instant; the building is usable when its build time
        /// has passed on the calendar. Returns Entity.Null when the zone allows
        /// nothing on the plot.
        /// </summary>
        public static Entity Place(EntityManager em, in Plot plot, in SimClock clock, TerrainMap map)
        {
            ZoneRules zone = ZoneCatalog.FromValue(plot.Zone);
            Random random = SimRandom.ForEntity(clock.WorldSeed, GenerateStream, clock.Tick, (int)(plot.Key ^ (plot.Key >> 32)));
            // A package model that fits the plot first; a generated building when none does.
            if (!PackBuildings.TryPick(plot, zone, ZoneCatalog.Construction, Core.Assets.AssetCatalog.Current.Growables, ref random, out Building building) &&
                !BuildingGenerator.TryGenerate(plot, zone, ZoneCatalog.Construction, ref random, out building))
            {
                return Entity.Null;
            }

            building.GroundLevel = GroundLevel(map, building.Footprint);
            Entity e = em.CreateEntity(typeof(Building), typeof(UnderConstruction));
            // A stable id from the saved counter, so saves (and households' homes) refer to it the same on every replay.
            Core.Saving.PersistentIds.Assign(em, e);
            em.SetComponentData(e, building);
            // The instant-construction cheat: the site finishes on the next check.
            long days = GameSetup.Current.Has(Cheats.InstantConstruction) ? 0 : building.BuildDays;
            em.SetComponentData(e, new UnderConstruction
            {
                StartMs = clock.CalendarMs,
                EndMs = clock.CalendarMs + days * Core.Calendar.GameCalendar.MsPerDay,
            });
            int siteId = Bump(em, building.FloorArea - building.HousingArea >= MinFirmFloorArea);
            if (siteId > 0)
            {
                em.AddComponentData(e, new FirmSiteSlot { Id = siteId, FirmId = -1 });
            }

            return e;
        }

        /// <summary>
        /// Starts demolishing the building or building site covering a point.
        /// Like building, it is ordered at once and takes real time: the
        /// building is emptied now (it loses its firm premises), comes down
        /// over the ruleset's demolition days, and frees its plot when the
        /// site is clear (<see cref="ConstructionSystem"/>). A site abandoned
        /// part-built takes the share of that time its progress calls for. With
        /// the instant-construction cheat, or no clock, it goes at once.
        /// Returns whether a demolition started (false when there is nothing
        /// there, or it is already coming down).
        /// </summary>
        public static bool Demolish(EntityManager em, float2 point)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(Building));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            for (int i = 0; i < buildings.Length; i++)
            {
                if (!buildings[i].Plot.Contains(point)) continue;
                Entity e = entities[i];
                if (em.HasComponent<UnderDemolition>(e)) return false;

                using EntityQuery clockQuery = em.CreateEntityQuery(typeof(SimClock));
                if (GameSetup.Current.Has(Cheats.InstantConstruction) || !clockQuery.TryGetSingleton(out SimClock clock))
                {
                    em.DestroyEntity(e);
                    Bump(em);
                    return true;
                }

                Building b = buildings[i];
                SiteShape shape = b.SiteShape;
                float standing = b.WallHeight, share = 1f;
                if (em.HasComponent<UnderConstruction>(e))
                {
                    SiteLook look = SiteStages.Construction(shape, em.GetComponentData<UnderConstruction>(e).Progress(clock.CalendarMs));
                    standing = look.FrameHeight;
                    share = math.max(0.1f, (look.FrameHeight / math.max(1f, b.WallHeight)) * 0.8f + (look.Phase >= SitePhase.Foundations ? 0.2f : 0.05f));
                    em.RemoveComponent<UnderConstruction>(e);
                }

                int days = math.max(1, (int)math.round(ZoneCatalog.Construction.DemolitionDays(b.Floors, b.BasementLevels, b.FloorArea + b.BasementArea) * share));
                em.AddComponentData(e, new UnderDemolition
                {
                    StartMs = clock.CalendarMs,
                    EndMs = clock.CalendarMs + days * Core.Calendar.GameCalendar.MsPerDay,
                    StandingHeight = standing,
                });
                if (em.HasComponent<FirmSiteSlot>(e)) em.RemoveComponent<FirmSiteSlot>(e);
                Bump(em);
                return true;
            }

            return false;
        }

        /// <summary>The ground floor sits at the highest corner of the footprint; the basement makes up the slope.</summary>
        public static float GroundLevel(TerrainMap map, in Rect2 footprint)
        {
            if (map == null) return 0f;
            System.Span<float2> corners = stackalloc float2[4];
            footprint.Corners(corners);
            float level = map.HeightAt(footprint.Centre);
            foreach (float2 c in corners)
            {
                level = math.max(level, map.HeightAt(c));
            }

            return level;
        }

        /// <summary>Removes a building whose demolition is done, freeing its plot.</summary>
        internal static void Cleared(EntityManager em, Entity e)
        {
            em.DestroyEntity(e);
            Bump(em);
        }

        /// <summary>Marks a building site finished.</summary>
        internal static void Finish(EntityManager em, Entity e)
        {
            em.RemoveComponent<UnderConstruction>(e);
            Bump(em);
        }
    }

    /// <summary>
    /// Finishes building sites when their build time has passed on the
    /// calendar, and clears demolition sites (removing the building and
    /// freeing its plot) when theirs has.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]
    public partial class ConstructionSystem : SystemBase
    {
        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            RequireAnyForUpdate(GetEntityQuery(ComponentType.ReadOnly<UnderConstruction>()),
                GetEntityQuery(ComponentType.ReadOnly<UnderDemolition>()));
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!clock.StartedNewDay && clock.Tick % SimConstants.TicksPerSecond != 0)
            {
                return;
            }

            CompleteDependency();
            using EntityQuery query = EntityManager.CreateEntityQuery(typeof(UnderConstruction));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<UnderConstruction> sites = query.ToComponentDataArray<UnderConstruction>(Allocator.Temp);
            for (int i = 0; i < sites.Length; i++)
            {
                if (clock.CalendarMs >= sites[i].EndMs)
                {
                    BuildingPlacement.Finish(EntityManager, entities[i]);
                }
            }

            using EntityQuery cleared = EntityManager.CreateEntityQuery(typeof(UnderDemolition));
            using NativeArray<Entity> doomed = cleared.ToEntityArray(Allocator.Temp);
            using NativeArray<UnderDemolition> works = cleared.ToComponentDataArray<UnderDemolition>(Allocator.Temp);
            for (int i = 0; i < works.Length; i++)
            {
                if (clock.CalendarMs >= works[i].EndMs)
                {
                    BuildingPlacement.Cleared(EntityManager, doomed[i]);
                }
            }
        }
    }

    /// <summary>
    /// Private developers building on zoned land. Until demand exists (M2),
    /// a stand-in: once a calendar day, each free plot gets a small chance of a
    /// new building site, up to a few a day, more or less likely with the
    /// broadband around it as the zone's uses care (<see cref="BroadbandDemand"/>).
    /// Deterministic: plots in layout order, one random stream per day.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(ConstructionSystem))]
    public partial class DevelopmentSystem : SystemBase
    {
        /// <summary>Random stream id for development. Never reuse it for something else.</summary>
        public const uint Stream = 0x7A0E1002u;

        /// <summary>Chance per day that a developer starts building on a given free plot.</summary>
        public static float DailyChance = 1f / 60f;

        /// <summary>Most new building sites a day.</summary>
        public static int MaxStartsPerDay = 8;

        /// <summary>Lets tests and the console stop growth.</summary>
        public static bool Enabled = true;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!Enabled || !clock.StartedNewDay || !MapSession.HasMap || ZoneCatalog.Zones.Count == 0)
            {
                return;
            }

            CompleteDependency();
            Run(EntityManager, clock, MapSession.Current);
        }

        /// <summary>One day of development. Returns the number of sites started.</summary>
        public static int Run(EntityManager em, in SimClock clock, TerrainMap map)
        {
            PlotLayout layout = PlotService.Get(em, map);
            if (layout == null) return 0;

            Random random = SimRandom.ForTick(clock.WorldSeed, Stream, clock.Tick);
            var chosen = new List<Plot>();
            IReadOnlyList<Plot> plots = layout.Plots;
            BroadbandMap broadband = Broadband(em);
            long expected = Utilities.UtilityStatus.Telecom.ExpectedKbps;
            for (int i = PlotService.OccupiedCount; i < plots.Count && chosen.Count < MaxStartsPerDay; i++)
            {
                // Broadband around the plot draws developers of offices strongly, of shops less, of homes barely.
                float chance = DailyChance;
                if (broadband != null)
                {
                    float2 c = plots[i].Area.Centre;
                    chance = chance * broadband.FactorPermille(c.x, c.y, BroadbandSensitivity(ZoneCatalog.FromValue(plots[i].Zone)), expected) / 1000f;
                }

                if (random.NextFloat() < chance) chosen.Add(plots[i]);
            }

            int started = 0;
            foreach (Plot p in chosen)
            {
                if (BuildingPlacement.Place(em, p, clock, map) != Entity.Null) started++;
            }

            return started;
        }

        /// <summary>
        /// Broadband by area from every building's link at the last utility
        /// solve, or null before the first solve (nothing known: no weighting).
        /// </summary>
        public static BroadbandMap Broadband(EntityManager em)
        {
            if (Utilities.UtilityStatus.SolvedAtMs == 0) return null;
            var map = new BroadbandMap();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<UtilityService>());
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            using NativeArray<UtilityService> services = query.ToComponentDataArray<UtilityService>(Allocator.Temp);
            for (int i = 0; i < buildings.Length; i++)
            {
                map.Add(buildings[i].Footprint.Centre.x, buildings[i].Footprint.Centre.y, services[i].Data, services[i].DataKbps);
            }

            return map;
        }

        /// <summary>How much what a zone grows cares about broadband, thousandths: its uses weighed by the middle of their allowed shares.</summary>
        public static int BroadbandSensitivity(ZoneRules zone)
        {
            if (zone == null) return 0;
            var weight = new long[ZoneRules.UseCount];
            foreach (UseShare u in zone.Uses)
            {
                if ((int)u.Use < weight.Length) weight[(int)u.Use] += (u.MinMilli + u.MaxMilli) / 2;
            }

            return BroadbandDemand.MixSensitivityPermille(weight);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            DailyChance = 1f / 60f;
            MaxStartsPerDay = 8;
            Enabled = true;
        }
    }
}
