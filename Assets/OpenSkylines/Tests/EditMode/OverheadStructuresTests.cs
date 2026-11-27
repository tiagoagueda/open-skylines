using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Services;
using OpenSkylines.Simulation.Transport;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Building under and over bridges (issue #35): what stands under a built
    /// viaduct fits below its deck and keeps off its piers, and a new viaduct
    /// keeps its clearance over public services as over zoned buildings.
    /// </summary>
    public class OverheadStructuresTests
    {
        /// <summary>Ground at <c>baseHeight</c> with a bump of <c>bump</c> metres (negative: a valley) centred on the origin.</summary>
        sealed class Valley : IHeightSource
        {
            readonly float m_Base, m_Bump;

            public Valley(float baseHeight, float bump)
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
        public void SetUp() => m_World = new World("Overhead Test World");

        [TearDown]
        public void TearDown()
        {
            MapSession.Close();
            RoadEngineering.Reset();
            BridgeRules.Current = null;
            m_World.Dispose();
        }

        static void Open(float baseHeight, float bump) =>
            MapSession.Open(new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new Valley(baseHeight, bump)), "Valley");

        /// <summary>A viaduct across a valley 40 m deep; returns its segment, curve and spans.</summary>
        (Entity e, RoadSegment road, List<RoadBridgeSpan> spans) Viaduct()
        {
            Open(60f, -40f);
            RoadNetworkEditor.BuildRoad(Em, Bezier3.Line(new float3(-400, 0, 0), new float3(400, 0, 0)), null,
                RoadVerticalMode.ConstantSlopeElevated, TerraformContext.Game, out _, out _);
            using EntityQuery q = Em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            Entity e = entities[0];
            var spans = new List<RoadBridgeSpan>();
            foreach (RoadBridgeSpan s in Em.GetBuffer<RoadBridgeSpan>(e)) spans.Add(s);
            Assert.That(spans.Count, Is.GreaterThan(3));
            return (e, Em.GetComponentData<RoadSegment>(e), spans);
        }

        static Rect2 Square(float3 at, float half) => new Rect2(at.xz, new float2(0f, 1f), new float2(half, half));

        [Test]
        public void SomethingLowFitsUnderTheDeckBetweenPiers()
        {
            (Entity _, RoadSegment road, List<RoadBridgeSpan> spans) = Viaduct();
            RoadBridgeSpan middle = spans[spans.Count / 2];
            float3 mid = road.Curve.Position((middle.T0 + middle.T1) * 0.5f);
            float ground = MapSession.GroundHeight(mid.x, mid.z);
            Rect2 site = Square(mid, 3f);

            OverheadVerdict low = OverheadStructures.Check(Em, site, ground, 6f, BridgeRules.Current.BuildingClearance);
            Assert.That(low.Clear, Is.True);
            Assert.That(OverheadStructures.BuildingRefusal(Em, site, ground, 6f), Is.Null);

            float room = mid.y - ground;
            OverheadVerdict tall = OverheadStructures.Check(Em, site, ground, room, BridgeRules.Current.BuildingClearance);
            Assert.That(tall.Problem, Is.EqualTo(OverheadProblem.LowClearance));
            Assert.That(tall.Short, Is.GreaterThan(BridgeRules.Current.BuildingClearance));
            Assert.That(OverheadStructures.BuildingRefusal(Em, site, ground, room), Is.Not.Null);
        }

        [Test]
        public void NothingStandsOnAPier()
        {
            (Entity _, RoadSegment road, List<RoadBridgeSpan> spans) = Viaduct();
            float3 pier = road.Curve.Position(spans[spans.Count / 2].T0);
            float ground = MapSession.GroundHeight(pier.x, pier.z);
            OverheadVerdict v = OverheadStructures.Check(Em, Square(pier, 3f), ground, 3f, BridgeRules.Current.BuildingClearance);
            Assert.That(v.Problem, Is.EqualTo(OverheadProblem.Support));
            Assert.That(OverheadStructures.BuildingHeadroom(Em, Square(pier, 3f), ground), Is.EqualTo(0f));
        }

        [Test]
        public void TheDeckOverheadIsNotARoadRunningThrough()
        {
            (Entity _, RoadSegment road, List<RoadBridgeSpan> spans) = Viaduct();
            RoadBridgeSpan middle = spans[spans.Count / 2];
            Rect2 site = Square(road.Curve.Position((middle.T0 + middle.T1) * 0.5f), 3f);
            Assert.That(TransportEditor.OverlapsRoad(Em, site), Is.True, "in plan the road runs through it");
            Assert.That(TransportEditor.OverlapsRoad(Em, site, underDecks: true), Is.False, "but high overhead, on its bridge");

            // Where the road is on its embankment, it still runs through.
            Rect2 end = Square(road.Curve.Position(0.02f), 3f);
            Assert.That(TransportEditor.OverlapsRoad(Em, end, underDecks: true), Is.True);
        }

        [Test]
        public void ANewViaductKeepsClearOverAPublicService()
        {
            Open(20f, 0f);
            Entity school = Em.CreateEntity(typeof(ServiceBuilding));
            Em.SetComponentData(school, new ServiceBuilding { Id = 1, Position = new float2(0f, 0f), Yaw = 0f, Open = true });

            var line = Bezier3.Line(new float3(-200, 0, 0), new float3(200, 0, 0));
            RoadPlan low = RoadNetworkEditor.Plan(Em, line, null, RoadVerticalMode.ConstantSlopeElevated, TerraformContext.Game,
                shape: new RoadShape(BridgeStyle.Auto, 8f, 8f));
            Assert.That(low.Issue, Is.EqualTo(RoadPlan.Problem.Bridge));
            Assert.That(low.BridgeIssue.Over, Is.EqualTo(ObstacleKind.Building));

            RoadPlan high = RoadNetworkEditor.Plan(Em, line, null, RoadVerticalMode.ConstantSlopeElevated, TerraformContext.Game,
                shape: new RoadShape(BridgeStyle.Auto, 25f, 25f));
            Assert.That(high.Valid, Is.True);
        }
    }
}
