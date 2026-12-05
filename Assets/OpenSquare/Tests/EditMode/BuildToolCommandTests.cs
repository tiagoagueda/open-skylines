using System.Linq;
using NUnit.Framework;
using OpenSquare.Commands;
using OpenSquare.Core;
using OpenSquare.Core.Assets;
using OpenSquare.Core.Networks;
using OpenSquare.Core.Notifications;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Utilities;
using OpenSquare.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Tests
{
    /// <summary>The priced street grid (issue #686), clearing an area (issue #689) and refusal reasons (issue #632), on a world.</summary>
    public class BuildToolCommandTests
    {
        static World NewWorld(string name)
        {
            var world = new World(name);
            Entity clock = world.EntityManager.CreateEntity(typeof(SimClock));
            world.EntityManager.SetComponentData(clock, SimClock.Create(1, Core.Calendar.GameCalendar.DefaultStartMs));
            return world;
        }

        static int Segments(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(RoadSegment));
            return q.CalculateEntityCount();
        }

        [Test]
        public void APlayersGridIsBuiltOfItsRoadAndPaidFor()
        {
            using World world = NewWorld("street grid");
            EntityManager em = world.EntityManager;
            double roads = GameSession.RoadSpent, state = GameSession.StateRoadSpent, ground = GameSession.TerraformSpent;
            try
            {
                var command = new BuildRoadGridCommand(new StreetGrid(0f, 0f, 0f, 2, 1, 100f), RoadPresets.Get(RoadPresets.LocalStreet), null,
                    TerraformContext.Game);
                command.Apply(em, 0);

                // Two blocks by one: 2 x 2 pieces along, 3 across.
                Assert.That(command.SegmentsCreated, Is.GreaterThan(0));
                Assert.That(Segments(em), Is.EqualTo(7));
                Assert.That(command.StreetsRefused, Is.EqualTo(0));
                Assert.That(command.Reason, Is.Null);
                Assert.That(command.CostCents, Is.GreaterThan(0));
            }
            finally
            {
                GameSession.RoadSpent = roads;
                GameSession.StateRoadSpent = state;
                GameSession.TerraformSpent = ground;
            }
        }

        [Test]
        public void TheTestCityIsStillFreeAndAGridOfNoRowsIsOutOfBounds()
        {
            using World world = NewWorld("test grid");
            var command = new BuildRoadGridCommand(float3.zero, 2, 100f);
            command.Apply(world.EntityManager, 0);
            Assert.That(Segments(world.EntityManager), Is.EqualTo(12));
            Assert.That(command.CostCents, Is.EqualTo(0));
            Assert.That(command.Validate(), Is.Null);
            Assert.That(new BuildRoadGridCommand(new StreetGrid(0f, 0f, 0f, 2, 0, 100f), null).Validate(), Is.Not.Null);
        }

        [Test]
        public void ClearingAnAreaTakesOnlyWhatIsWhollyInsideByTheFilter()
        {
            using World world = NewWorld("area bulldoze");
            EntityManager em = world.EntityManager;
            new BuildRoadGridCommand(float3.zero, 1, 100f).Apply(em, 0);
            new BuildRoadGridCommand(new float3(500f, 0f, 0f), 1, 100f).Apply(em, 0);

            AreaBulldoze.Found found = AreaBulldoze.Find(em, AreaSelection.Drag(-60f, -60f, 60f, 60f));
            Assert.That(found.Count(DemolitionFilter.Roads), Is.EqualTo(4));
            Assert.That(found.Select(DemolitionFilter.Buildings | DemolitionFilter.Trees, out _), Is.Empty);

            foreach (AreaBulldoze.Item item in found.Select(DemolitionFilter.Roads, out int leftOut))
            {
                item.Command.Apply(em, 0);
                Assert.That(((BulldozeRoadCommand)item.Command).Removed, Is.True);
            }

            Assert.That(Segments(em), Is.EqualTo(4), "the other grid stays");
        }

        [Test]
        public void ASpeedZoneSignsTheCitysStreetsUnderTheBrushAndNoOthers()
        {
            using World world = NewWorld("speed zone");
            EntityManager em = world.EntityManager;
            new BuildRoadGridCommand(float3.zero, 1, 100f).Apply(em, 0);
            new BuildRoadGridCommand(new float3(500f, 0f, 0f), 1, 100f).Apply(em, 0);
            new BuildRoadCommand(Bezier3.Line(new float3(-60f, 0f, 0f), new float3(40f, 0f, 0f)), TerraformContext.ScenarioEditor,
                RoadPresets.Get(RoadPresets.Motorway)).Apply(em, 0);

            float zone = 30f / 3.6f;
            var paint = new SetSpeedZoneCommand(float2.zero, 80f, zone);
            Assert.That(paint.Validate(), Is.Null);
            paint.Apply(em, 0);
            Assert.That(paint.RoadsChanged, Is.GreaterThan(0));

            using (EntityQuery q = em.CreateEntityQuery(typeof(RoadSegment)))
            using (var segments = q.ToEntityArray(Unity.Collections.Allocator.Temp))
            {
                foreach (Entity segment in segments)
                {
                    CrossSection section = SegmentCrossSection.Read(em, segment);
                    float2 middle = em.GetComponentData<RoadSegment>(segment).Curve.Position(0.5f).xz;
                    if (section.Class == RoadClass.Motorway)
                    {
                        Assert.That(section.SpeedLimit, Is.GreaterThan(zone + 1f), "a motorway keeps its limit");
                    }
                    else if (middle.x > 300f)
                    {
                        Assert.That(section.SpeedLimit, Is.GreaterThan(zone + 1f), "a street outside the brush keeps its limit");
                    }
                }
            }

            var again = new SetSpeedZoneCommand(float2.zero, 80f, zone);
            again.Apply(em, 0);
            Assert.That(again.RoadsChanged, Is.EqualTo(0), "already signed");

            var usual = new SetSpeedZoneCommand(float2.zero, 80f, 0f);
            Assert.That(usual.Validate(), Is.Null);
            usual.Apply(em, 0);
            Assert.That(usual.RoadsChanged, Is.EqualTo(paint.RoadsChanged), "each back to its preset's own");
        }

        // A landmark's deck, as in LandmarkDeckRoadTests: a motorway 30 m up from z = -300 to 300.
        const string DeckAsset = @"id = ""bridge""
name = ""A bridge""
type = ""landmark""
model = ""model.glb""
width_m = 30.0
depth_m = 600.0
height_m = 40.0

[structure]
road_speed_kmh = 70
road_advisory_speed_kmh = 40
rail_speed_kmh = 60

[deck-road]
network = ""road""
preset = ""core.motorway""
lanes = [3, 3]
line = [[0.0, 30.0, -300.0], [0.0, 33.0, 0.0], [0.0, 30.0, 300.0]]
";

        [Test]
        public void AreaBulldozeLeavesALandmarksDeckAlone()
        {
            using World world = NewWorld("area deck");
            EntityManager em = world.EntityManager;
            RoadNetworkEditor.BuildLandmarkDecks(em, 3, AssetDefinition.Parse(DeckAsset), float2.zero, 0f, 0f);
            int before = Segments(em);
            Assert.That(before, Is.GreaterThan(0));

            AreaBulldoze.Found found = AreaBulldoze.Find(em, AreaSelection.Drag(-400f, -400f, 400f, 400f));
            Assert.That(found.Count(DemolitionFilter.Roads), Is.EqualTo(0), "the deck goes only with the landmark");
            Assert.That(found.Items, Is.Empty);
            Assert.That(Segments(em), Is.EqualTo(before));
        }

        [Test]
        public void AreaBulldozeTakesOverheadLinesAndUtilityFacilitiesAsItsUtilitiesFilter()
        {
            using World world = NewWorld("area utilities");
            EntityManager em = world.EntityManager;
            new PlaceUtilityFacilityCommand("power.grid_mv", new float3(10f, 0f, 10f), 0f, editor: true).Apply(em, 0);
            new BuildUtilityLineCommand("power.mv_overhead", new float3(0f, 0f, 30f), new float3(40f, 0f, 30f), editor: true).Apply(em, 0);

            AreaBulldoze.Found found = AreaBulldoze.Find(em, AreaSelection.Drag(-60f, -60f, 60f, 60f));
            Assert.That(found.Count(DemolitionFilter.Utilities), Is.EqualTo(2), "the facility and the overhead line");
            Assert.That(found.Count(DemolitionFilter.Underground), Is.EqualTo(0), "nothing buried");
            Assert.That(DemolitionFilter.All & DemolitionFilter.Utilities, Is.EqualTo(DemolitionFilter.Utilities));

            foreach (AreaBulldoze.Item item in found.Select(DemolitionFilter.Utilities, out int leftOut))
            {
                item.Command.Apply(em, 0);
            }

            using (EntityQuery facilities = em.CreateEntityQuery(typeof(UtilityFacility)))
            using (EntityQuery lines = em.CreateEntityQuery(typeof(UtilityLine)))
            {
                Assert.That(facilities.CalculateEntityCount(), Is.EqualTo(0));
                Assert.That(lines.CalculateEntityCount(), Is.EqualTo(0));
            }
        }

        [Test]
        public void AreaBulldozeRefusesARoadWithTheStatesCableUnlessActingAsTheState()
        {
            UtilityRules.Current = UtilityRules.FromOwners((network, part) => part == "medium" ? UtilityOwner.State : UtilityOwner.Municipal);
            try
            {
                using World world = NewWorld("area state cable");
                EntityManager em = world.EntityManager;
                new BuildRoadGridCommand(float3.zero, 1, 100f).Apply(em, 0);
                float3 street = new float3(50f, 0f, 0f);
                new LayRoadUtilityCommand(street, UtilityKind.Power, 150) { AsState = true }.Apply(em, 0);

                Assert.That(AreaBulldoze.StateRefusal(em, new BulldozeRoadCommand(street)), Is.Not.Null, "a normal game cannot take it");
                Assert.That(AreaBulldoze.StateRefusal(em, new BulldozeRoadCommand(street) { AsState = true }), Is.Null, "the state can");
                Assert.That(AreaBulldoze.StateRefusal(em, new BulldozeRoadCommand(new float3(0f, 0f, 50f))), Is.Null, "a street without the cable");

                // No government runs here, so the player acts as the state and the area's commands say so;
                // the same streets taken by a normal game's player are checked.
                AreaBulldoze.Found found = AreaBulldoze.Find(em, AreaSelection.Drag(-60f, -60f, 60f, 60f));
                int refused = 0;
                foreach (AreaBulldoze.Item item in found.Items)
                {
                    if (item.Command is not BulldozeRoadCommand road) continue;
                    Assert.That(AreaBulldoze.StateRefusal(em, road), Is.Null, "acting as the state");
                    if (AreaBulldoze.StateRefusal(em, new BulldozeRoadCommand(road.Point, road.Radius)) != null) refused++;
                }

                Assert.That(refused, Is.GreaterThanOrEqualTo(1), "the state's street is named to be left out");
            }
            finally
            {
                UtilityRules.Current = null;
            }
        }

        [Test]
        public void ACommandThatDoesNothingSaysWhy()
        {
            using World world = NewWorld("refusals");
            var bulldoze = new BulldozeRoadCommand(new float3(9000f, 0f, 9000f));
            bulldoze.Apply(world.EntityManager, 0);
            Assert.That(CommandRefusalText.Of(bulldoze), Is.EqualTo("There is no road there."));
        }

        [Test]
        public void ARebuildOffARoadAndARemovalThatFindsNothingSayWhy()
        {
            using World world = NewWorld("refusals-2");
            EntityManager em = world.EntityManager;
            var section = new SetCrossSectionCommand(new float3(9000f, 0f, 9000f), RoadPresets.Get(RoadPresets.LocalStreet));
            section.Apply(em, 0);
            Assert.That(section.Applied, Is.False);
            Assert.That(CommandRefusalText.Of(section), Is.EqualTo("There is no road there."));

            var mall = new RemoveUndergroundMallCommand(new float3(9000f, 0f, 9000f));
            mall.Apply(em, 0);
            Assert.That(mall.Removed, Is.Null);
            Assert.That(CommandRefusalText.Of(mall), Is.EqualTo("There is no underground mall there."));

            var utility = new RemoveUtilityCommand(new float3(9000f, 0f, 9000f));
            utility.Apply(em, 0);
            Assert.That(utility.Removed, Is.Null);
            Assert.That(CommandRefusalText.Of(utility), Is.EqualTo("There is no utility line or facility there."));
        }

        [Test]
        public void TheRefusalOfThePlayersOwnCommandReachesThePointer()
        {
            var told = new System.Collections.Generic.List<string>();
            System.Action<string> hear = told.Add;
            SentCommands.RefusalRaised += hear;
            try
            {
                SentCommands.Tell("There is no road there.");
                SentCommands.Tell(null);
                using (CommandQueue.Isolate())
                {
                    SentCommands.Tell("A replay says nothing.");
                }

                Assert.That(told.Single(), Is.Not.Empty);
            }
            finally
            {
                SentCommands.RefusalRaised -= hear;
            }
        }
    }
}
