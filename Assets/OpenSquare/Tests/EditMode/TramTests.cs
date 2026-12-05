using System.Collections.Generic;
using NUnit.Framework;
using OpenSquare.Core;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Core.Traffic;
using OpenSquare.Core.Transit;
using OpenSquare.Simulation.Traffic;
using OpenSquare.Simulation.Transport;
using Unity.Mathematics;
using Lanes = OpenSquare.Core.Roads.Lanes;

namespace OpenSquare.Tests
{
    /// <summary>
    /// Trams on street track and trolleybuses under their wires, run by the
    /// bus service on lanes built from roads: track gauge, slopes, dead wires
    /// and the trolleybus battery.
    /// </summary>
    public class TramTests
    {
        // Noon on Wednesday 14 April 2027.
        static readonly long Noon = GameCalendar.ToMilliseconds(2027, 4, 14, 12);

        /// <summary>
        /// A straight street from x = -300 to x = 300 through a junction at 0,
        /// each half of its own cross-section, rising by <paramref name="rise"/>
        /// metres over its length.
        /// </summary>
        static TrafficNetwork Street(Lanes.CrossSection west, Lanes.CrossSection east, float rise = 0f)
        {
            var input = new Lanes.NetworkInput();
            input.Nodes.Add(new Lanes.NetworkInput.Node { Position = new float3(0, rise * 0.5f, 0) });
            input.Nodes.Add(new Lanes.NetworkInput.Node { Position = new float3(-300, 0, 0) });
            input.Nodes.Add(new Lanes.NetworkInput.Node { Position = new float3(300, rise, 0) });
            input.Segments.Add(new Lanes.NetworkInput.Segment
            {
                Key = 1, Start = 1, End = 0, Curve = Bezier3.Line(input.Nodes[1].Position, input.Nodes[0].Position), Section = west,
            });
            input.Segments.Add(new Lanes.NetworkInput.Segment
            {
                Key = 2, Start = 0, End = 2, Curve = Bezier3.Line(input.Nodes[0].Position, input.Nodes[2].Position), Section = east,
            });
            input.ShapeJunctions();
            return Lanes.TrafficNetworkAdapter.Build(Lanes.LaneNetworkBuilder.Build(input)).Network;
        }

        [Test]
        public void TheRoadsMenuOffersTheTramGaugeOnlyOnAStreetWithTramLines()
        {
            Lanes.CrossSection street = TramStreet();
            Assert.That(Lanes.RoadSupplements.HasTramLines(street), Is.True);
            Assert.That(Lanes.RoadSupplements.TramGaugeMm(street), Is.EqualTo(1435), "no gauge named: standard");

            Lanes.CrossSection lisbon = Lanes.RoadSupplements.WithTramGauge(street, 900);
            Assert.That(Lanes.RoadSupplements.TramGaugeMm(lisbon), Is.EqualTo(900));
            Assert.That(Lanes.RoadSupplements.TramGaugeMm(Lanes.RoadSupplements.WithTramGauge(lisbon, 1435)), Is.EqualTo(1435), "standard gauge is stored as none");
            Assert.That(street.TrackGaugeMm, Is.EqualTo(0), "the preset itself is not changed");

            Lanes.CrossSection plain = Lanes.RoadPresets.Get(Lanes.RoadPresets.TramTrack);
            Assert.That(Lanes.RoadSupplements.HasTramLines(plain), Is.False, "track of its own is the Tracks menu's");
            Assert.That(Lanes.RoadSupplements.WithTramGauge(plain, 900), Is.SameAs(plain));
            Assert.That(Lanes.RoadSupplements.HasTramLines(null), Is.False);
        }

        static Lanes.CrossSection TramStreet(int gaugeMm = 0) => Lanes.RoadPresets.Get(Lanes.RoadPresets.TramStreet).WithTrackGauge(gaugeMm);

        /// <summary>A line from a depot at the west end through stops on both kerbs (a loop: out on one side, back on the other).</summary>
        static BusLineInput Line(string vehicle, int vehicles)
        {
            var line = new BusLineInput { Number = 1, Shape = LineShape.Loop, Timetable = Timetable.Every(120), VehicleType = vehicle, Depot = (1, new float2(-290, 14)), Buses = vehicles };
            line.Stops.AddRange(new List<(long, float2)> { (2, new float2(-200, 12)), (3, new float2(200, 12)), (4, new float2(200, -12)), (5, new float2(-200, -12)) });
            return line;
        }

        static void Run(TrafficSim sim, BusService service, int minutes)
        {
            ulong tick = sim.Tick;
            for (int i = 0; i < minutes * 60 * SimConstants.TicksPerSecond; i++)
            {
                sim.Step(++tick);
                service.Update(tick, Noon);
            }
        }

        [Test]
        public void TramStreetsHaveTrackUnderTheWireThatOnlyTramsUse()
        {
            TrafficNetwork network = Street(TramStreet(), TramStreet());
            int track = 0;
            foreach (Lane lane in network.Lanes)
            {
                if (lane.Kind == LaneKind.Tram)
                {
                    track++;
                    Assert.That(lane.Wired, Is.True, "the contact wire runs over the track");
                    Assert.That(TrafficNetwork.Allows(lane.Kind, TravelMode.Car), Is.False);
                    Assert.That(TrafficNetwork.Allows(lane.Kind, TravelMode.Bus), Is.False);
                }
                else if (lane.Kind == LaneKind.Driving)
                {
                    Assert.That(lane.Wired, Is.False, "no trolleybus wires on a tram street");
                }
            }

            Assert.That(track, Is.EqualTo(4), "one track each way on both halves");
            foreach (Turn turn in network.Turns)
            {
                bool tram = network.Lanes[turn.FromLane].Kind == LaneKind.Tram;
                Assert.That(network.Lanes[turn.ToLane].Kind == LaneKind.Tram, Is.EqualTo(tram), "track joins only track");
            }
        }

        [Test]
        public void TramsLeaveTheDepotOnTheirTrackAndCallAtTheStopsBesideIt()
        {
            var sim = new TrafficSim(Street(TramStreet(), TramStreet()));
            var trams = new BusService();
            trams.Rebuild(sim, new[] { Line("tram.lowfloor", 2) }, 0);
            BusService.Line line = trams.Lines[0];
            Assert.That(line.Mode, Is.EqualTo(TransitMode.Tram));
            Assert.That(line.Depot.Reachable, Is.True);
            foreach (BusService.Point p in line.Round)
            {
                Assert.That(p.Reachable, Is.True, "every stop is beside the track");
                Assert.That(sim.Network.Lanes[p.Lane].Kind, Is.EqualTo(LaneKind.Tram));
            }

            var seen = new HashSet<int>();
            ulong tick = 0;
            for (int i = 0; i < 15 * 60 * SimConstants.TicksPerSecond; i++)
            {
                sim.Step(++tick);
                trams.Update(tick, Noon);
                foreach (int id in sim.Active)
                {
                    TrafficAgent agent = sim.Agents[id];
                    Assert.That(agent.Mode, Is.EqualTo(TravelMode.Tram));
                    if (seen.Add(id))
                    {
                        Assert.That(agent.Profile.Length, Is.GreaterThanOrEqualTo(29f), "a 30 m tram takes 30 m of track");
                        foreach (RouteStep step in agent.Route.Steps)
                        {
                            if (!sim.Network.IsTurnTraversable(step.Traversable))
                            {
                                Assert.That(sim.Network.Lanes[step.Traversable].Kind, Is.EqualTo(LaneKind.Tram), "trams never leave the track");
                            }
                        }
                    }
                }
            }

            Assert.That(trams.Stats.StopCalls, Is.GreaterThanOrEqualTo(6));
            Assert.That(trams.Stats.NoRoute, Is.EqualTo(0));
            Assert.That(trams.Stats.Lost, Is.EqualTo(0));
        }

        [Test]
        public void AMetreGaugeTramRunsOnlyOnMetreGaugeTrack()
        {
            var standard = new TrafficSim(Street(TramStreet(), TramStreet()));
            var hill = new BusService();
            hill.Rebuild(standard, new[] { Line("tram.hill", 1) }, 0);
            Assert.That(hill.Lines[0].Round.TrueForAll(p => !p.Reachable), Is.True, "no metre-gauge track to stop on");

            var metre = new TrafficSim(Street(TramStreet(1000), TramStreet(1000)));
            hill = new BusService();
            hill.Rebuild(metre, new[] { Line("tram.hill", 1) }, 0);
            Assert.That(hill.Lines[0].Round.TrueForAll(p => p.Reachable), Is.True);
            Run(metre, hill, 10);
            Assert.That(hill.Stats.StopCalls, Is.GreaterThanOrEqualTo(3));

            var lowFloor = new BusService();
            var metre2 = new TrafficSim(Street(TramStreet(1000), TramStreet(1000)));
            lowFloor.Rebuild(metre2, new[] { Line("tram.lowfloor", 1) }, 0);
            Assert.That(lowFloor.Lines[0].Round.TrueForAll(p => !p.Reachable), Is.True, "a standard-gauge tram does not fit metre-gauge track");
        }

        [Test]
        public void OnlyTheHillTramClimbsASteepStreet()
        {
            // 60 m up over 600 m: 10 %, more than a low-floor tram's 8 %, less than the hill tram's 13.5 %.
            TrafficNetwork steep = Street(TramStreet(1000), TramStreet(1000), rise: 60f);
            foreach (Lane lane in steep.Lanes)
            {
                if (lane.Kind == LaneKind.Tram)
                {
                    Assert.That(lane.GradePermille, Is.InRange(90, 110));
                }
            }

            var hill = new BusService();
            var sim = new TrafficSim(steep);
            hill.Rebuild(sim, new[] { Line("tram.hill", 1) }, 0);
            Run(sim, hill, 10);
            Assert.That(hill.Stats.StopCalls, Is.GreaterThanOrEqualTo(3));

            TrafficNetwork steepStandard = Street(TramStreet(), TramStreet(), rise: 60f);
            var modern = new BusService();
            modern.Rebuild(new TrafficSim(steepStandard), new[] { Line("tram.lowfloor", 1) }, 0);
            Assert.That(modern.Lines[0].Round.TrueForAll(p => !p.Reachable), Is.True, "too steep for a low-floor tram");
        }

        [Test]
        public void TramsStandWhileTheWiresAreDead()
        {
            var sim = new TrafficSim(Street(TramStreet(), TramStreet()));
            var trams = new BusService();
            BusLineInput input = Line("tram.lowfloor", 2);
            input.Powered = false;
            trams.Rebuild(sim, new[] { input }, 0);
            Run(sim, trams, 5);
            Assert.That(trams.Stats.StopCalls, Is.EqualTo(0));
            Assert.That(trams.Stats.NoPower, Is.GreaterThan(0));
            Assert.That(trams.Running, Is.EqualTo(0));

            trams.SetPowered(1, true);
            Run(sim, trams, 5);
            Assert.That(trams.Stats.StopCalls, Is.GreaterThan(0), "they set off once the power is back");
        }

        [Test]
        public void TrolleybusesRunUnderTheWiresAndOnTheirBatteryBeyondThem()
        {
            Lanes.CrossSection wired = Lanes.RoadPresets.Get(Lanes.RoadPresets.TrolleybusAvenue);
            Lanes.CrossSection plain = wired.WithOverhead(Lanes.OverheadWires.Trolleybus, false);

            // Wires all the way: no battery needed.
            var sim = new TrafficSim(Street(wired, wired));
            var service = new BusService();
            service.Rebuild(sim, new[] { Line("trolleybus.standard", 2) }, 0);
            Assert.That(service.Lines[0].Mode, Is.EqualTo(TransitMode.Trolleybus));
            Run(sim, service, 10);
            Assert.That(service.Stats.StopCalls, Is.GreaterThanOrEqualTo(4));
            Assert.That(service.Stats.BatteryLegs, Is.EqualTo(0));
            Assert.That(service.Lines[0].Runs.TrueForAll(r => r.Battery.ChargeMetres == r.Battery.RangeMetres), Is.True);

            // Wires on the west half only: the stops in the east are reached on the battery.
            sim = new TrafficSim(Street(wired, plain));
            service = new BusService();
            service.Rebuild(sim, new[] { Line("trolleybus.standard", 1) }, 0);
            Run(sim, service, 10);
            Assert.That(service.Stats.StopCalls, Is.GreaterThanOrEqualTo(3));
            Assert.That(service.Stats.BatteryLegs, Is.GreaterThan(0));
            Assert.That(service.Stats.NoRoute, Is.EqualTo(0));

            // Dead wires: the whole round on the battery.
            sim = new TrafficSim(Street(wired, wired));
            service = new BusService();
            BusLineInput dead = Line("trolleybus.standard", 1);
            dead.Powered = false;
            service.Rebuild(sim, new[] { dead }, 0);
            Run(sim, service, 10);
            Assert.That(service.Stats.StopCalls, Is.GreaterThanOrEqualTo(3));
            Assert.That(service.Lines[0].Runs[0].Battery.ChargeMetres, Is.LessThan(service.Lines[0].Runs[0].Battery.RangeMetres));
        }

        [Test]
        public void DieselBusesStillRunAnywhere()
        {
            Lanes.CrossSection wired = Lanes.RoadPresets.Get(Lanes.RoadPresets.TrolleybusAvenue);
            var sim = new TrafficSim(Street(wired, wired.WithOverhead(Lanes.OverheadWires.Trolleybus, false)));
            var service = new BusService();
            BusLineInput input = Line("bus.city", 1);
            input.Powered = false;
            service.Rebuild(sim, new[] { input }, 0);
            Assert.That(service.Lines[0].Powered, Is.True, "a diesel bus needs no wire");
            Run(sim, service, 10);
            Assert.That(service.Stats.StopCalls, Is.GreaterThanOrEqualTo(3));
            Assert.That(service.Stats.NoPower, Is.EqualTo(0));
        }
    }
}
