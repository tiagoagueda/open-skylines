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
        /// <summary>Takes layer 1 back towards zero, restoring the original ground.</summary>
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
    }

    public struct TerraformResult
    {
        /// <summary>Earth moved, in cubic metres (cut plus fill).</summary>
        public double Volume;

        /// <summary>What it costs in the context it was asked in.</summary>
        public double Cost;

        /// <summary>False when it was only estimated, or refused because it cost more than the budget.</summary>
        public bool Applied;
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
            double volume = 0.0;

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
                }
            }

            var result = new TerraformResult { Volume = volume, Cost = Price(volume, context) };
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
        /// Grades the ground along a path for a road: flat across
        /// <paramref name="flatHalfWidth"/> either side of the centre line at the
        /// path's heights, with 1:1.5 cuttings and embankments beyond. Written to
        /// layer 1 and priced like any other terraforming.
        /// </summary>
        public static TerraformResult GradeCorridor(TerrainMap map, float3[] path, float flatHalfWidth,
            TerraformContext context, double budget = double.PositiveInfinity, bool apply = true) =>
            GradeCorridor(map, path, null, 0f, flatHalfWidth, context, budget, apply);

        /// <summary>
        /// As <see cref="GradeCorridor(TerrainMap, float3[], float, TerraformContext, double, bool)"/>,
        /// but where <paramref name="onStructure"/> marks a path point (a viaduct),
        /// the pieces of path next to it only cut: the ground is lowered to
        /// <paramref name="structureDepth"/> under the path, never raised.
        /// </summary>
        public static TerraformResult GradeCorridor(TerrainMap map, float3[] path, bool[] onStructure, float structureDepth,
            float flatHalfWidth, TerraformContext context, double budget = double.PositiveInfinity, bool apply = true)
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
            double volume = 0.0;
            for (int j = lo.y; j <= hi.y; j++)
            {
                for (int i = lo.x; i <= hi.x; i++)
                {
                    float2 xz = d.Min + new float2(i, j) * cell;
                    float best = float.MaxValue, level = 0f;
                    bool structure = false;
                    for (int k = 1; k < path.Length; k++)
                    {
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
                        continue;
                    }

                    float delta = map.Delta(i, j);
                    float ground = map.BaseSample(0, i, j) + delta;
                    float slack = math.max(0f, best - flatHalfWidth) * EmbankmentSlope;
                    float graded = structure
                        ? math.min(ground, level - structureDepth + slack)
                        : math.clamp(ground, level - slack, level + slack);
                    if (math.abs(graded - ground) < 0.01f)
                    {
                        continue;
                    }

                    changes.Add((i, j, delta + graded - ground));
                    volume += math.abs(graded - ground) * cell * cell;
                }
            }

            var result = new TerraformResult { Volume = volume, Cost = Price(volume, context) };
            if (!apply || result.Cost > budget || changes.Count == 0)
            {
                return result;
            }

            foreach ((int i, int j, float delta) in changes)
            {
                map.SetDelta(i, j, delta);
            }

            map.CommitDeltas(new float4(d.Min + (float2)lo * cell, d.Min + (float2)hi * cell));
            result.Applied = true;
            return result;
        }

        /// <summary>
        /// Grades a building pad into the ground (issue #262): the samples
        /// inside <paramref name="plot"/> move towards
        /// <paramref name="groundLevel"/> under the footprint, with 1:1.5
        /// batters back to the natural ground around it, as
        /// <see cref="Zoning.SlopedSite.PadHeight"/> says. Nothing outside the
        /// plot changes. Written to layer 1 and priced like any terraforming.
        /// </summary>
        public static TerraformResult GradePad(TerrainMap map, in Zoning.Rect2 plot, in Zoning.Rect2 footprint, float groundLevel,
            TerraformContext context, double budget = double.PositiveInfinity, bool apply = true)
        {
            MapDefinition d = map.Definition;
            float cell = d.CellSize;
            float4 bounds = plot.Bounds();
            int2 lo = math.max((int2)math.ceil((bounds.xy - d.Min) / cell), 0);
            int2 hi = math.min((int2)math.floor((bounds.zw - d.Min) / cell), new int2(d.SamplesX - 1, d.SamplesZ - 1));
            if (math.any(hi < lo))
            {
                return default;
            }

            var changes = new List<(int i, int j, float delta)>();
            double volume = 0.0;
            for (int j = lo.y; j <= hi.y; j++)
            {
                for (int i = lo.x; i <= hi.x; i++)
                {
                    float2 xz = d.Min + new float2(i, j) * cell;
                    // Keep off the plot's street edge: the road graded that ground already.
                    float2 rel = xz - plot.Centre;
                    bool inPlot = plot.Contains(xz) && math.dot(rel, plot.Forward) < plot.HalfSize.y - 1f;
                    if (!inPlot) continue;

                    float2 local = xz - footprint.Centre;
                    float2 off = math.abs(new float2(math.dot(local, footprint.Right), math.dot(local, footprint.Forward))) - footprint.HalfSize;
                    float outside = math.length(math.max(off, 0f));
                    float delta = map.Delta(i, j);
                    float ground = map.BaseSample(0, i, j) + delta;
                    float graded = Zoning.SlopedSite.PadHeight(ground, groundLevel, outside, true);
                    if (math.abs(graded - ground) < 0.01f) continue;
                    changes.Add((i, j, delta + graded - ground));
                    volume += math.abs(graded - ground) * cell * cell;
                }
            }

            var result = new TerraformResult { Volume = volume, Cost = Price(volume, context) };
            if (!apply || result.Cost > budget || changes.Count == 0)
            {
                return result;
            }

            foreach ((int i, int j, float delta) in changes)
            {
                map.SetDelta(i, j, delta);
            }

            map.CommitDeltas(new float4(d.Min + (float2)lo * cell, d.Min + (float2)hi * cell));
            result.Applied = true;
            return result;
        }
    }
}
