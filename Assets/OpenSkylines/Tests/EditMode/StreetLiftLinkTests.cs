using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;
using Vector3 = System.Numerics.Vector3;

namespace OpenSkylines.Tests
{
    /// <summary>Street lifts in the walking network (issue #198): a lower and an upper street joined only by a lift.</summary>
    public class StreetLiftLinkTests
    {
        // A lower street along z = 0 at height 0 and an upper one along z = 40, 30 m up; nothing else joins them.
        static LaneNetwork TwoLevels()
        {
            var input = new NetworkInput();
            float3[] nodes = { new float3(0, 0, 0), new float3(100, 0, 0), new float3(0, 30, 40), new float3(100, 30, 40) };
            foreach (float3 n in nodes)
            {
                input.Nodes.Add(new NetworkInput.Node { Position = n });
            }

            for (int s = 0; s < 2; s++)
            {
                input.Segments.Add(new NetworkInput.Segment
                {
                    Key = (ulong)(s + 1),
                    Start = 2 * s,
                    End = 2 * s + 1,
                    Curve = Bezier3.Line(nodes[2 * s], nodes[2 * s + 1]),
                    Section = RoadPresets.Get(RoadPresets.LocalStreet).Clone(),
                });
            }

            input.ShapeJunctions();
            return LaneNetworkBuilder.Build(input);
        }

        static readonly StreetLiftSpan Lift = new StreetLiftSpan(7, new Vector3(5f, 0f, 3f), new Vector3(5f, 30f, 37f),
            StreetLifts.CrossingSeconds(StreetLifts.Type("lift.tower"), 30f, 34f));

        static int SidewalkOf(LaneNetwork lanes, TrafficNetworkAdapter.Result built, int segment)
        {
            for (int l = lanes.SegmentLaneStart[segment]; l < lanes.SegmentLaneStart[segment + 1]; l++)
            {
                if (lanes.Lanes[l].Type == LaneType.Sidewalk && built.TrafficLane[l] >= 0)
                {
                    return built.TrafficLane[l];
                }
            }

            return -1;
        }

        [Test]
        public void ALiftAddsOneWalkwayFromTheLowerCornerToTheUpperOne()
        {
            LaneNetwork lanes = TwoLevels();
            TrafficNetwork without = TrafficNetworkAdapter.Build(lanes).Network;
            TrafficNetwork with = TrafficNetworkAdapter.Build(lanes, lifts: new List<StreetLiftSpan> { Lift }).Network;
            Assert.That(with.Lanes.Count, Is.EqualTo(without.Lanes.Count + 1));
            for (int i = 0; i < without.Lanes.Count; i++)
            {
                Assert.That(with.Lanes[i].RoadId, Is.EqualTo(without.Lanes[i].RoadId), "the roads' lanes keep their numbers");
            }

            Lane lift = with.Lanes[with.Lanes.Count - 1];
            Assert.That(StreetLiftLinks.IsLift(lift), Is.True);
            Assert.That(lift.RoadId, Is.EqualTo(StreetLiftLinks.KeyOf(7)));
            Assert.That(lift.Kind, Is.EqualTo(LaneKind.Sidewalk));
            Assert.That(with.Intersections[lift.From].Position.y, Is.EqualTo(0f).Within(0.5f), "starts on the lower street");
            Assert.That(with.Intersections[lift.To].Position.y, Is.EqualTo(30f).Within(0.5f), "ends on the upper street");
            Assert.That(lift.SpeedLimit, Is.LessThan(TrafficNetworkBuilder.WalkSpeedLimit), "slowed for the wait and the ride");
            Assert.That(lift.Path.Length / lift.SpeedLimit, Is.GreaterThan(Lift.Seconds));
            Assert.That(lift.TurnsAtStart.Count, Is.GreaterThan(0));
            Assert.That(with.Lanes.Count(StreetLiftLinks.IsLift), Is.EqualTo(1));
        }

        [Test]
        public void PeopleWalkUpThroughTheLiftAndNotWithoutIt()
        {
            LaneNetwork lanes = TwoLevels();
            TrafficNetworkAdapter.Result plain = TrafficNetworkAdapter.Build(lanes);
            int lower = SidewalkOf(lanes, plain, 0), upper = SidewalkOf(lanes, plain, 1);
            Assert.That(lower, Is.GreaterThanOrEqualTo(0));
            Assert.That(upper, Is.GreaterThanOrEqualTo(0));
            Assert.That(new Pathfinder(plain.Network).Find(TravelMode.Walk, 1.4f, lower, 50f, upper, 50f), Is.Null, "no way up without the lift");

            TrafficNetworkAdapter.Result linked = TrafficNetworkAdapter.Build(lanes, lifts: new List<StreetLiftSpan> { Lift });
            Route route = new Pathfinder(linked.Network).Find(TravelMode.Walk, 1.4f, lower, 50f, upper, 50f);
            Assert.That(route, Is.Not.Null);
            Assert.That(route.Steps.Any(s => !linked.Network.IsTurnTraversable(s.Traversable) && StreetLiftLinks.IsLift(linked.Network.Lanes[s.Traversable])), Is.True);
            Assert.That(route.Seconds, Is.GreaterThan(Lift.Seconds));
        }

        [Test]
        public void ALiftWithNoStreetInReachStandsUnlinked()
        {
            LaneNetwork lanes = TwoLevels();
            var far = new StreetLiftSpan(9, new Vector3(500f, 0f, 500f), new Vector3(500f, 30f, 530f), 100f);
            TrafficNetwork without = TrafficNetworkAdapter.Build(lanes).Network;
            TrafficNetwork with = TrafficNetworkAdapter.Build(lanes, lifts: new List<StreetLiftSpan> { far }).Network;
            Assert.That(with.Lanes.Count, Is.EqualTo(without.Lanes.Count));
        }
    }
}
