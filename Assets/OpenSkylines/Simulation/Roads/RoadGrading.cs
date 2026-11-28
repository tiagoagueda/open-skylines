using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Terrain;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// Fits a road to the ground: a height profile that follows the terrain
    /// smoothly, meets its junctions at their heights and never climbs more
    /// than <see cref="MaxGrade"/>; then the ground is graded to it through
    /// layer 1 and, at <see cref="Terraformer.GradingSpacing"/>, the detail
    /// layer (issue #129: <see cref="Terraformer.GradeRoadBed"/>), at
    /// terraforming prices.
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
        public static float3[] Profile(TerrainMap map, in Bezier3 curve, float startHeight, float endHeight) =>
            Profile(map, curve, startHeight, endHeight, MaxGrade);

        /// <summary>As <see cref="Profile(TerrainMap, in Bezier3, float, float)"/>, never steeper than <paramref name="maxGrade"/>.</summary>
        public static float3[] Profile(TerrainMap map, in Bezier3 curve, float startHeight, float endHeight, float maxGrade)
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
            float rise = maxGrade * spacing;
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

        /// <summary>
        /// The centre line of a constant-slope road: heights rise evenly along the
        /// curve from <paramref name="startHeight"/> to <paramref name="endHeight"/>,
        /// whatever the ground does. Sampled like <see cref="Profile(TerrainMap, in Bezier3, float, float)"/>.
        /// </summary>
        public static float3[] ConstantProfile(in Bezier3 curve, float startHeight, float endHeight)
        {
            float length = curve.Length();
            int n = math.max(2, (int)math.ceil(length / Step)) + 1;
            var points = new float3[n];
            for (int k = 0; k < n; k++)
            {
                float t = k / (float)(n - 1);
                points[k] = curve.Position(t);
                points[k].y = math.lerp(startHeight, endHeight, t);
            }

            return points;
        }

        /// <summary>The profile of a segment as built: its curve's own heights.</summary>
        public static float3[] CurveProfile(in Bezier3 curve)
        {
            float length = curve.Length();
            int n = math.max(2, (int)math.ceil(length / Step)) + 1;
            var points = new float3[n];
            for (int k = 0; k < n; k++)
            {
                points[k] = curve.Position(k / (float)(n - 1));
            }

            return points;
        }

        /// <summary>Which profile points an elevated road carries on a viaduct: those high enough above the ground.</summary>
        public static bool[] OnStructure(TerrainMap map, float3[] profile)
        {
            var result = new bool[profile.Length];
            for (int k = 0; k < profile.Length; k++)
            {
                result[k] = profile[k].y - map.HeightAt(profile[k].xz) >= RoadEngineering.ViaductFrom;
            }

            return result;
        }

        /// <summary>Steepest grade between neighbouring profile points, as a fraction.</summary>
        public static float SteepestGrade(float3[] profile)
        {
            float steepest = 0f;
            for (int k = 1; k < profile.Length; k++)
            {
                float run = math.distance(profile[k].xz, profile[k - 1].xz);
                if (run > 1e-3f)
                {
                    steepest = math.max(steepest, math.abs(profile[k].y - profile[k - 1].y) / run);
                }
            }

            return steepest;
        }

        /// <summary>What a road along a profile costs to carry on structures.</summary>
        public struct StructureResult
        {
            /// <summary>Length of viaduct, in metres.</summary>
            public double Length;

            /// <summary>Its price in the context it was asked in.</summary>
            public double Cost;

            /// <summary>What building its designed bridges involves (#153); empty for viaducts priced by length only, and for widened decks.</summary>
            public OpenSkylines.Core.Roads.Bridges.BridgeQuantities Bridges;

            public static StructureResult operator +(StructureResult a, StructureResult b) =>
                new StructureResult { Length = a.Length + b.Length, Cost = a.Cost + b.Cost, Bridges = a.Bridges + b.Bridges };
        }

        /// <summary>Viaduct length and price for the parts of a profile on structures, <paramref name="width"/> metres wide.</summary>
        public static StructureResult Structures(TerrainMap map, float3[] profile, bool[] onStructure, float width, TerraformContext context)
        {
            var result = new StructureResult();
            for (int k = 1; k < profile.Length; k++)
            {
                if (!onStructure[k - 1] && !onStructure[k])
                {
                    continue;
                }

                float run = math.distance(profile[k].xz, profile[k - 1].xz);
                float height = (profile[k].y - map.HeightAt(profile[k].xz) + profile[k - 1].y - map.HeightAt(profile[k - 1].xz)) * 0.5f;
                result.Length += run;
                if (context == TerraformContext.Game)
                {
                    result.Cost += RoadEngineering.ViaductCost(run, width, height);
                }
            }

            return result;
        }

        /// <summary>
        /// Grades the ground along a profile <paramref name="halfWidth"/> each side
        /// of the centre line: cut and fill everywhere, or (with <paramref name="onStructure"/>)
        /// only cuttings under the viaduct parts.
        /// </summary>
        public static TerraformResult GradeProfile(TerrainMap map, float3[] profile, bool[] onStructure, float halfWidth,
            TerraformContext context, bool apply, bool walls = false)
        {
            // Cuttings priced by the ground they go through (issue #233), read before it is graded.
            int dig = CuttingDigCostBp(map, profile, onStructure, RoadEngineering.DeckDepth);
            return ByGeology(Terraformer.GradeRoadBed(map, profile, onStructure, RoadEngineering.DeckDepth, halfWidth, context, double.PositiveInfinity, apply, walls), dig);
        }

        /// <summary>
        /// The retaining walls a road graded with walls (issue #571) stands
        /// between, from the ground as it is now (call before grading), priced
        /// and, when <paramref name="apply"/>, built into the waterworks.
        /// Profile points on structures or in tunnels have none. Returns their
        /// cost (nothing in the scenario editor).
        /// </summary>
        public static long RoadWalls(TerrainMap map, float3[] profile, bool[] onStructure, bool[] inTunnel, float halfWidth, TerraformContext context,
            long nowMs, bool apply, ulong roadId = 0)
        {
            if (map == null || profile == null || profile.Length < 2) return 0;
            long cents = 0;
            int start = -1;
            for (int k = 0; k <= profile.Length; k++)
            {
                bool open = k < profile.Length && (onStructure == null || !onStructure[k]) && (inTunnel == null || !inTunnel[k]);
                if (open && start < 0) start = k;
                if (open || start < 0) continue;
                int n = k - start;
                if (n >= 2)
                {
                    var xs = new float[n];
                    var zs = new float[n];
                    var ys = new float[n];
                    for (int m = 0; m < n; m++)
                    {
                        xs[m] = profile[start + m].x;
                        zs[m] = profile[start + m].z;
                        ys[m] = profile[start + m].y;
                    }

                    cents += OpenSkylines.Simulation.Utilities.WaterworksSession.RoadWalls(xs, zs, ys, halfWidth,
                        (x, z) => map.HeightAt(new float2(x, z)), nowMs, context == TerraformContext.ScenarioEditor, apply, roadId);
                }

                start = -1;
            }

            return cents;
        }

        /// <summary>
        /// As <see cref="GradeProfile"/>, leaving the ground alone over the parts of
        /// the profile in a tunnel (<paramref name="inTunnel"/>, null for none): each
        /// open run is graded on its own, so the approaches get their cuttings and the
        /// hill stays over the tunnel.
        /// </summary>
        public static TerraformResult GradeOutsideTunnels(TerrainMap map, float3[] profile, bool[] onStructure, bool[] inTunnel, float halfWidth,
            TerraformContext context, bool apply, bool walls = false)
        {
            if (inTunnel == null || System.Array.IndexOf(inTunnel, true) < 0)
            {
                return GradeProfile(map, profile, onStructure, halfWidth, context, apply, walls);
            }

            var total = new TerraformResult();
            int start = -1;
            for (int k = 0; k <= profile.Length; k++)
            {
                bool open = k < profile.Length && !inTunnel[k];
                if (open && start < 0) start = k;
                if (!open && start >= 0)
                {
                    if (k - start >= 2)
                    {
                        float3[] run = new float3[k - start];
                        System.Array.Copy(profile, start, run, 0, run.Length);
                        bool[] structure = null;
                        if (onStructure != null)
                        {
                            structure = new bool[run.Length];
                            System.Array.Copy(onStructure, start, structure, 0, run.Length);
                        }

                        TerraformResult r = GradeProfile(map, run, structure, halfWidth, context, apply, walls);
                        total.Volume += r.Volume;
                        total.Cost += r.Cost;
                        total.Cut += r.Cut;
                        total.Fill += r.Fill;
                        total.Applied |= r.Applied;
                    }

                    start = -1;
                }
            }

            return total;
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
            TerraformContext context, out float3[] profile, bool walls = false)
        {
            profile = Profile(map, segment.Curve, startHeight, endHeight);
            int dig = CuttingDigCostBp(map, profile, null, 0f);
            // Flat a little beyond the kerbs, so the ground between samples never rises over the pavement.
            return ByGeology(Terraformer.GradeRoadBed(map, profile, null, 0f, halfWidth, context, double.PositiveInfinity, true, walls), dig);
        }

        /// <summary>
        /// How hard the ground is to dig in the cuttings along a profile, basis
        /// points of ordinary ground (issue #233, <see cref="OpenSkylines.Core.Geology.Trenches.CuttingDigCostBp"/>):
        /// at each point, the ground from the surface down to the road bed (the
        /// deck's underside on structures), weighted by how deep it is cut.
        /// Read before the ground is graded, so preview and build agree. 10 000
        /// with no geology.
        /// </summary>
        public static int CuttingDigCostBp(TerrainMap map, float3[] profile, bool[] onStructure, float structureDepth)
        {
            OpenSkylines.Core.Geology.GeologyModel geology = OpenSkylines.Core.Geology.MapGeology.Current;
            if (geology == null || map == null || profile == null)
            {
                return 10_000;
            }

            var cuts = new (float x, float z, float cut)[profile.Length];
            for (int k = 0; k < profile.Length; k++)
            {
                float bed = profile[k].y - (onStructure != null && onStructure[k] ? structureDepth : 0f);
                cuts[k] = (profile[k].x, profile[k].z, math.max(0f, map.HeightAt(profile[k].xz) - bed));
            }

            return OpenSkylines.Core.Geology.Trenches.CuttingDigCostBp(geology.ColumnAt, cuts);
        }

        /// <summary>Earthworks with their cut repriced at <paramref name="digCostBp"/> of the ordinary rate, fill unchanged (issue #233).</summary>
        static TerraformResult ByGeology(TerraformResult result, int digCostBp)
        {
            result.Cost = OpenSkylines.Core.Geology.Trenches.EarthworksCost(result.Cost, result.Cut, result.Fill, digCostBp);
            return result;
        }
    }
}
