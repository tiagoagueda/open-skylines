using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Import;
using OpenSkylines.Core.Underground;
using OpenSkylines.Core.Utilities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// The waterworks of the game in progress (issue #38, <see cref="Waterworks"/>):
    /// retaining walls, flood walls, levees, quays and canals on the open map,
    /// planned against its ground and water (<see cref="PlanWall"/>,
    /// <see cref="PlanCanal"/>, shared by the commands and the console),
    /// and the high waters they hold back, moved on each utility solve
    /// (<see cref="Step"/>, after the dams) with the tide. Flood walls and
    /// levees belong to whoever the ruleset gives storm drainage, quays and
    /// canals to whoever it gives water sources (<see cref="StateOwned"/>):
    /// the state's cost the city nothing. The city's upkeep is a monthly
    /// cost. Saved by <see cref="WaterworksSaveSection"/>. Main thread.
    /// </summary>
    public static class WaterworksSession
    {
        /// <summary>The budget line works are paid from, and the recurring upkeep's id.</summary>
        public const string BuildLine = "construction:waterworks";
        public const string UpkeepId = "utilities.waterworks";

        static Waterworks s_Works;
        static TerrainMap s_Map;
        static long s_Upkeep = -1;
        static MunicipalBudget s_Budget;

        /// <summary>The works on the open map; null without a map.</summary>
        public static Waterworks Current
        {
            get
            {
                TerrainMap map = MapSession.Current;
                if (map == null) return null;
                if (s_Works == null || s_Map != map)
                {
                    s_Works = new Waterworks();
                    s_Map = map;
                    s_Upkeep = -1;
                }

                return s_Works;
            }
        }

        /// <summary>Whether a high water stands now (flood damage reads its water).</summary>
        public static bool HasHighWater => s_Works != null && s_Works.HasHighWater;

        /// <summary>The open map's ground as the works dig and fill it (layer 1).</summary>
        public static TerrainPitGround Ground(TerrainMap map) => new TerrainPitGround(map);

        /// <summary>The effective water surface at a level-0 sample, NaN where dry.</summary>
        public static System.Func<int, int, float> WaterAt(TerrainMap map) => (i, j) => map.WaterSample(0, i, j);

        /// <summary>Whether the ruleset gives this kind of work to the state: flood walls and levees by storm drainage, quays and canals by water sources.</summary>
        public static bool StateOwned(WallKind? kind)
        {
            if (kind == WallKind.Retaining) return false;
            UtilityLayer layer = kind == WallKind.FloodWall || kind == WallKind.Levee ? UtilityLayer.StormDrainage : UtilityLayer.WaterSources;
            return UtilityRules.Current.Layer(layer).Owner == UtilityOwner.State;
        }

        /// <summary>How far the tide falls below a water surface: the map's tide on the open sea, nothing on rivers and lakes.</summary>
        public static float TideFallAt(TerrainMap map, float surface) => map.Definition.IsTidal(surface) ? map.Definition.Tide.MaxRise : 0f;

        /// <summary>Plans a wall on the open map (null without one). <paramref name="foot"/> is a quay's berth depth below low water.</summary>
        public static WallPlan PlanWall(WallKind kind, RetainingType? type, float2[] line, float top, float foot, bool highSideLeft, float bandM, bool free)
        {
            TerrainMap map = MapSession.Current;
            if (map == null || line == null) return null;
            Split(line, out float[] xs, out float[] zs);
            float tideFall = 0f;
            if (kind == WallKind.Quay)
            {
                // The tide falls as far as the sea's range; a river quay has none.
                foreach (float2 p in line)
                {
                    tideFall = math.max(tideFall, TideFallAt(map, map.WaterSurfaceAt(p)));
                }
            }

            return Waterworks.PlanWall(Ground(map), GroundModel.Current, kind, type, xs, zs, top, foot, highSideLeft, bandM, WaterAt(map), tideFall, free);
        }

        /// <summary>Plans a canal on the open map (null without one).</summary>
        public static CanalPlan PlanCanal(float2[] line, float[] widths, float[] depths, CanalBank bank, CanalUse use, bool free)
        {
            TerrainMap map = MapSession.Current;
            if (map == null || line == null) return null;
            Split(line, out float[] xs, out float[] zs);
            return Waterworks.PlanCanal(Ground(map), GroundModel.Current, xs, zs, widths, depths, bank, use, WaterAt(map), free);
        }

        /// <summary>Plans a dug canal's new width and depth at each point (issue #571) on the open map; null without one or for an unknown canal.</summary>
        public static CanalPlan PlanReprofile(int canalId, float[] widths, float[] depths, bool free)
        {
            TerrainMap map = MapSession.Current;
            Waterworks works = Current;
            if (map == null || works == null) return null;
            return works.PlanReprofile(Ground(map), GroundModel.Current, canalId, widths, depths, WaterAt(map), free);
        }

        /// <summary>
        /// Builds the retaining walls a road holds its cuttings and embankments
        /// with (issue #571, <see cref="Waterworks.PlanRoadWalls"/>) along a
        /// profile, from the ground before it was graded
        /// (<paramref name="groundAt"/>); the city's, so their upkeep is. Returns
        /// what they cost (nothing when <paramref name="free"/>, nor when
        /// <paramref name="apply"/> is false: then they are only priced).
        /// </summary>
        public static long RoadWalls(float[] xs, float[] zs, float[] ys, float halfWidth, System.Func<float, float, float> groundAt, long nowMs, bool free, bool apply,
            ulong roadId = 0)
        {
            Waterworks works = Current;
            if (works == null) return 0;
            long cents = 0;
            foreach (WallPlan plan in Waterworks.PlanRoadWalls(xs, zs, ys, halfWidth, groundAt, GroundModel.Current, free))
            {
                cents += plan.CostCents;
                if (apply) works.BuildWall(plan, null, nowMs, false).RoadId = roadId;
            }

            if (apply) works.MarkWalledRoad(roadId, true);
            return cents;
        }

        /// <summary>
        /// What taking down a road segment's walls does to the owner's money
        /// (issue #571), by the road rules' refund (<see cref="Core.Roads.RoadCostRules.DemolitionCents(long, long, long)"/>):
        /// positive a refund, negative the demolition's price; each wall by its
        /// own cost and age. 0 without walls.
        /// </summary>
        public static long RoadWallDemolitionCents(ulong roadId, long nowMs)
        {
            Waterworks works = Current;
            if (works == null || roadId == 0) return 0;
            long cents = 0;
            foreach (WaterWall w in works.RoadWallsOf(roadId))
            {
                cents += Core.Roads.RoadCostRules.Current.DemolitionCents(w.CostCents, w.BuiltMs > 0 ? nowMs - w.BuiltMs : -1, w.CostCents);
            }

            return cents;
        }

        /// <summary>
        /// Builds a developer's retaining walls along the edges of a building
        /// pad cut into the ground (issue #571): <paramref name="edges"/> each a
        /// line with the pad's level inside and the ground outside it (on the
        /// left when <c>outerLeft</c>). Cuttings only; returns what they cost
        /// the developer (the city neither pays nor keeps them).
        /// </summary>
        public static long PadWalls(IEnumerable<(float[] xs, float[] zs, float[] inner, float[] outer, bool outerLeft)> edges, long nowMs, bool apply)
        {
            Waterworks works = Current;
            if (works == null || edges == null) return 0;
            long cents = 0;
            foreach ((float[] xs, float[] zs, float[] inner, float[] outer, bool outerLeft) in edges)
            {
                foreach (WallPlan plan in Waterworks.PlanStepWalls(xs, zs, inner, outer, outerLeft, GroundModel.Current, cutsOnly: true))
                {
                    cents += plan.CostCents;
                    if (apply) works.BuildWall(plan, null, nowMs, false, true);
                }
            }

            return cents;
        }

        /// <summary>The crest a flood wall or levee needs to stand that high over the highest ground under its line, metres.</summary>
        public static float CrestFor(float2[] line, float heightM)
        {
            TerrainMap map = MapSession.Current;
            if (map == null || line == null || line.Length < 2) return float.NaN;
            Split(line, out float[] xs, out float[] zs);
            return Waterworks.CrestFor(Ground(map), xs, zs, heightM);
        }

        static void Split(float2[] line, out float[] xs, out float[] zs)
        {
            xs = new float[line.Length];
            zs = new float[line.Length];
            for (int k = 0; k < line.Length; k++)
            {
                xs[k] = line[k].x;
                zs[k] = line[k].y;
            }
        }

        /// <summary>
        /// Starts a high water at a point: a storm surge raises the sea there
        /// (on top of the tide); a river flood raises the river line nearest it
        /// (within 200 m) at stations every 400 m for up to 2 km either way,
        /// each from the river's own surface there. Returns it, or null when
        /// there is no map or no water near.
        /// </summary>
        public static HighWater StartHighWater(HighWaterKind kind, float2 at, float riseM, float hours, float radiusM, long nowMs)
        {
            TerrainMap map = MapSession.Current;
            Waterworks works = Current;
            if (map == null || works == null) return null;
            var stations = new List<(float x, float z, float baseLevel)>();
            if (kind == HighWaterKind.StormSurge)
            {
                stations.Add((at.x, at.y, map.Definition.SeaLevel));
            }
            else
            {
                RiverStations(map, at, stations);
                if (stations.Count == 0)
                {
                    float surface = map.WaterSurfaceAt(at);
                    if (float.IsNaN(surface)) return null;
                    stations.Add((at.x, at.y, surface));
                }
            }

            double total = math.max(1f, hours) * 3600.0;
            return works.StartHighWater(kind, stations, riseM, nowMs, total * 0.3, total * 0.3, total * 0.4, radiusM, map.Definition.Tide.MaxRise, map.PlayWater);
        }

        static void RiverStations(TerrainMap map, float2 at, List<(float x, float z, float baseLevel)> stations)
        {
            WaterLine best = null;
            float bestD = 200f, bestAlong = 0f;
            foreach (WaterLine line in map.WaterLines)
            {
                if (line.Points == null || line.Surface == null || line.Points.Length < 2) continue;
                float acc = 0f;
                for (int k = 1; k < line.Points.Length; k++)
                {
                    float2 a = line.Points[k - 1], ab = line.Points[k] - a;
                    float len = math.length(ab);
                    float t = len > 0f ? math.saturate(math.dot(at - a, ab) / (len * len)) : 0f;
                    float d = math.distance(at, a + ab * t);
                    if (d < bestD)
                    {
                        bestD = d;
                        best = line;
                        bestAlong = acc + t * len;
                    }

                    acc += len;
                }
            }

            if (best == null) return;
            for (float s = math.max(0f, bestAlong - 2000f); s <= bestAlong + 2000f; s += 400f)
            {
                if (!PointAlong(best, s, out float2 p, out float surface)) break;
                stations.Add((p.x, p.y, surface));
            }
        }

        static bool PointAlong(WaterLine line, float s, out float2 p, out float surface)
        {
            float acc = 0f;
            for (int k = 1; k < line.Points.Length; k++)
            {
                float len = math.distance(line.Points[k - 1], line.Points[k]);
                if (s <= acc + len)
                {
                    float t = len > 0f ? (s - acc) / len : 0f;
                    p = math.lerp(line.Points[k - 1], line.Points[k], t);
                    surface = math.lerp(line.Surface[k - 1], line.Surface[k], t);
                    return true;
                }

                acc += len;
            }

            p = default;
            surface = float.NaN;
            return false;
        }

        /// <summary>Moves the high waters on and checks the walls against them (from the utility solve, after the dams); posts the notices; books the upkeep.</summary>
        public static void Step(long nowMs, long elapsedMs)
        {
            TerrainMap map = MapSession.Current;
            if (map == null || s_Works == null || s_Map != map) return;
            float tide = map.Definition.Tide.Offset(nowMs / 3_600_000.0);
            s_Works.Step(nowMs, elapsedMs / 1000d, map.PlayWater, tide);
            Notify(nowMs, s_Works.TakeEvents());
            BookUpkeep(s_Works);
        }

        static void BookUpkeep(Waterworks works)
        {
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget == null) return;
            long upkeep = works.UpkeepCentsPerMonth();
            if (upkeep == s_Upkeep && ReferenceEquals(budget, s_Budget)) return;
            s_Upkeep = upkeep;
            s_Budget = budget;
            budget.SetRecurring(UpkeepId, Translations.Mark("Waterworks: upkeep"), upkeep);
        }

        /// <summary>The name of a kind of wall, translatable.</summary>
        public static string KindName(WallKind kind) => kind switch
        {
            WallKind.Retaining => Translations.Mark("Retaining wall"),
            WallKind.FloodWall => Translations.Mark("Flood wall"),
            WallKind.Levee => Translations.Mark("Levee"),
            _ => Translations.Mark("Quay"),
        };

        static void Notify(long nowMs, List<WaterworksEvent> events)
        {
            foreach (WaterworksEvent e in events)
            {
                var where = new float3(e.X, 0f, e.Z);
                string name = Translations.T("{0} {1}", Translations.T(KindName(e.Wall)), e.Id);
                switch (e.Kind)
                {
                    case WaterworksEventKind.HighWaterRising:
                        NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Warning, Translations.T("High water"),
                            Translations.T("The water is rising by {0}. Flood walls and levees hold it below their crests; close their gates.",
                                Core.Setup.DisplayUnits.Height(e.DepthM)), where);
                        break;
                    case WaterworksEventKind.HighWaterOver:
                        NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Info, Translations.T("High water over"),
                            Translations.T("The high water has gone down."), where);
                        break;
                    case WaterworksEventKind.Overtopped:
                        NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Critical, Translations.T("Flood defence overtopped"),
                            Translations.T("{0}: the water is {1} over its crest and floods the land behind.", name, Core.Setup.DisplayUnits.Height(e.DepthM)), where);
                        break;
                    case WaterworksEventKind.Breached:
                        NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Critical, Translations.T("Flood defence breached"),
                            Translations.T("{0} has washed out: the water pours through the breach. Repair it once the water is down.", name), where);
                        break;
                }
            }
        }

        // ------------------------------------------------------------------ saving

        public static void Write(System.IO.BinaryWriter w)
        {
            Waterworks works = Current ?? new Waterworks();
            works.Write(w);
        }

        public static void Read(System.IO.BinaryReader r)
        {
            Reset();
            Waterworks works = Current;
            if (works == null)
            {
                // No map: pass over what was written.
                new Waterworks().Read(r, null);
                return;
            }

            works.Read(r, MapSession.Current.PlayWater, Ground(MapSession.Current));
        }

        /// <summary>No works (a save without them): the crests go from the water too.</summary>
        public static void Clear()
        {
            Reset();
            Current?.Clear(MapSession.Current?.PlayWater);
        }

        /// <summary>Forget the works (a new game, tests).</summary>
        public static void Reset()
        {
            s_Works = null;
            s_Map = null;
            s_Upkeep = -1;
            s_Budget = null;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// The waterworks (issue #38, <see cref="WaterworksSession"/>,
    /// <see cref="Waterworks.Write"/>): walls, canals and high waters. Read
    /// before the play-time water (<c>core.play-water</c>, Order 8) so the
    /// crests are in place when its bodies are worked out again. A save
    /// without it has no works.
    /// </summary>
    [SaveSection]
    public sealed class WaterworksSaveSection : SaveSection
    {
        public override string Id => "utilities.waterworks";

        // 2 (#571): walls along roads and pads (per-point tops and feet, developers' walls); 3: the road each wall holds and the roads
        // built with walls; 4 (#624): coarse and fine terrain restoration records. Older formats read as before.
        public override int Version => 4;

        /// <summary>After the map (0), before the play-time water (8).</summary>
        public override int Order => 7;

        public override void Write(SaveWriter w) => WaterworksSession.Write(w.Out);

        public override void Read(SaveReader r) => WaterworksSession.Read(r.In);

        public override void ReadMissing(SaveReader r) => WaterworksSession.Clear();
    }
}
