using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Kerbside loading in traffic (issue #182): a van or lorry unloading at the kerb with no
    /// loading bay stands in its lane, a standing obstacle the traffic behind queues at; loading
    /// bays keep it out of the lane; lorries keep to delivery windows. Saved with the traffic.
    /// </summary>
    public class KerbsideLoadingTests
    {
        static readonly int Second = SimConstants.TicksPerSecond;

        /// <summary>One lane east from A to B (200 m), then on to C (200 m).</summary>
        static (TrafficNetwork network, int first, int second) Street()
        {
            var b = new TrafficNetworkBuilder();
            int a = b.AddIntersection(new float3(0, 0, 0));
            int j = b.AddIntersection(new float3(200, 0, 0));
            int c = b.AddIntersection(new float3(400, 0, 0));
            int first = b.AddLane(LaneKind.Driving, a, j, new Polyline(new float3(0, 0, -1.75f), new float3(200, 0, -1.75f)), 14f, 1);
            int second = b.AddLane(LaneKind.Driving, j, c, new Polyline(new float3(200, 0, -1.75f), new float3(400, 0, -1.75f)), 14f, 2);
            b.AddTurn(first, second);
            return (b.Build(), first, second);
        }

        /// <summary>A lorry stopping 100 m along the first lane, standing there for <paramref name="standSeconds"/>, and a car behind it going on to C.</summary>
        static (TrafficSim sim, int lorry, int car) LorryAndCar(DetailMode detail, int standSeconds)
        {
            (TrafficNetwork network, int first, int second) = Street();
            var sim = new TrafficSim(network);
            sim.SetDetail(detail, default);
            int lorry = sim.AddTrip(TravelMode.Car, first, 10f, first, 100f, 0, AgentProfile.Truck);
            int car = sim.AddTrip(TravelMode.Car, first, 5f, second, 50f, (ulong)(20 * Second));
            sim.StandAtEnd = a => a.Id == lorry && standSeconds > 0 ? sim.Tick + (ulong)(standSeconds * Second) : 0;
            return (sim, lorry, car);
        }

        static void RunTo(TrafficSim sim, ulong to)
        {
            for (ulong t = sim.Tick + 1; t <= to; t++)
            {
                sim.Step(t);
            }
        }

        [TestCase(DetailMode.Everything)]
        [TestCase(DetailMode.Nothing)]
        public void AVehicleLoadingAtTheKerbBlocksTheLaneBehindIt(DetailMode detail)
        {
            (TrafficSim free, int _, int freeCar) = LorryAndCar(detail, 0);
            RunTo(free, (ulong)(60 * Second));
            Assert.That(free.Agents[freeCar].Arrived, Is.True, "with nobody standing, the car is through in under a minute");

            (TrafficSim sim, int lorry, int car) = LorryAndCar(detail, 120);
            RunTo(sim, (ulong)(60 * Second));
            TrafficAgent l = sim.Agents[lorry];
            TrafficAgent c = sim.Agents[car];
            Assert.That(l.Standing, Is.True);
            Assert.That(l.Finished, Is.False);
            Assert.That(l.CurrentSpeed, Is.EqualTo(0f));
            Assert.That(c.Finished, Is.False, "the car is held behind the lorry");
            Assert.That(c.Step, Is.EqualTo(0));
            Assert.That(sim.CurrentDistance(c), Is.LessThanOrEqualTo(100f - AgentProfile.Truck.Length + 0.01f));

            RunTo(sim, (ulong)(300 * Second));
            Assert.That(l.Arrived, Is.True);
            Assert.That(l.FinishTick, Is.GreaterThanOrEqualTo(l.StandingUntil));
            Assert.That(c.Arrived, Is.True, "once the lorry has gone, the car goes on");
            Assert.That(c.FinishTick, Is.GreaterThan(l.FinishTick));
        }

        [Test]
        public void StandingIsNotBeingStuck()
        {
            // An hour at the kerb is longer than a stuck vehicle is left on the road.
            (TrafficSim sim, int lorry, _) = LorryAndCar(DetailMode.Nothing, 60 * 60);
            RunTo(sim, (ulong)((TrafficSim.StuckTicks / Second + 120) * Second));
            Assert.That(sim.Agents[lorry].Standing, Is.True, "still loading, not taken off the road");
            Assert.That(sim.Agents[lorry].Finished, Is.False);
        }

        [Test]
        public void AStandingVehicleIsSavedAndOldSavesHaveNone()
        {
            (TrafficSim sim, int lorry, int car) = LorryAndCar(DetailMode.Everything, 120);
            RunTo(sim, (ulong)(60 * Second));
            ulong until = sim.Agents[lorry].StandingUntil;
            Assert.That(until, Is.GreaterThan(sim.Tick));

            byte[] now = Bytes(sim, TrafficSim.StateVersion);
            TrafficSim back;
            using (var r = new BinaryReader(new MemoryStream(now)))
            {
                back = TrafficSim.ReadState(r, sim.Network);
            }

            Assert.That(back.Agents[lorry].StandingUntil, Is.EqualTo(until));
            Assert.That(back.Agents[lorry].Standing, Is.True);
            Assert.That(Bytes(back, TrafficSim.StateVersion), Is.EqualTo(now), "read back, it writes the same bytes");

            // Both go on the same way.
            RunTo(sim, (ulong)(300 * Second));
            RunTo(back, (ulong)(300 * Second));
            Assert.That(back.Agents[lorry].FinishTick, Is.EqualTo(sim.Agents[lorry].FinishTick));
            Assert.That(back.Agents[car].FinishTick, Is.EqualTo(sim.Agents[car].FinishTick));

            // A version 9 save had nobody standing.
            (TrafficSim again, int lorry2, _) = LorryAndCar(DetailMode.Everything, 120);
            RunTo(again, (ulong)(60 * Second));
            using (var r = new BinaryReader(new MemoryStream(Bytes(again, 9))))
            {
                TrafficSim old = TrafficSim.ReadState(r, again.Network, 9);
                Assert.That(old.Agents[lorry2].StandingUntil, Is.EqualTo(0UL));
            }
        }

        static byte[] Bytes(TrafficSim sim, int layout)
        {
            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream))
            {
                sim.WriteState(w, layout);
            }

            return stream.ToArray();
        }

        // ------------------------------------------------------------ the freight carrier

        static TrafficNetwork Grid() => GridNetwork.Build(new GridNetwork.Options());

        static Shipment ToAShop(long id, long massKg) => new Shipment
        {
            Id = id, FromFirm = 0, ToFirm = -1, LinkId = -1, MassKg = massKg,
            From = new MapPoint(3, 50), To = new MapPoint(197, 150), Mode = TransportMode.Road,
        };

        /// <summary>Runs the carrier's shipment to delivery; returns the tick it was delivered, and whether a vehicle stood in its lane on the way.</summary>
        static (ulong delivered, bool stood) Deliver(TrafficFreightCarrier carrier, TrafficSim sim, ref ulong tick, ulong maxTicks)
        {
            var delivered = new List<long>();
            bool stood = false;
            while (tick < maxTicks && delivered.Count == 0)
            {
                sim.Step(++tick);
                foreach (int id in sim.Active)
                {
                    stood |= sim.Agents[id].Standing;
                }

                if (tick % (ulong)Second == 0)
                {
                    carrier.CollectDelivered(0, delivered);
                }
            }

            Assert.That(delivered.Count, Is.EqualTo(1), "delivered");
            return (tick, stood);
        }

        [Test]
        public void AVanAtAShopWithNoLoadingBayStandsInTheLaneWhileItUnloads()
        {
            TrafficSim sim = new TrafficSim(Grid());
            ulong tick = 0;
            var carrier = new TrafficFreightCarrier(() => sim, () => tick);
            carrier.Dispatch(ToAShop(1, 500));
            (ulong delivered, bool stood) = Deliver(carrier, sim, ref tick, (ulong)(60 * 60 * Second));
            Assert.That(stood, Is.True);
            Assert.That(carrier.Stats.KerbStands, Is.EqualTo(1));
            float handling = Deliveries.HandlingSeconds(new DeliveryLoad { Vehicle = DeliveryVehicle.Van, MassKg = 500 }, CargoClass.General, BayKind.Kerbside);
            Assert.That(carrier.Stats.KerbStandSeconds, Is.EqualTo(handling).Within(1.0));
            Assert.That(delivered, Is.GreaterThan((ulong)(handling * Second)));
            Assert.That(carrier.TrucksOnTheRoad, Is.EqualTo(0));
        }

        [Test]
        public void ALoadingBayKeepsTheVanOutOfTheLane()
        {
            TrafficSim sim = new TrafficSim(Grid());
            ulong tick = 0;
            var supply = new ParkingSupply();
            ParkingPlace zone = supply.Add(ParkingPlaceKind.Kerb, ParkingSupply.KerbKey(1, 0), 190, 150, 1);
            zone.Use = BayUse.Loading;
            zone.DriveLane = 0;
            var carrier = new TrafficFreightCarrier(() => sim, () => tick) { Parking = () => supply };
            carrier.Dispatch(ToAShop(1, 500));
            (_, bool stood) = Deliver(carrier, sim, ref tick, (ulong)(60 * 60 * Second));
            Assert.That(stood, Is.False);
            Assert.That(carrier.Stats.KerbStands, Is.EqualTo(0));
            Assert.That(carrier.Stats.AtLoadingZones, Is.EqualTo(1));
        }

        [TestCase(500L, false)]
        [TestCase(1_500L, true)]
        public void LorriesKeepToTheDeliveryWindowAndVansDoNot(long massKg, bool lorry)
        {
            TrafficSim sim = new TrafficSim(Grid());
            sim.SetDetail(DetailMode.Nothing, default);
            ulong tick = 0;
            const long six = 6 * 3_600_000L;
            const int msPerTick = 33; // about a calendar second each movement second
            var carrier = new TrafficFreightCarrier(() => sim, () => tick)
            {
                WindowAt = _ => new DeliveryWindow(7 * 60, 11 * 60),
                Calendar = () => (tick, six + (long)tick * msPerTick, msPerTick),
            };

            carrier.Dispatch(ToAShop(1, massKg));
            (ulong delivered, _) = Deliver(carrier, sim, ref tick, (ulong)(4 * 60 * 60 * Second));
            long deliveredMs = six + (long)delivered * msPerTick;
            if (lorry)
            {
                Assert.That(carrier.Stats.WindowWaits, Is.GreaterThan(0));
                Assert.That(deliveredMs, Is.GreaterThan(7 * 3_600_000L), "not before the window opens at seven");
            }
            else
            {
                Assert.That(carrier.Stats.WindowWaits, Is.EqualTo(0));
                Assert.That(deliveredMs, Is.LessThan(7 * 3_600_000L), "a van comes at once");
            }
        }
    }
}
