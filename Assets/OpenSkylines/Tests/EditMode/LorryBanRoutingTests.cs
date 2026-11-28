using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Heavy-traffic bans in the lanes and routes (issue #167): access only, no lorries at all.</summary>
    public class LorryBanRoutingTests
    {
        /// <summary>
        /// A lane in from the west to A, then two ways east to C: straight through the banned
        /// street (400 m, <paramref name="ban"/>) or round by D (about 720 m), then a lane on east.
        /// </summary>
        static (TrafficNetwork network, int approach, int street, int detour, int beyond) Town(LorryBan ban)
        {
            var b = new TrafficNetworkBuilder();
            int w = b.AddIntersection(new float3(-200, 0, 0));
            int a = b.AddIntersection(new float3(0, 0, 0));
            int c = b.AddIntersection(new float3(400, 0, 0));
            int d = b.AddIntersection(new float3(200, 0, 300));
            int e = b.AddIntersection(new float3(600, 0, 0));
            int approach = b.AddLane(LaneKind.Driving, w, a, new Polyline(new float3(-200, 0, 0), new float3(-5, 0, 0)), 14f, 1);
            int street = b.AddLane(LaneKind.Driving, a, c, new Polyline(new float3(5, 0, 0), new float3(395, 0, 0)), 14f, 2);
            int detour = b.AddLane(LaneKind.Driving, a, d, new Polyline(new float3(5, 0, 5), new float3(197, 0, 297)), 14f, 3);
            int back = b.AddLane(LaneKind.Driving, d, c, new Polyline(new float3(203, 0, 297), new float3(395, 0, 5)), 14f, 4);
            int beyond = b.AddLane(LaneKind.Driving, c, e, new Polyline(new float3(405, 0, 0), new float3(600, 0, 0)), 14f, 5);
            b.AddTurn(approach, street);
            b.AddTurn(approach, detour);
            b.AddTurn(detour, back);
            b.AddTurn(street, beyond);
            b.AddTurn(back, beyond);
            if (ban == LorryBan.ExceptAccess)
            {
                b.SetLaneAccessOnlyFor(street, VehicleClasses.Lorry);
            }
            else if (ban == LorryBan.All)
            {
                b.SetLaneClosedTo(street, VehicleClasses.Lorry);
            }

            return (b.Build(), approach, street, detour, beyond);
        }

        static bool Uses(Route route, int lane) => route.Steps.Any(s => s.Traversable == lane);

        [Test]
        public void ThroughLorriesGoRoundARoadBannedToThemButCarsDoNot()
        {
            (TrafficNetwork network, int approach, int street, int detour, int beyond) = Town(LorryBan.ExceptAccess);
            Assert.That(network.Lanes[street].AccessOnlyFor, Is.EqualTo(VehicleClasses.Lorry));
            Assert.That(network.ClosedClasses & VehicleClasses.Lorry, Is.EqualTo(VehicleClasses.Lorry), "lorries keep to the plain search");

            var finder = new Pathfinder(network);
            Route car = finder.Find(TravelMode.Car, 14f, approach, 10f, beyond, 100f);
            Assert.That(car, Is.Not.Null);
            Assert.That(Uses(car, street), Is.True, "cars take the short way");

            Route lorry = finder.Find(TravelMode.Car, 14f, approach, 10f, beyond, 100f, null, null, VehicleClasses.Lorry);
            Assert.That(lorry, Is.Not.Null);
            Assert.That(Uses(lorry, street), Is.False, "a through lorry goes round");
            Assert.That(Uses(lorry, detour), Is.True);
            Assert.That(lorry.Seconds, Is.LessThan(LorryBans.AccessPenaltySeconds), "and pays no penalty");
        }

        [Test]
        public void ALorryStillReachesAndLeavesAPlaceOnAnAccessOnlyRoad()
        {
            (TrafficNetwork network, int approach, int street, _, int beyond) = Town(LorryBan.ExceptAccess);
            var finder = new Pathfinder(network);
            Route inbound = finder.Find(TravelMode.Car, 14f, approach, 10f, street, 200f, null, null, VehicleClasses.Lorry);
            Assert.That(inbound, Is.Not.Null, "it may drive in to load and unload");
            Assert.That(inbound.Seconds, Is.GreaterThanOrEqualTo(LorryBans.AccessPenaltySeconds), "paying once to enter");

            Route outbound = finder.Find(TravelMode.Car, 14f, street, 200f, beyond, 100f, null, null, VehicleClasses.Lorry);
            Assert.That(outbound, Is.Not.Null);
            Assert.That(outbound.Seconds, Is.LessThan(LorryBans.AccessPenaltySeconds), "leaving costs nothing extra");

            // The time ahead counts the penalty as the search does, so reroutes compare like with like.
            float ahead = finder.SecondsAhead(TravelMode.Car, 14f, inbound, 0, 10f, VehicleClasses.Lorry);
            Assert.That(ahead, Is.GreaterThanOrEqualTo(LorryBans.AccessPenaltySeconds));
            Assert.That(finder.SecondsAhead(TravelMode.Car, 14f, inbound, 0, 10f), Is.LessThan(LorryBans.AccessPenaltySeconds), "a car pays nothing");
        }

        [Test]
        public void NoLorriesAtAllKeepsThemOffEvenToReachAPlaceThere()
        {
            (TrafficNetwork network, int approach, int street, int detour, int beyond) = Town(LorryBan.All);
            var finder = new Pathfinder(network);
            Assert.That(finder.Find(TravelMode.Car, 14f, approach, 10f, street, 200f, null, null, VehicleClasses.Lorry), Is.Null, "vans serve it");
            Assert.That(finder.Find(TravelMode.Car, 14f, approach, 10f, street, 200f), Is.Not.Null, "cars (and vans) still may");
            Route lorry = finder.Find(TravelMode.Car, 14f, approach, 10f, beyond, 100f, null, null, VehicleClasses.Lorry);
            Assert.That(lorry, Is.Not.Null);
            Assert.That(Uses(lorry, detour), Is.True);
        }

        /// <summary>One local street from 0 to 300 m with the given ban, through the lane builder and the traffic adapter.</summary>
        static (LaneNetwork lanes, TrafficNetwork traffic) Street(LorryBan ban)
        {
            var input = new NetworkInput();
            input.Nodes.Add(new NetworkInput.Node { Position = float3.zero });
            input.Nodes.Add(new NetworkInput.Node { Position = new float3(300, 0, 0) });
            input.Segments.Add(new NetworkInput.Segment
            {
                Key = 1,
                Start = 0,
                End = 1,
                Curve = Bezier3.Line(float3.zero, new float3(300, 0, 0)),
                Section = RoadPresets.Get(RoadPresets.LocalStreet),
                Lorries = ban,
            });
            input.ShapeJunctions();
            LaneNetwork lanes = LaneNetworkBuilder.Build(input);
            return (lanes, TrafficNetworkAdapter.Build(lanes).Network);
        }

        [Test]
        public void TheLaneBuilderTurnsABanIntoLanePermissions()
        {
            (LaneNetwork open, TrafficNetwork openTraffic) = Street(LorryBan.None);
            Assert.That(open.Lanes.Count(l => l.Type == LaneType.Driving && (l.Allowed & VehicleMask.Lorry) != 0), Is.GreaterThan(0));
            Assert.That(open.Lanes.All(l => l.AccessOnly == VehicleMask.None), Is.True);
            Assert.That(openTraffic.ClosedClasses, Is.EqualTo(VehicleClasses.None));

            (LaneNetwork access, TrafficNetwork accessTraffic) = Street(LorryBan.ExceptAccess);
            foreach (NetLane lane in access.Lanes.Where(l => l.Type == LaneType.Driving))
            {
                Assert.That(lane.Allowed & VehicleMask.Lorry, Is.EqualTo(VehicleMask.Lorry), "lorries may drive in");
                Assert.That(lane.AccessOnly, Is.EqualTo(VehicleMask.Lorry));
            }

            int accessOnly = accessTraffic.Lanes.Count(l => l.AccessOnlyFor == VehicleClasses.Lorry);
            Assert.That(accessOnly, Is.EqualTo(access.Lanes.Count(l => l.Type == LaneType.Driving)), "every driving lane, both ways");
            Assert.That(accessTraffic.Lanes.All(l => l.ClosedTo == VehicleClasses.None), Is.True);

            (LaneNetwork none, TrafficNetwork noneTraffic) = Street(LorryBan.All);
            foreach (NetLane lane in none.Lanes.Where(l => l.Type == LaneType.Driving))
            {
                Assert.That(lane.Allowed & VehicleMask.Lorry, Is.EqualTo(VehicleMask.None));
                Assert.That(lane.Allowed & VehicleMask.Car, Is.EqualTo(VehicleMask.Car), "cars and vans still drive here");
                Assert.That(lane.AccessOnly, Is.EqualTo(VehicleMask.None));
            }

            Assert.That(noneTraffic.Lanes.Count(l => (l.ClosedTo & VehicleClasses.Lorry) != 0), Is.EqualTo(accessOnly));
            Assert.That(noneTraffic.Lanes.Count(l => l.Kind == LaneKind.Sidewalk), Is.EqualTo(openTraffic.Lanes.Count(l => l.Kind == LaneKind.Sidewalk)),
                "people walk on as before");
        }
    }
}
