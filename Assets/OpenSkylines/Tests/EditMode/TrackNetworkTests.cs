using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Simulation.Traffic;
using LaneKind = OpenSkylines.Core.Traffic.LaneKind;
using TrafficNetwork = OpenSkylines.Core.Traffic.TrafficNetwork;
using TravelMode = OpenSkylines.Core.Traffic.TravelMode;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Railways and tram track as their own networks on the road network's segments and junctions.</summary>
    public class TrackNetworkTests
    {
        static string Commuter => RailPresets.DefaultId(RailKind.Commuter, 2, Electrification.Overhead, RailRules.Current);

        /// <summary>Arms from a junction at the origin, one per (direction, preset).</summary>
        static NetworkInput Junction(params (float3 direction, string preset)[] arms)
        {
            var input = new NetworkInput();
            input.Nodes.Add(new NetworkInput.Node { Position = float3.zero });
            for (int i = 0; i < arms.Length; i++)
            {
                float3 end = math.normalize(arms[i].direction) * 200f;
                input.Nodes.Add(new NetworkInput.Node { Position = end });
                input.Segments.Add(new NetworkInput.Segment
                {
                    Key = (ulong)(i + 1), Start = 0, End = i + 1, Curve = Bezier3.Line(float3.zero, end), Section = RoadPresets.Get(arms[i].preset),
                });
            }

            input.ShapeJunctions();
            return input;
        }

        [Test]
        public void EverySectionKnowsItsNetwork()
        {
            Assert.That(RoadPresets.Get(RoadPresets.LocalStreet).Network, Is.EqualTo(TrackNetwork.Road));
            Assert.That(RoadPresets.Get(RoadPresets.TramStreet).Network, Is.EqualTo(TrackNetwork.Road), "a street with tram track is a road trams share");
            Assert.That(RoadPresets.Get(RoadPresets.TramTrack).Network, Is.EqualTo(TrackNetwork.Tram));
            Assert.That(RoadPresets.Get(RoadPresets.TramTrackBallast).Network, Is.EqualTo(TrackNetwork.Tram));

            CrossSection rail = RoadPresets.Get(Commuter);
            Assert.That(rail, Is.Not.Null, "railway presets are found by their id");
            Assert.That(rail.Network, Is.EqualTo(TrackNetwork.Rail));
            Assert.That(rail.Validate(), Is.Empty);
            Assert.That(rail.Lanes.Count(l => l.Type == LaneType.Rail), Is.EqualTo(2));
            Assert.That(rail.TrackGaugeMm, Is.EqualTo(RailPresets.Get(Commuter).GaugeMm));
            Assert.That(rail.Overhead & OverheadWires.RailCatenary, Is.Not.EqualTo(OverheadWires.None));
            Assert.That(RailSections.RailOf(rail).Kind, Is.EqualTo(RailKind.Commuter));
            Assert.That(RailSections.RailOf(RoadPresets.Get(RoadPresets.TramTrack)), Is.Null);
        }

        [Test]
        public void ARailwayIsPricedAndOwnedByTheRailRules()
        {
            CrossSection rail = RoadPresets.Get(Commuter);
            RoadCostEstimate km = RoadCosts.Build(rail, 1000);
            Assert.That(km[RoadCostItem.Railway], Is.EqualTo(RailRules.Current.CostPerMetreCents(RailPresets.Get(Commuter)) * 1000).Within(1000));
            Assert.That(km[RoadCostItem.Paving], Is.Zero, "no paving to pay for");
            Assert.That(RoadCosts.UpkeepPerYear(rail, 1000)[RoadCostItem.Railway], Is.GreaterThan(0));
            Assert.That(RoadCosts.OwnerOf(rail), Is.EqualTo(RailRules.Current.OwnerOf(RailKind.Commuter)));
        }

        [Test]
        public void WhereARailwayCrossesARoadTheRoadGivesWay()
        {
            NetworkInput input = Junction(
                (new float3(1, 0, 0), Commuter), (new float3(-1, 0, 0), Commuter),
                (new float3(0, 0, 1), RoadPresets.LocalStreet), (new float3(0, 0, -1), RoadPresets.LocalStreet));
            LaneNetwork network = LaneNetworkBuilder.Build(input);
            NetJunction j = network.Junctions[0];
            Assert.That(j.Control, Is.EqualTo(IntersectionControl.Priority), "a level crossing");
            for (int a = 0; a < j.ArmCount; a++)
            {
                NetArm arm = network.Arms[j.ArmStart + a];
                bool rail = input.Segments[arm.Segment].Section.Network == TrackNetwork.Rail;
                Assert.That(arm.Rule, Is.EqualTo(rail ? ApproachRule.Major : ApproachRule.Yield));
            }

            // Trains go straight over; nothing turns from the railway into the road or back.
            foreach (NetTurn t in network.Turns.Where(t => t.Junction == 0))
            {
                Assert.That(network.Lanes[t.From].Type == LaneType.Rail, Is.EqualTo(network.Lanes[t.To].Type == LaneType.Rail));
            }

            int railTracks = network.Lanes.Count(l => l.Type == LaneType.Rail && input.Segments[l.Segment].Key == 1);
            Assert.That(network.Turns.Count(t => t.Junction == 0 && network.Lanes[t.From].Type == LaneType.Rail), Is.EqualTo(railTracks),
                "each track runs on across the road");
        }

        [Test]
        public void TrainsFindTheirWayOverALevelCrossing()
        {
            NetworkInput input = Junction(
                (new float3(1, 0, 0), Commuter), (new float3(-1, 0, 0), Commuter),
                (new float3(0, 0, 1), RoadPresets.LocalStreet), (new float3(0, 0, -1), RoadPresets.LocalStreet));
            TrafficNetwork traffic = TrafficNetworkAdapter.Build(LaneNetworkBuilder.Build(input)).Network;
            var finder = new Pathfinder(traffic);
            var rails = traffic.Lanes.Where(l => l.Kind == LaneKind.Rail).ToList();
            Assert.That(rails.Count, Is.EqualTo(4), "two tracks each side");
            foreach (Core.Traffic.Lane from in rails.Where(l => math.length(l.Path.PointAt(l.Length).xz) < math.length(l.Path.PointAt(0f).xz)))
            {
                // Each track coming in runs on to the track going out on the far side.
                float side = math.sign(from.Path.PointAt(0f).x);
                bool any = rails.Any(to => math.sign(to.Path.PointAt(to.Length).x) == -side &&
                    finder.Find(TravelMode.Train, 20f, from.Id, 0f, to.Id, to.Length - 1f) != null);
                Assert.That(any, Is.True, $"a train on lane {from.Id} gets across");
            }
        }

        [Test]
        public void RailwaysBranchThroughSwitchesNotRoundCorners()
        {
            int Turns(LaneNetwork n, float3 from, float3 to) => n.Turns.Count(t =>
                n.Lanes[t.From].Type == LaneType.Rail && math.dot(math.normalize(n.Lanes[t.From].Curve.A.xz - n.Lanes[t.From].Curve.D.xz), math.normalize(from.xz)) > 0.9f &&
                math.dot(math.normalize(n.Lanes[t.To].Curve.D.xz - n.Lanes[t.To].Curve.A.xz), math.normalize(to.xz)) > 0.9f);

            float3 west = new float3(-1, 0, 0), east = new float3(1, 0, 0);
            float3 shallow = new float3(math.cos(math.radians(20f)), 0, math.sin(math.radians(20f)));
            float3 square = new float3(0, 0, 1);
            LaneNetwork branch = LaneNetworkBuilder.Build(Junction((west, Commuter), (east, Commuter), (shallow, Commuter)));
            Assert.That(Turns(branch, west, east), Is.GreaterThan(0), "straight through");
            Assert.That(Turns(branch, west, shallow), Is.GreaterThan(0), "and onto a branch leaving at 20°");

            LaneNetwork corner = LaneNetworkBuilder.Build(Junction((west, Commuter), (east, Commuter), (square, Commuter)));
            Assert.That(Turns(corner, west, square), Is.Zero, "no train turns a right angle");
        }

        [Test]
        public void TramTrackRunsOnIntoAStreetWithTramTrack()
        {
            LaneNetwork network = LaneNetworkBuilder.Build(Junction((new float3(-1, 0, 0), RoadPresets.TramTrack), (new float3(1, 0, 0), RoadPresets.TramStreet)));
            Assert.That(network.Turns.Any(t => network.Lanes[t.From].Type == LaneType.LightRail && network.Lanes[t.To].Type == LaneType.LightRail &&
                network.Lanes[t.From].Segment != network.Lanes[t.To].Segment), Is.True, "trams leave their own track for the street");
            Assert.That(network.Turns.Any(t => network.Lanes[t.From].Type == LaneType.Driving && network.Lanes[t.To].Type == LaneType.LightRail), Is.False,
                "cars do not drive onto the tram track");
        }
    }
}
