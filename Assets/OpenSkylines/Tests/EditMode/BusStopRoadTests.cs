using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Bus stops on real roads over a river (issue #824): where stopping is
    /// permitted and pedestrians can reach the stop it is accepted, on the
    /// road's own level, water below or not; elsewhere the refusal names the rule.
    /// </summary>
    public class BusStopRoadTests
    {
        /// <summary>Land 5 m up, with a river bed 10 m down where |z| is under 100 m.</summary>
        sealed class River : IHeightSource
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
                    heights[(j << HeightTile.Shift) + i] = math.abs(p.y) < 100f ? -10f : 5f;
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
            m_World = new World("Bus Stop Road Test World");
            Entity clock = Em.CreateEntity(typeof(SimClock));
            Em.SetComponentData(clock, SimClock.Create(7, 0L));
            TransportRules.Current = null;
            BusStopRules.Current = null;
            MapSession.Open(new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new River()), "River");
        }

        [TearDown]
        public void TearDown()
        {
            MapSession.Close();
            m_World.Dispose();
        }

        /// <summary>A deck from the south bank over the river to the north bank, 12 m up over the water, along x = 0.</summary>
        void Deck(int id, string preset, float bankHeight = 5f, float x = 0f, float deckHeight = 12f, bool? stopping = null)
        {
            string ends = bankHeight.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string top = deckHeight.ToString(System.Globalization.CultureInfo.InvariantCulture);
            AssetDefinition asset = AssetDefinition.Parse(@"id = ""bridge""
name = ""A bridge""
type = ""landmark""
model = ""model.glb""
width_m = 30.0
depth_m = 600.0
height_m = 40.0

[deck-road]
network = ""road""
" + (stopping.HasValue ? "stopping = " + (stopping.Value ? "true" : "false") : "") + @"
preset = """ + preset + @"""
join = ""none""
line = [[0.0, " + ends + @", -250.0], [0.0, " + top + @", -110.0], [0.0, " + top + @", 0.0], [0.0, " + top + @", 110.0], [0.0, " + ends + @", 250.0]]
");
            Assert.That(RoadNetworkEditor.BuildLandmarkDecks(Em, id, asset, new float2(x, 0f), 0f, 0f), Is.GreaterThan(0), preset);
        }

        Entity Place(float3 at, out string reason) =>
            TransportEditor.Place(Em, TransportCatalog.Type("bus.stop"), at, 0f, 0, true, out reason, out _);

        float3 PositionOf(Entity stop) => Em.GetComponentData<TransportFacility>(stop).Position;

        [Test]
        public void ALandmarkCanForbidStoppingOnAnOtherwiseAccessibleStreet()
        {
            Deck(1, RoadPresets.LocalStreet, stopping: false);
            Assert.That(Place(new float3(5f, 12f, 20f), out string reason), Is.EqualTo(Entity.Null));
            Assert.That(reason, Is.EqualTo(BusStopRules.Message(StopRefusal.NoStopping)));
        }

        [Test]
        public void ATunnelWithWalkablePortalsTakesAStopBelowTheRiverBed()
        {
            Deck(1, RoadPresets.LocalStreet, deckHeight: -20f);
            Entity stop = Place(new float3(5f, -20f, 20f), out string reason);
            Assert.That(reason, Is.Null);
            float3 position = PositionOf(stop);
            Entity road = TransportEditor.FindStopRoad(Em, position, TransportEditor.StopSnapRadius, out float t);
            float roadHeight = Em.GetComponentData<RoadSegment>(road).Curve.Position(t).y;
            Assert.That(position.y, Is.LessThan(-10f), "beneath the river bed");
            Assert.That(position.y, Is.EqualTo(roadHeight).Within(0.1f), "at the height of the smoothed tunnel curve");
        }

        [Test]
        public void ATramPlatformOpensOntoDryGroundButNeedsAWalkwayOnADeck()
        {
            var track = RoadPresets.Get(RoadPresets.TramTrack);
            var curve = Bezier3.Line(new float3(0f, 5f, 300f), new float3(100f, 5f, 300f));
            Assert.That(RoadNetworkEditor.BuildRoad(Em, curve, track, TerraformContext.ScenarioEditor, out _), Is.GreaterThan(0));
            Entity stop = Place(new float3(45f, 5f, 303f), out string reason);
            Assert.That(reason, Is.Null);
            Assert.That(TransportEditor.BesideTramTrack(Em, stop), Is.True);

            Deck(1, RoadPresets.TramTrack);
            Assert.That(Place(new float3(5f, 12f, 20f), out reason), Is.EqualTo(Entity.Null));
            Assert.That(reason, Is.EqualTo(BusStopRules.Message(StopRefusal.NoPedestrians)));
        }

        [Test]
        public void AViaductOverWaterWithPavementsTakesAStopOnItsDeck()
        {
            Deck(1, RoadPresets.LocalStreet);
            Entity stop = Place(new float3(5f, 12f, 20f), out string reason);
            Assert.That(reason, Is.Null);
            Assert.That(PositionOf(stop).y, Is.EqualTo(12f).Within(0.1f), "on the deck, not on the river bed");
        }

        [Test]
        public void TheDeckWithoutPavementsFailsForPedestriansAlone()
        {
            Deck(1, RoadPresets.CountryLane);
            Assert.That(Place(new float3(5f, 12f, 20f), out string reason), Is.EqualTo(Entity.Null));
            Assert.That(reason, Is.EqualTo(BusStopRules.Message(StopRefusal.NoPedestrians)));
        }

        [Test]
        public void AMotorwayDeckLikeThePontesFailsBothRules()
        {
            Deck(1, RoadPresets.Motorway);
            Assert.That(Place(new float3(16f, 12f, 20f), out string reason), Is.EqualTo(Entity.Null));
            Assert.That(reason, Is.EqualTo(BusStopRules.Message(StopRefusal.NoStopping | StopRefusal.NoPedestrians)));
        }

        [Test]
        public void APavementThatNeverReachesTheGroundIsNoWayToTheStop()
        {
            Deck(1, RoadPresets.LocalStreet, bankHeight: 14f);
            Assert.That(Place(new float3(5f, 12f, 20f), out string reason), Is.EqualTo(Entity.Null));
            Assert.That(reason, Is.EqualTo(BusStopRules.Message(StopRefusal.NoPedestrians)));
        }

        [Test]
        public void TheRoadUnderTheCursorByHeightIsTheOneTheStopStandsOn()
        {
            // High enough that the slope over the street is a viaduct: under 6 m of fill the
            // ground is raised into an embankment, and the street would meet the road on it.
            Deck(1, RoadPresets.LocalStreet, deckHeight: 16f);
            // A street on the south bank passing under the deck's slope.
            Assert.That(RoadNetworkEditor.BuildRoad(Em, Bezier3.Line(new float3(-150f, 5f, -150f), new float3(150f, 5f, -150f))), Is.GreaterThan(0));
            Entity below = Place(new float3(2f, 5f, -147f), out string reason);
            Assert.That(reason, Is.Null);
            Assert.That(PositionOf(below).y, Is.EqualTo(5f).Within(0.3f));
            float3 deckAt = new float3(5f, 13f, -150f);
            Entity above = Place(deckAt, out reason);
            Assert.That(reason, Is.Null, "a stop on the deck over a stop below is not in its way");
            Assert.That(PositionOf(above).y, Is.GreaterThan(11f), "on the deck");
        }

        [Test]
        public void AStopLeftUnderADeckByAnOlderGameMovesUpWhenBothRulesPass()
        {
            Deck(1, RoadPresets.LocalStreet);
            Deck(2, RoadPresets.CountryLane, x: 300f);
            Entity good = Place(new float3(5f, 12f, 20f), out _);
            Assert.That(good, Is.Not.EqualTo(Entity.Null));
            TransportFacility f = Em.GetComponentData<TransportFacility>(good);
            float3 sunk = f.Position;
            sunk.y = -10f;
            f.Position = sunk;
            Em.SetComponentData(good, f);
            var refused = new List<string>();
            Assert.That(TransportEditor.MoveStopsToTheirDecks(Em, refused), Is.EqualTo(1));
            Assert.That(refused, Is.Empty);
            Assert.That(PositionOf(good).y, Is.EqualTo(12f).Within(0.1f));
            Assert.That(TransportEditor.MoveStopsToTheirDecks(Em, refused), Is.EqualTo(0), "nothing left to move");
        }
    }
}
