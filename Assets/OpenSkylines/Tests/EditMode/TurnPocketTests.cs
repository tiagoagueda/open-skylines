using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Turn pockets: roads widening before junctions for the turns across the oncoming traffic.</summary>
    public class TurnPocketTests
    {
        /// <summary>A cross of four arms around the origin, ends at the compass points.</summary>
        static NetworkInput Cross(CrossSection eastWest, CrossSection northSouth, TrafficSide side = TrafficSide.Right, float arm = 100f)
        {
            var input = new NetworkInput { Side = side };
            input.Nodes.Add(new NetworkInput.Node { Position = float3.zero });
            float3[] ends = { new float3(arm, 0, 0), new float3(0, 0, arm), new float3(-arm, 0, 0), new float3(0, 0, -arm) };
            for (int i = 0; i < 4; i++)
            {
                input.Nodes.Add(new NetworkInput.Node { Position = ends[i] });
                input.Segments.Add(new NetworkInput.Segment
                {
                    Key = (ulong)(i + 1),
                    Start = 0,
                    End = i + 1,
                    Curve = Bezier3.Line(float3.zero, ends[i]),
                    Section = (i % 2 == 0 ? eastWest : northSouth).Clone(),
                });
            }

            input.ShapeJunctions();
            return input;
        }

        /// <summary>
        /// An avenue west to east through two junctions with local streets, A at x = -100 and
        /// B at x = 100: segment 0 runs from A to B.
        /// </summary>
        static NetworkInput TwoJunctions()
        {
            CrossSection avenue = RoadPresets.Get(RoadPresets.Avenue);
            CrossSection local = RoadPresets.Get(RoadPresets.LocalStreet);
            var input = new NetworkInput();
            float3[] nodes =
            {
                new float3(-100, 0, 0), new float3(100, 0, 0), new float3(-300, 0, 0), new float3(300, 0, 0),
                new float3(-100, 0, 100), new float3(-100, 0, -100), new float3(100, 0, 100), new float3(100, 0, -100),
            };
            foreach (float3 p in nodes)
            {
                input.Nodes.Add(new NetworkInput.Node { Position = p });
            }

            (int a, int b, CrossSection section)[] roads =
            {
                (0, 1, avenue), (2, 0, avenue), (1, 3, avenue), (0, 4, local), (0, 5, local), (1, 6, local), (1, 7, local),
            };
            for (int i = 0; i < roads.Length; i++)
            {
                input.Segments.Add(new NetworkInput.Segment
                {
                    Key = (ulong)(i + 1),
                    Start = roads[i].a,
                    End = roads[i].b,
                    Curve = Bezier3.Line(nodes[roads[i].a], nodes[roads[i].b]),
                    Section = roads[i].section.Clone(),
                });
            }

            input.ShapeJunctions();
            return input;
        }

        static List<int> Pockets(LaneNetwork network) => Enumerable.Range(0, network.Lanes.Length).Where(l => network.Lanes[l].Pocket).ToList();

        static IEnumerable<NetTurn> VehicleTurnsAt(LaneNetwork network, int junction)
        {
            NetJunction j = network.Junctions[junction];
            for (int t = j.TurnStart; t < j.TurnStart + j.TurnCount; t++)
            {
                if (!network.Turns[t].Type.IsPedestrian())
                {
                    yield return network.Turns[t];
                }
            }
        }

        [Test]
        public void AnAvenueWidensIntoAPocketOverItsMedianBeforeAJunction()
        {
            CrossSection avenue = RoadPresets.Get(RoadPresets.Avenue);
            LaneNetwork network = LaneNetworkBuilder.Build(Cross(avenue, avenue, arm: 200f));
            List<int> pockets = Pockets(network);
            Assert.That(pockets.Count, Is.EqualTo(4), "one per approach to the crossing, none at the dead ends");

            int median = avenue.Lanes.FindIndex(l => l.Type == LaneType.Median);
            foreach (int p in pockets)
            {
                NetLane pocket = network.Lanes[p];
                NetLane parent = network.Lanes[pocket.PocketParent];
                Assert.That(pocket.ToJunction, Is.EqualTo(0));
                Assert.That(pocket.FromJunction, Is.EqualTo(-1));
                Assert.That(pocket.Type, Is.EqualTo(LaneType.Driving));
                Assert.That(pocket.Index, Is.EqualTo(median), "it takes the room from the median");
                Assert.That(p, Is.InRange(network.SegmentLaneStart[pocket.Segment], network.SegmentLaneStart[pocket.Segment + 1] - 1));
                Assert.That(parent.Segment, Is.EqualTo(pocket.Segment));
                Assert.That(parent.Direction, Is.EqualTo(pocket.Direction));
                Assert.That(parent.ToJunction, Is.EqualTo(0));

                // Beside the innermost lane, towards the median, ending where it ends.
                float apart = math.distance(pocket.Curve.D.xz, parent.Curve.D.xz);
                Assert.That(apart, Is.EqualTo((parent.Width + pocket.Width) * 0.5f).Within(0.05f));
                Assert.That(pocket.Length, Is.EqualTo(LaneNetworkBuilder.PocketStorageMetres).Within(0.5f));
                Assert.That(pocket.PocketTaper, Is.EqualTo(LaneNetworkBuilder.PocketTaperMetres).Within(0.01f));
                Assert.That(pocket.Key, Is.Not.EqualTo(network.Lanes[network.SegmentLaneStart[pocket.Segment] + median].Key));

                // Towards the middle of the road, over the median.
                NetLane medianLane = network.Lanes[network.SegmentLaneStart[pocket.Segment] + median];
                Assert.That(medianLane.Curve.DistanceXZ(pocket.Curve.Position(0.5f)), Is.LessThan(1f), "it lies over the median");
            }
        }

        [Test]
        public void LeftTurnsGoFromThePocketAndOnlyFromIt()
        {
            CrossSection avenue = RoadPresets.Get(RoadPresets.Avenue);
            LaneNetwork network = LaneNetworkBuilder.Build(Cross(avenue, avenue, arm: 200f));
            List<NetTurn> turns = VehicleTurnsAt(network, 0).Where(t => network.Lanes[t.From].Type == LaneType.Driving).ToList();
            List<NetTurn> left = turns.Where(t => t.Type == TurnType.Left).ToList();

            Assert.That(left, Is.Not.Empty);
            Assert.That(left.All(t => network.Lanes[t.From].Pocket), Is.True, "left turns leave from pockets");
            Assert.That(turns.Where(t => network.Lanes[t.From].Pocket).All(t => t.Type == TurnType.Left), Is.True, "pockets only turn left");
            foreach (int p in Pockets(network))
            {
                Assert.That(network.Lanes[p].TurnCount, Is.GreaterThan(0), "no pocket is a dead end");
                Assert.That(network.Lanes[network.Lanes[p].PocketParent].TurnCount, Is.GreaterThan(0), "its lane still goes on");
            }

            // Every driving lane in still has somewhere to go.
            foreach (NetTurn straight in turns.Where(t => t.Type == TurnType.Straight))
            {
                Assert.That(network.Lanes[straight.From].Pocket, Is.False);
            }

            Assert.That(network.Junctions[0].Control, Is.EqualTo(Core.Roads.Lanes.IntersectionControl.Signal));
        }

        [Test]
        public void PocketsAreOnTheOtherSideWhereTrafficKeepsLeft()
        {
            CrossSection avenue = RoadPresets.Get(RoadPresets.Avenue, TrafficSide.Left);
            LaneNetwork network = LaneNetworkBuilder.Build(Cross(avenue, avenue, TrafficSide.Left));
            Assert.That(Pockets(network).Count, Is.EqualTo(4));
            List<NetTurn> fromPockets = VehicleTurnsAt(network, 0).Where(t => network.Lanes[t.From].Pocket).ToList();
            Assert.That(fromPockets, Is.Not.Empty);
            Assert.That(fromPockets.All(t => t.Type == TurnType.Right), Is.True, "the turn across the oncoming traffic is to the right");
            Assert.That(LaneNetworkBuilder.PocketTurn(TrafficSide.Left), Is.EqualTo(TurnType.Right));
        }

        [Test]
        public void ASharedTurningLaneBecomesAPocket()
        {
            CrossSection collector = RoadPresets.Get(RoadPresets.Collector);
            LaneNetwork network = LaneNetworkBuilder.Build(Cross(collector, RoadPresets.Get(RoadPresets.LocalStreet)));
            List<int> pockets = Pockets(network);
            Assert.That(pockets.Count, Is.EqualTo(2), "the two collector approaches");
            int shared = collector.Lanes.FindIndex(l => l.Type == LaneType.SharedLeftTurn);
            Assert.That(pockets.All(p => network.Lanes[p].Index == shared), Is.True);
        }

        [Test]
        public void NoPocketWithoutRoomOrAJunctionOrLength()
        {
            CrossSection local = RoadPresets.Get(RoadPresets.LocalStreet);
            CrossSection wide = RoadPresets.Get(RoadPresets.WideStreet);
            CrossSection avenue = RoadPresets.Get(RoadPresets.Avenue);
            CrossSection trolleybus = RoadPresets.Get(RoadPresets.TrolleybusAvenue);
            Assert.That(Pockets(LaneNetworkBuilder.Build(Cross(local, local))), Is.Empty, "no median");
            Assert.That(Pockets(LaneNetworkBuilder.Build(Cross(wide, wide))), Is.Empty, "no median");
            Assert.That(Pockets(LaneNetworkBuilder.Build(Cross(trolleybus, trolleybus))), Is.Empty, "a 2 m median is too narrow");
            Assert.That(Pockets(LaneNetworkBuilder.Build(Cross(avenue, avenue, arm: 40f))), Is.Empty, "too short");

            // A straight road with a bend in it: nothing to turn into.
            var input = new NetworkInput();
            input.Nodes.Add(new NetworkInput.Node { Position = new float3(-100, 0, 0) });
            input.Nodes.Add(new NetworkInput.Node { Position = float3.zero });
            input.Nodes.Add(new NetworkInput.Node { Position = new float3(100, 0, 20) });
            input.Segments.Add(new NetworkInput.Segment { Key = 1, Start = 0, End = 1, Curve = Bezier3.Line(new float3(-100, 0, 0), float3.zero), Section = avenue.Clone() });
            input.Segments.Add(new NetworkInput.Segment { Key = 2, Start = 1, End = 2, Curve = Bezier3.Line(float3.zero, new float3(100, 0, 20)), Section = avenue.Clone() });
            input.ShapeJunctions();
            Assert.That(Pockets(LaneNetworkBuilder.Build(input)), Is.Empty);
        }

        [Test]
        public void ATJunctionWithNothingAcrossGetsNoPocket()
        {
            // An avenue east to west with a local street off to the south only: eastbound traffic (keeping
            // right) turns right into it, westbound turns left. Only the westbound approach gets a pocket.
            CrossSection avenue = RoadPresets.Get(RoadPresets.Avenue);
            var input = new NetworkInput();
            input.Nodes.Add(new NetworkInput.Node { Position = float3.zero });
            input.Nodes.Add(new NetworkInput.Node { Position = new float3(-100, 0, 0) });
            input.Nodes.Add(new NetworkInput.Node { Position = new float3(100, 0, 0) });
            input.Nodes.Add(new NetworkInput.Node { Position = new float3(0, 0, -100) });
            input.Segments.Add(new NetworkInput.Segment { Key = 1, Start = 1, End = 0, Curve = Bezier3.Line(new float3(-100, 0, 0), float3.zero), Section = avenue.Clone() });
            input.Segments.Add(new NetworkInput.Segment { Key = 2, Start = 0, End = 2, Curve = Bezier3.Line(float3.zero, new float3(100, 0, 0)), Section = avenue.Clone() });
            input.Segments.Add(new NetworkInput.Segment
            {
                Key = 3, Start = 0, End = 3, Curve = Bezier3.Line(float3.zero, new float3(0, 0, -100)), Section = RoadPresets.Get(RoadPresets.LocalStreet).Clone(),
            });
            input.ShapeJunctions();
            LaneNetwork network = LaneNetworkBuilder.Build(input);
            List<int> pockets = Pockets(network);
            Assert.That(pockets.Count, Is.EqualTo(1));
            NetLane pocket = network.Lanes[pockets[0]];
            Assert.That(pocket.Segment, Is.EqualTo(1), "westbound, coming from the east");
            Assert.That(pocket.Curve.Direction(1f).x, Is.LessThan(0f));
        }

        [Test]
        public void BuildingTwiceGivesTheSamePockets()
        {
            LaneNetwork a = LaneNetworkBuilder.Build(TwoJunctions());
            LaneNetwork b = LaneNetworkBuilder.Build(TwoJunctions());
            Assert.That(a.Lanes.Select(l => l.Key), Is.EqualTo(b.Lanes.Select(l => l.Key)));
            Assert.That(a.Turns.Select(t => t.Key), Is.EqualTo(b.Turns.Select(t => t.Key)));
            Assert.That(a.Lanes.Select(l => l.Key).Distinct().Count(), Is.EqualTo(a.Lanes.Length), "keys are unique");
            Assert.That(Pockets(a).Count(p => a.Lanes[p].Segment == 0), Is.EqualTo(2), "the road between the junctions has one at each end");
        }

        [Test]
        public void TrafficReachesThePocketFromTheJunctionBefore()
        {
            LaneNetwork lanes = LaneNetworkBuilder.Build(TwoJunctions());
            TrafficNetworkAdapter.Result result = TrafficNetworkAdapter.Build(lanes);
            TrafficNetwork traffic = result.Network;

            int roadPocket = Pockets(lanes).First(p => lanes.Lanes[p].Segment == 0 && lanes.Lanes[p].ToJunction == 1);
            NetLane pocket = lanes.Lanes[roadPocket];
            int lane = result.TrafficLane[roadPocket];
            int parent = result.TrafficLane[pocket.PocketParent];
            Assert.That(lane, Is.GreaterThanOrEqualTo(0));
            Lane trafficPocket = traffic.Lanes[lane];
            Lane trafficParent = traffic.Lanes[parent];
            Assert.That(trafficPocket.PocketOf, Is.EqualTo(parent));
            Assert.That(trafficParent.PocketOf, Is.EqualTo(-1));
            Assert.That(trafficPocket.RoadId, Is.EqualTo((long)pocket.Key));
            Assert.That(trafficPocket.From, Is.EqualTo(trafficParent.From));
            Assert.That(trafficPocket.To, Is.EqualTo(trafficParent.To));

            // Along the parent, then across the taper, ending at the pocket's end.
            Assert.That(math.distance(trafficPocket.Path.Start, trafficParent.Path.Start), Is.LessThan(0.01f));
            Assert.That(math.distance(trafficPocket.Path.End, pocket.Curve.D), Is.LessThan(0.01f));
            Assert.That(math.distance(trafficPocket.Path.PointAt(5f), trafficParent.Path.PointAt(5f)), Is.LessThan(0.05f));

            // Every way into the parent lane also leads into the pocket, and the two merge.
            Assert.That(trafficPocket.TurnsAtStart.Count, Is.EqualTo(trafficParent.TurnsAtStart.Count));
            Assert.That(trafficPocket.TurnsAtStart.Count, Is.GreaterThanOrEqualTo(2));
            foreach (int into in trafficParent.TurnsAtStart)
            {
                foreach (int intoPocket in trafficPocket.TurnsAtStart)
                {
                    Turn a = traffic.Turns[into];
                    Turn b = traffic.Turns[intoPocket];
                    Assert.That(b.ConflictsWith(into), Is.EqualTo(a.FromLane != b.FromLane), "turns from other lanes merge");
                }
            }

            // Out of the pocket: the left turns at B.
            Assert.That(trafficPocket.TurnsAtEnd.Count, Is.GreaterThan(0));
            Assert.That(trafficPocket.TurnsAtEnd.All(t => traffic.Turns[t].Kind == TurnKind.Left), Is.True);
            Assert.That(trafficParent.TurnsAtEnd.Any(t => traffic.Turns[t].Kind == TurnKind.Left), Is.False);
        }

        [Test]
        public void SignalsGiveTheWayIntoThePocketGreenWithTheWayIntoItsLane()
        {
            LaneNetwork lanes = LaneNetworkBuilder.Build(TwoJunctions());
            TrafficNetworkAdapter.Result result = TrafficNetworkAdapter.Build(lanes);
            TrafficNetwork traffic = result.Network;
            for (int j = 0; j < lanes.Junctions.Length; j++)
            {
                if (traffic.Intersections[j].Control == Core.Traffic.IntersectionControl.Signal)
                {
                    traffic.Intersections[j].Signals.Validate(traffic, j);
                }
            }

            Assert.That(traffic.Intersections.Count, Is.EqualTo(lanes.Junctions.Length));
            Assert.That(result.RoadLane.Length, Is.EqualTo(traffic.Lanes.Count));
        }
    }
}
