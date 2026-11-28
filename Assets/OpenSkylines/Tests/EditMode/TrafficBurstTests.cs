using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The car-following step in Burst (#565) against the managed one: the same networks and
    /// trips, thousands of ticks each way, must leave every agent in the very same state, bit
    /// for bit, and save the same bytes. Only when this passes on the machines that matter is
    /// <see cref="TrafficSim.BurstMovementByDefault"/> turned on.
    /// </summary>
    public class TrafficBurstTests
    {
        static TrafficSim Traffic(GridNetwork.Options options, int trips, uint seed, bool burst, bool halfCoarse)
        {
            var sim = new TrafficSim(GridNetwork.Build(options)) { BurstMovement = burst };
            if (halfCoarse)
            {
                // Detailed only in the south-west quarter: vehicles cross between ticked and event-moved lanes.
                float half = options.BlockSize * options.Columns * 0.5f;
                sim.SetDetail(DetailMode.Area, new Unity.Mathematics.float4(-1000f, -1000f, half, half));
            }

            var driving = new List<int>();
            var walking = new List<int>();
            foreach (Lane lane in sim.Network.Lanes)
            {
                (lane.IsWalkway ? walking : driving).Add(lane.Id);
            }

            var random = new Benchmark.Seeded(seed);
            for (int i = 0; i < trips; i++)
            {
                bool walk = i % 5 == 4;
                List<int> lanes = walk ? walking : driving;
                int from = lanes[random.Range(lanes.Count)], to = lanes[random.Range(lanes.Count)];
                TravelMode mode = walk ? TravelMode.Walk : i % 7 == 3 ? TravelMode.Bus : TravelMode.Car;
                sim.AddTrip(mode, from, sim.Network.Lanes[from].Length * 0.4f, to, sim.Network.Lanes[to].Length * 0.6f,
                    (ulong)random.Range(1, 90 * SimConstants.TicksPerSecond));
            }

            return sim;
        }

        static byte[] Saved(TrafficSim sim)
        {
            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream))
            {
                sim.WriteState(w);
            }

            return stream.ToArray();
        }

        static void AssertSame(TrafficSim managed, TrafficSim burst, ulong tick)
        {
            Assert.That(burst.ActiveCount, Is.EqualTo(managed.ActiveCount), $"agents on the network at tick {tick}");
            for (int i = 0; i < managed.Active.Count; i++)
            {
                int id = managed.Active[i];
                Assert.That(burst.Active[i], Is.EqualTo(id), $"the same agents at tick {tick}");
                TrafficAgent a = managed.Agents[id], b = burst.Agents[id];
                Assert.That(System.BitConverter.SingleToInt32Bits(b.Distance), Is.EqualTo(System.BitConverter.SingleToInt32Bits(a.Distance)),
                    $"agent {id}'s place at tick {tick}");
                Assert.That(System.BitConverter.SingleToInt32Bits(b.Speed), Is.EqualTo(System.BitConverter.SingleToInt32Bits(a.Speed)),
                    $"agent {id}'s speed at tick {tick}");
                Assert.That(b.Step, Is.EqualTo(a.Step), $"agent {id}'s step at tick {tick}");
            }
        }

        static void RunBothWays(GridNetwork.Options options, int trips, uint seed, int ticks, bool halfCoarse = false)
        {
            TestContext.Out.WriteLine($"[burst] Burst compiler enabled: {Unity.Burst.BurstCompiler.IsEnabled} (when off, the job runs as managed code and this proves nothing about Burst's floats)");
            TrafficSim managed = Traffic(options, trips, seed, burst: false, halfCoarse);
            TrafficSim burst = Traffic(options, trips, seed, burst: true, halfCoarse);
            Assert.That(burst.PendingCount, Is.EqualTo(managed.PendingCount));
            int moving = 0;
            for (ulong tick = 1; tick <= (ulong)ticks; tick++)
            {
                managed.Step(tick);
                burst.Step(tick);
                moving = System.Math.Max(moving, managed.ActiveCount);
                if (tick % 250 == 0)
                {
                    AssertSame(managed, burst, tick);
                }
            }

            AssertSame(managed, burst, (ulong)ticks);
            Assert.That(Saved(burst), Is.EqualTo(Saved(managed)), "the same game saved either way");
            Assert.That(moving, Is.GreaterThan(100), "the run had traffic to compare");
        }

        [Test]
        [Explicit("Burst is off: not bit-identical, see PERFORMANCE.md")]
        public void BurstCarFollowingMatchesTheManagedStepOnASignalledGrid()
        {
            RunBothWays(new GridNetwork.Options { Columns = 8, Rows = 8, FourWayControl = IntersectionControl.Signal }, 900, 565, 6000);
        }

        [Test]
        [Explicit("Burst is off: not bit-identical, see PERFORMANCE.md")]
        public void BurstCarFollowingMatchesTheManagedStepWithStopSignsAndCoarseLanes()
        {
            var options = new GridNetwork.Options { Columns = 6, Rows = 6, FourWayControl = IntersectionControl.StopSign };
            RunBothWays(options, 600, 1565, 4000, halfCoarse: true);
        }
    }

    /// <summary>The traffic step with car following managed and in Burst (#565), on the benchmark's busy grid.</summary>
    [Category(Benchmark.Category)]
    public class TrafficBurstBenchmarks
    {
        static TrafficSim BusyGrid(bool burst, out ulong tick)
        {
            var sim = new TrafficSim(GridNetwork.Build(new GridNetwork.Options { Columns = 12, Rows = 12 })) { BurstMovement = burst };
            var lanes = new List<int>();
            foreach (Lane lane in sim.Network.Lanes)
            {
                if (!lane.IsWalkway) lanes.Add(lane.Id);
            }

            var random = new Benchmark.Seeded(378);
            for (int i = 0; i < 2000; i++)
            {
                int from = lanes[random.Range(lanes.Count)], to = lanes[random.Range(lanes.Count)];
                sim.AddTrip(TravelMode.Car, from, sim.Network.Lanes[from].Length * 0.5f, to, sim.Network.Lanes[to].Length * 0.5f,
                    (ulong)random.Range(1, 60 * SimConstants.TicksPerSecond));
            }

            tick = 0;
            for (int i = 0; i < 60 * SimConstants.TicksPerSecond; i++)
            {
                sim.Step(++tick);
            }

            return sim;
        }

        [Test]
        public void TrafficTickManagedAndInBurst()
        {
            TrafficSim managed = BusyGrid(false, out ulong t0);
            Benchmark.Measure($"traffic step, 12 x 12 grid, {managed.ActiveCount} cars, car following managed", 2.0, 0, 30 * SimConstants.TicksPerSecond,
                () => managed.Step(++t0));
            TrafficSim burst = BusyGrid(true, out ulong t1);
            Benchmark.Measure($"traffic step, 12 x 12 grid, {burst.ActiveCount} cars, car following in Burst", 2.0, 0, 30 * SimConstants.TicksPerSecond,
                () => burst.Step(++t1));
            TestContext.Out.WriteLine($"[benchmark] Burst compiler enabled: {Unity.Burst.BurstCompiler.IsEnabled}");
        }
    }
}
