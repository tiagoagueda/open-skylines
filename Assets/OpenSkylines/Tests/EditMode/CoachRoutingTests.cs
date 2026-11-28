using System.Linq;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using Lanes = OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Tests
{
    /// <summary>Coaches (issue #431): they keep to motorways and main roads, and call only at coach stops.</summary>
    public class CoachRoutingTests
    {
        [SetUp]
        [TearDown]
        public void Reset() => TransportRules.Current = null;

        /// <summary>
        /// From the west to C: straight along a local street (400 m at 14 m/s, about 29 s), or round
        /// by D on a motorway (about 700 m at 20 m/s, about 35 s, and two left turns of 3 s each).
        /// At 16 m/s, as the test first had it, the motorway's turns tipped even a coach's weighted
        /// costs (the street at 1.8 times) the street's way by a second.
        /// </summary>
        static (TrafficNetwork network, int approach, int street, int detour, int beyond) Town()
        {
            var b = new TrafficNetworkBuilder();
            int w = b.AddIntersection(new float3(-200, 0, 0));
            int a = b.AddIntersection(new float3(0, 0, 0));
            int c = b.AddIntersection(new float3(400, 0, 0));
            int d = b.AddIntersection(new float3(200, 0, 300));
            int e = b.AddIntersection(new float3(600, 0, 0));
            int approach = b.AddLane(LaneKind.Driving, w, a, new Polyline(new float3(-200, 0, 0), new float3(-5, 0, 0)), 14f, 1);
            int street = b.AddLane(LaneKind.Driving, a, c, new Polyline(new float3(5, 0, 0), new float3(395, 0, 0)), 14f, 2);
            int detour = b.AddLane(LaneKind.Driving, a, d, new Polyline(new float3(5, 0, 5), new float3(197, 0, 297)), 20f, 3);
            int back = b.AddLane(LaneKind.Driving, d, c, new Polyline(new float3(203, 0, 297), new float3(395, 0, 5)), 20f, 4);
            int beyond = b.AddLane(LaneKind.Driving, c, e, new Polyline(new float3(405, 0, 0), new float3(600, 0, 0)), 14f, 5);
            b.AddTurn(approach, street);
            b.AddTurn(approach, detour);
            b.AddTurn(detour, back);
            b.AddTurn(street, beyond);
            b.AddTurn(back, beyond);
            foreach (int lane in new[] { approach, detour, back, beyond }) b.SetRoadClass(lane, RoadClass.Motorway);
            b.SetRoadClass(street, RoadClass.Local);
            return (b.Build(), approach, street, detour, beyond);
        }

        static bool Uses(Route route, int lane) => route.Steps.Any(s => s.Traversable == lane);

        [Test]
        public void CoachesKeepToTheMotorwayWhereCarsCutThroughTheStreet()
        {
            (TrafficNetwork network, int approach, int street, int detour, int beyond) = Town();
            Assert.That(network.Lanes[street].RoadClass, Is.EqualTo(RoadClass.Local));
            Assert.That(network.Lanes[detour].RoadClass, Is.EqualTo(RoadClass.Motorway));
            var finder = new Pathfinder(network);

            Route car = finder.Find(TravelMode.Bus, 30f, approach, 10f, beyond, 100f);
            Assert.That(Uses(car, street), Is.True, "a bus or car takes the quickest way");

            Route coach = finder.Find(TravelMode.Bus, 30f, approach, 10f, beyond, 100f, null, null, VehicleClasses.None, CoachLinks.RoadClassCost());
            Assert.That(coach, Is.Not.Null);
            Assert.That(Uses(coach, street), Is.False, "a coach keeps to the motorway");
            Assert.That(Uses(coach, detour), Is.True);
            Assert.That(coach.Seconds, Is.EqualTo(finder.SecondsAhead(TravelMode.Bus, 30f, coach, 0, coach.StartOffset)).Within(1e-3f),
                "its seconds are the real ones, not the weighted cost");
            Assert.That(coach.Seconds, Is.GreaterThan(car.Seconds));

            // The search after it is not weighted.
            Route again = finder.Find(TravelMode.Bus, 30f, approach, 10f, beyond, 100f);
            Assert.That(Uses(again, street), Is.True);
            Assert.That(again.Seconds, Is.EqualTo(car.Seconds));
        }

        [Test]
        public void TheFactorsPreferMotorwaysThenTrunkThenMainRoads()
        {
            Assert.That(CoachLinks.RoadClassFactor(RoadClass.Motorway), Is.EqualTo(1f));
            Assert.That(CoachLinks.RoadClassFactor(RoadClass.Trunk), Is.GreaterThan(1f));
            Assert.That(CoachLinks.RoadClassFactor(RoadClass.Arterial), Is.GreaterThan(CoachLinks.RoadClassFactor(RoadClass.Trunk)));
            Assert.That(CoachLinks.RoadClassFactor(RoadClass.Collector), Is.GreaterThan(CoachLinks.RoadClassFactor(RoadClass.Arterial)));
            Assert.That(CoachLinks.RoadClassFactor(RoadClass.Local), Is.GreaterThan(CoachLinks.RoadClassFactor(RoadClass.Collector)));
            float[] cost = CoachLinks.RoadClassCost();
            Assert.That(cost.Length, Is.EqualTo((int)RoadClass.Trunk + 1));
            Assert.That(cost.All(f => f >= 1f), Is.True, "never below 1: the search stays exact");
        }

        // ---------------------------------------------------------------- the line tool

        static Entity Place(TrafficTestWorld w, string type, float3 at, float yaw = 0f)
        {
            var c = new PlaceTransportFacilityCommand(type, at, yaw, 0, editor: false);
            w.Apply(c);
            Assert.That(c.Placed, Is.Not.EqualTo(Entity.Null), type + ": " + c.Reason);
            return c.Placed;
        }

        static float3 At(TrafficTestWorld w, Entity e) => w.Em.GetComponentData<TransportFacility>(e).Position;

        const string CoachRule = "Coaches call only at coach terminals, bus interchanges and stops in a hub with a railway station.";

        /// <summary>A coach line refuses an ordinary bus stop, making it or adding stops, and takes an interchange and a stop in a coach hub (#431).</summary>
        [Test]
        public void ACoachLineRefusesAPlainStopAndTakesAHubStop()
        {
            using var w = new TrafficTestWorld("Coaches");
            TransitHubSystem hubs = w.World.CreateSystemManaged<TransitHubSystem>();
            w.Apply(new BuildRoadCommand(Bezier3.Line(new float3(-400, 0, 0), new float3(400, 0, 0)),
                Lanes.RoadPresets.Get(Lanes.RoadPresets.LocalStreetParking)));
            Entity terminal = Place(w, "coach.terminal", new float3(-250, 0, 15));
            Entity plain = Place(w, "bus.stop", new float3(-120, 0, 15));
            Entity interchange = Place(w, "bus.interchange", new float3(60, 0, -15));
            Entity hubStop = Place(w, "bus.stop", new float3(250, 0, 15));
            w.Step();

            // The stop at the far end joins a hub with the coach terminal: a coach hub.
            TransitHub hub = hubs.Hubs.Create("Coach station", new[]
            {
                TransitHubSystem.MemberOf(w.Em, terminal).Value,
                TransitHubSystem.MemberOf(w.Em, hubStop).Value,
            }, out string why);
            Assert.That(hub, Is.Not.Null, why);
            Assert.That(CoachLinks.HubServesCoaches(hub), Is.True);

            float3 depot = At(w, terminal);
            Entity refused = TransportEditor.AddLine(w.Em, depot, new[] { At(w, plain), At(w, interchange) }, 1, 15f, false, out string reason, TransitMode.Coach);
            Assert.That(refused, Is.EqualTo(Entity.Null));
            Assert.That(reason, Is.EqualTo(CoachRule), "an ordinary bus stop");

            Entity line = TransportEditor.AddLine(w.Em, depot, new[] { At(w, interchange), At(w, hubStop) }, 1, 15f, false, out reason, TransitMode.Coach);
            Assert.That(line, Is.Not.EqualTo(Entity.Null), reason);
            int number = w.Em.GetComponentData<BusLine>(line).Number;

            Assert.That(TransportEditor.SetLineStops(w.Em, number, new[] { At(w, interchange), At(w, plain), At(w, hubStop) }, 15f), Is.EqualTo(CoachRule),
                "adding an ordinary stop is refused");
            Assert.That(TransportEditor.SetLineStops(w.Em, number, new[] { At(w, hubStop), At(w, interchange) }, 15f), Is.Null, "coach stops in another order");

            // The editor (real lines imported) may still call anywhere.
            Entity imported = TransportEditor.AddLine(w.Em, depot, new[] { At(w, plain), At(w, interchange) }, 1, 15f, true, out reason, TransitMode.Coach);
            Assert.That(imported, Is.Not.EqualTo(Entity.Null), reason);
        }
    }
}
