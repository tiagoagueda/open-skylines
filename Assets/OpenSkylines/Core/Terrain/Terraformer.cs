using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>Who is reshaping the ground, which decides what it costs.</summary>
    public enum TerraformContext
    {
        /// <summary>The scenario editor: free.</summary>
        ScenarioEditor,

        /// <summary>A running game: priced per cubic metre moved, deliberately ruinous.</summary>
        Game,
    }

    public enum TerraformOperation
    {
        Raise,
        Lower,
        /// <summary>Moves the ground towards <see cref="TerraformBrush.TargetHeight"/>.</summary>
        Flatten,
        /// <summary>Evens out bumps.</summary>
        Smooth,
        /// <summary>
        /// Takes layer 1 and the detail layer back towards zero, restoring the
        /// original ground, whatever the brush's <see cref="TerraformBrush.DetailSpacing"/>.
        /// </summary>
        Restore,
    }

    public struct TerraformBrush
    {
        public float2 Centre;
        public float Radius;

        /// <summary>Metres per application at the centre of the brush (fraction 0-1 for Flatten, Smooth and Restore).</summary>
        public float Strength;

        public TerraformOperation Operation;
        public float TargetHeight;

        /// <summary>
        /// The resolution the brush works at (issue #130): 0 paints layer 1 on
        /// the map's own cells; 4, 2 or 1 shapes the detail layer at that many
        /// metres (see <see cref="TerrainDetail.SpacingForBrush"/>, which the
        /// terraform tool asks with its radius). Carried in the brush so a
        /// replayed command works at the same resolution.
        /// </summary>
        public int DetailSpacing;
    }

    public struct TerraformResult
    {
        /// <summary>Earth moved, in cubic metres (cut plus fill).</summary>
        public double Volume;

        /// <summary>What it costs in the context it was asked in.</summary>
        public double Cost;

        /// <summary>False when it was only estimated, or refused because it cost more than the budget.</summary>
        public bool Applied;

        /// <summary>
        /// Of <see cref="Volume"/>, the earth dug out and the earth brought in,
        /// in cubic metres (issue #129): the hooks for pricing earthworks by
        /// geology (#232, #233; <c>Zoning.SlopedSite.EarthworksCost</c>), which
        /// prices cut by how hard the ground is to dig and fill at the ordinary rate.
        /// </summary>
        public double Cut;
        public double Fill;
    }

    /// <summary>
    /// The only way layer 1 changes. Layer 0 is never written: every operation
    /// changes the delta, so the original terrain can always be restored and
    /// saves only carry what players changed.
    /// </summary>
    public static class Terraformer
    {
        /// <summary>
        /// Price of moving one cubic metre of earth during a game. Real earthworks
        /// cost a few euros per cubic metre; this is meant to make terraforming a
        /// last resort, not a way to flatten a mountain.
        /// </summary>
        public const double GameCostPerCubicMetre = 400.0;

        /// <summary>Largest change one application may make to a sample, in metres.</summary>
        public const float MaxStepPerApplication = 5f;

        public static TerraformResult Estimate(TerrainMap map, in TerraformBrush brush, TerraformContext context) =>
            Run(map, brush, context, double.PositiveInfinity, apply: false);

        /// <summary>Applies the brush if it costs no more than the budget.</summary>
        public static TerraformResult Apply(TerrainMap map, in TerraformBrush brush, TerraformContext context, double budget = double.PositiveInfinity) =>
            Run(map, brush, context, budget, apply: true);

        public static double Price(double volume, TerraformContext context) =>
            context == TerraformContext.ScenarioEditor ? 0.0 : volume * GameCostPerCubicMetre;

        static TerraformResult Run(TerrainMap map, TerraformBrush brush, TerraformContext context, double budget, bool apply)
        {
            if (brush.Operation == TerraformOperation.Restore)
            {
                return Restore(map, brush, context, budget, apply);
            }

            if (brush.DetailSpacing > 0 && map.Detail.Allows(brush.DetailSpacing))
            {
                return RunDetail(map, brush, context, budget, apply);
            }

            return RunLayer1(map, brush, context, budget, apply);
        }

        /// <summary>
        /// Restore works on both layers at once: layer 1 back towards zero as
        /// ever, and the detail layer's residuals faded towards zero in the
        /// same circle, priced together and refused together.
        /// </summary>
        static TerraformResult Restore(TerrainMap map, in TerraformBrush brush, TerraformContext context, double budget, bool apply)
        {
            TerraformResult coarse = RunLayer1(map, brush, context, double.PositiveInfinity, apply: false);
            List<(int spacing, int sx, int sz, float residual)> fine = RestoreDetailChanges(map, brush, out double fineVolume);
            double volume = coarse.Volume + fineVolume;
            var result = new TerraformResult { Volume = volume, Cost = Price(volume, context) };
            if (!apply || result.Cost > budget || volume <= 0.0)
            {
                return result;
            }

            // Layer 1 first: residuals sit over it, so they keep their meaning.
            RunLayer1(map, brush, context, double.PositiveInfinity, apply: true);
            if (fine.Count > 0)
            {
                foreach ((int spacing, int sx, int sz, float residual) in fine)
                {
                    map.Detail.SetResidual(spacing, sx, sz, residual);
                }

                map.CommitDeltas(new float4(brush.Centre - brush.Radius, brush.Centre + brush.Radius));
            }

            result.Applied = true;
            return result;
        }

        /// <summary>A residual Restore brings this close to zero is cleared, so the tile can be dropped.</summary>
        const float RestoreSnap = 0.01f;

        /// <summary>
        /// The detail samples in the brush with their faded residuals, each at
        /// the coarsest spacing that holds it (so a coarser neighbouring tile
        /// is refined only where it must be) and each once, however many tiles
        /// share it; and the earth that moves.
        /// </summary>
        static List<(int, int, int, float)> RestoreDetailChanges(TerrainMap map, in TerraformBrush brush, out double volume)
        {
            var changes = new List<(int, int, int, float)>();
            volume = 0.0;
            TerrainDetail detail = map.Detail;
            if (detail.TileCount == 0)
            {
                return changes;
            }

            float radius = math.max(brush.Radius, 1f);
            var seen = new HashSet<long>();
            foreach (DetailTile tile in detail.SortedTiles())
            {
                int tileX = tile.X * TerrainDetail.TileSize, tileZ = tile.Z * TerrainDetail.TileSize; // metres from the map's corner
                float2 corner = new float2(detail.MinX + tileX, detail.MinZ + tileZ);
                float2 nearest = math.clamp(brush.Centre, corner, corner + TerrainDetail.TileSize);
                if (math.distance(nearest, brush.Centre) > radius)
                {
                    continue;
                }

                int s = tile.Spacing, n = tile.SamplesPerSide;
                for (int z = 0; z < n; z++)
                {
                    for (int x = 0; x < n; x++)
                    {
                        float residual = tile[x, z];
                        if (residual == 0f) continue;
                        int mx = tileX + x * s, mz = tileZ + z * s;
                        float distance = math.distance(new float2(detail.MinX + mx, detail.MinZ + mz), brush.Centre);
                        if (distance > radius || !seen.Add(((long)mz << 32) | (uint)mx)) continue;

                        float weight = 1f - math.smoothstep(radius * 0.5f, radius, distance);
                        float next = residual * (1f - math.saturate(brush.Strength * weight));
                        if (math.abs(next) < RestoreSnap) next = 0f;
                        if (next == residual) continue;

                        int write = mx % 4 == 0 && mz % 4 == 0 ? 4 : mx % 2 == 0 && mz % 2 == 0 ? 2 : 1;
                        changes.Add((write, mx / write, mz / write, next));
                        volume += math.abs(residual - next) * s * s;
                    }
                }
            }

            return changes;
        }

        /// <summary>
        /// A small brush (issue #130): the same operations on the detail layer
        /// at the brush's spacing, through <see cref="GradeDetail"/>, so they
        /// are priced per sample like any terraforming. Layer 1 is not touched.
        /// </summary>
        static TerraformResult RunDetail(TerrainMap map, TerraformBrush brush, TerraformContext context, double budget, bool apply)
        {
            int spacing = brush.DetailSpacing;
            brush.Radius = math.max(brush.Radius, 2f * spacing);
            float2 centre = brush.Centre;
            float radius = brush.Radius, strength = brush.Strength, target = brush.TargetHeight;
            TerraformOperation operation = brush.Operation;
            var area = new float4(centre - radius, centre + radius);
            return GradeDetail(map, area, spacing, (p, ground) =>
            {
                float distance = math.distance(p, centre);
                if (distance > radius) return ground;
                float weight = 1f - math.smoothstep(radius * 0.5f, radius, distance);
                float s = strength * weight;
                float change;
                switch (operation)
                {
                    case TerraformOperation.Raise: change = s; break;
                    case TerraformOperation.Lower: change = -s; break;
                    case TerraformOperation.Flatten: change = (target - ground) * math.saturate(s); break;
                    case TerraformOperation.Smooth:
                        float average = (map.HeightAt(p + new float2(spacing, 0f)) + map.HeightAt(p - new float2(spacing, 0f)) +
                                         map.HeightAt(p + new float2(0f, spacing)) + map.HeightAt(p - new float2(0f, spacing))) * 0.25f;
                        change = (average - ground) * math.saturate(s);
                        break;
                    default: change = 0f; break;
                }

                return ground + math.clamp(change, -MaxStepPerApplication, MaxStepPerApplication);
            }, context, budget, apply);
        }

        /// <summary>A large brush (or one with no detail spacing): layer 1 on the map's own cells.</summary>
        static TerraformResult RunLayer1(TerrainMap map, TerraformBrush brush, TerraformContext context, double budget, bool apply)
        {
            MapDefinition d = map.Definition;
            float cell = d.CellSize;
            brush.Radius = math.max(brush.Radius, cell);

            int2 lo = (int2)math.floor((brush.Centre - brush.Radius - d.Min) / cell);
            int2 hi = (int2)math.ceil((brush.Centre + brush.Radius - d.Min) / cell);
            lo = math.max(lo, 0);
            hi = math.min(hi, new int2(d.SamplesX - 1, d.SamplesZ - 1));
            if (math.any(hi < lo))
            {
                return default;
            }

            int width = hi.x - lo.x + 1;
            int height = hi.y - lo.y + 1;
            var newDelta = new float[width * height];
            double volume = 0.0, fill = 0.0;

            for (int j = lo.y; j <= hi.y; j++)
            {
                for (int i = lo.x; i <= hi.x; i++)
                {
                    float2 p = d.Min + new float2(i, j) * cell;
                    float distance = math.distance(p, brush.Centre);
                    float delta = map.Delta(i, j);
                    int index = (j - lo.y) * width + (i - lo.x);
                    newDelta[index] = delta;
                    if (distance > brush.Radius)
                    {
                        continue;
                    }

                    // Soft edge: full effect in the middle, none at the rim.
                    float weight = 1f - math.smoothstep(brush.Radius * 0.5f, brush.Radius, distance);
                    float ground = map.BaseSample(0, i, j) + delta;
                    float change = Change(map, brush, i, j, ground, delta, weight);
                    change = math.clamp(change, -MaxStepPerApplication, MaxStepPerApplication);
                    newDelta[index] = delta + change;
                    volume += math.abs(change) * cell * cell;
                    if (change > 0f) fill += change * cell * cell;
                }
            }

            var result = new TerraformResult { Volume = volume, Cost = Price(volume, context), Cut = volume - fill, Fill = fill };
            if (!apply || result.Cost > budget || volume <= 0.0)
            {
                return result;
            }

            for (int j = lo.y; j <= hi.y; j++)
            {
                for (int i = lo.x; i <= hi.x; i++)
                {
                    map.SetDelta(i, j, newDelta[(j - lo.y) * width + (i - lo.x)]);
                }
            }

            map.CommitDeltas(new float4(d.Min + (float2)lo * cell, d.Min + (float2)hi * cell));
            result.Applied = true;
            return result;
        }

        /// <summary>
        /// Nature reshaping the ground (issue #354: lava setting over it):
        /// adds <paramref name="change"/>(sample position) metres to layer 1 at
        /// every map sample in <paramref name="area"/> (min x, min z, max x,
        /// max z), free: nobody pays for nature's earthworks. Samples in
        /// order, one commit. Returns the samples changed.
        /// </summary>
        public static int Deposit(TerrainMap map, float4 area, Func<float2, float> change)
        {
            if (map == null || change == null) return 0;
            MapDefinition d = map.Definition;
            float cell = d.CellSize;
            int2 lo = math.max((int2)math.floor((area.xy - d.Min) / cell), 0);
            int2 hi = math.min((int2)math.ceil((area.zw - d.Min) / cell), new int2(d.SamplesX - 1, d.SamplesZ - 1));
            if (math.any(hi < lo)) return 0;
            int changed = 0;
            for (int j = lo.y; j <= hi.y; j++)
            {
                for (int i = lo.x; i <= hi.x; i++)
                {
                    float c = change(d.Min + new float2(i, j) * cell);
                    if (!(math.abs(c) > 0f)) continue;
                    map.SetDelta(i, j, map.Delta(i, j) + c);
                    changed++;
                }
            }

            if (changed > 0) map.CommitDeltas(new float4(d.Min + (float2)lo * cell, d.Min + (float2)hi * cell));
            return changed;
        }

        static float Change(TerrainMap map, in TerraformBrush brush, int i, int j, float ground, float delta, float weight)
        {
            float strength = brush.Strength * weight;
            switch (brush.Operation)
            {
                case TerraformOperation.Raise:
                    return strength;
                case TerraformOperation.Lower:
                    return -strength;
                case TerraformOperation.Flatten:
                    return (brush.TargetHeight - ground) * math.saturate(strength);
                case TerraformOperation.Restore:
                    return -delta * math.saturate(strength);
                case TerraformOperation.Smooth:
                    float average = (map.Sample(0, i - 1, j) + map.Sample(0, i + 1, j) +
                                     map.Sample(0, i, j - 1) + map.Sample(0, i, j + 1)) * 0.25f;
                    return (average - ground) * math.saturate(strength);
                default:
                    return 0f;
            }
        }

        /// <summary>Cut and fill slopes beside a graded road: metres of height per metre sideways (1:1.5).</summary>
        public const float EmbankmentSlope = 1f / 1.5f;

        /// <summary>Furthest a road's cuttings and embankments reach beyond its flat strip, in metres.</summary>
        public const float MaxEmbankmentWidth = 45f;

        /// <summary>
        /// Metres between the detail samples roads and building pads grade
        /// (issue #129): embankments, cuttings, the road bed and plinths keep
        /// edges this sharp, whatever the map's cells. 2 m keeps a whole built-up
        /// 5 by 5 km city at about 26 MB of detail (1 m would be four times
        /// that); where the ground already has finer detail, that is used.
        /// </summary>
        public const int GradingDetailSpacing = 2;

        /// <summary>
        /// The detail spacing grading works at on this map: <see cref="GradingDetailSpacing"/>,
        /// or 0 when the map's cells are already that fine (then only layer 1 is graded).
        /// </summary>
        public static int GradingSpacing(TerrainMap map) =>
            map.Detail.Allows(GradingDetailSpacing) ? GradingDetailSpacing : 0;

        /// <summary>
        /// Grades the ground along a path for a road: flat across
        /// <paramref name="flatHalfWidth"/> either side of the centre line at the
        /// path's heights, with 1:1.5 cuttings and embankments beyond. Written to
        /// layer 1 and the detail layer, and priced like any other terraforming.
        /// </summary>
        public static TerraformResult GradeCorridor(TerrainMap map, float3[] path, float flatHalfWidth,
            TerraformContext context, double budget = double.PositiveInfinity, bool apply = true) =>
            GradeCorridor(map, path, null, 0f, flatHalfWidth, context, budget, apply);

        /// <summary>
        /// An even slope from one point's ground height to the other's (issue
        /// #699): flat across <paramref name="halfWidth"/> either side of the
        /// straight line between them, rising or falling evenly, with the 1:1.5
        /// cuttings and embankments of <see cref="GradeCorridor(TerrainMap, float3[], float, TerraformContext, double, bool)"/>.
        /// The heights are the ground's as it is when applied.
        /// </summary>
        public static TerraformResult GradeSlope(TerrainMap map, float2 from, float2 to, float halfWidth,
            TerraformContext context, double budget = double.PositiveInfinity, bool apply = true)
        {
            float length = math.distance(from, to);
            if (!(length >= SlopeRun.MinLength)) return default; // also NaN
            float y0 = map.HeightAt(from), y1 = map.HeightAt(to);
            int pieces = SlopeRun.Pieces(length);
            var path = new float3[pieces + 1];
            for (int k = 0; k <= pieces; k++)
            {
                float t = k / (float)pieces;
                float2 p = math.lerp(from, to, t);
                path[k] = new float3(p.x, SlopeRun.Height(y0, y1, t), p.y);
            }

            return GradeCorridor(map, path, null, 0f, halfWidth, context, budget, apply);
        }

        /// <summary>
        /// As <see cref="GradeCorridor(TerrainMap, float3[], float, TerraformContext, double, bool)"/>,
        /// but where <paramref name="onStructure"/> marks a path point (a viaduct),
        /// the pieces of path next to it only cut: the ground is lowered to
        /// <paramref name="structureDepth"/> under the path, never raised.
        /// </summary>
        public static TerraformResult GradeCorridor(TerrainMap map, float3[] path, bool[] onStructure, float structureDepth,
            float flatHalfWidth, TerraformContext context, double budget = double.PositiveInfinity, bool apply = true) =>
            Corridor(map, path, onStructure, structureDepth, flatHalfWidth, flatHalfWidth, context, budget, apply);

        /// <summary>
        /// Grades a road bed (issue #129): as
        /// <see cref="GradeCorridor(TerrainMap, float3[], bool[], float, float, TerraformContext, double, bool)"/>
        /// for a road <paramref name="halfWidth"/> metres either side of its
        /// centre line. Layer 1 stays flat half a cell beyond the kerbs (so the
        /// ground between its samples never rises over the pavement); the
        /// detail layer, at <see cref="GradingSpacing"/>, only half a detail
        /// sample beyond them, so its cuttings and embankments start at the kerb.
        /// </summary>
        public static TerraformResult GradeRoadBed(TerrainMap map, float3[] path, bool[] onStructure, float structureDepth,
            float halfWidth, TerraformContext context, double budget = double.PositiveInfinity, bool apply = true, bool walls = false)
        {
            int spacing = GradingSpacing(map);
            float coarseFlat = halfWidth + map.Definition.CellSize * 0.5f;
            float detailFlat = spacing > 0 ? halfWidth + spacing * 0.5f : coarseFlat;
            return Corridor(map, path, onStructure, structureDepth, coarseFlat, detailFlat, context, budget, apply, walls);
        }

        /// <summary>
        /// The height a corridor grades the ground at, or <paramref name="ground"/>
        /// beyond its reach. With <paramref name="walls"/> (issue #571) the
        /// road's cuttings and embankments stand on retaining walls instead of
        /// slopes: the ground is the road's level across the flat strip and left
        /// as it is beyond, a step the wall holds (up to
        /// <see cref="Waterworks.MaxStepWallM"/>; a higher step keeps its slope).
        /// </summary>
        static float CorridorHeight(float3[] path, bool[] onStructure, float structureDepth, float flatHalfWidth, float reach,
            float2 xz, float ground, bool walls, List<int> candidates = null)
        {
            float best = float.MaxValue, level = 0f;
            bool structure = false;
            int count = candidates?.Count ?? path.Length - 1;
            for (int c = 0; c < count; c++)
            {
                int k = (candidates != null ? candidates[c] : c) + 1;
                float2 a = path[k - 1].xz, ab = path[k].xz - a;
                float t = math.saturate(math.dot(xz - a, ab) / math.max(math.dot(ab, ab), 1e-6f));
                float dist = math.distance(xz, a + ab * t);
                if (dist < best)
                {
                    best = dist;
                    level = math.lerp(path[k - 1].y, path[k].y, t);
                    structure = onStructure != null && (onStructure[k - 1] || onStructure[k]);
                }
            }

            if (best > reach)
            {
                return ground;
            }

            if (walls && !structure && math.abs(ground - level) <= Waterworks.MaxStepWallM)
            {
                return best <= flatHalfWidth ? level : ground;
            }

            float slack = math.max(0f, best - flatHalfWidth) * EmbankmentSlope;
            return structure
                ? math.min(ground, level - structureDepth + slack)
                : math.clamp(ground, level - slack, level + slack);
        }

        static TerraformResult Corridor(TerrainMap map, float3[] path, bool[] onStructure, float structureDepth,
            float flatHalfWidth, float detailFlatHalfWidth, TerraformContext context, double budget, bool apply, bool walls = false)
        {
            MapDefinition d = map.Definition;
            float cell = d.CellSize;
            float reach = flatHalfWidth + MaxEmbankmentWidth;

            float2 min = new float2(float.MaxValue), max = new float2(float.MinValue);
            foreach (float3 p in path)
            {
                min = math.min(min, p.xz);
                max = math.max(max, p.xz);
            }

            int2 lo = math.max((int2)math.floor((min - reach - d.Min) / cell), 0);
            int2 hi = math.min((int2)math.ceil((max + reach - d.Min) / cell), new int2(d.SamplesX - 1, d.SamplesZ - 1));
            if (math.any(hi < lo) || path.Length < 2)
            {
                return default;
            }

            var changes = new List<(int i, int j, float delta)>();
            double volume = 0.0, fill = 0.0;
            for (int j = lo.y; j <= hi.y; j++)
            {
                for (int i = lo.x; i <= hi.x; i++)
                {
                    float2 xz = d.Min + new float2(i, j) * cell;
                    float delta = map.Delta(i, j);
                    float ground = map.BaseSample(0, i, j) + delta;
                    float graded = CorridorHeight(path, onStructure, structureDepth, flatHalfWidth, reach, xz, ground, walls);
                    if (math.abs(graded - ground) < 0.01f)
                    {
                        continue;
                    }

                    changes.Add((i, j, delta + graded - ground));
                    volume += math.abs(graded - ground) * cell * cell;
                    if (graded > ground) fill += (graded - ground) * cell * cell;
                }
            }

            // The detail layer: the same corridor, sample by sample, from the ground as it is now.
            int spacing = GradingSpacing(map);
            float detailReach = detailFlatHalfWidth + MaxEmbankmentWidth;
            List<DetailTarget> fine = spacing > 0
                ? CorridorDetail(map, path, onStructure, structureDepth, detailFlatHalfWidth, detailReach, math.max(reach, detailReach) + cell * 1.5f, ref spacing, walls)
                : null;
            if (fine != null)
            {
                // The detail is the earth that really moves; layer 1 is its coarse outline.
                Measure(fine, spacing, out volume, out fill);
            }

            var result = new TerraformResult { Volume = volume, Cost = Price(volume, context), Cut = volume - fill, Fill = fill };
            if (!apply || result.Cost > budget || (changes.Count == 0 && volume <= 0.0))
            {
                return result;
            }

            foreach ((int i, int j, float delta) in changes)
            {
                map.SetDelta(i, j, delta);
            }

            float4 area = new float4(d.Min + (float2)lo * cell, d.Min + (float2)hi * cell);
            if (fine != null)
            {
                area = Union(area, ApplyDetail(map, spacing, fine));
            }

            map.CommitDeltas(area);
            result.Applied = true;
            return result;
        }

        /// <summary>
        /// One detail sample a grading writes: where it is, the height it goes
        /// to, and the ground and the coarse surface under it before.
        /// </summary>
        struct DetailTarget
        {
            public int Sx, Sz;
            public float Target, Before, CoarseBefore;
        }

        /// <summary>
        /// The detail samples within <paramref name="pin"/> metres of a
        /// corridor's path, each once, with the height the corridor grades it
        /// to; samples beyond its reach keep the ground they have (they are
        /// pinned there, so the coarse change under them does not show through).
        /// Rows of samples are walked over the merged spans of the path pieces'
        /// boxes, so a long diagonal road does not walk its whole bounding box.
        /// </summary>
        static List<DetailTarget> CorridorDetail(TerrainMap map, float3[] path, bool[] onStructure, float structureDepth,
            float flatHalfWidth, float reach, float pin, ref int spacing, bool walls = false)
        {
            TerrainDetail detail = map.Detail;
            int pieces = path.Length - 1;
            var boxMin = new float2[pieces];
            var boxMax = new float2[pieces];
            float2 min = new float2(float.MaxValue), max = new float2(float.MinValue);
            for (int k = 0; k < pieces; k++)
            {
                boxMin[k] = math.min(path[k].xz, path[k + 1].xz) - pin;
                boxMax[k] = math.max(path[k].xz, path[k + 1].xz) + pin;
                min = math.min(min, boxMin[k]);
                max = math.max(max, boxMax[k]);
            }

            var targets = new List<DetailTarget>();
            int finest = detail.FinestSpacingIn(min.x, min.y, max.x, max.y);
            if (finest > 0 && finest < spacing) spacing = finest;
            if (!detail.SampleRange(spacing, min.x, min.y, max.x, max.y, out int sx0, out int sz0, out int sx1, out int sz1))
            {
                return targets;
            }

            var candidates = new List<int>();
            var near = new List<int>();
            var spans = new List<int2>();
            for (int sz = sz0; sz <= sz1; sz++)
            {
                float z = detail.MinZ + sz * spacing;
                candidates.Clear();
                spans.Clear();
                for (int k = 0; k < pieces; k++)
                {
                    if (z < boxMin[k].y || z > boxMax[k].y) continue;
                    candidates.Add(k);
                    int a = math.max(sx0, (int)math.ceil((boxMin[k].x - detail.MinX) / spacing));
                    int b = math.min(sx1, (int)math.floor((boxMax[k].x - detail.MinX) / spacing));
                    if (a <= b) spans.Add(new int2(a, b));
                }

                spans.Sort((u, v) => u.x != v.x ? u.x.CompareTo(v.x) : u.y.CompareTo(v.y));
                int next = int.MinValue; // first sample of this row not yet visited
                foreach (int2 span in spans)
                {
                    for (int sx = math.max(span.x, next); sx <= span.y; sx++)
                    {
                        float2 p = map.DetailSamplePosition(spacing, sx, sz);
                        near.Clear();
                        foreach (int k in candidates)
                        {
                            if (p.x >= boxMin[k].x && p.x <= boxMax[k].x) near.Add(k);
                        }

                        float before = map.HeightAt(p);
                        float target = CorridorHeight(path, onStructure, structureDepth, flatHalfWidth, reach, p, before, walls, near);
                        targets.Add(new DetailTarget { Sx = sx, Sz = sz, Target = target, Before = before, CoarseBefore = map.CoarseHeightAt(p) });
                    }

                    next = math.max(next, span.y + 1);
                }
            }

            return targets;
        }

        /// <summary>Earth a detail grading moves (|change| x spacing² per sample), and how much of it is fill.</summary>
        static void Measure(List<DetailTarget> targets, int spacing, out double volume, out double fill)
        {
            volume = 0.0;
            fill = 0.0;
            float footprint = spacing * spacing;
            foreach (DetailTarget t in targets)
            {
                float change = t.Target - t.Before;
                if (!(math.abs(change) >= 0.001f)) continue;
                volume += math.abs(change) * footprint;
                if (change > 0f) fill += change * footprint;
            }
        }

        /// <summary>
        /// Writes a grading's detail samples, after its layer-1 changes: those
        /// that move, and those whose coarse ground moved under them (pinned
        /// back to where they were). Returns the area written (min.xy, max.xy).
        /// </summary>
        static float4 ApplyDetail(TerrainMap map, int spacing, List<DetailTarget> targets)
        {
            var area = new float4(float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
            foreach (DetailTarget t in targets)
            {
                float2 p = map.DetailSamplePosition(spacing, t.Sx, t.Sz);
                if (!(math.abs(t.Target - t.Before) >= 0.001f) && map.CoarseHeightAt(p) == t.CoarseBefore) continue;
                map.SetDetailHeight(spacing, t.Sx, t.Sz, math.abs(t.Target - t.Before) >= 0.001f ? t.Target : t.Before);
                area = Union(area, new float4(p, p));
            }

            return area;
        }

        static float4 Union(float4 a, float4 b) => new float4(math.min(a.xy, b.xy), math.max(a.zw, b.zw));

        /// <summary>
        /// Grades a building pad into the ground (issue #262): the ground
        /// inside <paramref name="plot"/> moves towards
        /// <paramref name="groundLevel"/> under the footprint, with 1:1.5
        /// batters back to the natural ground around it, as
        /// <see cref="Zoning.SlopedSite.PadHeight"/> says. Nothing outside the
        /// plot changes. Written to layer 1 (its samples inside the plot) and,
        /// at <see cref="GradingSpacing"/>, to the detail layer (issue #129),
        /// which keeps the plinth's edges sharp and pins the ground around the
        /// plot where layer 1's change would show through; priced like any
        /// terraforming, by the detail where there is some. With
        /// <paramref name="walls"/> (issue #571) the cut is level to the plot's
        /// edge, where retaining walls hold the step, instead of battered.
        /// </summary>
        public static TerraformResult GradePad(TerrainMap map, in Zoning.Rect2 plot, in Zoning.Rect2 footprint, float groundLevel,
            TerraformContext context, double budget = double.PositiveInfinity, bool apply = true, bool walls = false)
        {
            MapDefinition d = map.Definition;
            float cell = d.CellSize;
            float4 bounds = plot.Bounds();
            int2 lo = math.max((int2)math.ceil((bounds.xy - d.Min) / cell), 0);
            int2 hi = math.min((int2)math.floor((bounds.zw - d.Min) / cell), new int2(d.SamplesX - 1, d.SamplesZ - 1));

            var changes = new List<(int i, int j, float delta)>();
            double volume = 0.0, fill = 0.0;
            for (int j = lo.y; j <= hi.y; j++)
            {
                for (int i = lo.x; i <= hi.x; i++)
                {
                    float2 xz = d.Min + new float2(i, j) * cell;
                    float delta = map.Delta(i, j);
                    float ground = map.BaseSample(0, i, j) + delta;
                    float graded = PadHeight(plot, footprint, groundLevel, xz, ground, walls);
                    if (math.abs(graded - ground) < 0.01f) continue;
                    changes.Add((i, j, delta + graded - ground));
                    volume += math.abs(graded - ground) * cell * cell;
                    if (graded > ground) fill += (graded - ground) * cell * cell;
                }
            }

            // The detail layer: the plot and a cell around it (where layer 1's change reaches).
            int spacing = GradingSpacing(map);
            List<DetailTarget> fine = null;
            if (spacing > 0)
            {
                float4 pin = new float4(bounds.xy - cell, bounds.zw + cell);
                int finest = map.Detail.FinestSpacingIn(pin.x, pin.y, pin.z, pin.w);
                if (finest > 0 && finest < spacing) spacing = finest;
                fine = new List<DetailTarget>();
                if (map.Detail.SampleRange(spacing, pin.x, pin.y, pin.z, pin.w, out int sx0, out int sz0, out int sx1, out int sz1))
                {
                    for (int sz = sz0; sz <= sz1; sz++)
                    {
                        for (int sx = sx0; sx <= sx1; sx++)
                        {
                            float2 p = map.DetailSamplePosition(spacing, sx, sz);
                            float before = map.HeightAt(p);
                            fine.Add(new DetailTarget
                            {
                                Sx = sx, Sz = sz, Before = before, CoarseBefore = map.CoarseHeightAt(p),
                                Target = PadHeight(plot, footprint, groundLevel, p, before, walls),
                            });
                        }
                    }
                }

                Measure(fine, spacing, out volume, out fill);
            }

            var result = new TerraformResult { Volume = volume, Cost = Price(volume, context), Cut = volume - fill, Fill = fill };
            if (!apply || result.Cost > budget || (changes.Count == 0 && volume <= 0.0))
            {
                return result;
            }

            foreach ((int i, int j, float delta) in changes)
            {
                map.SetDelta(i, j, delta);
            }

            float4 area = new float4(d.Min + (float2)lo * cell, d.Min + (float2)hi * cell);
            if (fine != null)
            {
                area = Union(area, ApplyDetail(map, spacing, fine));
            }

            map.CommitDeltas(area);
            result.Applied = true;
            return result;
        }

        /// <summary>The height a pad grades the ground at a point: <paramref name="ground"/> outside the plot and on its street edge.</summary>
        public static float PadHeight(in Zoning.Rect2 plot, in Zoning.Rect2 footprint, float groundLevel, float2 xz, float ground, bool walls = false)
        {
            // Keep off the plot's street edge: the road graded that ground already.
            float2 rel = xz - plot.Centre;
            bool inPlot = plot.Contains(xz) && math.dot(rel, plot.Forward) < plot.HalfSize.y - 1f;
            if (!inPlot) return ground;

            float2 local = xz - footprint.Centre;
            float2 off = math.abs(new float2(math.dot(local, footprint.Right), math.dot(local, footprint.Forward))) - footprint.HalfSize;
            float outside = math.length(math.max(off, 0f));
            return Zoning.SlopedSite.PadHeight(ground, groundLevel, outside, true, walls);
        }

        /// <summary>Largest change <see cref="GradeDetail"/> may make to a detail sample, in metres.</summary>
        public const float MaxDetailChange = 50f;

        /// <summary>
        /// Reshapes the ground finer than the map's cells, in the detail layer
        /// (issue #127). Every detail sample of <paramref name="spacing"/>
        /// metres (4, 2 or 1, finer than the map's cells: see
        /// <see cref="TerrainDetail.Allows"/>) inside <paramref name="area"/>
        /// (world min.xy, max.xy) goes to
        /// <paramref name="shape"/>(position, current height); return the
        /// current height to leave a sample alone. Where the area already has
        /// finer detail, that finer spacing is used, so no sample of it is
        /// skipped. Earth moved is |change| x spacing² per sample, priced like
        /// any terraforming. Layer 1 is not touched: write it first if a
        /// coarse change goes with this one.
        /// </summary>
        public static TerraformResult GradeDetail(TerrainMap map, float4 area, int spacing, Func<float2, float, float> shape,
            TerraformContext context, double budget = double.PositiveInfinity, bool apply = true)
        {
            TerrainDetail detail = map.Detail;
            if (!detail.Allows(spacing))
            {
                throw new ArgumentOutOfRangeException(nameof(spacing), spacing, $"Detail is 4, 2 or 1 m and finer than this map's {map.Definition.CellSize} m cells.");
            }

            int finest = detail.FinestSpacingIn(area.x, area.y, area.z, area.w);
            if (finest > 0 && finest < spacing) spacing = finest;
            if (!detail.SampleRange(spacing, area.x, area.y, area.z, area.w, out int sx0, out int sz0, out int sx1, out int sz1))
            {
                return default;
            }

            var changes = new List<(int sx, int sz, float height)>();
            double volume = 0.0, fill = 0.0;
            float footprint = spacing * spacing;
            for (int sz = sz0; sz <= sz1; sz++)
            {
                for (int sx = sx0; sx <= sx1; sx++)
                {
                    float2 p = map.DetailSamplePosition(spacing, sx, sz);
                    float ground = map.HeightAt(p);
                    float change = math.clamp(shape(p, ground) - ground, -MaxDetailChange, MaxDetailChange);
                    if (!(math.abs(change) >= 0.001f)) continue; // also skips NaN
                    changes.Add((sx, sz, ground + change));
                    volume += math.abs(change) * footprint;
                    if (change > 0f) fill += change * footprint;
                }
            }

            var result = new TerraformResult { Volume = volume, Cost = Price(volume, context), Cut = volume - fill, Fill = fill };
            if (!apply || result.Cost > budget || changes.Count == 0)
            {
                return result;
            }

            foreach ((int sx, int sz, float height) in changes)
            {
                map.SetDetailHeight(spacing, sx, sz, height);
            }

            map.CommitDeltas(new float4(map.DetailSamplePosition(spacing, sx0, sz0), map.DetailSamplePosition(spacing, sx1, sz1)));
            result.Applied = true;
            return result;
        }
    }
}
