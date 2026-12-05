using System.Collections.Generic;
using NUnit.Framework;
using OpenSquare.Commands;
using OpenSquare.Core;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Saving;
using OpenSquare.Core.Traffic;
using OpenSquare.Core.Transit;
using OpenSquare.Core.Transport;
using OpenSquare.Simulation.Roads;
using OpenSquare.Simulation.Traffic;
using OpenSquare.Simulation.Transport;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Lanes = OpenSquare.Core.Roads.Lanes;

namespace OpenSquare.Tests
{
    /// <summary>Car trips through the parking supply, on lanes built from roads by the road code.</summary>
    public class ParkingTrafficTests
    {
        /// <summary>A crossroads at the origin, arms 200 m long east, west, north and south, with parking on both kerbs.</summary>
        static TrafficNetwork Street(string preset = Lanes.RoadPresets.LocalStreetParking)
        {
            var input = new Lanes.NetworkInput();
            input.Nodes.Add(new Lanes.NetworkInput.Node { Position = float3.zero });
            float3[] ends = { new float3(200, 0, 0), new float3(0, 0, 200), new float3(-200, 0, 0), new float3(0, 0, -200) };
            for (int i = 0; i < ends.Length; i++)
            {
                input.Nodes.Add(new Lanes.NetworkInput.Node { Position = ends[i] });
                input.Segments.Add(new Lanes.NetworkInput.Segment
                {
                    Key = (ulong)(i + 1), Start = 0, End = i + 1, Curve = Bezier3.Line(float3.zero, ends[i]), Section = Lanes.RoadPresets.Get(preset),
                });
            }

            input.ShapeJunctions();
            return Lanes.TrafficNetworkAdapter.Build(Lanes.LaneNetworkBuilder.Build(input)).Network;
        }

        static readonly List<(long, TransportFacility)> NoCarParks = new List<(long, TransportFacility)>();

        static ulong Run(TrafficSim sim, ParkingTraffic parking, ulong tick, int ticks)
        {
            for (int i = 0; i < ticks; i++)
            {
                sim.Step(++tick);
                parking.Update(tick);
            }

            return tick;
        }

        static ulong Minutes(int m) => (ulong)(m * 60 * SimConstants.TicksPerSecond);

        [Test]
        public void KerbsOfAStreetWithParkingHoldOneCarEveryFiveAndAHalfMetres()
        {
            var sim = new TrafficSim(Street());
            var parking = new ParkingTraffic();
            parking.Rebuild(sim, NoCarParks, TransportRules.Default());
            int expected = 0;
            foreach (Lane lane in sim.Network.Lanes)
            {
                if (lane.Kind == LaneKind.Parking) expected += ParkingSupply.KerbSpaces(lane.Length);
            }

            Assert.That(expected, Is.GreaterThan(200), "eight kerbs of about 190 m");
            Assert.That(parking.Supply.CapacityOf(ParkingPlaceKind.Kerb), Is.EqualTo(expected));
            foreach (ParkingPlace p in parking.Supply.Places)
            {
                Assert.That(p.Reachable, Is.True, "every stretch is reached from the lane beside it");
                Assert.That(p.Capacity, Is.InRange(1, ParkingSupply.KerbChunkSpaces));
            }

            var plain = new ParkingTraffic();
            plain.Rebuild(new TrafficSim(Street(Lanes.RoadPresets.LocalStreet)), NoCarParks, TransportRules.Default());
            Assert.That(plain.Supply.Capacity, Is.EqualTo(0), "a street without parking lanes has no kerb bays");
        }

        [Test]
        public void CarsParkNearWhereTheyGoTheDriversWalkOnAndTheCarsLeaveAfterTheirStay()
        {
            var sim = new TrafficSim(Street());
            var parking = new ParkingTraffic();
            parking.Rebuild(sim, NoCarParks, TransportRules.Default());
            for (int i = 0; i < 12; i++)
            {
                Assert.That(parking.AddCarTrip(new float2(-180, 0), new float2(20 + i * 12, 15), (ulong)i * 30, Minutes(30)), Is.GreaterThanOrEqualTo(0));
            }

            Assert.That(parking.Supply.Reserved, Is.EqualTo(12), "each trip holds a bay before it leaves");
            ulong tick = Run(sim, parking, 0, (int)Minutes(5));
            Assert.That(parking.Stats.Parked, Is.EqualTo(12));
            Assert.That(parking.Supply.Parked, Is.EqualTo(12));
            Assert.That(parking.Supply.Reserved, Is.EqualTo(0));
            Assert.That(parking.Stats.WalksStarted, Is.EqualTo(12), "every driver walks to the door");
            foreach (ParkingPlace p in parking.Supply.Places)
            {
                if (p.Parked > 0) Assert.That(p.X, Is.GreaterThan(-30), "parked near where they went, on the east arm");
            }

            Run(sim, parking, tick, (int)Minutes(31));
            Assert.That(parking.Supply.Parked, Is.EqualTo(0), "after half an hour they have all gone");
            Assert.That(parking.Stats.Left, Is.EqualTo(12));
            Assert.That(parking.Stats.FeesCents, Is.EqualTo(0), "kerbs are free by default");
        }

        [Test]
        public void CarsUseTheCarParkAtTheirDoorAndPayItsCharge()
        {
            var sim = new TrafficSim(Street());
            // A surface car park north of the street, its entrance facing it.
            var lot = new TransportFacility { Type = new FixedString64Bytes("parking.surface"), Position = new float3(100, 0, 30), Yaw = math.PI, Levels = 1 };
            var parking = new ParkingTraffic();
            parking.Rebuild(sim, new List<(long, TransportFacility)> { (77, lot) }, TransportRules.Default());
            ParkingPlace carPark = parking.Supply.ByKey(77);
            Assert.That(carPark, Is.Not.Null);
            Assert.That(carPark.Capacity, Is.EqualTo(24));
            Assert.That(carPark.Reachable, Is.True);

            for (int i = 0; i < 30; i++)
            {
                Assert.That(parking.AddCarTrip(new float2(-190, 0), new float2(100, 20), (ulong)(i * 20), Minutes(60)), Is.GreaterThanOrEqualTo(0));
            }

            Assert.That(carPark.Reserved, Is.EqualTo(24), "its entrance is the nearest bay to where they go");
            Assert.That(parking.Supply.Reserved, Is.EqualTo(30), "the last six take the kerb");
            Run(sim, parking, 0, (int)Minutes(30));
            Assert.That(carPark.Parked, Is.EqualTo(24));
            Run(sim, parking, Minutes(30), (int)Minutes(45));
            Assert.That(parking.Stats.FeesCents, Is.EqualTo(24 * 100), "an hour each at €1, the kerbs free");
        }

        [Test]
        public void TheSameTripsGiveTheSameParkingEveryRun()
        {
            string Play()
            {
                var sim = new TrafficSim(Street());
                var parking = new ParkingTraffic();
                parking.Rebuild(sim, NoCarParks, TransportRules.Default());
                var random = new Random(42);
                for (int i = 0; i < 80; i++)
                {
                    parking.AddCarTrip(new float2(random.NextFloat(-190, 190), 0), new float2(random.NextFloat(-190, 190), 10),
                        (ulong)random.NextInt(0, 3000), Minutes(random.NextInt(5, 20)));
                }

                Run(sim, parking, 0, (int)Minutes(12));
                var sb = new System.Text.StringBuilder();
                foreach (ParkingPlace p in parking.Supply.Places) sb.Append(p.Parked).Append(',');
                sb.Append(parking.Stats.Parked).Append('/').Append(parking.Stats.Left).Append('/').Append(sim.Stats.Arrived);
                return sb.ToString();
            }

            Assert.That(Play(), Is.EqualTo(Play()));
        }

        [Test]
        public void ParkedCarsStayWhenTheRoadsAreRebuilt()
        {
            TrafficNetwork network = Street();
            var sim = new TrafficSim(network);
            var parking = new ParkingTraffic();
            parking.Rebuild(sim, NoCarParks, TransportRules.Default());
            for (int i = 0; i < 6; i++)
            {
                parking.AddCarTrip(new float2(-190, 0), new float2(150, 10), 0, Minutes(60));
            }

            for (int i = 0; i < 4; i++)
            {
                parking.AddCarTrip(new float2(190, 0), new float2(-150, 10), Minutes(4), Minutes(60));
            }

            ulong tick = Run(sim, parking, 0, (int)Minutes(3));
            Assert.That(parking.Supply.Parked, Is.EqualTo(6));
            Assert.That(parking.Supply.Reserved, Is.EqualTo(4), "four cars still to leave hold their bays");

            TrafficSim rebuilt = TrafficSim.Rebuild(sim, Street());
            parking.Rebuild(rebuilt, NoCarParks, TransportRules.Default());
            Assert.That(parking.Supply.Parked, Is.EqualTo(6));
            Assert.That(parking.Supply.Reserved, Is.EqualTo(4));
            Run(rebuilt, parking, tick, (int)Minutes(6));
            Assert.That(parking.Supply.Parked, Is.EqualTo(10));
        }

        /// <summary>The street with district 1 east of x = 0 and the given kerb rules there (issue #183).</summary>
        static (TrafficSim sim, ParkingTraffic parking) Zoned(ParkingZoneRules rules)
        {
            var sim = new TrafficSim(Street());
            var parking = new ParkingTraffic { DistrictAt = (x, z) => x > 0 ? (byte)1 : (byte)0 };
            parking.Zones.Set(1, rules);
            parking.Rebuild(sim, NoCarParks, TransportRules.Default());
            int zoned = 0;
            foreach (ParkingPlace p in parking.Supply.Places)
            {
                if (p.District == 1 && p.Zoned) zoned++;
            }

            Assert.That(zoned, Is.GreaterThan(0), "the east arm's kerbs are in the district");
            return (sim, parking);
        }

        [Test]
        public void VisitorsDoNotParkOnAResidentsOnlyKerb()
        {
            (TrafficSim sim, ParkingTraffic parking) = Zoned(new ParkingZoneRules(ParkingZoneRules.CityFee, 0, ParkingPermits.ResidentsOnly, 3_000));
            for (int i = 0; i < 8; i++)
            {
                Assert.That(parking.AddCarTrip(new float2(-180, 0), new float2(60 + i * 12, 15), (ulong)i * 30, Minutes(30)), Is.GreaterThanOrEqualTo(0));
            }

            Run(sim, parking, 0, (int)Minutes(5));
            Assert.That(parking.Stats.Parked, Is.GreaterThan(0), "they parked outside the district");
            foreach (ParkingPlace p in parking.Supply.Places)
            {
                if (p.Parked > 0) Assert.That(p.District, Is.Not.EqualTo((byte)1), "never in the residents' zone");
            }

            Assert.That(parking.Zones.Stats.SkippedPermits, Is.GreaterThan(0));
        }

        [Test]
        public void ATimeLimitShorterThanTheStayTurnsDriversAway()
        {
            (TrafficSim sim, ParkingTraffic parking) = Zoned(new ParkingZoneRules(ParkingZoneRules.CityFee, 30, ParkingPermits.None));
            for (int i = 0; i < 6; i++)
            {
                parking.AddCarTrip(new float2(-180, 0), new float2(60 + i * 12, 15), (ulong)i * 30, Minutes(60));
            }

            // A short errand keeps to the limit and may park there.
            parking.AddCarTrip(new float2(-180, 0), new float2(100, 15), 200, Minutes(20));
            Run(sim, parking, 0, (int)Minutes(5));
            int inDistrict = 0;
            foreach (ParkingPlace p in parking.Supply.Places)
            {
                if (p.District == 1) inDistrict += p.Parked;
            }

            Assert.That(inDistrict, Is.EqualTo(1), "only the short errand parked in the district");
            Assert.That(parking.Zones.Stats.SkippedTimeLimit, Is.GreaterThan(0));
        }

        [Test]
        public void AZoneChargesItsOwnPriceOnTheKerb()
        {
            (TrafficSim sim, ParkingTraffic parking) = Zoned(new ParkingZoneRules(300, 0, ParkingPermits.None));
            for (int i = 0; i < 8; i++)
            {
                parking.AddCarTrip(new float2(-180, 0), new float2(60 + i * 12, 15), (ulong)i * 30, Minutes(60));
            }

            ulong tick = Run(sim, parking, 0, (int)Minutes(5));
            int charged = 0;
            foreach (ParkingPlace p in parking.Supply.Places)
            {
                if (p.District == 1 && p.Zoned) charged += p.Parked;
            }

            Assert.That(charged, Is.GreaterThan(0));
            Run(sim, parking, tick, (int)Minutes(60));
            Assert.That(parking.Stats.FeesCents, Is.EqualTo(charged * 300L), "an hour each at €3 in the district, the rest free");
        }
    }

    /// <summary>Electric cars on the road: their batteries, the kerb chargers they choose, and running flat.</summary>
    public class EvTrafficTests
    {
        /// <summary>
        /// A crossroads at the origin, arms 200 m long east, west, north and south, with parking
        /// on both kerbs; <paramref name="chargerArms"/> (0 east, 1 north, 2 west, 3 south) also
        /// have two charging bays per 100 m with <paramref name="kind"/> chargers.
        /// </summary>
        static TrafficNetwork Street(ChargerKind kind, params int[] chargerArms)
        {
            var input = new Lanes.NetworkInput();
            input.Nodes.Add(new Lanes.NetworkInput.Node { Position = float3.zero });
            float3[] ends = { new float3(200, 0, 0), new float3(0, 0, 200), new float3(-200, 0, 0), new float3(0, 0, -200) };
            for (int i = 0; i < ends.Length; i++)
            {
                Lanes.CrossSection section = Lanes.RoadPresets.Get(Lanes.RoadPresets.LocalStreetParking);
                if (System.Array.IndexOf(chargerArms, i) >= 0)
                {
                    KerbParking kerb = KerbParking.Of(ParkingLayout.Parallel).With(BayUse.EvCharging, 2);
                    kerb.Charger = kind;
                    section.Kerb = kerb;
                }

                input.Nodes.Add(new Lanes.NetworkInput.Node { Position = ends[i] });
                input.Segments.Add(new Lanes.NetworkInput.Segment
                {
                    Key = (ulong)(i + 1), Start = 0, End = i + 1, Curve = Bezier3.Line(float3.zero, ends[i]), Section = section,
                });
            }

            input.ShapeJunctions();
            return Lanes.TrafficNetworkAdapter.Build(Lanes.LaneNetworkBuilder.Build(input)).Network;
        }

        static readonly List<(long, TransportFacility)> NoCarParks = new List<(long, TransportFacility)>();

        static ulong Minutes(int m) => (ulong)(m * 60 * SimConstants.TicksPerSecond);

        static ulong Run(TrafficSim sim, ParkingTraffic parking, ulong tick, ulong ticks)
        {
            for (ulong i = 0; i < ticks; i++)
            {
                sim.Step(++tick);
                parking.Update(tick);
            }

            return tick;
        }

        static EvCar Car(ParkingTraffic parking, int permille)
        {
            EvCar car = parking.Fleet.Add(TransportRules.Default());
            car.ChargeWh = car.CapacityWh * permille / 1000;
            car.State = EvState.Driving;
            return car;
        }

        [SetUp]
        [TearDown]
        public void ResetGrid() => ChargingGrid.Clear();

        [Test]
        public void ALowCarPlugsInNearWhereItGoesAndPaysForTheEnergy()
        {
            var sim = new TrafficSim(Street(ChargerKind.AcFast, 0));
            var parking = new ParkingTraffic();
            parking.Rebuild(sim, NoCarParks, TransportRules.Default());
            Assert.That(parking.Supply.BaysFor(BayUse.EvCharging), Is.GreaterThan(0));

            EvCar car = Car(parking, 300);
            int agent = parking.AddCarTrip(new float2(-180, 0), new float2(150, 15), 0, Minutes(60), car);
            Assert.That(agent, Is.GreaterThanOrEqualTo(0));
            Assert.That(parking.IsElectric(agent), Is.True);

            ulong tick = Run(sim, parking, 0, Minutes(5));
            Assert.That(car.State, Is.EqualTo(EvState.Charging));
            Assert.That(parking.CarsCharging, Is.EqualTo(1));
            Assert.That(ChargingGrid.TotalWatts, Is.EqualTo(11_000), "a car on a 22 kW post draws its onboard charger's 11 kW");
            long before = car.ChargeWh;

            Run(sim, parking, tick, Minutes(61));
            Assert.That(car.State, Is.EqualTo(EvState.Idle));
            Assert.That(car.ChargeWh - before, Is.EqualTo(11_000).Within(10), "an hour at 11 kW");
            Assert.That(parking.Fleet.Stats.DestinationCharges, Is.EqualTo(1));
            Assert.That(parking.Fleet.Stats.FeesCents, Is.EqualTo(385), "11 kWh at €0.35");
            Assert.That(ChargingGrid.TotalWatts, Is.Zero, "unplugged when it leaves");
        }

        [Test]
        public void AWellChargedCarTakesAnOrdinaryBay()
        {
            var sim = new TrafficSim(Street(ChargerKind.AcFast, 0));
            var parking = new ParkingTraffic();
            parking.Rebuild(sim, NoCarParks, TransportRules.Default());
            EvCar car = Car(parking, 900);
            parking.AddCarTrip(new float2(-180, 0), new float2(150, 15), 0, Minutes(30), car);
            Run(sim, parking, 0, Minutes(5));
            Assert.That(car.State, Is.EqualTo(EvState.Parked));
            Assert.That(parking.CarsCharging, Is.Zero);
            Assert.That(car.ChargeWh, Is.LessThan(car.CapacityWh * 900 / 1000), "the drive used some charge");
        }

        [Test]
        public void ACarWithoutTheRangeAndNoChargerRunsFlatAndIsRecovered()
        {
            var sim = new TrafficSim(Street(ChargerKind.AcFast));
            var parking = new ParkingTraffic();
            parking.Rebuild(sim, NoCarParks, TransportRules.Default());
            EvCar car = Car(parking, 0);
            car.ChargeWh = 36;   // 200 m at 180 Wh/km

            Assert.That(parking.AddCarTrip(new float2(-180, 0), new float2(150, 15), 0, Minutes(30), car), Is.GreaterThanOrEqualTo(0));
            Assert.That(parking.Supply.Reserved, Is.Zero, "it never reaches a bay, so holds none");
            ulong tick = Run(sim, parking, 0, Minutes(5));
            Assert.That(parking.Fleet.Stats.Stranded, Is.EqualTo(1));
            Assert.That(car.State, Is.EqualTo(EvState.Stranded));
            Assert.That(car.ChargeWh, Is.Zero);
            Assert.That(car.MetresDriven, Is.InRange(150, 210));

            Run(sim, parking, tick, ParkingTraffic.RecoveryTicks);
            Assert.That(car.State, Is.EqualTo(EvState.Idle));
            Assert.That(car.Permille, Is.EqualTo(300));
        }

        [Test]
        public void ACarWithoutTheRangeStopsAtAChargerOnTheWayAndCarriesOn()
        {
            var sim = new TrafficSim(Street(ChargerKind.DcFast, 1));
            var parking = new ParkingTraffic();
            parking.Rebuild(sim, NoCarParks, TransportRules.Default());
            EvCar car = Car(parking, 0);
            car.ChargeWh = 60;   // 333 m: enough to the north arm's chargers, not to the far east

            parking.AddCarTrip(new float2(-180, 0), new float2(190, 15), 0, Minutes(30), car);
            ulong tick = Run(sim, parking, 0, Minutes(5));
            Assert.That(parking.Fleet.Stats.ChargingStops, Is.EqualTo(1));
            Assert.That(car.State, Is.EqualTo(EvState.Charging));

            Run(sim, parking, tick, Minutes(75));
            Assert.That(parking.Fleet.Stats.Stranded, Is.Zero);
            Assert.That(car.State, Is.EqualTo(EvState.Parked), "charged, then on to where it was going");
            Assert.That(car.Permille, Is.InRange(600, 700), "an hour on 50 kW, the longest a DC bay allows: 50 kWh");
            Assert.That(parking.Fleet.Stats.PublicWh, Is.EqualTo(50_000).Within(10));
        }

        [Test]
        public void ChargersWithoutPowerAreNotChosen()
        {
            var sim = new TrafficSim(Street(ChargerKind.AcFast, 0));
            var parking = new ParkingTraffic();
            parking.Rebuild(sim, NoCarParks, TransportRules.Default());
            var dead = new List<long>();
            foreach (ParkingPlace p in parking.Supply.Places)
            {
                if (p.Use == BayUse.EvCharging) dead.Add(p.LaneKey);
            }

            ChargingGrid.SetPower(dead);
            EvCar car = Car(parking, 300);
            parking.AddCarTrip(new float2(-180, 0), new float2(150, 15), 0, Minutes(30), car);
            Run(sim, parking, 0, Minutes(5));
            Assert.That(car.State, Is.EqualTo(EvState.Parked));
            Assert.That(parking.Fleet.Stats.NoFreeCharger, Is.EqualTo(1), "it wanted one: unmet demand");
        }

        [Test]
        public void ElectricTrafficReplaysTheSame()
        {
            string Play()
            {
                ChargingGrid.Clear();
                var sim = new TrafficSim(Street(ChargerKind.AcSlow, 0, 2));
                var parking = new ParkingTraffic();
                TransportRules rules = TransportRules.Default();
                parking.Rebuild(sim, NoCarParks, rules);
                var random = new Random(7);
                for (int i = 0; i < 60; i++)
                {
                    ulong depart = (ulong)random.NextInt(0, 3000);
                    EvCar car = random.NextInt(0, 2) == 0 ? parking.Fleet.Take(depart, random.NextUInt(), rules, true) : null;
                    if (car != null) car.ChargeWh = car.CapacityWh * random.NextInt(0, 600) / 1000;
                    parking.AddCarTrip(new float2(random.NextFloat(-190, 190), 0), new float2(random.NextFloat(-190, 190), 10), depart, Minutes(random.NextInt(5, 20)), car);
                }

                Run(sim, parking, 0, Minutes(30));
                var sb = new System.Text.StringBuilder();
                foreach (EvCar c in parking.Fleet.Cars) sb.Append(c.ChargeWh).Append(c.State).Append(',');
                EvStats st = parking.Fleet.Stats;
                sb.Append(st.DestinationCharges).Append('/').Append(st.PublicWh).Append('/').Append(st.FeesCents).Append('/').Append(st.NoFreeCharger);
                return sb.ToString();
            }

            Assert.That(Play(), Is.EqualTo(Play()));
        }
    }

    /// <summary>Buses running lines between stops on lanes built from roads.</summary>
    public class BusServiceTests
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

        // Noon on Wednesday 14 April 2027.
        static readonly long Noon = GameCalendar.ToMilliseconds(2027, 4, 14, 12);

        static BusLineInput AvenueLine(LineShape shape, Timetable timetable, int buses)
        {
            var line = new BusLineInput { Number = 1, Shape = shape, Timetable = timetable, Depot = (1, new float2(-280, 20)), Buses = buses };
            line.Stops.AddRange(new List<(long, float2)> { (2, new float2(-200, 12)), (3, new float2(200, 12)), (4, new float2(200, -12)), (5, new float2(-200, -12)) });
            return line;
        }

        [Test]
        public void BusesLeaveTheDepotAndCallAtEveryStopInTurn()
        {
            var sim = new TrafficSim(Avenue());
            var buses = new BusService();
            buses.Rebuild(sim, new[] { AvenueLine(LineShape.Loop, Timetable.Every(60), 2) }, 0);
            Assert.That(buses.Lines.Count, Is.EqualTo(1));
            foreach (BusService.Point p in buses.Lines[0].Round)
            {
                Assert.That(p.Reachable, Is.True);
            }

            ulong tick = 0;
            for (int i = 0; i < 15 * 60 * SimConstants.TicksPerSecond; i++)
            {
                sim.Step(++tick);
                buses.Update(tick, Noon);
                foreach (int id in sim.Active)
                {
                    Assert.That(sim.Agents[id].Mode, Is.EqualTo(TravelMode.Bus));
                }
            }

            Assert.That(buses.Stats.StopCalls, Is.GreaterThanOrEqualTo(8), "two buses each go round four stops at least once in 15 minutes");
            Assert.That(buses.Stats.NoRoute, Is.EqualTo(0));
            Assert.That(buses.Stats.Lost, Is.EqualTo(0));
            Assert.That(buses.Lines[0].HeadwayNow, Is.GreaterThanOrEqualTo(60), "never closer than two buses can run");
            Assert.That(buses.Book.Line(1).Departures[12], Is.GreaterThan(0), "departures from the terminus counted at noon");
        }

        [Test]
        public void ALineItsDepotCannotReachIsRefusedAndSuspended()
        {
            var sim = new TrafficSim(Avenue());
            BusLineInput good = AvenueLine(LineShape.Loop, Timetable.Every(60), 1);
            Assert.That(BusService.Reachable(sim, good, out _, out _), Is.True, "every avenue stop is on the avenue");

            // A stop far from any road: the leg to it is cut, and named.
            var cut = new BusLineInput { Number = 1, Shape = LineShape.Loop, Timetable = Timetable.Every(60), Depot = (1, new float2(-280, 20)), Buses = 1 };
            cut.Stops.Add((2, new float2(-200, 12)));
            cut.Stops.Add((9, new float2(5000, 5000)));
            Assert.That(BusService.Reachable(sim, cut, out long from, out long to), Is.False);
            Assert.That((from, to), Is.EqualTo((2L, 9L)), "from the first stop to the unreachable one");

            var buses = new BusService();
            buses.Rebuild(sim, new[] { cut }, 0);
            Assert.That(buses.Lines[0].Suspended, Is.True);
            ulong tick = 0;
            for (int i = 0; i < 3 * 60 * SimConstants.TicksPerSecond; i++)
            {
                sim.Step(++tick);
                buses.Update(tick, Noon);
            }

            Assert.That(buses.Stats.Legs, Is.Zero, "a suspended line sends nothing out");
            Assert.That(sim.Active.Count, Is.Zero);
        }

        [Test]
        public void ABusStandingAtAStopKeepsItsPlaceWhenTheRoadsChange()
        {
            var sim = new TrafficSim(Avenue());
            var buses = new BusService();
            BusLineInput[] lines = { AvenueLine(LineShape.Loop, Timetable.Every(600), 1) };
            buses.Rebuild(sim, lines, 0);

            // Until the bus stands at its terminus, waiting for its departure.
            ulong tick = 0;
            BusService.Run run = buses.Lines[0].Runs[0];
            for (int i = 0; i < 10 * 60 * SimConstants.TicksPerSecond && !(run.Agent < 0 && run.At == 0 && run.Lane >= 0); i++)
            {
                sim.Step(++tick);
                buses.Update(tick, Noon);
            }

            Assert.That(run.Agent < 0 && run.At == 0 && run.Lane >= 0, Is.True, "the bus stands at the first stop");
            long road = sim.Network.Lanes[run.Lane].RoadId;
            float along = run.Distance;

            // Roads built elsewhere: the traffic is rebuilt, lane numbers and all.
            TrafficSim rebuilt = TrafficSim.Rebuild(sim, Avenue());
            buses.Rebuild(rebuilt, lines, tick);
            run = buses.Lines[0].Runs[0];
            Assert.That(run.At, Is.EqualTo(0));
            Assert.That(run.Lane, Is.GreaterThanOrEqualTo(0), "still on a lane, so it is still drawn there");
            Assert.That(rebuilt.Network.Lanes[run.Lane].RoadId, Is.EqualTo(road), "the lane it stood on");
            Assert.That(run.Distance, Is.EqualTo(along).Within(0.5f));
        }

        [Test]
        public void RidersWaitBoardRideAndArriveWithFaresAndCosts()
        {
            var sim = new TrafficSim(Avenue());
            var buses = new BusService { TimeScale = 24 };
            buses.Rebuild(sim, new[] { AvenueLine(LineShape.TwoWay, Timetable.Every(120), 2) }, 0);
            Assert.That(buses.Lines[0].Round.Count, Is.EqualTo(6), "out through four stops and back, each terminus once");
            Assert.That(buses.Lines[0].Termini, Is.EqualTo(new[] { 0, 3 }));
            Assert.That(buses.Graph.Lines.Count, Is.EqualTo(1));

            for (int i = 0; i < 30; i++)
            {
                var rider = new Rider { TripId = (ulong)i };
                rider.Legs.Add(new TransitLeg(1, 1, 3));
                Assert.That(buses.AddRider(rider, 0), Is.True);
            }

            buses.ChargeFare(1, 30 * 180);
            ulong tick = 0;
            var finished = new List<(Rider rider, bool arrived, ulong tick)>();
            for (int i = 0; i < 20 * 60 * SimConstants.TicksPerSecond && finished.Count < 30; i++)
            {
                sim.Step(++tick);
                buses.Update(tick, Noon);
                finished.AddRange(buses.TakeFinished());
            }

            Assert.That(finished.Count, Is.EqualTo(30));
            Assert.That(finished.TrueForAll(f => f.arrived), Is.True);
            LineDayStats st = buses.Book.Line(1);
            Assert.That(st.TotalBoardings, Is.EqualTo(30));
            Assert.That(st.Alightings[12], Is.EqualTo(30));
            Assert.That(st.MaxLoad[12], Is.EqualTo(30));
            Assert.That(st.FaresCents, Is.EqualTo(30 * 180));
            Assert.That(st.VehicleKm, Is.GreaterThan(0));

            var income = new List<(string, long)>();
            var costs = new List<(string, long)>();
            buses.TakeMoney(income, costs);
            Assert.That(income, Is.EqualTo(new[] { (BusService.FareIncomeLine, 30L * 180) }), "the municipal company's fares go to the budget");
            Assert.That(costs.Count, Is.GreaterThan(0));
            Assert.That(costs.TrueForAll(c => c.Item1 == BusService.OperatingCostLine), Is.True);
        }

        [Test]
        public void NobodyLeavesTheTerminusWhenTheLineIsNotRunning()
        {
            var sim = new TrafficSim(Avenue());
            var buses = new BusService();
            buses.Rebuild(sim, new[] { AvenueLine(LineShape.Loop, Timetable.UrbanDefault(), 2) }, 0);
            long threeAm = GameCalendar.ToMilliseconds(2027, 4, 14, 3);
            ulong tick = 0;
            for (int i = 0; i < 10 * 60 * SimConstants.TicksPerSecond; i++)
            {
                sim.Step(++tick);
                buses.Update(tick, threeAm);
            }

            Assert.That(buses.Lines[0].HeadwayNow, Is.EqualTo(0));
            Assert.That(buses.Book.Line(1).Departures[3], Is.EqualTo(0), "the buses wait at the first stop until six");
            Assert.That(buses.Stats.StopCalls, Is.EqualTo(2), "each bus came from the depot to the terminus, no further");
        }
    }

    /// <summary>Car parks, depots, stops and lines on a real ECS world (no map loaded: flat ground at 0 m).</summary>
    public class TransportSystemTests
    {
        [Test]
        public void InGodModeTheStatesRailDepotsAndStationsAreThePlayersToBuild()
        {
            try
            {
                TransportRules.GodMode = false;
                Assert.That(TransportEditor.OwnerReason(TransportOwner.State), Is.Not.Null);
                TransportRules.GodMode = true;
                Assert.That(TransportEditor.OwnerReason(TransportOwner.State), Is.Null, "the player acts as the state (issue #619)");
                Assert.That(TransportEditor.OwnerReason(TransportOwner.Regional), Is.Not.Null, "the metropolitan authority's stays negotiated");
                Assert.That(TransportEditor.OwnerReason(TransportOwner.Private), Is.Not.Null);
            }
            finally
            {
                TransportRules.GodMode = false;
            }
        }

        World m_World;
        EntityManager Em => m_World.EntityManager;

        [SetUp]
        public void SetUp()
        {
            m_World = new World("Transport Test World");
            Entity clock = Em.CreateEntity(typeof(SimClock));
            Em.SetComponentData(clock, SimClock.Create(7, GameCalendar.ToMilliseconds(2027, 4, 14, 12)));
            TransportRules.Current = null;
        }

        [TearDown]
        public void TearDown()
        {
            m_World.Dispose();
            TransportRules.Current = null;
        }

        /// <summary>Applies a command; roads it builds open at once (their works, #152, are not what these tests are about).</summary>
        void Apply(ISimCommand command)
        {
            command.Apply(Em, 0);
            RoadWorksSystem.FinishAll(Em);
        }

        /// <summary>A street from west to east along z = 0.</summary>
        void Street() => Apply(new BuildRoadCommand(Bezier3.Line(new float3(-300, 0, 0), new float3(300, 0, 0)),
            Lanes.RoadPresets.Get(Lanes.RoadPresets.LocalStreetParking)));

        PlaceTransportFacilityCommand Place(string type, float3 at, float yaw = 0f, int levels = 0)
        {
            var c = new PlaceTransportFacilityCommand(type, at, yaw, levels, editor: false);
            Apply(c);
            return c;
        }

        [Test]
        public void CarParksStandBesideRoadsNotOnThem()
        {
            Street();
            Assert.That(Place("parking.surface", new float3(0, 0, 0)).Reason, Is.EqualTo("A road runs through it."));
            Assert.That(Place("parking.surface", new float3(0, 0, 200)).Reason, Is.EqualTo("The entrance must face a road."));

            // North of the street, turned to face it (south, -Z).
            PlaceTransportFacilityCommand ok = Place("parking.surface", new float3(0, 0, 25), math.PI);
            Assert.That(ok.Placed, Is.Not.EqualTo(Entity.Null), ok.Reason);
            Assert.That(ok.CostCents, Is.EqualTo(24L * 250_000));
            Assert.That(Place("parking.garage", new float3(5, 0, 35), math.PI).Reason, Is.EqualTo("Too close to another car park, depot or stop."));
        }

        [Test]
        public void UndergroundCarParksBuildTheLevelsAskedAndCostMoreDeeper()
        {
            Street();
            PlaceTransportFacilityCommand two = Place("parking.underground", new float3(-100, 0, 36), math.PI, 2);
            PlaceTransportFacilityCommand four = Place("parking.underground", new float3(100, 0, 36), math.PI, 4);
            Assert.That(two.Placed, Is.Not.EqualTo(Entity.Null), two.Reason);
            Assert.That(four.Placed, Is.Not.EqualTo(Entity.Null), four.Reason);
            Assert.That(Em.GetComponentData<TransportFacility>(four.Placed).Levels, Is.EqualTo(4));
            Assert.That(four.CostCents, Is.GreaterThan(two.CostCents * 2), "the third and fourth levels cost more than the first two");
            Assert.That(Place("parking.underground", new float3(-100, 0, -36), 0f, 0).Placed, Is.Not.EqualTo(Entity.Null));
            Assert.That(Em.GetComponentData<TransportFacility>(Place("parking.underground", new float3(100, 0, -36), 0f, 9).Placed).Levels,
                Is.EqualTo(TransportCatalog.MaxUndergroundLevels));
        }

        [Test]
        public void StopsSnapBesideTheRoadAndFaceIt()
        {
            Street();
            PlaceTransportFacilityCommand north = Place("bus.stop", new float3(50, 0, 15));
            Assert.That(north.Placed, Is.Not.EqualTo(Entity.Null), north.Reason);
            TransportFacility f = Em.GetComponentData<TransportFacility>(north.Placed);
            float half = SegmentCrossSection.HalfWidth(Em, RoadNetworkEditor.FindSegment(Em, f.Position, 50f, out _));
            Assert.That(f.Position.z, Is.EqualTo(half + TransportEditor.StopSetback).Within(0.05f));
            Assert.That(f.Forward.y, Is.EqualTo(-1f).Within(1e-3f), "facing the road to the south");
            Assert.That(Place("bus.stop", new float3(50, 0, 14)).Reason, Is.EqualTo("There is a stop here already."));
            Assert.That(Place("bus.stop", new float3(50, 0, 200)).Reason, Is.EqualTo("A stop stands beside a road."));
        }

        [Test]
        public void WhatAnotherLevelOwnsIsNotTheMunicipalitysToBuild()
        {
            Street();
            TransportRules.Current = new TransportRules { BusOwner = TransportOwner.Regional };
            Assert.That(Place("bus.stop", new float3(50, 0, 15)).Reason, Does.Contain("metropolitan transport authority"));
            Assert.That(Place("parking.surface", new float3(0, 0, 25), math.PI).Placed, Is.Not.EqualTo(Entity.Null));
        }

        Entity Depot(float x = 0f) => Place("bus.depot", new float3(x, 0, 60), math.PI).Placed;

        [Test]
        public void TrainLinesNeedPlatformsAsLongAsTheTrainsAndADepotThatReachesEveryStation()
        {
            var lanes = m_World.CreateSystemManaged<LaneNetworkSystem>();
            var traffic = m_World.CreateSystemManaged<TrafficSystem>();
            string commuter = Core.Rail.RailPresets.DefaultId(Core.Rail.RailKind.Commuter, 2, Core.Rail.Electrification.Overhead, Core.Rail.RailRules.Current);
            Apply(new BuildRoadCommand(Bezier3.Line(new float3(-400, 0, 0), new float3(400, 0, 0)), Lanes.RoadPresets.Get(commuter)));
            // A second railway, not joined to the first.
            Apply(new BuildRoadCommand(Bezier3.Line(new float3(-400, 0, 600), new float3(400, 0, 600)), Lanes.RoadPresets.Get(commuter)));
            lanes.Update();
            traffic.Update();
            Assert.That(traffic.FollowsRoads, Is.True);

            Entity Beside(string type, float3 near)
            {
                Assert.That(TransportEditor.BesideNearestRoad(Em, TransportCatalog.Type(type), near, 80f, out float3 at, out float yaw), Is.True);
                var c = new PlaceTransportFacilityCommand(type, at, yaw, 0, editor: true);
                Apply(c);
                Assert.That(c.Placed, Is.Not.EqualTo(Entity.Null), c.Reason);
                return c.Placed;
            }

            float3 At(Entity e) => Em.GetComponentData<TransportFacility>(e).Position;
            Entity depot = Beside("rail.depot", new float3(-250, 0, -40));
            Entity west = Beside("rail.station", new float3(-60, 0, 30));
            Entity east = Beside("rail.station", new float3(250, 0, 30));
            Entity away = Beside("rail.station", new float3(0, 0, 630));

            var line = new AddBusLineCommand(At(depot), new[] { At(west), At(east) }, 1, 5f, editor: true);
            Apply(line);
            Assert.That(line.Line, Is.Not.EqualTo(Entity.Null), line.Reason);

            // Made automatic on commuter track: a commuter line, on the suburban timetable.
            Assert.That(Em.GetComponentData<BusLine>(line.Line).Mode, Is.EqualTo(TransitMode.CommuterRail));
            Timetable suburban = BusLinePeriod.ToTimetable(Em.GetBuffer<BusLinePeriod>(line.Line));
            Assert.That(suburban.Periods(ServiceDay.Weekday)[1].HeadwaySeconds, Is.EqualTo(15 * 60));

            // Kinds chosen in the line tool: metro trains cannot run on commuter track, an
            // intercity train is too long for a 160 m platform, and a bus line is not a train depot's.
            var metro = new AddBusLineCommand(At(depot), new[] { At(west), At(east) }, 1, 5f, editor: true, kind: TransitMode.Metro);
            Apply(metro);
            Assert.That(metro.Line, Is.EqualTo(Entity.Null));
            Assert.That(metro.Reason, Is.Not.Null);
            var intercity = new AddBusLineCommand(At(depot), new[] { At(west), At(east) }, 1, 5f, editor: true, kind: TransitMode.HeavyRail);
            Apply(intercity);
            Assert.That(intercity.Reason, Does.Contain("platform"));
            var bus = new AddBusLineCommand(At(depot), new[] { At(west), At(east) }, 1, 5f, editor: true, kind: TransitMode.Bus);
            Apply(bus);
            Assert.That(bus.Reason, Does.Contain("bus depot"));

            // 200 m high-speed trains do not fit 160 m platforms.
            var longer = new SetBusLineServiceCommand(line.Number, vehicleType: "highspeed.8car");
            Apply(longer);
            Assert.That(longer.Reason, Does.Contain("platform"));

            // A station the depot's trains cannot get to: the leg to it is named.
            var cut = new AddBusLineCommand(At(depot), new[] { At(west), At(away) }, 1, 5f, editor: true);
            Apply(cut);
            Assert.That(cut.Line, Is.EqualTo(Entity.Null));
            Assert.That(cut.Reason, Does.Contain("stop 1").And.Contain("stop 2"));
        }

        [Test]
        public void AnIberianGaugeCommuterLineGetsTrainsBuiltToItsGauge()
        {
            var lanes = m_World.CreateSystemManaged<LaneNetworkSystem>();
            var traffic = m_World.CreateSystemManaged<TrafficSystem>();
            Core.Rail.RailRules rules = Core.Rail.RailRules.Current;
            string iberian = Core.Rail.RailPresets.IdOf(Core.Rail.RailKind.Commuter, 1, Core.Rail.Electrification.Overhead,
                rules.PowerOf(Core.Rail.RailKind.Commuter, Core.Rail.Electrification.Overhead), rules.GaugeName(Core.Rail.RailRules.IberianGaugeMm));
            Assert.That(Lanes.RoadPresets.Get(iberian), Is.Not.Null, iberian);
            Apply(new BuildRoadCommand(Bezier3.Line(new float3(-400, 0, 0), new float3(400, 0, 0)), Lanes.RoadPresets.Get(iberian)));
            lanes.Update();
            traffic.Update();

            float3 Beside(string type, float3 near)
            {
                Assert.That(TransportEditor.BesideNearestRoad(Em, TransportCatalog.Type(type), near, 80f, out float3 at, out float yaw), Is.True);
                var c = new PlaceTransportFacilityCommand(type, at, yaw, 0, editor: true);
                Apply(c);
                Assert.That(c.Placed, Is.Not.EqualTo(Entity.Null), c.Reason);
                return Em.GetComponentData<TransportFacility>(c.Placed).Position;
            }

            float3 depot = Beside("rail.depot", new float3(-250, 0, -40));
            float3 west = Beside("rail.station", new float3(-60, 0, 30));
            float3 east = Beside("rail.station", new float3(250, 0, 30));
            var line = new AddBusLineCommand(depot, new[] { west, east }, 1, 5f, editor: true);
            Apply(line);
            Assert.That(line.Line, Is.Not.EqualTo(Entity.Null), line.Reason);
            string vehicle = Em.GetComponentData<BusLine>(line.Line).VehicleType.ToString();
            Assert.That(vehicle, Does.EndWith("@" + Core.Rail.RailRules.IberianGaugeMm), "a train built to the track's gauge (issue #619)");
        }

        [Test]
        public void LinesRunFromADepotThroughStopsWithTheBusesItHasRoomFor()
        {
            Street();
            Entity depot = Depot();
            Assert.That(depot, Is.Not.EqualTo(Entity.Null));
            float3 a = Em.GetComponentData<TransportFacility>(Place("bus.stop", new float3(-150, 0, 15)).Placed).Position;
            float3 b = Em.GetComponentData<TransportFacility>(Place("bus.shelter", new float3(150, 0, -15)).Placed).Position;
            float3 depotAt = Em.GetComponentData<TransportFacility>(depot).Position;

            var tooMany = new AddBusLineCommand(depotAt, new[] { a, b }, 41);
            Apply(tooMany);
            Assert.That(tooMany.Reason, Is.EqualTo("The depot has no room for that many buses."));
            var one = new AddBusLineCommand(depotAt, new[] { a }, 2);
            Apply(one);
            Assert.That(one.Reason, Is.EqualTo("A line needs at least two stops."));

            var line = new AddBusLineCommand(depotAt, new[] { a, b }, 30);
            Apply(line);
            Assert.That(line.Number, Is.EqualTo(1), line.Reason);
            Assert.That(TransportEditor.FreeBays(Em, depot), Is.EqualTo(10));
            Apply(new SetBusLineBusesCommand(1, 40));
            Assert.That(TransportEditor.FreeBays(Em, depot), Is.EqualTo(0));

            // Removing a stop takes it off the line; the line, down to one stop, closes.
            Apply(new RemoveTransportFacilityCommand(a));
            Assert.That(TransportEditor.Lines(Em).Count, Is.EqualTo(0));
        }

        [Test]
        public void CarParksDepotsStopsAndLinesSurviveASave()
        {
            Street();
            Place("parking.underground", new float3(-100, 0, 36), math.PI, 3);
            Entity depot = Depot();
            float3 a = Em.GetComponentData<TransportFacility>(Place("bus.stop", new float3(-150, 0, 15)).Placed).Position;
            float3 b = Em.GetComponentData<TransportFacility>(Place("bus.stop", new float3(150, 0, -15)).Placed).Position;
            Apply(new AddBusLineCommand(Em.GetComponentData<TransportFacility>(depot).Position, new[] { a, b, a }, 5));

            var warnings = new List<string>();
            List<SaveChunk> chunks = WorldSaver.Capture(Em, SaveRegistry.Sections, warnings);
            Assert.That(warnings, Is.Empty);
            ulong hash = WorldSaver.StateHash(Em);

            using var loaded = new World("Loaded");
            Entity clock = loaded.EntityManager.CreateEntity(typeof(SimClock));
            loaded.EntityManager.SetComponentData(clock, SimClock.Create(7, GameCalendar.ToMilliseconds(2027, 4, 14, 12)));
            WorldSaver.Restore(loaded.EntityManager, chunks, SaveRegistry.Sections, warnings);
            Assert.That(warnings, Is.Empty);
            Assert.That(WorldSaver.StateHash(loaded.EntityManager), Is.EqualTo(hash));
            List<(Entity, TransportFacility)> facilities = TransportEditor.Facilities(loaded.EntityManager);
            Assert.That(facilities.Count, Is.EqualTo(4));
            Assert.That(facilities[0].Item2.Levels, Is.EqualTo(3));
            List<(Entity e, BusLine line)> lines = TransportEditor.Lines(loaded.EntityManager);
            Assert.That(lines.Count, Is.EqualTo(1));
            Assert.That(lines[0].line.Buses, Is.EqualTo(5));
            Assert.That(loaded.EntityManager.GetBuffer<BusLineStop>(lines[0].e).Length, Is.EqualTo(3), "a, b and a again: the stops run in order");
            Assert.That(TransportEditor.GetNetworks(loaded.EntityManager).NextLineNumber, Is.EqualTo(2));
        }

        [Test]
        public void ALineKeepsTheColourChosenForItThroughASave()
        {
            Street();
            Entity depot = Depot();
            float3 a = Em.GetComponentData<TransportFacility>(Place("bus.stop", new float3(-150, 0, 15)).Placed).Position;
            float3 b = Em.GetComponentData<TransportFacility>(Place("bus.stop", new float3(150, 0, -15)).Placed).Position;
            Apply(new AddBusLineCommand(Em.GetComponentData<TransportFacility>(depot).Position, new[] { a, b }, 2));
            Assert.That(TransportEditor.Lines(Em)[0].line.ColourRgb, Is.EqualTo(LineColours.ByNumber(1)), "a new line takes its number's colour");

            var wrong = new SetBusLineServiceCommand(1, colour: 0x1000000);
            Apply(wrong);
            Assert.That(wrong.Reason, Is.Not.Null);
            int next = LineColours.Next(0, 1);
            var set = new SetBusLineServiceCommand(1, colour: next);
            Apply(set);
            Assert.That(set.Reason, Is.Null);
            Assert.That(TransportEditor.Lines(Em)[0].line.ColourRgb, Is.EqualTo(next));

            var warnings = new List<string>();
            List<SaveChunk> chunks = WorldSaver.Capture(Em, SaveRegistry.Sections, warnings);
            using var loaded = new World("Loaded");
            Entity clock = loaded.EntityManager.CreateEntity(typeof(SimClock));
            loaded.EntityManager.SetComponentData(clock, SimClock.Create(7, GameCalendar.ToMilliseconds(2027, 4, 14, 12)));
            WorldSaver.Restore(loaded.EntityManager, chunks, SaveRegistry.Sections, warnings);
            Assert.That(warnings, Is.Empty);
            Assert.That(TransportEditor.Lines(loaded.EntityManager)[0].line.Colour, Is.EqualTo(next));
        }

        [Test]
        public void ALineKeepsItsNameCleanedThroughASave()
        {
            Street();
            Entity depot = Depot();
            float3 a = Em.GetComponentData<TransportFacility>(Place("bus.stop", new float3(-150, 0, 15)).Placed).Position;
            float3 b = Em.GetComponentData<TransportFacility>(Place("bus.stop", new float3(150, 0, -15)).Placed).Position;
            Apply(new AddBusLineCommand(Em.GetComponentData<TransportFacility>(depot).Position, new[] { a, b }, 2));
            Assert.That(TransitLineNames.Get(Em, NamedLineKind.Transit, 1), Is.Empty, "a new line has no name");

            var none = new SetTransitLineNameCommand(NamedLineKind.Transit, 99, "Nowhere");
            Apply(none);
            Assert.That(none.Reason, Is.Not.Null);

            uint before = TransportEditor.Version(Em);
            var named = new SetTransitLineNameCommand(NamedLineKind.Transit, 1, "  Hill\n\tcircular‮ ");
            Assert.That(named.Validate(), Is.Null);
            Apply(named);
            Assert.That(named.Reason, Is.Null);
            Assert.That(TransitLineNames.Get(Em, NamedLineKind.Transit, 1), Is.EqualTo("Hill circular"));
            Assert.That(TransportEditor.Version(Em), Is.Not.EqualTo(before), "the map draws it again");

            var warnings = new List<string>();
            List<SaveChunk> chunks = WorldSaver.Capture(Em, SaveRegistry.Sections, warnings);
            using var loaded = new World("Loaded");
            Entity clock = loaded.EntityManager.CreateEntity(typeof(SimClock));
            loaded.EntityManager.SetComponentData(clock, SimClock.Create(7, GameCalendar.ToMilliseconds(2027, 4, 14, 12)));
            WorldSaver.Restore(loaded.EntityManager, chunks, SaveRegistry.Sections, warnings);
            Assert.That(warnings, Is.Empty);
            Assert.That(TransitLineNames.Get(loaded.EntityManager, NamedLineKind.Transit, 1), Is.EqualTo("Hill circular"));

            Apply(new SetTransitLineNameCommand(NamedLineKind.Transit, 1, ""));
            Assert.That(TransitLineNames.Get(Em, NamedLineKind.Transit, 1), Is.Empty);
        }

        [Test]
        public void ACableCarAndAFunicularKeepTheirNamesAndColoursThroughASave()
        {
            // Without a map the ground is flat for the cable car, and the straight line between its ends for the funicular (#828).
            var cable = new AddCableCarLineCommand("cable.gondola", new[] { new float3(2_000, 0, 0), new float3(2_600, 0, 0) }, true);
            Apply(cable);
            Assert.That(cable.Line, Is.Not.EqualTo(Entity.Null), cable.Reason);
            var funicular = new PlaceFunicularCommand("funicular.street", new float3(3_000, 0, 0), new float3(3_000, 46, 260), true);
            Apply(funicular);
            Assert.That(funicular.Placed, Is.Not.EqualTo(Entity.Null), funicular.Reason);
            int number = Em.GetComponentData<Funicular>(funicular.Placed).Number;

            Apply(new SetTransitLineNameCommand(NamedLineKind.CableCar, cable.Number, "Gaia"));
            Apply(new SetTransitLineNameCommand(NamedLineKind.Funicular, number, "Glória"));
            var colour = new SetFunicularColourCommand(number, 0x123456);
            Assert.That(colour.Validate(), Is.Null);
            Apply(colour);
            Assert.That(colour.Done, Is.True);
            Assert.That(new SetFunicularColourCommand(0, -1).Validate(), Is.Not.Null);
            var nowhere = new SetTransitLineNameCommand(NamedLineKind.Helicopter, 99, "Nowhere");
            Assert.That(nowhere.Validate(), Is.Null);
            Apply(nowhere);
            Assert.That(nowhere.Reason, Is.Not.Null, "no such shuttle");

            var warnings = new List<string>();
            List<SaveChunk> chunks = WorldSaver.Capture(Em, SaveRegistry.Sections, warnings);
            using var loaded = new World("Loaded");
            Entity clock = loaded.EntityManager.CreateEntity(typeof(SimClock));
            loaded.EntityManager.SetComponentData(clock, SimClock.Create(7, GameCalendar.ToMilliseconds(2027, 4, 14, 12)));
            WorldSaver.Restore(loaded.EntityManager, chunks, SaveRegistry.Sections, warnings);
            Assert.That(warnings, Is.Empty);
            Assert.That(TransitLineNames.Get(loaded.EntityManager, NamedLineKind.CableCar, cable.Number), Is.EqualTo("Gaia"));
            Assert.That(TransitLineNames.Get(loaded.EntityManager, NamedLineKind.Funicular, number), Is.EqualTo("Glória"));
            Entity again = FunicularLines.FindLine(loaded.EntityManager, number);
            Assert.That(loaded.EntityManager.GetComponentData<Funicular>(again).Colour, Is.EqualTo(0x123456));
        }

        [Test]
        public void ALineRunsAMixedFleetAndKeepsItThroughASave()
        {
            Street();
            Entity depot = Depot();
            float3 a = Em.GetComponentData<TransportFacility>(Place("bus.stop", new float3(-150, 0, 15)).Placed).Position;
            float3 b = Em.GetComponentData<TransportFacility>(Place("bus.stop", new float3(150, 0, -15)).Placed).Position;
            Apply(new AddBusLineCommand(Em.GetComponentData<TransportFacility>(depot).Position, new[] { a, b }, 5));

            // Not a bus, or more than the line runs: refused.
            var tram = new SetBusLineMixCommand(1, new[] { ("tram.lowfloor", 1) });
            Apply(tram);
            Assert.That(tram.Reason, Is.Not.Null);
            var tooMany = new SetBusLineMixCommand(1, new[] { ("bus.articulated", 6) });
            Apply(tooMany);
            Assert.That(tooMany.Reason, Is.Not.Null);

            var mix = new SetBusLineMixCommand(1, new[] { ("bus.articulated", 2) });
            Apply(mix);
            Assert.That(mix.Reason, Is.Null);
            Entity line = TransportEditor.FindLine(Em, 1);
            Assert.That(TransportEditor.MixOf(Em, line), Is.EqualTo(new List<(string, int)> { ("bus.articulated", 2) }));

            var warnings = new List<string>();
            List<SaveChunk> chunks = WorldSaver.Capture(Em, SaveRegistry.Sections, warnings);
            using var loaded = new World("Loaded");
            Entity clock = loaded.EntityManager.CreateEntity(typeof(SimClock));
            loaded.EntityManager.SetComponentData(clock, SimClock.Create(7, GameCalendar.ToMilliseconds(2027, 4, 14, 12)));
            WorldSaver.Restore(loaded.EntityManager, chunks, SaveRegistry.Sections, warnings);
            Assert.That(warnings, Is.Empty);
            Assert.That(TransportEditor.MixOf(loaded.EntityManager, TransportEditor.FindLine(loaded.EntityManager, 1)),
                Is.EqualTo(new List<(string, int)> { ("bus.articulated", 2) }));

            // Choosing the articulated bus as the line's own type takes it out of the mix.
            Apply(new SetBusLineServiceCommand(1, vehicleType: "bus.articulated"));
            Assert.That(TransportEditor.MixOf(Em, line), Is.Empty);
        }

        [Test]
        public void TheSystemBuildsParkingFromTheRoadsAndCarParksAndRunsTheBuses()
        {
            var lanes = m_World.CreateSystemManaged<LaneNetworkSystem>();
            var traffic = m_World.CreateSystemManaged<TrafficSystem>();
            var transport = m_World.CreateSystemManaged<TransportSystem>();
            Street();
            Assert.That(Place("parking.surface", new float3(0, 0, 25), math.PI).Placed, Is.Not.EqualTo(Entity.Null));
            Entity depot = Depot(150f);
            Assert.That(depot, Is.Not.EqualTo(Entity.Null));
            float3 a = Em.GetComponentData<TransportFacility>(Place("bus.stop", new float3(-150, 0, 15)).Placed).Position;
            float3 b = Em.GetComponentData<TransportFacility>(Place("bus.stop", new float3(150, 0, -15)).Placed).Position;
            Apply(new AddBusLineCommand(Em.GetComponentData<TransportFacility>(depot).Position, new[] { a, b }, 2));

            void Tick()
            {
                Entity e = Em.CreateEntityQuery(typeof(SimClock)).GetSingletonEntity();
                SimClock c = Em.GetComponentData<SimClock>(e);
                c.Tick++;
                Em.SetComponentData(e, c);
                lanes.Update();
                traffic.Update();
                transport.Update();
            }

            Tick();
            Assert.That(transport.Parking.Supply.CapacityOf(ParkingPlaceKind.CarPark), Is.EqualTo(24));
            Assert.That(transport.Parking.Supply.CapacityOf(ParkingPlaceKind.Kerb), Is.GreaterThan(150));
            Assert.That(transport.Buses.Lines.Count, Is.EqualTo(1));

            var trips = new AddRandomTripsCommand(100);
            trips.Apply(Em, 1);
            Assert.That(trips.Added, Is.GreaterThan(80));
            for (int i = 0; i < 10 * 60 * SimConstants.TicksPerSecond; i++)
            {
                Tick();
            }

            Assert.That(transport.Parking.Stats.Parked, Is.GreaterThan(30), "the car trips parked");
            Assert.That(transport.Buses.Stats.StopCalls, Is.GreaterThan(2), "the buses called at the stops");

            // Removing the car park keeps the cars parked on the kerbs.
            int kerb = transport.Parking.Supply.ParkedIn(ParkingPlaceKind.Kerb);
            Apply(new RemoveTransportFacilityCommand(new float3(0, 0, 25)));
            Tick();
            Assert.That(transport.Parking.Supply.CapacityOf(ParkingPlaceKind.CarPark), Is.EqualTo(0));
            Assert.That(transport.Parking.Supply.ParkedIn(ParkingPlaceKind.Kerb), Is.EqualTo(kerb).Within(2));
        }
    }
}
