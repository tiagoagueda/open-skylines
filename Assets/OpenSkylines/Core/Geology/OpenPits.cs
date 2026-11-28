using System;
using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;

namespace OpenSkylines.Core.Geology
{
    /// <summary>
    /// The ground an open pit digs (issue #135): the map's layer-1 samples
    /// (<c>TerrainMap</c>'s saved deltas over the original ground), seen
    /// through this seam so the pit's arithmetic stays pure.
    /// <c>Terrain.TerrainPitGround</c> is the map's.
    /// </summary>
    public interface IPitGround
    {
        int SamplesX { get; }
        int SamplesZ { get; }

        /// <summary>World position of sample (0, 0) and the spacing of samples, metres.</summary>
        float MinX { get; }
        float MinZ { get; }
        float CellSize { get; }

        /// <summary>The original ground (layer 0) at a sample, metres.</summary>
        float OriginalY(int i, int j);

        /// <summary>The change made to the ground at a sample (layer 1), metres; negative where dug.</summary>
        float Delta(int i, int j);

        void SetDelta(int i, int j, float value);

        /// <summary>Tells the map (views, play-time water) that the ground in this rectangle changed.</summary>
        void Commit(float minX, float minZ, float maxX, float maxZ);

        /// <summary>The play-time water a restored pit's lake joins; null where there is none.</summary>
        PlayWater Water { get; }
    }

    /// <summary>How a worked-out pit is restored (issue #135).</summary>
    public enum PitRestoration : byte
    {
        /// <summary>Backfilled to the original ground.</summary>
        Fill = 0,

        /// <summary>Walls graded back to 1:3 and planted, leaving a shallow dry hollow.</summary>
        Landscape = 1,

        /// <summary>Banks above the water graded and planted, the pit left to flood to the water table.</summary>
        Lake = 2,
    }

    /// <summary>What restoring a pit would do and cost (<see cref="OpenPits.PlanRestoration"/>).</summary>
    public sealed class PitRestorationPlan
    {
        public PitRestoration Method;
        public float CentreX, CentreZ, Radius;

        /// <summary>Earth brought in, cubic metres.</summary>
        public double FillCubicMetres;

        /// <summary>Ground graded and planted (above any lake), square metres.</summary>
        public double PlantedSquareMetres;

        /// <summary>The lake's level for <see cref="PitRestoration.Lake"/>, else NaN.</summary>
        public float LakeLevel = float.NaN;

        /// <summary>The pit's lowest ground before restoring, metres.</summary>
        public float FloorY;

        public long CostCents;

        /// <summary>Why it cannot be done (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Refusal;

        internal readonly List<(int i, int j, float delta)> Changes = new List<(int, int, float)>();
        internal int SeedI, SeedJ, MinI, MinJ, MaxI, MaxJ;
    }

    /// <summary>
    /// Open pits change the ground (issue #135, docs/GEOLOGY.md "Open
    /// pits"). A quarry (aggregates) or clay pit works the ground under its
    /// premises (<see cref="ExtractionReach"/>): as material is taken, the
    /// pit deepens by the volume taken out, in benches stepping down from
    /// the rim to a floor no deeper than the resource's
    /// <see cref="ExtractionReach.Depth"/>. The pit's depth is a function of
    /// what the saved <c>resource-extracted-*</c> layers say was taken out,
    /// and the ground it lowers is the terrain's saved layer 1, so nothing new
    /// is saved and every machine digs the same. The ground only ever goes
    /// down here, and only where it stands above the pit's shape.
    /// A worked-out pit is restored at a price through
    /// <see cref="PlanRestoration"/> and <see cref="ApplyRestoration"/>.
    /// Main thread only, like the geology.
    /// </summary>
    public static class OpenPits
    {
        /// <summary>The pit deepens in steps of this many metres, so the ground is redrawn now and then, not every day.</summary>
        public const float DepthStep = 0.5f;

        /// <summary>A sample lowered more than this counts as part of a pit for restoring, metres.</summary>
        public const float DisturbedDepth = 0.25f;

        /// <summary>Restored walls and banks slope no steeper than one in this many.</summary>
        public const float RestoredBatter = 3f;

        /// <summary>A lake must be at least this deep over the pit's floor, metres.</summary>
        public const float MinLakeDepth = 1f;

        /// <summary>The lake stands this far below the lowest ground round the pit, metres.</summary>
        public const float LakeFreeboard = 1f;

        public const long RestorationSetUpCents = 2_500_000;          // €25,000
        public const long FillCentsPerCubicMetre = 1_200;             // €12/m³ moved, spread and compacted
        public const long PlantingCentsPerSquareMetre = 300;          // €3/m² of topsoil and planting

        /// <summary>Whether an industry's resource is worked from an open pit that lowers the ground.</summary>
        public static bool IsOpenPit(string resource) => resource == "aggregates" || resource == "clay";

        /// <summary>Height of a bench, metres: hard-rock quarries 10 m, clay 4 m.</summary>
        public static float BenchHeight(string resource) => resource == "clay" ? 4f : 10f;

        /// <summary>The walls' overall batter, metres across per metre down: 1:1 in a quarry, 2:1 in soft clay.</summary>
        public static float Batter(string resource) => resource == "clay" ? 2f : 1f;

        /// <summary>
        /// How deep the benched wall is <paramref name="inset"/> metres in from
        /// the rim: each bench's face rises over the first half of its width
        /// (steeper than the overall batter) and its flat bench follows.
        /// </summary>
        public static float WallDepth(string resource, float inset)
        {
            if (!(inset > 0f)) return 0f;
            float h = BenchHeight(resource);
            float period = h * Batter(resource);
            float t = inset / period;
            float k = (float)Math.Floor(t);
            float f = t - k;
            return h * (k + Math.Min(1f, f * 2f));
        }

        /// <summary>
        /// Rock dug for what was taken out of a site's reach, cubic metres: each
        /// cell's extracted tonnes over the yield of a cubic metre at the
        /// grade of its shallowest deposit (poor deposits move more ground).
        /// </summary>
        public static double ExcavatedCubicMetres(ResourceDeposits deposits, string resource, MapPoint at, int floorAreaM2)
        {
            if (deposits == null) return 0;
            ResourceKind[] kinds = ResourceDeposits.ForIndustryResource(resource);
            List<(int i, int j)> cells = deposits.CellsAround(at.X, at.Z, ExtractionReach.Radius(resource, floorAreaM2));
            double volume = 0;
            foreach (ResourceKind kind in kinds)
            {
                float yield = ResourceDeposits.YieldPerCubicMetre(kind);
                if (!(yield > 0f)) continue;
                foreach ((int i, int j) in cells)
                {
                    float taken = deposits.ExtractedAt(kind, i, j);
                    if (!(taken > 0f)) continue;
                    Deposit[] found = deposits.DepositsAt(kind, i, j);
                    int grade = found.Length > 0 ? Math.Max(100, found[0].GradePermille) : 1000;
                    volume += taken / (yield * grade / 1000.0);
                }
            }

            return volume;
        }

        /// <summary>The samples inside a disc with their inset from its rim, by Z then X.</summary>
        static List<(int i, int j, float inset)> Disc(IPitGround g, float cx, float cz, float radius)
        {
            var list = new List<(int, int, float)>();
            float cell = g.CellSize;
            int i0 = Math.Max(0, (int)Math.Floor((cx - radius - g.MinX) / cell));
            int i1 = Math.Min(g.SamplesX - 1, (int)Math.Ceiling((cx + radius - g.MinX) / cell));
            int j0 = Math.Max(0, (int)Math.Floor((cz - radius - g.MinZ) / cell));
            int j1 = Math.Min(g.SamplesZ - 1, (int)Math.Ceiling((cz + radius - g.MinZ) / cell));
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    float dx = g.MinX + i * cell - cx, dz = g.MinZ + j * cell - cz;
                    float r = (float)Math.Sqrt(dx * dx + dz * dz);
                    if (r < radius) list.Add((i, j, radius - r));
                }
            }

            return list;
        }

        /// <summary>Volume of a pit dug to <paramref name="depth"/> below the original ground, cubic metres.</summary>
        static double Volume(List<float> walls, float depth, float cellArea)
        {
            double v = 0;
            foreach (float w in walls) v += Math.Min(depth, w);
            return v * cellArea;
        }

        /// <summary>
        /// The pit's floor depth below the original ground once
        /// <paramref name="volume"/> cubic metres are dug out of a disc of
        /// <paramref name="radius"/>, in whole <see cref="DepthStep"/>s, at most
        /// the resource's depth.
        /// </summary>
        public static float DepthFor(IPitGround g, string resource, float cx, float cz, float radius, double volume)
        {
            if (g == null || !(volume > 0)) return 0f;
            float maxDepth = ExtractionReach.Depth(resource);
            if (float.IsPositiveInfinity(maxDepth)) return 0f;
            var walls = new List<float>();
            foreach ((_, _, float inset) in Disc(g, cx, cz, radius)) walls.Add(WallDepth(resource, inset));
            if (walls.Count == 0) return 0f;
            float area = g.CellSize * g.CellSize;
            if (volume >= Volume(walls, maxDepth, area)) return maxDepth;
            float lo = 0f, hi = maxDepth;
            for (int n = 0; n < 40; n++)
            {
                float mid = (lo + hi) * 0.5f;
                if (Volume(walls, mid, area) <= volume) lo = mid;
                else hi = mid;
            }

            return (float)Math.Floor(lo / DepthStep) * DepthStep;
        }

        /// <summary>
        /// Lowers the ground of a site's pit to the shape <paramref name="volume"/>
        /// cubic metres dug out of it gives: each sample within the premises'
        /// disc goes down to the lesser of the floor depth and the benched
        /// wall's, below the original ground, where it stands higher. Returns
        /// the floor depth; commits the change only when a sample moved.
        /// </summary>
        public static float Dig(IPitGround g, string resource, float cx, float cz, float radius, double volume)
        {
            float depth = DepthFor(g, resource, cx, cz, radius, volume);
            if (!(depth > 0f)) return 0f;
            bool changed = false;
            foreach ((int i, int j, float inset) in Disc(g, cx, cz, radius))
            {
                float target = -Math.Min(depth, WallDepth(resource, inset));
                if (target >= 0f || g.Delta(i, j) <= target + 1e-4f) continue;
                g.SetDelta(i, j, target);
                changed = true;
            }

            if (changed) g.Commit(cx - radius, cz - radius, cx + radius, cz + radius);
            return depth;
        }

        /// <summary>Whether an extraction site that digs an open pit is still working within a disc (it must close first).</summary>
        public static bool WorkingSiteWithin(IEnumerable<Firm> firms, float cx, float cz, float radius)
        {
            if (firms == null) return false;
            foreach (Firm f in firms)
            {
                if (f.State != FirmState.Active || f.Industry == null || !IsOpenPit(f.Industry.Resource)) continue;
                float dx = f.Position.X - cx, dz = f.Position.Z - cz;
                float reach = radius + ExtractionReach.Radius(f.Industry.Resource, f.FloorAreaM2);
                if (dx * dx + dz * dz < reach * reach) return true;
            }

            return false;
        }

        /// <summary>
        /// What restoring the pit inside a disc would do and cost. The pit is
        /// the samples lowered more than <see cref="DisturbedDepth"/>.
        /// <see cref="PitRestoration.Fill"/> brings them back to the original
        /// ground; <see cref="PitRestoration.Landscape"/> grades the walls back
        /// to 1:<see cref="RestoredBatter"/> from the disc's edge;
        /// <see cref="PitRestoration.Lake"/> does that only above the water
        /// and lets the pit flood to the water table at the centre
        /// (<paramref name="waterTableY"/>), kept <see cref="LakeFreeboard"/>
        /// below the lowest ground round the disc; refused when the floor is
        /// above the table. Priced at <see cref="RestorationSetUpCents"/> plus
        /// the earth brought in and the ground planted; free in the editor.
        /// </summary>
        public static PitRestorationPlan PlanRestoration(IPitGround g, float cx, float cz, float radius, PitRestoration method, float waterTableY, bool free = false)
        {
            var plan = new PitRestorationPlan { Method = method, CentreX = cx, CentreZ = cz, Radius = radius };
            if (g == null || !(radius > 0f))
            {
                plan.Refusal = Translations.Mark("There is no pit here.");
                return plan;
            }

            float cell = g.CellSize, area = cell * cell;
            var pit = new List<(int i, int j, float inset, float depth)>();
            float floor = float.PositiveInfinity;
            int seedI = -1, seedJ = -1;
            foreach ((int i, int j, float inset) in Disc(g, cx, cz, radius))
            {
                float d = -g.Delta(i, j);
                if (d <= DisturbedDepth) continue;
                pit.Add((i, j, inset, d));
                float y = g.OriginalY(i, j) - d;
                if (y < floor)
                {
                    floor = y;
                    seedI = i;
                    seedJ = j;
                }
            }

            if (pit.Count == 0)
            {
                plan.Refusal = Translations.Mark("There is no pit here.");
                return plan;
            }

            plan.FloorY = floor;
            if (method == PitRestoration.Lake)
            {
                // The lowest ground round the disc: two samples' width outside it.
                float rimLow = float.PositiveInfinity;
                foreach ((int i, int j, float inset) in Disc(g, cx, cz, radius + 2f * cell))
                {
                    if (inset > 2f * cell) continue;
                    rimLow = Math.Min(rimLow, g.OriginalY(i, j) + g.Delta(i, j));
                }

                float level = Math.Min(rimLow - LakeFreeboard, waterTableY);
                if (float.IsNaN(level) || level < floor + MinLakeDepth)
                {
                    plan.Refusal = Translations.Mark("The pit's floor is above the water table: it would not hold a lake.");
                    return plan;
                }

                plan.LakeLevel = level;
                plan.SeedI = seedI;
                plan.SeedJ = seedJ;
                int reach = (int)Math.Ceiling(radius / cell) + 2;
                int ci = (int)Math.Round((cx - g.MinX) / cell), cj = (int)Math.Round((cz - g.MinZ) / cell);
                plan.MinI = Math.Max(0, ci - reach);
                plan.MinJ = Math.Max(0, cj - reach);
                plan.MaxI = Math.Min(g.SamplesX - 1, ci + reach);
                plan.MaxJ = Math.Min(g.SamplesZ - 1, cj + reach);
            }

            foreach ((int i, int j, float inset, float depth) in pit)
            {
                float ground = g.OriginalY(i, j) - depth;
                float next;
                switch (method)
                {
                    case PitRestoration.Fill:
                        next = 0f;
                        break;
                    case PitRestoration.Landscape:
                        next = Math.Min(depth, inset / RestoredBatter);
                        break;
                    default:
                        if (ground < plan.LakeLevel) continue; // under the water: left as dug
                        next = Math.Min(depth, inset / RestoredBatter);
                        break;
                }

                plan.PlantedSquareMetres += area;
                if (next < depth)
                {
                    plan.FillCubicMetres += (depth - next) * area;
                    plan.Changes.Add((i, j, -next));
                }
            }

            plan.CostCents = free
                ? 0
                : RestorationSetUpCents + (long)Math.Round(plan.FillCubicMetres * FillCentsPerCubicMetre)
                  + (long)Math.Round(plan.PlantedSquareMetres * PlantingCentsPerSquareMetre);
            return plan;
        }

        /// <summary>
        /// Carries out a plan (<see cref="PlanRestoration"/> with no refusal):
        /// raises the ground and, for a lake, adds a <see cref="WaterBodyKind.Basin"/>
        /// at its level to the play-time water. Returns the lake's body id, or 0.
        /// </summary>
        public static int ApplyRestoration(IPitGround g, PitRestorationPlan plan)
        {
            if (g == null || plan == null || plan.Refusal != null) return 0;
            foreach ((int i, int j, float delta) in plan.Changes) g.SetDelta(i, j, delta);
            float r = plan.Radius + g.CellSize;
            if (plan.Changes.Count > 0) g.Commit(plan.CentreX - r, plan.CentreZ - r, plan.CentreX + r, plan.CentreZ + r);
            if (float.IsNaN(plan.LakeLevel) || g.Water == null) return 0;
            WaterBody body = g.Water.Add(WaterBodyKind.Basin, plan.SeedI, plan.SeedJ, plan.MinI, plan.MinJ, plan.MaxI, plan.MaxJ,
                plan.LakeLevel, plan.LakeLevel);
            return body.Id;
        }
    }
}
