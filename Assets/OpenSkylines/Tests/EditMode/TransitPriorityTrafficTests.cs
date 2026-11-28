using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Transit priority in the traffic (#430): a tram brings its green forward at signals, and has right of way where there are none.</summary>
    public class TransitPriorityTrafficTests
    {
        const float Limit = 13.9f;

        /// <summary>Tram track west to east and a street south to north, crossing at the origin.</summary>
        static TrafficNetwork Crossing(out int junction, out int tramIn, out int tramOut, out int tramTurn, out int carTurn)
        {
            var b = new TrafficNetworkBuilder();
            junction = b.AddIntersection(float3.zero);
            int west = b.AddIntersection(new float3(-200f, 0f, 0f));
            int east = b.AddIntersection(new float3(200f, 0f, 0f));
            int south = b.AddIntersection(new float3(2f, 0f, -200f));
            int north = b.AddIntersection(new float3(2f, 0f, 200f));
            tramIn = b.AddLane(LaneKind.Tram, west, junction, new Polyline(new float3(-200f, 0f, 0f), new float3(-8f, 0f, 0f)), Limit, 1);
            tramOut = b.AddLane(LaneKind.Tram, junction, east, new Polyline(new float3(8f, 0f, 0f), new float3(200f, 0f, 0f)), Limit, 2);
            int carIn = b.AddLane(LaneKind.Driving, south, junction, new Polyline(new float3(2f, 0f, -200f), new float3(2f, 0f, -8f)), Limit, 3);
            int carOut = b.AddLane(LaneKind.Driving, junction, north, new Polyline(new float3(2f, 0f, 8f), new float3(2f, 0f, 200f)), Limit, 4);
            tramTurn = b.AddTurn(tramIn, tramOut);
            carTurn = b.AddTurn(carIn, carOut);
            return b.Build();
        }

        /// <summary>The tick the tram's trip ends.</summary>
        static ulong TramArrives(TrafficSim sim, int tramIn, int tramOut)
        {
            int tram = sim.AddTrip(TravelMode.Tram, tramIn, 10f, tramOut, 100f, 0);
            Assert.That(tram, Is.GreaterThanOrEqualTo(0), "the tram has a way");
            for (ulong tick = 1; tick < 180UL * (ulong)SimConstants.TicksPerSecond; tick++)
            {
                sim.Step(tick);
                if (sim.Agents[tram].Finished)
                {
                    Assert.That(sim.Agents[tram].Arrived, Is.True);
                    return tick;
                }
            }

            Assert.Fail("the tram never arrived");
            return 0;
        }

        static TrafficSim Signalled(bool priority, out int tramIn, out int tramOut)
        {
            TrafficNetwork network = Crossing(out int junction, out tramIn, out tramOut, out int tramTurn, out int carTurn);
            var plan = new SignalPlan();
            int green = 30 * SimConstants.TicksPerSecond;
            var cars = new SignalStage { GreenTicks = green };
            cars.Protected.Add(carTurn);
            var trams = new SignalStage { GreenTicks = green };
            trams.Protected.Add(tramTurn);
            plan.Stages.Add(cars); // the street first: the tram comes up to red
            plan.Stages.Add(trams);
            network.SetSignals(junction, plan);
            return new TrafficSim(network) { TransitSignalPriorityEnabled = priority };
        }

        [Test]
        public void ATramBringsItsGreenForwardAtSignals()
        {
            TrafficSim with = Signalled(true, out int tramIn, out int tramOut);
            ulong early = TramArrives(with, tramIn, tramOut);
            TrafficSim without = Signalled(false, out tramIn, out tramOut);
            ulong late = TramArrives(without, tramIn, tramOut);

            Assert.That(with.TransitServed.Preemptions, Is.GreaterThan(0), "the junction served the tram");
            Assert.That(without.TransitServed.Preemptions, Is.EqualTo(0));
            Assert.That(early + 10UL * (ulong)SimConstants.TicksPerSecond, Is.LessThan(late),
                "without priority the tram waits for the street's green to run out");
        }

        [Test]
        public void EachJunctionCanTurnItOffOrOnWhateverTheRules()
        {
            // The rules give priority, the junction none.
            TrafficSim off = Signalled(true, out int tramIn, out int tramOut);
            off.Network.SetTransitPriority(0, TransitPrioritySetting.Off);
            ulong late = TramArrives(off, tramIn, tramOut);
            Assert.That(off.TransitServed.Preemptions, Is.EqualTo(0), "no priority at a junction set to none");

            // The rules give none, the junction trams.
            TrafficSim on = Signalled(false, out tramIn, out tramOut);
            on.Network.SetTransitPriority(0, TransitPrioritySetting.Trams);
            ulong early = TramArrives(on, tramIn, tramOut);
            Assert.That(on.TransitServed.Preemptions, Is.GreaterThan(0), "a junction set to trams serves them");
            Assert.That(early, Is.LessThan(late));

            Assert.That(on.Delays.At(0, DelayGroup.Tram).count, Is.EqualTo(1), "the tram's wait is counted at the junction");
            Assert.That(on.Delays.At(0, DelayGroup.Tram).meanSeconds, Is.LessThan(off.Delays.At(0, DelayGroup.Tram).meanSeconds));
        }

        /// <summary>Three cars and then a bus on the street, all waiting at red; the tick each arrives, and the bus's id.</summary>
        static (ulong[] cars, ulong bus, TrafficSim sim) BusBehindCars(TransitPrioritySetting setting)
        {
            TrafficNetwork network = Crossing(out int junction, out _, out _, out int tramTurn, out int carTurn);
            var plan = new SignalPlan();
            var trams = new SignalStage { GreenTicks = 40 * SimConstants.TicksPerSecond };
            trams.Protected.Add(tramTurn);
            var cars = new SignalStage { GreenTicks = 30 * SimConstants.TicksPerSecond };
            cars.Protected.Add(carTurn);
            plan.Stages.Add(trams); // the street waits at red for the first 45 s
            plan.Stages.Add(cars);
            network.SetSignals(junction, plan);
            network.SetTransitPriority(junction, setting);

            var sim = new TrafficSim(network);
            int carIn = network.Turns[carTurn].FromLane, carOut = network.Turns[carTurn].ToLane;
            var ids = new int[3];
            for (int i = 0; i < 3; i++)
            {
                ids[i] = sim.AddTrip(TravelMode.Car, carIn, 5f, carOut, 100f, (ulong)(i * 2 * SimConstants.TicksPerSecond));
            }

            int bus = sim.AddTrip(TravelMode.Bus, carIn, 5f, carOut, 100f, (ulong)(8 * SimConstants.TicksPerSecond));
            Assert.That(bus, Is.GreaterThanOrEqualTo(0));
            var arrived = new ulong[3];
            ulong busArrived = 0;
            for (ulong tick = 1; tick < 180UL * (ulong)SimConstants.TicksPerSecond && (busArrived == 0 || System.Array.IndexOf(arrived, 0UL) >= 0); tick++)
            {
                sim.Step(tick);
                for (int i = 0; i < 3; i++)
                {
                    if (arrived[i] == 0 && sim.Agents[ids[i]].Finished) arrived[i] = tick;
                }

                if (busArrived == 0 && sim.Agents[bus].Finished) busArrived = tick;
            }

            Assert.That(busArrived, Is.GreaterThan(0UL), "the bus arrived");
            Assert.That(arrived, Has.No.Member(0UL), "every car arrived");
            return (arrived, busArrived, sim);
        }

        [Test]
        public void ABusInMixedTrafficJumpsTheQueueAtRedWhereTheJunctionHasQueueJumps()
        {
            (ulong[] cars, ulong bus, TrafficSim sim) = BusBehindCars(TransitPrioritySetting.TramsAndBuses);
            Assert.That(sim.QueueJumps, Is.EqualTo(1), "the bus went to the front of the queue");
            foreach (ulong car in cars)
            {
                Assert.That(bus, Is.LessThan(car), "the bus leaves first");
            }

            (cars, bus, sim) = BusBehindCars(TransitPrioritySetting.Auto);
            Assert.That(sim.QueueJumps, Is.EqualTo(0), "no queue jump where the junction has none");
            foreach (ulong car in cars)
            {
                Assert.That(bus, Is.GreaterThan(car), "the bus waits its turn behind the cars");
            }
        }

        [Test]
        public void ATramHasRightOfWayWhereThereAreNoSignals()
        {
            // A stop sign on the track: a tram with right of way does not stop for it.
            TrafficNetwork network = Crossing(out int junction, out int tramIn, out int tramOut, out _, out _);
            network.SetStopSigns(junction, new[] { tramIn });
            ulong first = TramArrives(new TrafficSim(network) { TramPriorityEnabled = true }, tramIn, tramOut);

            network = Crossing(out junction, out tramIn, out tramOut, out _, out _);
            network.SetStopSigns(junction, new[] { tramIn });
            ulong stopped = TramArrives(new TrafficSim(network) { TramPriorityEnabled = false }, tramIn, tramOut);
            Assert.That(first, Is.LessThan(stopped), "without right of way it stops at the line first");
        }
    }
}
