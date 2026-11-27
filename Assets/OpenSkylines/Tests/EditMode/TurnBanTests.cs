using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Turn bans (issue #161) through the lane network builder, the traffic network and the pathfinder.</summary>
    public class TurnBanTests
    {
        // A junction at the origin with four local streets 100 m long: east, north, west, south (segment i ends at node i + 1).
        static NetworkInput Junction()
        {
            var input = new NetworkInput();
            input.Nodes.Add(new NetworkInput.Node { Position = float3.zero });
            float3[] ends = { new float3(100, 0, 0), new float3(0, 0, 100), new float3(-100, 0, 0), new float3(0, 0, -100) };
            for (int i = 0; i < ends.Length; i++)
            {
                input.Nodes.Add(new NetworkInput.Node { Position = ends[i] });
                input.Segments.Add(new NetworkInput.Segment
                {
                    Key = (ulong)(i + 1),
                    Start = 0,
                    End = i + 1,
                    Curve = Bezier3.Line(float3.zero, ends[i]),
                    Section = RoadPresets.Get(RoadPresets.LocalStreet),
                });
            }

            input.ShapeJunctions();
            return input;
        }

        const int East = 0, North = 1, West = 2, South = 3;

        [Test]
        public void ABannedMovementLeavesTheNetworkAndTheOthersStay()
        {
            NetworkInput input = Junction();
            List<LaneLink> game = LaneNetworkBuilder.ConnectionsAt(input, 0, null, out _);
            Assert.That(TurnBans.HasMovement(game, South, West), Is.True);

            List<LaneRule> rules = LaneNetworkBuilder.SetTurnBan(input, 0, null, South, West, VehicleMask.None, true, out LaneConnectionProblem problem);
            Assert.That(rules, Is.Not.Null, problem.ToString());
            Assert.That(rules, Is.EqualTo(new[] { TurnBans.Ban(South, West) }));

            input.Nodes[0].Junction = new JunctionInput { LaneRules = rules };
            List<LaneLink> now = LaneNetworkBuilder.ConnectionsAt(input, 0, rules, out _);
            Assert.That(TurnBans.HasMovement(now, South, West), Is.False);
            foreach ((int from, int to) in TurnBans.Movements(game))
            {
                if (from != South || to != West)
                {
                    Assert.That(TurnBans.HasMovement(now, from, to), Is.True, $"{from} -> {to}");
                }
            }

            Assert.That(TurnBans.Check(game, now), Is.EqualTo(LaneConnectionProblem.None));

            // Lifting it gives the game's connections back, with no rule left.
            List<LaneRule> back = LaneNetworkBuilder.SetTurnBan(input, 0, rules, South, West, VehicleMask.None, false, out problem);
            Assert.That(back, Is.Empty, problem.ToString());
        }

        [Test]
        public void EveryWayOutOfARoadCannotBeBanned()
        {
            NetworkInput input = Junction();
            List<LaneRule> rules = null;
            LaneConnectionProblem problem = LaneConnectionProblem.None;
            foreach (int to in new[] { East, North, West })
            {
                List<LaneRule> next = LaneNetworkBuilder.SetTurnBan(input, 0, rules, South, to, VehicleMask.None, true, out problem);
                if (next == null)
                {
                    break;
                }

                rules = next;
            }

            Assert.That(problem, Is.EqualTo(LaneConnectionProblem.LaneStranded));
            Assert.That(rules, Has.Count.EqualTo(2));

            // Bans that would strand a lane anyway (an old save, a rebuilt road) leave it its turns.
            var all = new List<LaneRule> { TurnBans.Ban(South, East), TurnBans.Ban(South, North), TurnBans.Ban(South, West) };
            List<LaneLink> stranded = LaneNetworkBuilder.ConnectionsAt(input, 0, all, out _);
            Assert.That(TurnBans.Check(LaneNetworkBuilder.ConnectionsAt(input, 0, null, out _), stranded), Is.EqualTo(LaneConnectionProblem.None));
        }

        [Test]
        public void ABanForLorriesClosesTheTurnToThemOnly()
        {
            NetworkInput input = Junction();
            List<LaneRule> rules = LaneNetworkBuilder.SetTurnBan(input, 0, null, South, West, VehicleMask.Lorry, true, out LaneConnectionProblem problem);
            Assert.That(rules, Is.Not.Null, problem.ToString());
            input.Nodes[0].Junction = new JunctionInput { LaneRules = rules };
            LaneNetwork lanes = LaneNetworkBuilder.Build(input);

            TrafficNetworkAdapter.Result built = TrafficNetworkAdapter.Build(lanes);
            int closed = 0;
            foreach (Turn turn in built.Network.Turns)
            {
                if (turn.ClosedTo != VehicleClasses.None)
                {
                    Assert.That(turn.ClosedTo, Is.EqualTo(VehicleClasses.Lorry));
                    closed++;
                }
            }

            Assert.That(closed, Is.GreaterThan(0));
            Assert.That(built.Network.ClosedClasses, Is.EqualTo(VehicleClasses.Lorry));
        }

        [Test]
        public void TheLaneConnectorsResetKeepsBans()
        {
            var rules = new List<LaneRule> { LaneRule.Connect(South, 0, West, 1), TurnBans.Ban(South, East, VehicleMask.Lorry), TurnBans.Ban(South, West) };
            Assert.That(LaneConnections.WithoutLaneConnections(rules), Is.EqualTo(new[] { rules[1], rules[2] }));
        }

        [Test]
        public void ThePathfinderKeepsLorriesOffATurnClosedToThem()
        {
            TrafficNetwork network = GridNetwork.Build(new GridNetwork.Options { FourWayControl = Core.Traffic.IntersectionControl.Signal });
            var finder = new Pathfinder(network);
            int start = GridNetwork.DrivingLane(network, 3, 4);
            int end = GridNetwork.DrivingLane(network, 4, 5);
            Route direct = finder.Find(TravelMode.Car, 16f, start, 10f, end, 50f);
            int straight = network.TurnOf(direct.Steps[1].Traversable);

            network.Turns[straight].ClosedTo = VehicleClasses.Lorry;
            network.ClosedClasses = VehicleClasses.Lorry;

            Route car = finder.Find(TravelMode.Car, 16f, start, 10f, end, 50f);
            Assert.That(network.TurnOf(car.Steps[1].Traversable), Is.EqualTo(straight), "cars still go straight on");

            Route lorry = finder.Find(TravelMode.Car, 16f, start, 10f, end, 50f, null, null, VehicleClasses.Lorry);
            Assert.That(lorry, Is.Not.Null);
            foreach (RouteStep step in lorry.Steps)
            {
                Assert.That(step.Traversable, Is.Not.EqualTo(network.TurnTraversable(straight)));
            }

            Assert.That(AgentProfile.Truck.ClassFor(TravelMode.Car), Is.EqualTo(VehicleClasses.Lorry));
            Assert.That(AgentProfile.Car.ClassFor(TravelMode.Car), Is.EqualTo(VehicleClasses.Car));
            Assert.That(AgentProfile.Bus.ClassFor(TravelMode.Bus), Is.EqualTo(VehicleClasses.Bus));
        }
    }
}
