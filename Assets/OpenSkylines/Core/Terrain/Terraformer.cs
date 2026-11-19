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
    }
}
