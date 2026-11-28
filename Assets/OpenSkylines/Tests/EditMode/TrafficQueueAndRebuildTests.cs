using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Fixes from the code audit of 28 November 2026 in the traffic: the nearest lane found
    /// past the first ring that has one (#542), barriers kept across a road edit (#540), and
    /// the positions drawn from whole queues at once (#554).
    /// </summary>
    public class TrafficQueueAndRebuildTests
    {
        static TrafficNetwork Grid() => GridNetwork.Build(new GridNetwork.Options());

        [Test]
        public void TheNearestLaneIsFoundWhenItsSamplesLieARingFurtherOut()
        {
            // A lane 95 m west of the point, listed in the point's own cell; and a lane that bends to
            // 87 m east of it, sampled only in cells two rings out (its bend falls between samples).
            var builder = new TrafficNetworkBuilder();
            int a0 = builder.AddIntersection(new float3(5f, 0f, -50f));
            int a1 = builder.AddIntersection(new float3(5f, 0f, 150f));
            int m0 = builder.AddIntersection(new float3(232f, 0f, -10f));
            int m1 = builder.AddIntersection(new float3(232f, 0f, 110f));
            int west = builder.AddLane(LaneKind.Driving, a0, a1, new Polyline(new float3(5f, 0f, -50f), new float3(5f, 0f, 150f)), 13.9f);
            int bend = builder.AddLane(LaneKind.Driving, m0, m1,
                new Polyline(new float3(232f, 0f, -10f), new float3(187f, 0f, 50f), new float3(232f, 0f, 110f)), 13.9f);
            TrafficNetwork network = builder.Build();

            var locator = new LaneLocator(network);
            var point = new float2(99.9f, 50f);
            Assert.That(locator.TryNearest(point, TravelMode.Car, 500f, out int lane, out _, out float away), Is.True);
            Assert.That(lane, Is.EqualTo(bend), $"the bend, 87 m away, not the lane {west} 95 m away");
            Assert.That(away, Is.EqualTo(87.1f).Within(0.1f));
        }

        [Test]
        public void ARoadEditKeepsCrossingAndBridgeBarriersUntilTheyAreSetAgain()
        {
            var sim = new TrafficSim(Grid());
            int lane = GridNetwork.DrivingLane(sim.Network, 0, 1);
            Assert.That(lane, Is.GreaterThanOrEqualTo(0), "a street from the first junction to the next");
            int crossing = sim.Network.Lanes[lane].To;
            sim.SetCrossingClosed(crossing, true);
            sim.SetLaneBarred(lane, true);

            TrafficSim rebuilt = TrafficSim.Rebuild(sim, Grid());
            Assert.That(rebuilt.IsCrossingClosed(crossing), Is.True, "the barriers stay down for the rebuilt traffic's first step");
            Assert.That(rebuilt.IsLaneBarred(lane), Is.True, "the raised span stays barred");

            // The trains' service sets its crossing again; the bridge does not (as if the edit took it away).
            rebuilt.SetCrossingClosed(crossing, true);
            rebuilt.Step(rebuilt.Tick + 1);
            Assert.That(rebuilt.IsCrossingClosed(crossing), Is.True);
            Assert.That(rebuilt.IsLaneBarred(lane), Is.False, "a barrier nobody set again is lifted after the first step");
        }

        [Test]
        public void DrawnPositionsAreTheSimulationsOwn()
        {
            // Coarse lanes, where a vehicle's place follows the one ahead in its queue.
            var sim = new TrafficSim(GridNetwork.Build(new GridNetwork.Options { Columns = 4, Rows = 4 }));
            sim.SetDetail(DetailMode.Nothing, default);
            var random = new Random(554);
            int lanes = sim.Network.Lanes.Count;
            for (int i = 0; i < 200; i++)
            {
                int from = random.NextInt(lanes), to = random.NextInt(lanes);
                if (sim.Network.Lanes[from].IsWalkway || sim.Network.Lanes[to].IsWalkway)
                {
                    continue;
                }

                sim.AddTrip(TravelMode.Car, from, 5f, to, sim.Network.Lanes[to].Length * 0.5f, (ulong)random.NextInt(0, 20 * SimConstants.TicksPerSecond));
            }

            int compared = 0;
            for (ulong tick = 1; tick <= 90UL * (ulong)SimConstants.TicksPerSecond; tick++)
            {
                sim.Step(tick);
                if (tick % 7 != 0)
                {
                    continue;
                }

                foreach (int id in sim.Active)
                {
                    TrafficAgent agent = sim.Agents[id];
                    Assert.That(sim.DrawDistance(agent), Is.EqualTo(sim.CurrentDistance(agent)), $"agent {id} at tick {tick}");
                    sim.GetDrawPose(agent, out float3 drawn, out _);
                    sim.GetPose(agent, out float3 posed, out _);
                    Assert.That(math.distance(drawn, posed), Is.LessThan(1e-4f));
                    compared++;
                }
            }

            Assert.That(compared, Is.GreaterThan(1000), "the run had traffic to compare");
        }
    }
}
