using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Routing;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>The two rules of a bus stop (issue #824): stopping permitted on the road, and pedestrians able to reach it.</summary>
    public class BusStopRulesTests
    {
        [TearDown]
        public void TearDown() => BusStopRules.Current = null;

        [Test]
        public void BuiltInRulesForbidStoppingOnMotorwaysAndWhereNoBusRuns()
        {
            Assert.That(BusStopRules.StoppingAllowed(true, RoadClass.Local, BusStoppingRule.ByClass), Is.True);
            Assert.That(BusStopRules.StoppingAllowed(true, RoadClass.Trunk, BusStoppingRule.ByClass), Is.True);
            Assert.That(BusStopRules.StoppingAllowed(true, RoadClass.Motorway, BusStoppingRule.ByClass), Is.False, "motorways and their slip roads");
            Assert.That(BusStopRules.StoppingAllowed(false, RoadClass.Footway, BusStoppingRule.Allowed), Is.False, "no bus runs there");
        }

        [Test]
        public void ARulesetChangesTheClassAndAPresetHasTheLastWord()
        {
            BusStopRules.Current = BusStopRules.From(c => c == RoadClass.Trunk ? false : c == RoadClass.Motorway ? true : (bool?)null);
            Assert.That(BusStopRules.StoppingAllowed(true, RoadClass.Trunk, BusStoppingRule.ByClass), Is.False);
            Assert.That(BusStopRules.StoppingAllowed(true, RoadClass.Motorway, BusStoppingRule.ByClass), Is.True);
            Assert.That(BusStopRules.StoppingAllowed(true, RoadClass.Local, BusStoppingRule.ByClass), Is.True, "kinds not named keep the default");
            Assert.That(BusStopRules.StoppingAllowed(true, RoadClass.Local, BusStoppingRule.Forbidden), Is.False);
            Assert.That(BusStopRules.StoppingAllowed(true, RoadClass.Trunk, BusStoppingRule.Allowed), Is.True);
        }

        [Test]
        public void APresetFileSaysWhetherBusesStopAndWritesItBack()
        {
            var roads = new List<RoadPresetData>();
            var errors = new List<string>();
            RoadPresetFile.Parse("test", "[\"a.clearway\"]\nclass = \"arterial\"\nspeed = 70\nlanes = [\"driving forward 3.5\", \"sidewalk both 2\"]\nbus_stops = false\n",
                roads, new List<OpenSkylines.Core.Rail.RailCrossSection>(), errors);
            Assert.That(errors, Is.Empty);
            Assert.That(roads[0].BusStops, Is.EqualTo(BusStoppingRule.Forbidden));
            string written = RoadPresetFile.Write(roads);
            Assert.That(written, Does.Contain("bus_stops = false"));
            roads.Clear();
            RoadPresetFile.Parse("test", written.Replace("bus_stops = false", "bus_stops = \"no\""), roads, new List<OpenSkylines.Core.Rail.RailCrossSection>(), errors);
            Assert.That(errors, Is.Not.Empty, "it takes true or false");
        }

        [Test]
        public void TheRefusalNamesTheRuleOrRulesFailed()
        {
            Assert.That(BusStopRules.Message(StopRefusal.None), Is.Null);
            Assert.That(BusStopRules.Message(StopRefusal.NoStopping), Does.Contain("Stopping is not allowed"));
            Assert.That(BusStopRules.Message(StopRefusal.NoPedestrians), Does.Contain("pedestrians"));
            string both = BusStopRules.Message(StopRefusal.NoStopping | StopRefusal.NoPedestrians);
            Assert.That(both, Does.Contain("Stopping is not allowed"));
            Assert.That(both, Does.Contain("pedestrians"));
        }

        [Test]
        public void TheRoadUnderTheCursorIsPickedByPlaceAndHeight()
        {
            // A cursor on a deck 12 m up, over a street: the deck. On the ground under it: the street.
            Assert.That(BusStopRules.PickScore(2f, 6f, 0f), Is.LessThan(BusStopRules.PickScore(2f, 6f, 12f)));
            // Under a viaduct, a ground road 20 m aside beats the deck 12 m overhead.
            Assert.That(BusStopRules.PickScore(20f, 6f, 0f), Is.LessThan(BusStopRules.PickScore(0f, 6f, -12f)));
            // On the level, the road whose edge is nearer.
            Assert.That(BusStopRules.PickScore(9f, 8f, 0f), Is.LessThan(BusStopRules.PickScore(8f, 4f, 0f)));
        }

        [Test]
        public void ARoadIsOffTheGroundOnADeckInATunnelOrOverWater()
        {
            Assert.That(BusStopRules.OffGround(10f, 10.5f, false), Is.False, "graded");
            Assert.That(BusStopRules.OffGround(22f, 10f, false), Is.True, "a viaduct");
            Assert.That(BusStopRules.OffGround(0f, 10f, false), Is.True, "a tunnel");
            Assert.That(BusStopRules.OffGround(1f, -8f, true), Is.True, "a low bridge over water");
        }

        [Test]
        public void AWalkwayReachesTheGroundThroughWhatItJoins()
        {
            // 0 - 1 - 2 on a deck, 2 comes down to land; 5 - 6 a deck joined to nothing.
            var joined = new Dictionary<int, int[]> { [0] = new[] { 1 }, [1] = new[] { 0, 2 }, [2] = new[] { 1 }, [5] = new[] { 6 }, [6] = new[] { 5 } };
            Assert.That(BusStopRules.ReachesGround(0, s => s == 2, s => joined[s]), Is.True);
            Assert.That(BusStopRules.ReachesGround(5, s => s == 2, s => joined[s]), Is.False);
        }

        [Test]
        public void PeopleWalkToAStopOnADeckFromWalkwaysAtItsLevelNotThroughTheAir()
        {
            // A street node right under the stop, and one 60 m along the deck's pavement.
            var walk = new TravelGraph();
            int under = walk.AddNode(0f, 0f, true, 0f);
            int along = walk.AddNode(60f, 0f, true, 20f);
            var lines = new TransitGraph();
            lines.AddStop(1, 0f, 5f, 20f);
            RouteGraph routes = RouteGraphBuilder.Build(walk, null, null, lines);
            var linked = new List<int>();
            for (int n = 0; n < routes.NodeCount; n++)
            {
                if (routes.Layer(n) != RouteLayer.Walk) continue;
                routes.EdgesFrom(n, out int start, out int end);
                for (int e = start; e < end; e++)
                {
                    if (routes.Layer(routes.Edge(e).To) == RouteLayer.Stop) linked.Add(n);
                }
            }

            Assert.That(linked.Count, Is.EqualTo(1));
            Assert.That(routes.X(linked[0]), Is.EqualTo(60f), "the pavement on the deck, not the street 20 m below");

            // Accessibility's graph the same; a stop on the ground takes the nearest corners whatever their height.
            TravelGraph access = TransitAccess.Build(walk, lines);
            access.EdgesFrom(under, out int from, out int to);
            Assert.That(to - from, Is.EqualTo(0));
            access.EdgesFrom(along, out from, out to);
            Assert.That(to - from, Is.EqualTo(1));
            var ground = new TransitGraph();
            ground.AddStop(1, 0f, 5f);
            access = TransitAccess.Build(walk, ground);
            access.EdgesFrom(under, out from, out to);
            Assert.That(to - from, Is.EqualTo(1));
        }
    }
}
