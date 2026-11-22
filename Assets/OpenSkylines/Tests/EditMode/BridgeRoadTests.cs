using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Roads;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Bridges on built roads: the spans an elevated road keeps, splits, saves,
    /// piers that block roads under them, the bridge type the player asks for,
    /// and road ends standing in the air.
    /// </summary>
    public class BridgeRoadTests
    {
        /// <summary>Ground at <c>baseHeight</c> with a bump of <c>bump</c> metres (negative: a valley) centred on the origin.</summary>
        sealed class Bump : IHeightSource
        {
            readonly float m_Base, m_Bump;

            public Bump(float baseHeight, float bump)
            {
                m_Base = baseHeight;
                m_Bump = bump;
            }

            public void FillTile(in MapDefinition map, TileKey key, float[] heights)
            {
                int step = 1 << key.Level;
                for (int j = 0; j < HeightTile.Size; j++)
                for (int i = 0; i < HeightTile.Size; i++)
                {
                    int gi = math.min(((key.X << HeightTile.Shift) + i) * step, map.SamplesX - 1);
                    int gj = math.min(((key.Z << HeightTile.Shift) + j) * step, map.SamplesZ - 1);
                    float2 p = map.Min + new float2(gi, gj) * map.CellSize;
                    heights[(j << HeightTile.Shift) + i] = m_Base + m_Bump * math.exp(-math.lengthsq(p) / (120f * 120f));
                }
            }

            public void Dispose()
            {
            }
        }

        World m_World;
        EntityManager Em => m_World.EntityManager;

        [SetUp]
        public void SetUp() => m_World = new World("Bridge Test World");

        [TearDown]
        public void TearDown()
        {
            MapSession.Close();
            RoadEngineering.Reset();
            BridgeRules.Current = null;
            m_World.Dispose();
        }

        static void Open(float baseHeight, float bump) =>
            MapSession.Open(new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new Bump(baseHeight, bump)), "Bump");

        static readonly Bezier3 AcrossTheMiddle = Bezier3.Line(new float3(-400, 0, 0), new float3(400, 0, 0));

        int Build(in Bezier3 curve, RoadVerticalMode mode, RoadShape shape = default) =>
            RoadNetworkEditor.BuildRoad(Em, curve, null, mode, TerraformContext.Game, out _, out _, shape: shape);

        List<(Entity entity, RoadSegment segment)> Segments()
        {
            using EntityQuery q = Em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            var list = new List<(Entity, RoadSegment)>();
            foreach (Entity e in entities) list.Add((e, Em.GetComponentData<RoadSegment>(e)));
            return list;
        }

        List<RoadBridgeSpan> Spans(Entity segment)
        {
            var list = new List<RoadBridgeSpan>();
            if (!Em.HasBuffer<RoadBridgeSpan>(segment)) return list;
            foreach (RoadBridgeSpan s in Em.GetBuffer<RoadBridgeSpan>(segment)) list.Add(s);
            return list;
        }

        [Test]
        public void AnElevatedRoadKeepsItsSpans()
        {
            Open(60f, -40f);
            Assert.That(Build(AcrossTheMiddle, RoadVerticalMode.ConstantSlopeElevated), Is.EqualTo(1));
            (Entity e, RoadSegment road) = Segments()[0];
            List<RoadBridgeSpan> spans = Spans(e);
            Assert.That(spans.Count, Is.GreaterThan(3));
            for (int i = 1; i < spans.Count; i++)
            {
                Assert.That(spans[i].T0, Is.EqualTo(spans[i - 1].T1).Within(1e-4f), "one bridge, pier to pier");
            }

            // The bridge spans the deep middle of the valley; the shallow ends are on embankments.
            Assert.That(spans[0].T0, Is.GreaterThan(0.2f));
            Assert.That(spans[spans.Count - 1].T1, Is.LessThan(0.8f));
            Assert.That(RoadNetworkEditor.BridgeSpans(Em, e).Count, Is.EqualTo(spans.Count));
        }

        [Test]
        public void ARoadUnderABridgeMayNotRunIntoAPier()
        {
            Open(60f, -40f);
            Build(AcrossTheMiddle, RoadVerticalMode.ConstantSlopeElevated);
            (Entity e, RoadSegment road) = Segments()[0];
            List<RoadBridgeSpan> spans = Spans(e);
            float pierX = road.Curve.Position(spans[spans.Count / 2].T0).x;
            float midX = road.Curve.Position((spans[spans.Count / 2].T0 + spans[spans.Count / 2].T1) * 0.5f).x;

            RoadPlan atPier = RoadNetworkEditor.Plan(Em, Bezier3.Line(new float3(pierX, 0, -300), new float3(pierX, 0, 300)), null,
                RoadVerticalMode.FollowTerrain, TerraformContext.Game);
            Assert.That(atPier.Issue, Is.EqualTo(RoadPlan.Problem.Pier));

            RoadPlan between = RoadNetworkEditor.Plan(Em, Bezier3.Line(new float3(midX, 0, -300), new float3(midX, 0, 300)), null,
                RoadVerticalMode.FollowTerrain, TerraformContext.Game);
            Assert.That(between.Valid, Is.True);
        }

        [Test]
        public void ANewBridgeKeepsItsPiersOffTheRoadBelow()
        {
            Open(60f, -40f);
            Build(Bezier3.Line(new float3(0, 0, -300), new float3(0, 0, 300)), RoadVerticalMode.FollowTerrain);
            Build(AcrossTheMiddle, RoadVerticalMode.ConstantSlopeElevated);
            foreach ((Entity e, RoadSegment s) in Segments())
            {
                List<RoadBridgeSpan> spans = Spans(e);
                for (int i = 1; i < spans.Count; i++)
                {
                    float x = s.Curve.Position(spans[i].T0).x;
                    Assert.That(math.abs(x), Is.GreaterThan(6f + BridgeRules.Current.PierMargin - 0.5f), $"pier at x = {x} on the road below");
                }
            }
        }

        [Test]
        public void SplittingABridgeKeepsItsPiersWhereTheyWere()
        {
            Open(60f, -40f);
            Build(AcrossTheMiddle, RoadVerticalMode.ConstantSlopeElevated);
            (Entity e, RoadSegment road) = Segments()[0];
            var piers = new List<float>();
            foreach (RoadBridgeSpan s in Spans(e)) piers.Add(road.Curve.Position(s.T0).x);

            // A road ending on the approach splits the elevated road there.
            Build(Bezier3.Line(new float3(-300, 0, 0), new float3(-300, 0, 200)), RoadVerticalMode.FollowTerrain);
            var after = new List<float>();
            foreach ((Entity piece, RoadSegment s) in Segments())
            {
                foreach (RoadBridgeSpan span in Spans(piece)) after.Add(s.Curve.Position(span.T0).x);
            }

            after.Sort();
            Assert.That(after.Count, Is.EqualTo(piers.Count));
            for (int i = 0; i < piers.Count; i++)
            {
                Assert.That(after[i], Is.EqualTo(piers[i]).Within(0.5f));
            }
        }

        [Test]
        public void BridgesSurviveASave()
        {
            Open(60f, -40f);
            Build(AcrossTheMiddle, RoadVerticalMode.ConstantSlopeElevated, new RoadShape(BridgeStyle.Arch));
            (Entity e, RoadSegment _) = Segments()[0];
            List<RoadBridgeSpan> spans = Spans(e);

            var sections = new SaveSection[] { new RoadSaveSection() };
            List<SaveChunk> chunks = WorldSaver.Capture(Em, sections, new List<string>());
            using var other = new World("Bridge Load World");
            WorldSaver.Restore(other.EntityManager, chunks, sections, new List<string>());

            using EntityQuery q = other.EntityManager.CreateEntityQuery(typeof(RoadSegment), typeof(RoadBridgeSpan));
            using NativeArray<Entity> loaded = q.ToEntityArray(Allocator.Temp);
            Assert.That(loaded.Length, Is.EqualTo(1));
            DynamicBuffer<RoadBridgeSpan> back = other.EntityManager.GetBuffer<RoadBridgeSpan>(loaded[0]);
            Assert.That(back.Length, Is.EqualTo(spans.Count));
            Assert.That(back[0].T0, Is.EqualTo(spans[0].T0));
            Assert.That(back.Reinterpret<RoadBridgeSpan>()[spans.Count / 2].Type, Is.EqualTo(spans[spans.Count / 2].Type));
        }

        [Test]
        public void AChosenArchSpansTheValley()
        {
            Open(60f, -40f);
            RoadPlan plan = RoadNetworkEditor.Plan(Em, AcrossTheMiddle, null, RoadVerticalMode.ConstantSlopeElevated, TerraformContext.Game,
                shape: new RoadShape(BridgeStyle.Arch));
            Assert.That(plan.Valid, Is.True);
            Assert.That(plan.MainSpan.Type, Is.EqualTo(BridgeType.Arch));
            Assert.That(plan.MainSpan.Length, Is.GreaterThan(100f));

            RoadPlan auto = RoadNetworkEditor.Plan(Em, AcrossTheMiddle, null, RoadVerticalMode.ConstantSlopeElevated, TerraformContext.Game);
            Assert.That(plan.Structures.Cost, Is.GreaterThan(auto.Structures.Cost), "a signature bridge costs more than a viaduct");
        }

        [Test]
        public void RoadEndsCanStandInTheAir()
        {
            Open(20f, 0f);
            var line = Bezier3.Line(new float3(-200, 0, 0), new float3(200, 0, 0));
            RoadPlan plan = RoadNetworkEditor.Plan(Em, line, null, RoadVerticalMode.ConstantSlopeElevated, TerraformContext.Game,
                shape: new RoadShape(BridgeStyle.Auto, 12f, 12f));
            Assert.That(plan.Valid, Is.True);
            Assert.That(plan.StartHeight, Is.EqualTo(32f).Within(0.01f));
            Assert.That(plan.Structures.Length, Is.GreaterThan(380.0), "on structures from end to end");

            Assert.That(Build(line, RoadVerticalMode.ConstantSlopeElevated, new RoadShape(BridgeStyle.Auto, 12f, 12f)), Is.EqualTo(1));
            Assert.That(Segments()[0].segment.Curve.A.y, Is.EqualTo(32f).Within(0.01f));

            // Following the terrain ignores the height: its ends stay on the ground.
            RoadPlan follow = RoadNetworkEditor.Plan(Em, Bezier3.Line(new float3(-200, 0, 100), new float3(200, 0, 100)), null,
                RoadVerticalMode.FollowTerrain, TerraformContext.Game, shape: new RoadShape(BridgeStyle.Auto, 12f, 12f));
            Assert.That(follow.StartHeight, Is.EqualTo(20f).Within(0.01f));
        }

        [Test]
        public void ADeckTooLowOverABuildingIsRefused()
        {
            Open(20f, 0f);
            Entity building = Em.CreateEntity(typeof(Core.Zoning.Building));
            Em.SetComponentData(building, new Core.Zoning.Building
            {
                Footprint = new Core.Zoning.Rect2(new float2(0f, 0f), new float2(0f, 1f), new float2(10f, 10f)),
                GroundLevel = 20f, Floors = 6, GroundFloorHeight = 4f, UpperFloorHeight = 3f, RoofHeight = 1f,
            });

            var line = Bezier3.Line(new float3(-200, 0, 0), new float3(200, 0, 0));
            RoadPlan low = RoadNetworkEditor.Plan(Em, line, null, RoadVerticalMode.ConstantSlopeElevated, TerraformContext.Game,
                shape: new RoadShape(BridgeStyle.Auto, 12f, 12f));
            Assert.That(low.Issue, Is.EqualTo(RoadPlan.Problem.Bridge));
            Assert.That(low.BridgeIssue.Over, Is.EqualTo(ObstacleKind.Building));

            RoadPlan high = RoadNetworkEditor.Plan(Em, line, null, RoadVerticalMode.ConstantSlopeElevated, TerraformContext.Game,
                shape: new RoadShape(BridgeStyle.Auto, 25f, 25f));
            Assert.That(high.Valid, Is.True);
        }
    }
}
