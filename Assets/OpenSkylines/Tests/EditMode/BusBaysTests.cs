using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using Unity.Mathematics;
using Lanes = OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Stops with several bays and bays off the carriageway (#194): a bus pulls
    /// in only where a bay is free, waits behind otherwise, and is let in first
    /// come first served; an off-street bay costs a pull-out after.
    /// </summary>
    public class BusBaysTests
    {
        static TrafficNetwork Avenue()
        {
            var input = new Lanes.NetworkInput();
            input.Nodes.Add(new Lanes.NetworkInput.Node { Position = float3.zero });
            float3[] ends = { new float3(300, 0, 0), new float3(-300, 0, 0) };
            for (int i = 0; i < ends.Length; i++)
            {
                input.Nodes.Add(new Lanes.NetworkInput.Node { Position = ends[i] });
                input.Segments.Add(new Lanes.NetworkInput.Segment
                {
                    Key = (ulong)(i + 1), Start = 0, End = i + 1, Curve = Bezier3.Line(float3.zero, ends[i]), Section = Lanes.RoadPresets.Get(Lanes.RoadPresets.Avenue),
                });
            }

            input.ShapeJunctions();
            return Lanes.TrafficNetworkAdapter.Build(Lanes.LaneNetworkBuilder.Build(input)).Network;
        }

        static readonly long Noon = GameCalendar.ToMilliseconds(2027, 4, 14, 12);

        static BusLineInput Line(int buses)
        {
            var line = new BusLineInput { Number = 1, Shape = LineShape.Loop, Timetable = Timetable.Every(120), Depot = (1, new float2(-280, 20)), Buses = buses };
            line.Stops.AddRange(new List<(long, float2)> { (2, new float2(-200, 12)), (3, new float2(200, 12)), (4, new float2(200, -12)), (5, new float2(-200, -12)) });
            return line;
        }

        /// <summary>Runs the line for some minutes, checking no stop ever has more buses in bays on one side than it has bays.</summary>
        static BusService Run(StopBerths first, int buses, int minutes, System.Action<BusService> each = null)
        {
            var sim = new TrafficSim(Avenue());
            var service = new BusService();
            service.SetBerths(new Dictionary<long, StopBerths> { [2] = first });
            service.Rebuild(sim, new[] { Line(buses) }, 0);
            ulong tick = 0;
            for (int i = 0; i < minutes * 60 * SimConstants.TicksPerSecond; i++)
            {
                sim.Step(++tick);
                service.Update(tick, Noon);
                var inBays = new Dictionary<long, int>();
                foreach (BusService.Run run in service.Lines[0].Runs)
                {
                    if (run.Bay < 0) continue;
                    Assert.That(run.Agent, Is.LessThan(0), "a bus in a bay stands");
                    Assert.That(run.Bay, Is.LessThan(first.Bays));
                    inBays[run.BaySide] = inBays.TryGetValue(run.BaySide, out int n) ? n + 1 : 1;
                }

                foreach (int n in inBays.Values) Assert.That(n, Is.LessThanOrEqualTo(first.Bays), "never more buses than bays");
                each?.Invoke(service);
            }

            return service;
        }

        [Test]
        public void AOneBayStopTakesOneBusAndTheNextWaitsBehind()
        {
            bool sawWaiting = false;
            BusService buses = Run(new StopBerths(1, false), 3, 20, s =>
            {
                foreach (BusService.Run run in s.Lines[0].Runs)
                {
                    if (!run.WaitingForBay) continue;
                    sawWaiting = true;
                    Assert.That(run.Agent, Is.LessThan(0), "it waits off the road's trips, doors shut");
                    Assert.That(s.StandBack(s.Lines[0], run), Is.GreaterThan(0f), "drawn behind the bus in the bay");
                }
            });

            Assert.That(sawWaiting, Is.True, "buses leaving the depot ten seconds apart find the terminus bay taken");
            Assert.That(buses.Stats.BayWaits, Is.GreaterThan(0));
            Assert.That(buses.Stats.BayWaitSeconds, Is.GreaterThan(0));
            Assert.That(buses.Stats.StreetSeconds, Is.GreaterThan(0), "kerbside: the bus stands in the lane");
            Assert.That(buses.Stats.StopCalls, Is.GreaterThanOrEqualTo(8), "the line keeps going round");
            Assert.That(buses.Stats.Lost, Is.EqualTo(0));
        }

        [Test]
        public void AThreeBayInterchangeTakesThreeBusesAtOnceAndTheyPullOutAfter()
        {
            int most = 0;
            bool pulledOut = false;
            BusService buses = Run(new StopBerths(3, true), 3, 20, s =>
            {
                (int standing, int _) = s.AtStop(2);
                most = math.max(most, standing);
                foreach (BusService.Run run in s.Lines[0].Runs)
                {
                    if (run.Bay >= 0 && run.BayStop == 2 && run.DwellSeconds >= StopBerths.PullOutSeconds) pulledOut = true;
                }
            });

            Assert.That(buses.Stats.BayWaits, Is.EqualTo(0), "three buses, three bays");
            Assert.That(most, Is.GreaterThanOrEqualTo(2), "several buses stand at once");
            Assert.That(pulledOut, Is.True, "off the carriageway a bus waits for a gap to pull out");
            Assert.That(buses.Stats.Lost, Is.EqualTo(0));
        }

        [Test]
        public void StopsWithoutBaysTakeAnyNumber()
        {
            BusService buses = Run(StopBerths.Unlimited, 3, 10);
            Assert.That(buses.Stats.BayWaits, Is.EqualTo(0));
            foreach (BusService.Run run in buses.Lines[0].Runs) Assert.That(run.Bay, Is.EqualTo(-1));
        }

        [Test]
        public void TheSameLineRunsTheSameTwice()
        {
            BusService a = Run(new StopBerths(1, false), 3, 15);
            BusService b = Run(new StopBerths(1, false), 3, 15);
            Assert.That((b.Stats.BayWaits, b.Stats.BayWaitSeconds, b.Stats.StopCalls), Is.EqualTo((a.Stats.BayWaits, a.Stats.BayWaitSeconds, a.Stats.StopCalls)));
        }
    }
}
