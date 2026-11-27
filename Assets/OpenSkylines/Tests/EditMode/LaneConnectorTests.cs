using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>The lane connector (issue #160) through the lane network builder.</summary>
    public class LaneConnectorTests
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

        static List<LaneLink> VehicleLinks(LaneNetwork network, int junction)
        {
            var result = new List<LaneLink>();
            NetJunction j = network.Junctions[junction];
            for (int t = j.TurnStart; t < j.TurnStart + j.TurnCount; t++)
            {
                NetTurn turn = network.Turns[t];
                if (turn.Type.IsPedestrian())
                {
                    continue;
                }

                NetLane from = network.Lanes[turn.From], to = network.Lanes[turn.To];
                result.Add(new LaneLink { FromSegment = from.Segment, FromLane = from.Index, ToSegment = to.Segment, ToLane = to.Index });
            }

            return result;
        }

        static bool Same(List<LaneLink> a, List<LaneLink> b)
        {
            if (a.Count != b.Count) return false;
            foreach (LaneLink l in a)
            {
                if (!LaneConnections.Has(b, l.FromSegment, l.FromLane, l.ToSegment, l.ToLane)) return false;
            }

            return true;
        }

        [Test]
        public void TheJunctionAloneHasTheSameConnectionsAsTheWholeNetwork()
        {
            NetworkInput input = Junction();
            List<LaneLink> whole = VehicleLinks(LaneNetworkBuilder.Build(input), 0);
            List<LaneLink> alone = LaneNetworkBuilder.ConnectionsAt(input, 0, null, out LaneConnectionProblem problem);
            Assert.That(whole, Is.Not.Empty);
            Assert.That(problem, Is.EqualTo(LaneConnectionProblem.None));
            Assert.That(Same(whole, alone), Is.True);

            List<LaneLink> possible = LaneNetworkBuilder.PossibleConnectionsAt(input, 0);
            foreach (LaneLink l in whole)
            {
                Assert.That(LaneConnections.Has(possible, l.FromSegment, l.FromLane, l.ToSegment, l.ToLane), Is.True, l.ToString());
            }
        }

        [Test]
        public void APartedConnectionLeavesTheNetworkAndIsSavedAsARule()
        {
            NetworkInput input = Junction();
            List<LaneLink> game = LaneNetworkBuilder.ConnectionsAt(input, 0, null, out _);
            LaneLink first = game[0];
            List<LaneRule> rules = LaneNetworkBuilder.SetLaneConnection(input, 0, null,
                first.FromSegment, first.FromLane, first.ToSegment, first.ToLane, false, out LaneConnectionProblem problem);
            Assert.That(rules, Is.Not.Null, problem.ToString());
            Assert.That(rules, Is.EqualTo(new[] { LaneRule.Disconnect(first.FromSegment, first.FromLane, first.ToSegment, first.ToLane) }));

            input.Nodes[0].Junction = new JunctionInput { LaneRules = rules };
            LaneNetwork network = LaneNetworkBuilder.Build(input);
            List<LaneLink> now = VehicleLinks(network, 0);
            Assert.That(LaneConnections.Has(now, first.FromSegment, first.FromLane, first.ToSegment, first.ToLane), Is.False);
            Assert.That(now.Count, Is.EqualTo(game.Count - 1));
            Assert.That(network.Junctions[0].PlayerLanes, Is.True);

            // Joining them again gives the game's connections back, with no rule left.
            List<LaneRule> back = LaneNetworkBuilder.SetLaneConnection(input, 0, rules,
                first.FromSegment, first.FromLane, first.ToSegment, first.ToLane, true, out problem);
            Assert.That(back, Is.Empty, problem.ToString());
        }

        [Test]
        public void ALaneCannotBeLeftWithNowhereToGo()
        {
            NetworkInput input = Junction();
            List<LaneLink> game = LaneNetworkBuilder.ConnectionsAt(input, 0, null, out _);
            LaneLink lane = game[0];
            List<LaneRule> rules = null;
            LaneConnectionProblem problem = LaneConnectionProblem.None;
            foreach (LaneLink l in game)
            {
                if (l.FromSegment != lane.FromSegment || l.FromLane != lane.FromLane)
                {
                    continue;
                }

                List<LaneRule> next = LaneNetworkBuilder.SetLaneConnection(input, 0, rules, l.FromSegment, l.FromLane, l.ToSegment, l.ToLane, false, out problem);
                if (next == null)
                {
                    break;
                }

                rules = next;
            }

            Assert.That(problem, Is.EqualTo(LaneConnectionProblem.LaneStranded));

            // Rules that strand a lane anyway (the road changed) are not used: the game's connections stand.
            var stranding = new List<LaneRule>();
            foreach (LaneLink l in game)
            {
                if (l.FromSegment == lane.FromSegment && l.FromLane == lane.FromLane)
                {
                    stranding.Add(LaneRule.Disconnect(l.FromSegment, l.FromLane, l.ToSegment, l.ToLane));
                }
            }

            input.Nodes[0].Junction = new JunctionInput { LaneRules = stranding };
            LaneNetwork network = LaneNetworkBuilder.Build(input);
            Assert.That(network.Junctions[0].LaneProblem, Is.EqualTo(LaneConnectionProblem.LaneStranded));
            Assert.That(network.Junctions[0].PlayerLanes, Is.False);
            Assert.That(Same(VehicleLinks(network, 0), game), Is.True);
        }

        [Test]
        public void LanesThatCannotJoinAreRefused()
        {
            NetworkInput input = Junction();
            List<LaneLink> game = LaneNetworkBuilder.ConnectionsAt(input, 0, null, out _);
            LaneLink l = game[0];

            // A lane into a lane of its own road: a U-turn, which the junction does not offer.
            int[] lanes = { 0, 1, 2, 3, 4, 5, 6, 7 };
            foreach (int to in lanes)
            {
                List<LaneRule> rules = LaneNetworkBuilder.SetLaneConnection(input, 0, null, l.FromSegment, l.FromLane, l.FromSegment, to, true, out LaneConnectionProblem problem);
                Assert.That(rules, Is.Null);
                Assert.That(problem == LaneConnectionProblem.CannotConnect || problem == LaneConnectionProblem.NoSuchLane, Is.True, problem.ToString());
            }
        }

        [Test]
        public void TheSameRulesBuildTheSameNetwork()
        {
            NetworkInput input = Junction();
            List<LaneLink> game = LaneNetworkBuilder.ConnectionsAt(input, 0, null, out _);
            input.Nodes[0].Junction = new JunctionInput
            {
                LaneRules = new List<LaneRule> { LaneRule.Disconnect(game[0].FromSegment, game[0].FromLane, game[0].ToSegment, game[0].ToLane) },
            };

            LaneNetwork a = LaneNetworkBuilder.Build(input);
            LaneNetwork b = LaneNetworkBuilder.Build(input);
            Assert.That(b.Turns.Length, Is.EqualTo(a.Turns.Length));
            for (int t = 0; t < a.Turns.Length; t++)
            {
                Assert.That(b.Turns[t].Key, Is.EqualTo(a.Turns[t].Key));
            }
        }
    }
}
