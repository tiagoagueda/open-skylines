using OpenSkylines.Core;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Builds one road along a curve. Snapping and junctions are decided by the
    /// simulation, which also grades the ground under the road through layer 1,
    /// priced in the command's context (free in the scenario editor).
    /// </summary>
    public sealed class BuildRoadCommand : ISimCommand
    {
        public readonly Bezier3 Curve;
        public readonly TerraformContext Context;

        /// <summary>Segments the road was split into when applied; 0 if it was rejected.</summary>
        public int SegmentsCreated { get; private set; }

        /// <summary>Earth moved to grade the road, and its price.</summary>
        public TerraformResult Grading { get; private set; }

        public BuildRoadCommand(Bezier3 curve) : this(curve, GameSession.TerraformContext)
        {
        }

        public BuildRoadCommand(Bezier3 curve, TerraformContext context)
        {
            Curve = curve;
            Context = context;
        }

        public static BuildRoadCommand Straight(float3 from, float3 to) => new BuildRoadCommand(Bezier3.Line(from, to));

        public static BuildRoadCommand Curved(float3 from, float3 control, float3 to) =>
            new BuildRoadCommand(Bezier3.FromQuadratic(from, control, to));

        public void Apply(EntityManager entityManager, ulong tick)
        {
            SegmentsCreated = RoadNetworkEditor.BuildRoad(entityManager, Curve, Context, out TerraformResult grading);
            Grading = grading;
            GameSession.TerraformSpent += grading.Cost;
        }
    }

    /// <summary>Removes the road segment nearest to a point. Addressed by position so replays do not depend on entity ids.</summary>
    public sealed class BulldozeRoadCommand : ISimCommand
    {
        public readonly float3 Point;
        public readonly float Radius;

        public bool Removed { get; private set; }

        public BulldozeRoadCommand(float3 point, float radius = RoadSpec.HalfWidth)
        {
            Point = point;
            Radius = radius;
        }

        public void Apply(EntityManager entityManager, ulong tick) =>
            Removed = RoadNetworkEditor.Bulldoze(entityManager, Point, Radius);
    }

    /// <summary>Builds a square grid of roads; a quick test city for traffic and benchmarks.</summary>
    public sealed class BuildRoadGridCommand : ISimCommand
    {
        public readonly float3 Centre;
        public readonly int Blocks;
        public readonly float BlockSize;

        public BuildRoadGridCommand(float3 centre, int blocks, float blockSize)
        {
            Centre = centre;
            Blocks = blocks;
            BlockSize = blockSize;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            float half = Blocks * BlockSize * 0.5f;
            for (int i = 0; i <= Blocks; i++)
            {
                float offset = -half + i * BlockSize;
                RoadNetworkEditor.BuildRoad(entityManager, Bezier3.Line(
                    Centre + new float3(-half, 0f, offset), Centre + new float3(half, 0f, offset)));
            }

            for (int i = 0; i <= Blocks; i++)
            {
                float offset = -half + i * BlockSize;
                RoadNetworkEditor.BuildRoad(entityManager, Bezier3.Line(
                    Centre + new float3(offset, 0f, -half), Centre + new float3(offset, 0f, half)));
            }
        }
    }
}
