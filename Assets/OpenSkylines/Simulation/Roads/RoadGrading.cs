using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Terrain;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// Fits a road to the ground: a height profile that follows the terrain
    /// smoothly, meets its junctions at their heights and never climbs more
    /// than <see cref="MaxGrade"/>; then the ground is graded to it through
    /// layer 1, at terraforming prices.
    /// </summary>
    public static class RoadGrading
    {
        /// <summary>Steepest slope a road is built at (10 %); steeper ground is cut or filled.</summary>
        public const float MaxGrade = 0.10f;

        /// <summary>Distance between profile points, in metres.</summary>
        public const float Step = 4f;

        /// <summary>Profile smoothing reaches this many points each way (about 28 m).</summary>
        const int SmoothRadius = 7;

        /// <summary>The road's centre line with heights, from the start node's height to the end node's.</summary>
        public static float3[] Profile(TerrainMap map, in Bezier3 curve, float startHeight, float endHeight)
        {
            float length = curve.Length();
            int n = math.max(2, (int)math.ceil(length / Step)) + 1;
            var points = new float3[n];
            var ground = new float[n];
            for (int k = 0; k < n; k++)
            {
                points[k] = curve.Position(k / (float)(n - 1));
                ground[k] = map.HeightAt(points[k].xz);
            }

            // Smooth the ground so the road does not follow every bump.
            var smooth = new float[n];
            for (int k = 0; k < n; k++)
            {
                float sum = 0f;
                int count = 0;
                for (int m = math.max(0, k - SmoothRadius); m <= math.min(n - 1, k + SmoothRadius); m++)
                {
                    sum += ground[m];
                    count++;
                }

                smooth[k] = sum / count;
            }

            // Bend the ends onto the junction heights.
            float startOffset = startHeight - smooth[0];
            float endOffset = endHeight - smooth[n - 1];
            var height = new float[n];
            for (int k = 0; k < n; k++)
            {
                height[k] = smooth[k] + math.lerp(startOffset, endOffset, k / (float)(n - 1));
            }

            // Limit the grade, keeping both ends where the junctions are.
            float spacing = length / (n - 1);
            float rise = MaxGrade * spacing;
            for (int pass = 0; pass < 2; pass++)
            {
                for (int k = 1; k < n - 1; k++) height[k] = math.clamp(height[k], height[k - 1] - rise, height[k - 1] + rise);
                for (int k = n - 2; k > 0; k--) height[k] = math.clamp(height[k], height[k + 1] - rise, height[k + 1] + rise);
            }

            height[0] = startHeight;
            height[n - 1] = endHeight;
            for (int k = 0; k < n; k++)
            {
                points[k].y = height[k];
            }

            return points;
        }

        /// <summary>Grades the ground for one segment of the original 12 m road. Returns what it moved and cost.</summary>
        public static TerraformResult Grade(TerrainMap map, in RoadSegment segment, float startHeight, float endHeight,
            TerraformContext context, out float3[] profile) =>
            Grade(map, segment, RoadSpec.HalfWidth, startHeight, endHeight, context, out profile);

        /// <summary>
        /// Grades the ground for one segment as wide as its cross-section
        /// (<paramref name="halfWidth"/> each side of the centre line). Returns what it moved and cost.
        /// </summary>
        public static TerraformResult Grade(TerrainMap map, in RoadSegment segment, float halfWidth, float startHeight, float endHeight,
            TerraformContext context, out float3[] profile)
        {
            profile = Profile(map, segment.Curve, startHeight, endHeight);
            // Flat a little beyond the kerbs, so the ground between grid samples never rises over the pavement.
            float flat = halfWidth + map.Definition.CellSize * 0.5f;
            return Terraformer.GradeCorridor(map, profile, flat, context);
        }
    }
}
