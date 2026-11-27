using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Cyclists in traffic (issue #174): where they ride, which way they choose, and what is counted and saved.</summary>
    public class CyclistTests
    {
        /// <summary>
        /// From a cycle lane into node A, to B and on along a cycle lane: straight along a
        /// 50 km/h street (200 m), or round by C on cycle lanes (about 209 m).
        /// </summary>
        static TrafficNetwork TwoWays(bool streetBarsBikes, out int start, out int street, out int cycleIn, out int end)
        {
            var b = new TrafficNetworkBuilder();
            int p = b.AddIntersection(new float3(-50, 0, 0));
            int a = b.AddIntersection(new float3(0, 0, 0));
            int c = b.AddIntersection(new float3(100, 0, 30));
            int bNode = b.AddIntersection(new float3(200, 0, 0));
            int q = b.AddIntersection(new float3(250, 0, 0));
            start = b.AddLane(LaneKind.Bike, p, a, new Polyline(new float3(-50, 0, 0), new float3(0, 0, 0)), 8f);
            street = b.AddLane(LaneKind.Driving, a, bNode, new Polyline(new float3(0, 0, 0), new float3(200, 0, 0)), 50f / 3.6f);
            cycleIn = b.AddLane(LaneKind.Bike, a, c, new Polyline(new float3(0, 0, 0), new float3(100, 0, 30)), 8f);
            int cycleOut = b.AddLane(LaneKind.Bike, c, bNode, new Polyline(new float3(100, 0, 30), new float3(200, 0, 0)), 8f);
            end = b.AddLane(LaneKind.Bike, bNode, q, new Polyline(new float3(200, 0, 0), new float3(250, 0, 0)), 8f);
            if (streetBarsBikes)
            {
                b.SetNoBikes(street);
            }

            b.AddTurn(start, street);
            b.AddTurn(start, cycleIn);
            b.AddTurn(cycleIn, cycleOut);
            b.AddTurn(street, end);
            b.AddTurn(cycleOut, end);
            return b.Build();
        }

        static bool Uses(Route route, int lane)
        {
            foreach (RouteStep step in route.Steps)
            {
                if (step.Traversable == lane)
                {
                    return true;
                }
            }

            return false;
        }

        [Test]
        public void CyclistsTakeTheCycleLanesOverABusyStreet()
        {
            TrafficNetwork network = TwoWays(false, out int start, out int street, out int cycleIn, out int end);
            var sim = new TrafficSim(network);
            Route route = sim.Pathfinder.Find(TravelMode.Bike, AgentProfile.Bike.MaxSpeed, start, 10f, end, 40f);
            Assert.That(route, Is.Not.Null);
            Assert.That(Uses(route, cycleIn), Is.True, "a few metres more on cycle lanes beat 200 m among cars");
            Assert.That(Uses(route, street), Is.False);
        }

        [Test]
        public void CyclistsKeepOffLanesClosedToThem()
        {
            TrafficNetwork network = TwoWays(true, out int start, out int street, out _, out int end);
            Assert.That(TrafficNetwork.Allows(network.Lanes[street], TravelMode.Bike), Is.False);
            Assert.That(TrafficNetwork.Allows(network.Lanes[street], TravelMode.Car), Is.True);
            var sim = new TrafficSim(network);
            Assert.That(sim.Pathfinder.Find(TravelMode.Bike, AgentProfile.Bike.MaxSpeed, street, 10f, end, 40f), Is.Null);
            Route route = sim.Pathfinder.Find(TravelMode.Bike, AgentProfile.Bike.MaxSpeed, start, 10f, end, 40f);
            Assert.That(route, Is.Not.Null);
            Assert.That(Uses(route, street), Is.False);
        }

        static byte[] Bytes(TrafficSim s, int layout = TrafficSim.StateVersion)
        {
            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                s.WriteState(w, layout);
            }

            return stream.ToArray();
        }

        [Test]
        public void RidesAreCountedAndSaved()
        {
            TrafficNetwork network = TwoWays(false, out int start, out _, out _, out int end);
            var sim = new TrafficSim(network);
            Assert.That(sim.AddTrip(TravelMode.Bike, start, 10f, end, 40f, 0), Is.GreaterThanOrEqualTo(0));
            ulong tick = 0;
            while ((sim.ActiveCount > 0 || sim.PendingCount > 0) && tick < 10 * 60 * SimConstants.TicksPerSecond)
            {
                sim.Step(++tick);
            }

            Assert.That(sim.Stats.BikesArrived, Is.EqualTo(1));
            Assert.That(sim.Stats.BikeMixedMetres, Is.EqualTo(0));
            // 40 m of the first lane, about 209 m round by C, 40 m of the last.
            Assert.That(sim.Stats.BikeLaneMetres, Is.EqualTo(289.0).Within(3.0));
            Assert.That(BikeRules.CycleLaneShare(sim.Stats.BikeLaneMetres, sim.Stats.BikeMixedMetres), Is.EqualTo(1.0));

            byte[] saved = Bytes(sim);
            using (var r = new BinaryReader(new MemoryStream(saved)))
            {
                TrafficSim back = TrafficSim.ReadState(r, network);
                Assert.That(back.Stats.BikesArrived, Is.EqualTo(1));
                Assert.That(back.Stats.BikeLaneMetres, Is.EqualTo(sim.Stats.BikeLaneMetres));
                Assert.That(Bytes(back), Is.EqualTo(saved), "read back, it writes the same bytes");
            }

            // A version 6 save had no cycling totals: they start at nought.
            using (var r = new BinaryReader(new MemoryStream(Bytes(sim, 6))))
            {
                TrafficSim old = TrafficSim.ReadState(r, network, 6);
                Assert.That(old.Stats.BikesArrived, Is.EqualTo(0));
                Assert.That(old.Stats.BikeLaneMetres, Is.EqualTo(0));
            }
        }
    }
}
