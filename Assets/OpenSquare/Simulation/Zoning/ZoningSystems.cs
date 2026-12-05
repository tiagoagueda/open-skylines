using System.Collections.Generic;
using OpenSquare.Core;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Terrain.Import;
using OpenSquare.Core.Utilities;
using OpenSquare.Core.Zoning;
using OpenSquare.Simulation.Roads;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Simulation.Zoning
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

        /// <summary>
        /// Real parcels to lay plots on, in key order (issue #261). Null means
        /// the current map's own (<see cref="RealPlots.FileName"/> in its
        /// folder; none for an invented map); tests may set a list instead.
        /// </summary>
        public static IReadOnlyList<(ulong key, Rect2 area)> RealOverride;

        static string s_RealFolder;
        static List<(ulong key, Rect2 area)> s_Real;

        /// <summary>The real parcels of the map in a folder, read once per folder, as plot rectangles in key order.</summary>
        public static IReadOnlyList<(ulong key, Rect2 area)> RealParcels(string folder)
        {
            if (s_Real != null && s_RealFolder == folder) return s_Real;
            var list = new List<(ulong key, Rect2 area)>();
            try
            {
                foreach (RealPlot p in RealPlots.Load(folder))
                {
                    list.Add((p.PlotKey, new Rect2(new float2(p.CentreX, p.CentreZ), new float2(p.ForwardX, p.ForwardZ), new float2(p.HalfWidth, p.HalfDepth))));
                }
            }
            catch (System.IO.IOException e)
            {
                // A damaged plots file is not worth failing over: generated plots cover the land.
                UnityEngine.Debug.LogWarning($"OpenSquare: real plots not read ({e.Message})");
            }

            list.Sort((a, b) => a.key.CompareTo(b.key));
            s_RealFolder = folder;
            s_Real = list;
            return list;
        }

        static readonly PlotLayout s_Layout = new PlotLayout();
        static readonly List<Plot> s_Occupied = new List<Plot>();
        static (TerrainMap map, uint roads, uint zoning, uint buildings, object zones, uint seed, int roadsSource, int catalog, object real) s_Built;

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
            IReadOnlyList<(ulong key, Rect2 area)> real = RealOverride ?? RealParcels(MapSession.Folder);
            var key = (map, roads.Version, map.Zoning.Revision, BuildingPlacement.Version(em), (object)ZoneCatalog.Zones, seed,
                RoadsOverride == null ? 0 : RoadsOverride.GetHashCode(), Core.Assets.AssetCatalog.Generation, (object)real);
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
            s_Layout.Build(roads, p => map.Zoning.At(p), ZoneCatalog.FromValue, s_Occupied, new float4(d.Min, d.Max), seed, WidthsFor, real);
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
            RealOverride = null;
            s_Real = null;
            s_RealFolder = null;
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
        internal static int Bump(EntityManager em, bool newSite = false)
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
        /// nothing on the plot. With <paramref name="weighGround"/> (a developer
        /// choosing freely, <see cref="DevelopmentSystem"/>) dear ground may also
        /// put them off: Entity.Null then too (issue #232).
        /// </summary>
        public static Entity Place(EntityManager em, in Plot plot, in SimClock clock, TerrainMap map, float replacesFloorArea = 0f, bool weighGround = false)
        {
            ZoneRules zone = ZoneCatalog.FromValue(plot.Zone);
            Random random = SimRandom.ForEntity(clock.WorldSeed, GenerateStream, clock.Tick, (int)(plot.Key ^ (plot.Key >> 32)));
            // Under a bridge or viaduct (issue #35) a building grows only as tall as fits below the deck, its clearance kept,
            // and nothing grows on a pier.
            float plotBase = PlotBase(map, plot.Area);
            float headroom = OverheadStructures.BuildingHeadroom(em, plot.Area, plotBase);
            // Height limits (issue #119): airport cones and protected views take the same room off the zone's limit.
            float heightLimit = OverheadStructures.HeightLimitOver(map, plot.Area);
            headroom = math.min(headroom, Core.Terrain.Layers.HeightLimits.Headroom(heightLimit, plotBase));
            if (zone != null && headroom < zone.MaxHeight)
            {
                if (headroom < MinHeadroom) return Entity.Null;
                zone = zone.WithMaxHeight(headroom);
            }
            // A package model that fits the plot first; a generated building when none does.
            // Only models the calendar offers today grow (docs/ASSETS.md "Dates"); what stands already stays.
            IReadOnlyList<Core.Assets.CatalogAsset> growables = Core.Assets.AssetAvailability.FilterCached(Core.Assets.AssetCatalog.Current.Growables, clock.CalendarMs);
            // A redevelopment (issue #259) builds bigger than what it replaces: RedevelopmentSystem.Bigger.
            Building building;
            if (replacesFloorArea > 0f
                    ? !RedevelopmentSystem.Bigger(plot, zone, growables, replacesFloorArea, ref random, out building)
                    : !PackBuildings.TryPick(plot, zone, ZoneCatalog.Construction, growables, ref random, out building) &&
                      !BuildingGenerator.TryGenerate(plot, zone, ZoneCatalog.Construction, ref random, out building))
            {
                return Entity.Null;
            }

            // Not every building is a rectangle (issue #263): an L, or a block round a courtyard.
            FootprintOutline outline = BuildingGenerator.Shape(ref building, plot, zone, ZoneCatalog.Construction,
                replacesFloorArea > 0f ? replacesFloorArea * Redevelopment.MinGain : 0f);

            // Slopes (docs/design/LAND.md "Slopes"): too steep a plot for this kind of building grows nothing;
            // otherwise the entrance meets the street, a pad is graded into the plot (layer 1) and a plinth takes the rest.
            // Foundations and basements by geology (issue #232, Core.Geology.Groundworks): the ground under the footprint,
            // read before the pad changes it, times the works below ground and may put a developer off.
            Core.Geology.GroundColumn column = Core.Geology.MapGeology.Current?.ColumnAt(building.Footprint.Centre.x, building.Footprint.Centre.y);
            bool padWalls = false;   // a pad cut deep into the hill is held by retaining walls at the plot's edge (#571)
            if (map != null)
            {
                SlopeSurvey ground = Survey(map, building.Footprint);
                if (!SlopedSite.Fits(ground, SlopedSite.MaxSlope((int)building.MainUse))) return Entity.Null;
                building.GroundLevel = SlopedSite.GroundLevel(ground);
                padWalls = SlopedSite.WallsFor(ground, building.GroundLevel);
            }
            else building.GroundLevel = 0f;

            // The building as shaped, on its graded ground, under any height limit (issue #119) and under any deck over it (issue #35).
            if (!float.IsPositiveInfinity(heightLimit) &&
                !Core.Terrain.Layers.HeightLimits.Fits(OverheadStructures.HeightLimitOver(map, building.Footprint), building.GroundLevel, building.Height))
            {
                return Entity.Null;
            }

            if (!float.IsPositiveInfinity(headroom) &&
                !OverheadStructures.Check(em, building.Footprint, building.GroundLevel, building.Height, Core.Roads.Bridges.BridgeRules.Current.BuildingClearance).Clear)
            {
                return Entity.Null;
            }

            // Below the surface (issue #231): no basement cuts into a tunnel, car park or station.
            if (!OpenSquare.Simulation.Underground.UndergroundIndex.BasementClear(em, building, out _)) return Entity.Null;

            int padDig = 10_000;
            if (column != null)
            {
                double padVolume = map != null ? Terraformer.GradePad(map, plot.Area, building.Footprint, building.GroundLevel, TerraformContext.Game, apply: false, walls: padWalls).Volume : 0.0;
                Core.Geology.BuildingGroundworks works = Core.Geology.Groundworks.For(column, building.Height, building.BasementLevels, building.BasementDepth,
                    building.FloorArea + building.BasementArea, padVolume, ZoneCatalog.Construction.DaysPerBasementLevel);
                int goAhead = Core.Geology.Groundworks.GoAheadBp(works.CostFactorBp);
                if (weighGround && goAhead < 10_000 && random.NextInt(10_000) >= goAhead) return Entity.Null;
                building.BuildDays = math.max(1, building.BuildDays + works.ExtraDays);
                padDig = works.PadDigCostBp;
            }

            if (map != null)
            {
                // The pad's retaining walls, from the ground before it is graded: a developer's, saved and drawn with the waterworks (#571).
                if (padWalls) OpenSquare.Simulation.Utilities.WaterworksSession.PadWalls(PadWallEdges(map, plot.Area, building.Footprint, building.GroundLevel), clock.CalendarMs, true);
                TerraformResult pad = Terraformer.GradePad(map, plot.Area, building.Footprint, building.GroundLevel, TerraformContext.Game, walls: padWalls);
                building.BuildDays += SlopedSite.EarthworksDays(pad.Volume, padDig);
            }

            // The year it goes up picks its regional style's era (Core.Zoning.BuildingStyles).
            building.BuiltYear = (short)math.clamp(Core.Calendar.GameCalendar.YearOf(clock.CalendarMs), 1, short.MaxValue);
            Entity e = em.CreateEntity(typeof(Building), typeof(UnderConstruction));
            // A stable id from the saved counter, so saves (and households' homes) refer to it the same on every replay.
            Core.Saving.PersistentIds.Assign(em, e);
            em.SetComponentData(e, building);
            BuildingOutlines.Attach(em, e, outline);
            // The instant-construction cheat: the site finishes on the next check.
            bool instant = GameSetup.Current.Has(Cheats.InstantConstruction);
            // The game's construction speed (#633) shortens the permit and the works; the building keeps its realistic days.
            ConstructionSpeed speed = GameSetup.Current.ConstructionSpeed;
            long days = instant ? 0 : ConstructionSpeeds.Days(building.BuildDays, speed);
            // The building permit (issue #323): the site waits for it before work starts (StartMs in the future;
            // the builders, the weather and the view leave it alone until then), and the application pays the fee.
            BuildingPermitRules permits = ZoneCatalog.Construction.Permits;
            int grossM2 = (int)math.round(building.FloorArea + building.BasementArea);
            long startMs = permits.StartMs(clock.CalendarMs, grossM2, instant, speed);
            em.SetComponentData(e, new UnderConstruction
            {
                StartMs = startMs,
                EndMs = startMs + days * Core.Calendar.GameCalendar.MsPerDay,
            });
            long fee = permits.FeeCents(grossM2);
            if (fee > 0) EconomySession.Current?.Budget?.Receive(BuildingPermitRules.FeeLine, fee);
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
            // Plots round real outlines can overlap (issue #263): the building actually under the point goes first.
            int under = -1;
            for (int i = 0; i < buildings.Length && under < 0; i++)
            {
                if (!buildings[i].Plot.Contains(point)) continue;
                FootprintOutline outline = BuildingOutlines.Of(em, entities[i]);
                if (outline != null && outline.Contains(point.x, point.y)) under = i;
            }

            for (int i = 0; i < buildings.Length; i++)
            {
                if (!buildings[i].Plot.Contains(point) || (under >= 0 && i != under)) continue;
                return Demolish(em, entities[i]);
            }

            return false;
        }

        /// <summary>
        /// Starts demolishing one building or building site, as
        /// <see cref="Demolish(EntityManager, float2)"/> does. False when it is
        /// no building or is already coming down.
        /// </summary>
        public static bool Demolish(EntityManager em, Entity e)
        {
            if (!em.Exists(e) || !em.HasComponent<Building>(e) || em.HasComponent<UnderDemolition>(e)) return false;
            // Nobody repairs what is coming down.
            Disasters.DisasterDamage.BuildingGoing(em, e);

            using EntityQuery clockQuery = em.CreateEntityQuery(typeof(SimClock));
            if (GameSetup.Current.Has(Cheats.InstantConstruction) || !clockQuery.TryGetSingleton(out SimClock clock))
            {
                em.DestroyEntity(e);
                Bump(em);
                return true;
            }

            Building b = em.GetComponentData<Building>(e);
            SiteShape shape = b.SiteShape;
            float standing = b.WallHeight, share = 1f;
            if (em.HasComponent<UnderConstruction>(e))
            {
                SiteLook look = SiteStages.Construction(shape, em.GetComponentData<UnderConstruction>(e).Progress(clock.CalendarMs));
                standing = look.FrameHeight;
                share = math.max(0.1f, (look.FrameHeight / math.max(1f, b.WallHeight)) * 0.8f + (look.Phase >= SitePhase.Foundations ? 0.2f : 0.05f));
                em.RemoveComponent<UnderConstruction>(e);
            }

            int days = ConstructionSpeeds.Days(
                math.max(1, (int)math.round(ZoneCatalog.Construction.DemolitionDays(b.Floors, b.BasementLevels, b.FloorArea + b.BasementArea) * share)),
                GameSetup.Current.ConstructionSpeed);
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

        /// <summary>The ground floor sits at the highest corner of the footprint; the basement makes up the slope.</summary>
        public static float GroundLevel(TerrainMap map, in Rect2 footprint) =>
            map == null ? 0f : SlopedSite.GroundLevel(Survey(map, footprint));

        /// <summary>The ground at a footprint's corners and centre, for building on slopes (<see cref="SlopedSite"/>).</summary>
        /// <summary>Least room over a plot worth building under a bridge, metres: one low storey.</summary>
        public const float MinHeadroom = 3f;

        /// <summary>The highest ground under a plot, where a building on it stands at most (0 with no map).</summary>
        static float PlotBase(TerrainMap map, in Rect2 area)
        {
            if (map == null) return 0f;
            System.Span<float2> corners = stackalloc float2[4];
            area.Corners(corners);
            float high = map.HeightAt(area.Centre);
            foreach (float2 c in corners) high = math.max(high, map.HeightAt(c));
            return high;
        }

        /// <summary>Metres between the points a pad's walls are worked out at along the plot's edges (#571).</summary>
        const float PadWallStep = 2f;

        /// <summary>
        /// The plot's back and side edges (not the street's) for a pad cut with
        /// walls (issue #571): along each, the pad's graded height just inside
        /// and the ground just outside, from the ground as it is now (before the
        /// pad is graded), with which side of the line the outside is.
        /// </summary>
        static List<(float[] xs, float[] zs, float[] inner, float[] outer, bool outerLeft)> PadWallEdges(TerrainMap map, in Rect2 plot, in Rect2 footprint, float level)
        {
            var edges = new List<(float[], float[], float[], float[], bool)>();
            System.Span<float2> c = stackalloc float2[4];
            plot.Corners(c);
            // Back (outside: behind the plot), right, left; corners back left, back right, front right, front left.
            (float2 a, float2 b, float2 outward)[] sides =
            {
                (c[0], c[1], -plot.Forward),
                (c[1], c[2], plot.Right),
                (c[3], c[0], -plot.Right),
            };

            foreach ((float2 a, float2 b, float2 outward) in sides)
            {
                float length = math.distance(a, b);
                int n = math.max(2, (int)math.ceil(length / PadWallStep) + 1);
                var xs = new float[n];
                var zs = new float[n];
                var inner = new float[n];
                var outer = new float[n];
                for (int k = 0; k < n; k++)
                {
                    float2 p = math.lerp(a, b, k / (float)(n - 1));
                    float2 inside = p - outward * 0.5f;
                    xs[k] = p.x;
                    zs[k] = p.y;
                    inner[k] = Terraformer.PadHeight(plot, footprint, level, inside, map.HeightAt(inside), walls: true);
                    outer[k] = map.HeightAt(p + outward * 0.5f);
                }

                float2 d = b - a;
                edges.Add((xs, zs, inner, outer, math.dot(new float2(-d.y, d.x), outward) > 0f));
            }

            return edges;
        }

        public static SlopeSurvey Survey(TerrainMap map, in Rect2 footprint)
        {
            System.Span<float2> corners = stackalloc float2[4];
            footprint.Corners(corners);
            return new SlopeSurvey(map.HeightAt(corners[0]), map.HeightAt(corners[1]), map.HeightAt(corners[2]), map.HeightAt(corners[3]),
                map.HeightAt(footprint.Centre), footprint.HalfSize.x * 2f, footprint.HalfSize.y * 2f);
        }

        /// <summary>
        /// Adds buildings that already stand, finished (a real place's buildings
        /// at the start of a game, issue #150), in the order given: each gets a
        /// persistent id, and firm premises when it has a zone and floor area
        /// for business (<paramref name="premises"/>). The registry changes
        /// once, so plots and views rebuild once. Returns how many were added.
        /// <paramref name="outlines"/>, when given, holds each one's real outline
        /// (issue #263), or null for a rectangle. <paramref name="listed"/>,
        /// when given, says which are listed heritage (issue #277).
        /// </summary>
        public static int AddStanding(EntityManager em, IReadOnlyList<Building> buildings, IReadOnlyList<bool> premises,
            IReadOnlyList<FootprintOutline> outlines = null, IReadOnlyList<bool> listed = null)
        {
            if (buildings.Count == 0) return 0;
            for (int i = 0; i < buildings.Count; i++)
            {
                Entity e = em.CreateEntity(typeof(Building));
                Core.Saving.PersistentIds.Assign(em, e);
                em.SetComponentData(e, buildings[i]);
                if (outlines != null) BuildingOutlines.Attach(em, e, outlines[i]);
                if (listed != null && listed[i]) em.AddComponentData(e, new HeritageListed());
                if (premises[i] && ZoneCatalog.FromValue(buildings[i].Zone) != null &&
                    buildings[i].FloorArea - buildings[i].HousingArea >= MinFirmFloorArea)
                {
                    em.AddComponentData(e, new FirmSiteSlot { Id = Bump(em, true), FirmId = -1 });
                }
            }

            Bump(em);
            return buildings.Count;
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
            long hoursPassed = Core.Sky.WeatherModel.HourNumber(clock.CalendarMs) - Core.Sky.WeatherModel.HourNumber(clock.PreviousCalendarMs);
            if (hoursPassed > 0 && SystemAPI.TryGetSingleton(out Core.Sky.WeatherNow weather))
            {
                CompleteDependency();
                DelayForWeather(EntityManager, clock, weather.State, hoursPassed);
            }

            // Each day private sites buy their work from builders, who need workers and materials (issue #276).
            if (clock.StartedNewDay)
            {
                CompleteDependency();
                PrivateConstructionWork.Day(EntityManager, clock);
            }

            if (!clock.StartedNewDay && clock.Tick % SimConstants.TicksPerSecond != 0)
            {
                return;
            }

            CompleteDependency();
            Run(EntityManager, clock, MapSession.HasMap ? MapSession.Current : null);
        }

        /// <summary>
        /// Building and demolition sites lose the work the weather stopped in
        /// the hour (or hours) just ended (issue #339,
        /// <see cref="Core.Sky.WeatherEffects.ConstructionWorkFactor"/>): rain,
        /// frost, snow, gales and storms. A site that lost work is paused for
        /// that time, its start and end both moved on, so it keeps its build
        /// time and finishes later. Runs on the first tick of each calendar
        /// hour with the simulated (saved) weather of the moment, and only
        /// changes saved times, so it replays the same.
        /// </summary>
        public static void DelayForWeather(EntityManager em, in SimClock clock, in Core.Sky.WeatherState weather, long hoursPassed)
        {
            float work = Core.Sky.WeatherEffects.ConstructionWorkFactor(weather);
            if (work >= 1f || GameSetup.Current.Has(Cheats.InstantConstruction))
            {
                return;
            }

            long lost = (long)math.round((1f - work) * math.min(hoursPassed, 48L) * (double)Core.Calendar.GameCalendar.MsPerHour);
            if (lost <= 0)
            {
                return;
            }

            using (EntityQuery query = em.CreateEntityQuery(typeof(UnderConstruction)))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            using (NativeArray<UnderConstruction> sites = query.ToComponentDataArray<UnderConstruction>(Allocator.Temp))
            {
                for (int i = 0; i < sites.Length; i++)
                {
                    UnderConstruction s = sites[i];
                    if (s.StartMs > clock.PreviousCalendarMs || s.EndMs <= clock.CalendarMs) continue;
                    s.StartMs += lost;
                    s.EndMs += lost;
                    em.SetComponentData(entities[i], s);
                }
            }

            using (EntityQuery query = em.CreateEntityQuery(typeof(UnderDemolition)))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            using (NativeArray<UnderDemolition> works = query.ToComponentDataArray<UnderDemolition>(Allocator.Temp))
            {
                for (int i = 0; i < works.Length; i++)
                {
                    UnderDemolition d = works[i];
                    if (d.StartMs > clock.PreviousCalendarMs || d.EndMs <= clock.CalendarMs) continue;
                    d.StartMs += lost;
                    d.EndMs += lost;
                    em.SetComponentData(entities[i], d);
                }
            }
        }

        /// <summary>One check: finishes and clears the sites whose time has come.</summary>
        public static void Run(EntityManager em, in SimClock clock, TerrainMap map)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(UnderConstruction));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<UnderConstruction> sites = query.ToComponentDataArray<UnderConstruction>(Allocator.Temp);
            List<(ulong id, Building building)> finished = null;
            for (int i = 0; i < sites.Length; i++)
            {
                if (clock.CalendarMs >= sites[i].EndMs)
                {
                    if (Core.Modding.PluginEvents.Open && em.HasComponent<Building>(entities[i]))
                    {
                        (finished ??= new List<(ulong, Building)>()).Add((Core.Saving.PersistentIds.Of(em, entities[i]), em.GetComponentData<Building>(entities[i])));
                    }

                    BuildingPlacement.Finish(em, entities[i]);
                }
            }

            // Plugin events (issue #364), by persistent id: the same order however the chunks were laid out after a load.
            if (finished != null)
            {
                finished.Sort((a, b) => a.id.CompareTo(b.id));
                foreach ((ulong id, Building b) in finished)
                {
                    float2 centre = b.Footprint.Centre;
                    Core.Modding.PluginEventSources.BuildingFinished(clock.CalendarMs, id, ZoneCatalog.FromValue(b.Zone)?.Id,
                        b.Floors, b.Homes, b.Jobs, centre.x, centre.y);
                }
            }

            using EntityQuery cleared = em.CreateEntityQuery(typeof(UnderDemolition));
            using NativeArray<Entity> doomed = cleared.ToEntityArray(Allocator.Temp);
            using NativeArray<UnderDemolition> works = cleared.ToComponentDataArray<UnderDemolition>(Allocator.Temp);
            List<Entity> redeveloped = null;
            for (int i = 0; i < works.Length; i++)
            {
                if (clock.CalendarMs < works[i].EndMs) continue;
                // A redevelopment's bigger building goes up on the cleared plot at once (issue #259).
                if (works[i].RedevelopZone != 0) (redeveloped ??= new List<Entity>()).Add(doomed[i]);
                else BuildingPlacement.Cleared(em, doomed[i]);
            }

            if (redeveloped != null) RedevelopmentSystem.Rebuild(em, redeveloped, clock, map);
        }
    }

    /// <summary>
    /// Private developers building on zoned land, as demand calls for (issue
    /// #258, <see cref="DevelopmentDemand"/>): once a calendar day each free
    /// plot gets a chance of a new building site, scaled by the demand for the
    /// uses its zone allows (homes from vacancies and would-be arrivals, shops,
    /// offices, industry and farms from firms looking for premises and from job
    /// seekers) and by the broadband around it as those uses care
    /// (<see cref="BroadbandDemand"/>). The plots drawn are built best first
    /// (highest demand and broadband), up to a few a day, and each building
    /// started takes what it supplies off the day's demand, so developers stop
    /// when the need is met. With no people simulated, every use is wanted.
    /// Deterministic: plots in layout order, one random stream per day.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(ConstructionSystem))]
    public partial class DevelopmentSystem : SystemBase
    {
        /// <summary>Random stream id for development. Never reuse it for something else.</summary>
        public const uint Stream = 0x7A0E1002u;

        /// <summary>Chance per day that a developer starts building on a given free plot whose uses are all in full demand.</summary>
        public static float DailyChance = 1f / 30f;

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
            var drawn = new List<(int index, float chance)>();
            IReadOnlyList<Plot> plots = layout.Plots;
            BroadbandMap broadband = Broadband(em);
            long expected = Utilities.UtilityStatus.Telecom.ExpectedKbps;
            DevelopmentDemand demand = Demand(em);
            LastDemand = demand;
            var weights = new Dictionary<ZoneRules, long[]>();
            long[] Weights(ZoneRules z)
            {
                if (z == null) return UseWeights(null);
                if (!weights.TryGetValue(z, out long[] w)) weights[z] = w = UseWeights(z);
                return w;
            }

            for (int i = PlotService.OccupiedCount; i < plots.Count; i++)
            {
                // Demand for what the zone allows, then broadband around the plot: it draws developers of offices strongly, of shops less, of homes barely.
                ZoneRules zone = ZoneCatalog.FromValue(plots[i].Zone);
                float chance = DailyChance * demand.ForMix(Weights(zone)) / 1000f;
                if (broadband != null)
                {
                    float2 c = plots[i].Area.Centre;
                    chance = chance * broadband.FactorPermille(c.x, c.y, BroadbandSensitivity(zone), expected) / 1000f;
                }

                // Contaminated ground (issue #113) puts off developers of homes and farms, less those of shops and offices.
                chance = chance * GroundContaminationSystem.DevelopmentPermille(map, zone, plots[i].Area.Centre) / 1000f;
                // Farmers want fertile soil (issue #120).
                chance = chance * SoilFertilitySystem.DevelopmentPermille(map, zone, plots[i].Area.Centre) / 1000f;
                // No homes or shops inside a tanker terminal's safety distance (#428).
                chance = chance * OpenSquare.Simulation.Transport.TankerSession.DevelopmentPermille(zone, plots[i].Area.Centre) / 1000f;

                if (random.NextFloat() < chance) drawn.Add((i, chance));
            }

            // Developers take the plots that promise most first (stable: equal ones in layout order).
            var chosen = new List<int>(drawn.Count);
            foreach ((int index, float chance) d in System.Linq.Enumerable.OrderByDescending(drawn, d => d.chance)) chosen.Add(d.index);

            // Developers may merge or split plots first (Core.Zoning.PlotChanges), from a stream of their own.
            // A plot merged into one built on earlier today is gone: what is taken today is skipped.
            Random changes = SimRandom.ForTick(clock.WorldSeed, PlotChangeStream, clock.Tick);
            var taken = new List<Rect2>();
            var absorbed = new List<int>();
            int started = 0;
            foreach (int i in chosen)
            {
                if (started >= MaxStartsPerDay) break;
                Plot original = plots[i];
                if (Overlaps(taken, original.Area)) continue;
                // Buildings started earlier today may have met the need this zone answers.
                if (demand.ForMix(Weights(ZoneCatalog.FromValue(original.Zone))) == 0) continue;
                Plot p = MergeAndSplit ? Reshape(layout, i, ref changes, taken, absorbed) : original;
                Entity e = BuildingPlacement.Place(em, p, clock, map, weighGround: true);
                // Nothing grows on the merged or split plot: the developer builds on the plot as it was.
                if (e == Entity.Null && !p.Area.Centre.Equals(original.Area.Centre))
                {
                    p = original;
                    e = BuildingPlacement.Place(em, p, clock, map, weighGround: true);
                }

                if (e == Entity.Null) continue;
                started++;
                taken.Add(p.Area);
                Supply(demand, em.GetComponentData<Building>(e));
            }

            return started;
        }

        /// <summary>Random stream id for merging and splitting plots. Never reuse it for something else.</summary>
        public const uint PlotChangeStream = 0x7A0E1004u;

        /// <summary>Lets tests and the console keep plots as laid out.</summary>
        public static bool MergeAndSplit = true;

        /// <summary>
        /// The plot a developer builds on: merged with the free plots beside it,
        /// part of it when split, or as it is (<see cref="PlotChanges.Choose"/>).
        /// Two numbers are drawn for every plot, whatever is chosen, so one
        /// plot's choice never shifts the next one's.
        /// </summary>
        static Plot Reshape(PlotLayout layout, int index, ref Random random, List<Rect2> taken, List<int> absorbed)
        {
            IReadOnlyList<Plot> plots = layout.Plots;
            Plot plot = plots[index];
            ZoneRules zone = ZoneCatalog.FromValue(plot.Zone);
            float roll = random.NextFloat(), share = random.NextFloat();
            switch (PlotChanges.Choose(zone, plot, roll))
            {
                case PlotChange.Merge:
                    if (PlotChanges.TryMergeRun(plot, zone, plots, layout.PlotAt,
                            j => j >= PlotService.OccupiedCount && j != index && !Overlaps(taken, plots[j].Area), absorbed, out Plot merged))
                    {
                        return merged;
                    }

                    break;
                case PlotChange.Split:
                    if (PlotChanges.TrySplit(plot, zone, share, out Plot first, out _)) return first;
                    break;
            }

            return plot;
        }

        static bool Overlaps(List<Rect2> taken, in Rect2 area)
        {
            foreach (Rect2 t in taken)
            {
                if (Rect2.Overlap(t, area)) return true;
            }

            return false;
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
        public static int BroadbandSensitivity(ZoneRules zone) => zone == null ? 0 : BroadbandDemand.MixSensitivityPermille(UseWeights(zone));

        /// <summary>What a zone grows, by use: the middle of each use's allowed share, thousandths (all zero for no zone).</summary>
        public static long[] UseWeights(ZoneRules zone)
        {
            var weight = new long[ZoneRules.UseCount];
            if (zone == null) return weight;
            foreach (UseShare u in zone.Uses)
            {
                if ((int)u.Use < weight.Length) weight[(int)u.Use] += (u.MinMilli + u.MaxMilli) / 2;
            }

            return weight;
        }

        /// <summary>The demand developers answered on the last day they ran, for the HUD and the console (derived each day, not saved); null before.</summary>
        public static DevelopmentDemand LastDemand { get; private set; }

        /// <summary>
        /// Today's demand by use (<see cref="DevelopmentDemand"/>), from the
        /// people's statistics and settings, the homes and premises standing,
        /// empty and going up, the housing and job markets, and the premises
        /// firms could not find (<see cref="EconomyWorld.PremisesWantedM2"/>).
        /// A world without people wants everything.
        /// </summary>
        public static DevelopmentDemand Demand(EntityManager em)
        {
            using EntityQuery people = em.CreateEntityQuery(ComponentType.ReadOnly<People.PeopleSingleton>(),
                ComponentType.ReadOnly<Core.People.PopulationStats>(), ComponentType.ReadOnly<Core.People.PeopleSettings>());
            if (!people.TryGetSingletonEntity<People.PeopleSingleton>(out Entity singleton)) return DevelopmentDemand.Everything();
            Core.People.PopulationStats stats = em.GetComponentData<Core.People.PopulationStats>(singleton);
            Core.People.PeopleSettings settings = em.GetComponentData<Core.People.PeopleSettings>(singleton);

            var input = new DevelopmentDemand.Inputs
            {
                Households = stats.Households,
                Homeless = stats.Homeless,
                JobSeekers = stats.JobSeekers,
                DemandPercent = GameSetup.Current.DemandPercent,
                PremisesWantedM2 = new long[DevelopmentDemand.UseCount],
                PremisesVacantM2 = new long[DevelopmentDemand.UseCount],
                PremisesBuildingM2 = new long[DevelopmentDemand.UseCount],
            };

            // Homes and premises standing, empty, and going up (ones coming down count for nothing).
            using (EntityQuery query = em.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>() },
                None = new[] { ComponentType.ReadOnly<UnderDemolition>() },
            }))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            using (NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp))
            {
                for (int i = 0; i < buildings.Length; i++)
                {
                    Building b = buildings[i];
                    bool going = em.HasComponent<UnderConstruction>(entities[i]);
                    if (going) input.HomesBuilding += b.Homes;
                    // An abandoned building's homes (issue #269) are not on offer.
                    else if (!BuildingCondition.IsAbandoned(em, entities[i])) input.Homes += b.Homes;
                    bool empty = !going && em.HasComponent<FirmSiteSlot>(entities[i]) && em.GetComponentData<FirmSiteSlot>(entities[i]).FirmId < 0;
                    for (int u = DevelopmentDemand.Shops; u < DevelopmentDemand.UseCount; u++)
                    {
                        long area = (long)math.round(b.Area((BuildingUse)u));
                        if (going) input.PremisesBuildingM2[u] += area;
                        else if (empty) input.PremisesVacantM2[u] += area;
                    }
                }
            }

            Core.People.IHousingMarket housing = Core.People.CityMarkets.Housing;
            input.VacantHomes = housing is People.ZonedHousingMarket zoned ? zoned.ZonedVacant : housing?.VacantHomes ?? 0;

            int openJobs = 0;
            if (Core.People.CityMarkets.Jobs != null)
            {
                for (int s = 0; s <= (int)SkillLevel.Expert; s++) openJobs += Core.People.CityMarkets.Jobs.OpenJobs((SkillLevel)s);
            }

            input.OpenJobs = openJobs;
            // How newcomers judge the city (HouseholdMonthSystem.Attraction), with the households' satisfaction for the quality of life they feel.
            int quality = stats.Households > 0 ? stats.AverageSatisfaction : settings.OutsideQualityOfLife;
            input.Attraction = People.HouseholdMonthSystem.Attraction(settings, stats.UnemploymentPermille, quality, openJobs, stats.JobSeekers);
            // What it compared, for the demand's main reason (issue #678).
            input.UnemploymentPermille = stats.UnemploymentPermille;
            input.QualityOfLife = quality;
            Core.People.NeighbourMigration.Reference(settings.OutsideUnemploymentPermille, settings.OutsideQualityOfLife, Core.People.CityMarkets.Neighbours,
                out input.ReferenceUnemploymentPermille, out input.ReferenceQualityOfLife);

            EconomyWorld economy = EconomySession.Current;
            if (economy != null)
            {
                for (int u = DevelopmentDemand.Shops; u < DevelopmentDemand.UseCount; u++) input.PremisesWantedM2[u] = economy.PremisesWantedM2(u);
                TaxPressures(economy.Budget, out input.ResidentTaxPermille, out input.BusinessTaxPermille);
            }

            return DevelopmentDemand.Compute(input);
        }

        /// <summary>
        /// How heavy the taxes are on households and on business against the
        /// ruleset's own rates, taken as neutral (issue #828, <see cref="TaxPressure"/>).
        /// Income, sales and home property taxes weigh on households; profit
        /// and business property taxes on firms; whole-property taxes on both.
        /// </summary>
        public static void TaxPressures(MunicipalBudget budget, out int residentPermille, out int businessPermille)
        {
            residentPermille = businessPermille = 1000;
            if (budget == null) return;
            var residents = new TaxPressure();
            var business = new TaxPressure();
            foreach (TaxRate neutral in budget.Rules.Taxes)
            {
                int rate = budget.TaxRateBp(neutral.Id);
                bool homes = neutral.Base == TaxBase.Income || neutral.Base == TaxBase.IncomeTaxCollected || neutral.Base == TaxBase.Sales
                    || (neutral.Base == TaxBase.Property && neutral.Scope != PropertyScope.Business && neutral.Scope != PropertyScope.Rural);
                bool firms = neutral.Base == TaxBase.BusinessProfit
                    || (neutral.Base == TaxBase.Property && neutral.Scope != PropertyScope.Homes && neutral.Scope != PropertyScope.Rural);
                if (homes) residents.Add(rate, neutral.RateBp);
                if (firms) business.Add(rate, neutral.RateBp);
            }

            residentPermille = residents.Permille;
            businessPermille = business.Permille;
        }

        /// <summary>Takes what a building started supplies off the day's demand.</summary>
        static void Supply(DevelopmentDemand demand, in Building b)
        {
            var area = new long[DevelopmentDemand.UseCount];
            for (int u = DevelopmentDemand.Shops; u < DevelopmentDemand.UseCount; u++) area[u] = (long)math.round(b.Area((BuildingUse)u));
            demand.Supply(b.Homes, area);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            DailyChance = 1f / 30f;
            MaxStartsPerDay = 8;
            LastDemand = null;
            Enabled = true;
            MergeAndSplit = true;
        }
    }
}
