using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using SimConstants = OpenSkylines.Core.SimConstants;
using LaneKind = OpenSkylines.Core.Traffic.LaneKind;
using TrafficNetwork = OpenSkylines.Core.Traffic.TrafficNetwork;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Single-track lines with passing loops (#204): trains facing each other meet at the loop instead of waiting for good.</summary>
    public class PassingLoopTests
    {
        static string Single => RailPresets.DefaultId(RailKind.Commuter, 1, Electrification.Overhead, RailRules.Current);

        /// <summary>
        /// A single track from x = -700 to +700 with a passing loop between x = -300 and
        /// +300: the straight track and a second one bowed out through (0, 60).
        /// </summary>
        static TrafficNetwork LoopLine()
        {
            var input = new NetworkInput();
            float3[] at = { new float3(-700, 0, 0), new float3(-300, 0, 0), new float3(300, 0, 0), new float3(700, 0, 0), new float3(0, 0, 60) };
            foreach (float3 p in at) input.Nodes.Add(new NetworkInput.Node { Position = p });
            (int a, int b)[] segments = { (0, 1), (1, 2), (1, 4), (4, 2), (2, 3) };
            for (int i = 0; i < segments.Length; i++)
            {
                input.Segments.Add(new NetworkInput.Segment
                {
                    Key = (ulong)(i + 1), Start = segments[i].a, End = segments[i].b,
                    Curve = Bezier3.Line(at[segments[i].a], at[segments[i].b]), Section = RoadPresets.Get(Single),
                });
            }

            input.ShapeJunctions();
            return TrafficNetworkAdapter.Build(LaneNetworkBuilder.Build(input)).Network;
        }

        [Test]
        public void TheSingleTrackEitherSideOfTheLoopIsASectionAndTheLoopIsNot()
        {
            TrafficNetwork network = LoopLine();
            var sections = BusService.SectionsOf(network);
            foreach (Core.Traffic.Lane lane in network.Lanes.Where(l => l.Kind == LaneKind.Rail))
            {
                float x = (lane.Path.PointAt(0f).x + lane.Path.PointAt(lane.Length).x) * 0.5f;
                bool outside = math.abs(x) > 400f;
                Assert.That(sections.Contains(BusService.BlockOf(lane)), Is.EqualTo(outside),
                    $"lane {lane.Id} around x = {x:0}: {(outside ? "single track" : "a track of the loop")}");
            }
        }

        [Test]
        public void TwoTrainsFacingEachOtherMeetAtTheLoop()
        {
            TrafficNetwork network = LoopLine();
            var sim = new TrafficSim(network);
            var line = new BusLineInput
            {
                Number = 1, Shape = LineShape.Loop, Timetable = Timetable.Every(120), VehicleType = "commuter.emu4",
                Depot = (1, new float2(-680, 6)), Buses = 2, Powered = true,
            };
            // A terminus at each end of the line, and a station at the loop with a platform on each of its tracks.
            line.Stops.Add((2, new float2(-600, 6)));
            line.Stops.Add((3, new float2(-150, 15)));
            line.Stops.Add((4, new float2(600, 6)));
            Assert.That(BusService.Reachable(sim, line, out long from, out long to), Is.True, $"cut from {from} to {to}");

            var trains = new BusService();
            trains.Rebuild(sim, new[] { line }, 0);
            ulong tick = 0;
            bool metAtTheLoop = false;
            for (int i = 0; i < 40 * 60 * SimConstants.TicksPerSecond; i++)
            {
                sim.Step(++tick);
                trains.Update(tick, GameCalendar.ToMilliseconds(2027, 4, 14, 12));
                if (!metAtTheLoop)
                {
                    // Both standing or running within the loop at once, one on each track.
                    var inLoop = trains.Lines[0].Runs
                        .Select(r => r.Agent >= 0 && !sim.Agents[r.Agent].Finished && !sim.Network.IsTurnTraversable(sim.Agents[r.Agent].CurrentStep.Traversable)
                            ? sim.Agents[r.Agent].CurrentStep.Traversable
                            : r.Agent < 0 ? r.Lane : -1)
                        .Where(l => l >= 0 && !trains.IsSingleTrack(BusService.BlockOf(sim.Network.Lanes[l])))
                        .Select(l => BusService.BlockOf(sim.Network.Lanes[l]))
                        .ToList();
                    metAtTheLoop = inLoop.Count == 2 && inLoop[0] != inLoop[1];
                }
            }

            Assert.That(trains.Stats.NoRoute, Is.Zero);
            Assert.That(trains.Stats.Lost, Is.Zero);
            Assert.That(trains.Stats.StopCalls, Is.GreaterThanOrEqualTo(12), "both trains keep going round, passing at the loop");
            Assert.That(metAtTheLoop, Is.True, "the trains were in the loop together, on its two tracks");
        }
    }
}
