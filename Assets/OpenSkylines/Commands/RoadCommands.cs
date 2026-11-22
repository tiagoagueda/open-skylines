using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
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

        /// <summary>The road's cross-section (a preset, maybe edited); null for the default preset.</summary>
        public readonly CrossSection Section;

        /// <summary>Whether the road follows the ground or keeps a constant slope, graded or on structures.</summary>
        public readonly RoadVerticalMode Vertical;

        /// <summary>How its tunnels are dug, or null for the method the ground suggests.</summary>
        public readonly DigMethod? Dig;

        /// <summary>How its tunnels' bores are laid out: as the rules suggest, one bore, or one per direction.</summary>
        public readonly TunnelLayout Layout;

        /// <summary>The bridge type asked for, and how high new ends stand above the ground.</summary>
        public readonly RoadShape Shape;

        /// <summary>Segments the road was split into when applied; 0 if it was rejected.</summary>
        public int SegmentsCreated { get; private set; }

        /// <summary>Earth moved to grade the road, and its price.</summary>
        public TerraformResult Grading { get; private set; }

        /// <summary>Bridges built for the road, and their price.</summary>
        public RoadGrading.StructureResult Structures { get; private set; }

        public BuildRoadCommand(Bezier3 curve) : this(curve, GameSession.TerraformContext)
        {
        }

        public BuildRoadCommand(Bezier3 curve, TerraformContext context, CrossSection section = null,
            RoadVerticalMode vertical = RoadVerticalMode.FollowTerrain, DigMethod? dig = null, TunnelLayout layout = TunnelLayout.Auto,
            RoadShape shape = default)
        {
            Curve = curve;
            Context = context;
            Section = section?.Clone();
            Vertical = vertical;
            Dig = dig;
            Layout = layout;
            Shape = shape;
        }

        public BuildRoadCommand(Bezier3 curve, CrossSection section, RoadVerticalMode vertical = RoadVerticalMode.FollowTerrain, DigMethod? dig = null,
            TunnelLayout layout = TunnelLayout.Auto, RoadShape shape = default)
            : this(curve, GameSession.TerraformContext, section, vertical, dig, layout, shape)
        {
        }

        public static BuildRoadCommand Straight(float3 from, float3 to) => new BuildRoadCommand(Bezier3.Line(from, to));

        public static BuildRoadCommand Curved(float3 from, float3 control, float3 to) =>
            new BuildRoadCommand(Bezier3.FromQuadratic(from, control, to));

        public void Apply(EntityManager entityManager, ulong tick)
        {
            SegmentsCreated = RoadNetworkEditor.BuildRoad(entityManager, Curve, Section, Vertical, Context,
                out TerraformResult grading, out RoadGrading.StructureResult structures, Dig, Layout, Shape);
            Grading = grading;
            Structures = structures;
            GameSession.TerraformSpent += grading.Cost;
            RoadStructureCharges.Pay(structures.Cost);
        }
    }

    /// <summary>Books road structures (bridges, viaducts and tunnels) to the municipal budget as road construction.</summary>
    static class RoadStructureCharges
    {
        public static void Pay(double cost)
        {
            if (cost <= 0.0)
            {
                return;
            }

            long cents = (long)math.round(cost * 100.0);
            GameSession.RoadStructureSpent += cost;
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget != null)
            {
                budget.Pay("construction:roads", cents);
                budget.ReportProject("roads", cents);
            }
        }
    }

    /// <summary>
    /// Changes the cross-section of the road segment nearest to a point, in place:
    /// lanes, sidewalks, surfaces, speed limit and underground utility lines.
    /// Addressed by position so replays do not depend on entity ids.
    /// </summary>
    public sealed class SetCrossSectionCommand : ISimCommand
    {
        public readonly float3 Point;
        public readonly CrossSection Section;
        public readonly TerraformContext Context;

        public bool Applied { get; private set; }

        /// <summary>Extra grading when the road got wider, and its price.</summary>
        public TerraformResult Grading { get; private set; }

        public SetCrossSectionCommand(float3 point, CrossSection section) : this(point, section, GameSession.TerraformContext)
        {
        }

        public SetCrossSectionCommand(float3 point, CrossSection section, TerraformContext context)
        {
            Point = point;
            Section = section?.Clone();
            Context = context;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Entity segment = RoadNetworkEditor.FindSegment(entityManager, Point, RoadSpec.SnapRadius, out _);
            Applied = segment != Entity.Null &&
                RoadNetworkEditor.SetCrossSection(entityManager, segment, Section, Context, out TerraformResult grading,
                    out RoadGrading.StructureResult structures) &&
                Record(grading, structures);
        }

        bool Record(TerraformResult grading, RoadGrading.StructureResult structures)
        {
            Grading = grading;
            GameSession.TerraformSpent += grading.Cost;
            RoadStructureCharges.Pay(structures.Cost);
            return true;
        }
    }

    /// <summary>
    /// Builds a roundabout at a point: on the junction there, on the road there, or
    /// on open ground. Roads that reach the ring are cut and join it. The ring's
    /// ground is graded like any road, priced in the command's context.
    /// Addressed by position so replays do not depend on entity ids.
    /// </summary>
    public sealed class BuildRoundaboutCommand : ISimCommand
    {
        public readonly float3 Point;
        public readonly RoundaboutSize Size;
        public readonly TerraformContext Context;

        public bool Built { get; private set; }

        /// <summary>What was planned, and why it was refused if it was.</summary>
        public RoundaboutPlan Plan { get; private set; }

        public TerraformResult Grading { get; private set; }

        public BuildRoundaboutCommand(float3 point, RoundaboutSize size) : this(point, size, GameSession.TerraformContext)
        {
        }

        public BuildRoundaboutCommand(float3 point, RoundaboutSize size, TerraformContext context)
        {
            Point = point;
            Size = size;
            Context = context;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Built = RoadNetworkEditor.BuildRoundabout(entityManager, Point, Size, Context, out RoundaboutPlan plan, out TerraformResult grading);
            Plan = plan;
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
