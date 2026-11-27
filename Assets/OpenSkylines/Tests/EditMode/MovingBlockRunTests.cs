using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using Unity.Mathematics;
using SimConstants = OpenSkylines.Core.SimConstants;
using TrafficNetwork = OpenSkylines.Core.Traffic.TrafficNetwork;

namespace OpenSkylines.Tests
{
    /// <summary>Metro trains on moving blocks (#205), run on the traffic: they follow one another into a block and never run into one another.</summary>
    public class MovingBlockRunTests
    {
        /// <summary>A straight double-track metro line from x = -1000 to +1000 through a node at the origin, ending at buffers both ends.</summary>
        static TrafficNetwork StraightMetro()
        {
            string preset = RailPresets.DefaultId(RailKind.Metro, 2, Electrification.ThirdRail, RailRules.Current);
            var input = new NetworkInput();
            float3[] at = { new float3(-1000, 0, 0), float3.zero, new float3(1000, 0, 0) };
            foreach (float3 p in at) input.Nodes.Add(new NetworkInput.Node { Position = p });
            for (int i = 0; i < 2; i++)
            {
                input.Segments.Add(new NetworkInput.Segment
                {
                    Key = (ulong)(i + 1), Start = i, End = i + 1, Curve = Bezier3.Line(at[i], at[i + 1]), Section = RoadPresets.Get(preset),
                });
            }

            input.ShapeJunctions();
            return TrafficNetworkAdapter.Build(LaneNetworkBuilder.Build(input)).Network;
        }

        static (BusService trains, TrafficSim sim, bool shared, string overlap) Run(int minutes)
        {
            var sim = new TrafficSim(StraightMetro());
            var line = new BusLineInput
            {
                Number = 1, Shape = LineShape.Loop, Timetable = Timetable.Every(60), VehicleType = "metro.4car",
                Depot = (1, new float2(-980, 12)), Buses = 3, Powered = true,
            };
            line.Stops.Add((2, new float2(-700, 12)));
            line.Stops.Add((3, new float2(600, 12)));

            var trains = new BusService();
            trains.Rebuild(sim, new[] { line }, 0);
            bool shared = false;
            string overlap = null;
            ulong tick = 0;
            for (int i = 0; i < minutes * 60 * SimConstants.TicksPerSecond; i++)
            {
                sim.Step(++tick);
                trains.Update(tick, GameCalendar.ToMilliseconds(2027, 4, 14, 12));

                // Where each train is: the lane its front is on, how far along, and its length.
                var at = new List<(int lane, float front, float length)>();
                foreach (BusService.Run run in trains.Lines[0].Runs)
                {
                    foreach (long b in run.Blocks) shared |= trains.HoldersOf(b) > 1;
                    if (run.Agent >= 0)
                    {
                        TrafficAgent agent = sim.Agents[run.Agent];
                        if (agent.Finished || !agent.Spawned || sim.Network.IsTurnTraversable(agent.CurrentStep.Traversable)) continue;
                        at.Add((agent.CurrentStep.Traversable, sim.CurrentDistance(agent), agent.Profile.Length));
                    }
                    else if (run.At >= 0 && run.Lane >= 0)
                    {
                        at.Add((run.Lane, run.Distance, trains.Lines[0].Profile.Length));
                    }
                }

                for (int a = 0; a < at.Count && overlap == null; a++)
                {
                    for (int b = a + 1; b < at.Count; b++)
                    {
                        if (at[a].lane != at[b].lane) continue;
                        bool apart = at[a].front <= at[b].front - at[b].length + 0.5f || at[b].front <= at[a].front - at[a].length + 0.5f;
                        if (!apart) overlap = $"tick {tick}: trains at {at[a].front} and {at[b].front} on lane {at[a].lane}";
                    }
                }
            }

            return (trains, sim, shared, overlap);
        }

        [Test]
        public void ADoubleTrackHasNoTwoWayBlocks()
        {
            // Lane keys are hashes: the reverse-lane bit is set in about half of them, so it cannot mark two-way track alone.
            TrafficNetwork network = StraightMetro();
            Assert.That(BusService.TwoWayBlocks(network), Is.Empty, "one-way tracks each way: shareable on moving blocks");
            Assert.That(BusService.SectionsOf(network), Is.Empty);
        }

        [Test]
        public void MetroTrainsFollowOneAnotherIntoABlockWithoutRunningIntoEachOther()
        {
            (BusService trains, TrafficSim _, bool shared, string overlap) = Run(25);
            Assert.That(trains.Lines[0].Profile.MovingBlockMargin, Is.EqualTo(MovingBlock.MarginMetres), "metro trains keep their braking distance");
            Assert.That(trains.Lines[0].Runs.TrueForAll(r => r.MovingBlock), Is.True);
            Assert.That(trains.Stats.NoRoute, Is.Zero);
            Assert.That(trains.Stats.StopCalls, Is.GreaterThanOrEqualTo(4), "the trains still go round");
            Assert.That(overlap, Is.Null);
            Assert.That(shared, Is.True, "a train follows the one ahead into its block, up behind it at the platform, instead of waiting for the whole block");
        }

        [Test]
        public void MovingBlockWorkingIsTheSameEveryRun()
        {
            (BusService first, TrafficSim firstSim, bool _, string _) = Run(10);
            (BusService second, TrafficSim secondSim, bool _, string _) = Run(10);
            Assert.That(second.Stats.StopCalls, Is.EqualTo(first.Stats.StopCalls));
            Assert.That(second.HeldBlocks, Is.EqualTo(first.HeldBlocks));
            for (int i = 0; i < first.Lines[0].Runs.Count; i++)
            {
                BusService.Run a = first.Lines[0].Runs[i], b = second.Lines[0].Runs[i];
                Assert.That(b.At, Is.EqualTo(a.At));
                Assert.That(b.Blocks, Is.EqualTo(a.Blocks));
                if (a.Agent >= 0) Assert.That(secondSim.CurrentDistance(secondSim.Agents[b.Agent]), Is.EqualTo(firstSim.CurrentDistance(firstSim.Agents[a.Agent])));
            }
        }
    }
}
