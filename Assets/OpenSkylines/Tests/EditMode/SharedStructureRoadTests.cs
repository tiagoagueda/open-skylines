using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Roads;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Decks added to built bridges (issue #34): a railway beside a road
    /// viaduct and slung under it, each with ends of its own, the strictest
    /// grade, and decks handed on when the structure's segment is split.
    /// </summary>
    public class SharedStructureRoadTests
    {
        /// <summary>Ground at 60 m with a valley 40 m deep centred on the origin.</summary>
        sealed class Valley : IHeightSource
        {
            public void FillTile(in MapDefinition map, TileKey key, float[] heights)
            {
                int step = 1 << key.Level;
                for (int j = 0; j < HeightTile.Size; j++)
                for (int i = 0; i < HeightTile.Size; i++)
                {
                    int gi = math.min(((key.X << HeightTile.Shift) + i) * step, map.SamplesX - 1);
                    int gj = math.min(((key.Z << HeightTile.Shift) + j) * step, map.SamplesZ - 1);
                    float2 p = map.Min + new float2(gi, gj) * map.CellSize;
                    heights[(j << HeightTile.Shift) + i] = 60f - 40f * math.exp(-math.lengthsq(p) / (120f * 120f));
                }
            }

            public void Dispose()
            {
            }
        }

        World m_World;
        EntityManager Em => m_World.EntityManager;

        [SetUp]
        public void SetUp()
        {
            m_World = new World("Shared Structure Test World");
            MapSession.Open(new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new Valley()), "Valley");
        }

        [TearDown]
        public void TearDown()
        {
            MapSession.Close();
            RoadEngineering.Reset();
            BridgeRules.Current = null;
            m_World.Dispose();
        }

        static CrossSection Railway() =>
            RoadPresets.Get(RailPresets.DefaultId(RailKind.Commuter, 2, Electrification.Overhead, RailRules.Current));

        Entity Viaduct(RoadShape shape = default)
        {
            Assert.That(RoadNetworkEditor.BuildRoad(Em, Bezier3.Line(new float3(-400, 0, 0), new float3(400, 0, 0)), null,
                RoadVerticalMode.ConstantSlopeElevated, TerraformContext.ScenarioEditor, out _, out _, shape: shape), Is.EqualTo(1));
            using EntityQuery q = Em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            return entities[0];
        }

        [Test]
        public void ARailwayBesideARoadBridgeIsARailwayOfItsOwnOnTheSameStructure()
        {
            Entity road = Viaduct();
            CrossSection rail = Railway();
            RoadNetworkEditor.ShareOutcome outcome = RoadNetworkEditor.AddToStructure(Em, road, rail, StructureLevel.Beside, false, TerraformContext.ScenarioEditor);
            Assert.That(outcome.Problem, Is.EqualTo(ShareProblem.None));
            Entity deck = outcome.Deck;
            Assert.That(SegmentCrossSection.Read(Em, deck).Network, Is.EqualTo(TrackNetwork.Rail));
            Assert.That(Em.GetComponentData<SharedStructure>(deck).Host, Is.EqualTo(road));
            Assert.That(Em.GetBuffer<RoadBridgeSpan>(deck).Length, Is.GreaterThan(0));

            // Beside the road, half of each and the barrier off its centre line, its ends its own.
            RoadSegment d = Em.GetComponentData<RoadSegment>(deck);
            float off = SharedStructures.SideOffset(SegmentCrossSection.Read(Em, road).TotalWidth, rail.TotalWidth);
            Assert.That(math.abs(d.Curve.Position(0.5f).z), Is.EqualTo(off).Within(0.1f));
            Assert.That(Em.GetBuffer<NodeSegment>(d.Start).Length, Is.EqualTo(1));
            Assert.That(Em.GetBuffer<NodeSegment>(d.End).Length, Is.EqualTo(1));

            // The same side again is taken; the other side is free.
            Assert.That(RoadNetworkEditor.AddToStructure(Em, road, rail, StructureLevel.Beside, false, TerraformContext.ScenarioEditor).Problem,
                Is.EqualTo(ShareProblem.Taken));
            Assert.That(RoadNetworkEditor.AddToStructure(Em, road, rail, StructureLevel.Beside, true, TerraformContext.ScenarioEditor).Problem,
                Is.EqualTo(ShareProblem.None));
        }

        [Test]
        public void ARailwayUnderTheRoadDeckRunsWhereItClearsTheValley()
        {
            Entity road = Viaduct();
            CrossSection rail = Railway();
            RoadNetworkEditor.ShareOutcome outcome = RoadNetworkEditor.AddToStructure(Em, road, rail, StructureLevel.Below, false, TerraformContext.ScenarioEditor);
            Assert.That(outcome.Problem, Is.EqualTo(ShareProblem.None));
            Assert.That(outcome.Rise, Is.LessThan(-RoadNetworkEditor.DeckUseOf(rail).Clearance));

            RoadSegment upper = Em.GetComponentData<RoadSegment>(road), lower = Em.GetComponentData<RoadSegment>(outcome.Deck);
            Assert.That(lower.Curve.Position(0.5f).y, Is.EqualTo(upper.Curve.Position(0.5f).y + outcome.Rise).Within(0.2f));
            // Shorter than the bridge: near the banks the valley floor rises too close under it.
            Assert.That(lower.Length, Is.LessThan(upper.Length));
        }

        [Test]
        public void ARailwayDoesNotGoOnABridgeTooSteepForIt()
        {
            Entity road = Viaduct(new RoadShape(BridgeStyle.Auto, 0f, 40f));
            CrossSection rail = RoadPresets.Get(RailPresets.DefaultId(RailKind.Heavy, 2, Electrification.Overhead, RailRules.Current));
            float grade = RoadGrading.SteepestGrade(RoadGrading.CurveProfile(Em.GetComponentData<RoadSegment>(road).Curve));
            Assume.That(grade, Is.GreaterThan(RoadNetworkEditor.DeckUseOf(rail).MaxGrade));
            Assert.That(RoadNetworkEditor.AddToStructure(Em, road, rail, StructureLevel.Beside, false, TerraformContext.ScenarioEditor).Problem,
                Is.EqualTo(ShareProblem.TooSteep));
        }

        [Test]
        public void SplittingTheStructureHandsItsDecksOn()
        {
            Entity road = Viaduct();
            RoadNetworkEditor.ShareOutcome outcome = RoadNetworkEditor.AddToStructure(Em, road, Railway(), StructureLevel.Beside, false, TerraformContext.ScenarioEditor);
            Assume.That(outcome.Built);
            Assert.That(RoadNetworkEditor.NodeAt(Em, new float3(-300f, 0f, 0f), 2f), Is.Not.EqualTo(Entity.Null));
            Entity host = Em.GetComponentData<SharedStructure>(outcome.Deck).Host;
            Assert.That(Em.Exists(host), Is.True);
            Assert.That(RoadNetworkEditor.IsCarriedDeck(Em, outcome.Deck, out _), Is.True);
        }
    }
}
