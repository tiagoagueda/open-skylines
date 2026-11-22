using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>Electric cars' batteries, charging, the fleet and the chargers' load: the Unity-free parts.</summary>
    public class EvChargingTests
    {
        static readonly ulong TicksPerHour = 3600UL * (ulong)SimConstants.TicksPerSecond;

        [TearDown]
        public void ResetGrid() => ChargingGrid.Clear();

        static EvCar Car(int permille, bool home = false, bool work = false) => new EvCar
        {
            CapacityWh = EvBattery.DefaultCapacityWh,
            WhPerKm = EvBattery.DefaultWhPerKm,
            ChargeWh = EvBattery.DefaultCapacityWh * permille / 1000,
            HomeCharger = home,
            WorkCharger = work,
        };

        [Test]
        public void DrivingDrainsByDistance()
        {
            EvCar car = Car(1000);
            Assert.That(car.RangeMetres, Is.EqualTo(420_000));
            Assert.That(EvBattery.Drive(car, 10_000), Is.EqualTo(10_000));
            Assert.That(car.ChargeWh, Is.EqualTo(EvBattery.DefaultCapacityWh - 1800));
        }

        [Test]
        public void ACarRunsFlatWhereItsRangeEnds()
        {
            EvCar car = Car(10);   // 756 Wh: 4.2 km
            double driven = EvBattery.Drive(car, 10_000);
            Assert.That(driven, Is.EqualTo(4200).Within(1));
            Assert.That(car.ChargeWh, Is.Zero);
        }

        [Test]
        public void NeedGrowsAsTheBatteryEmpties()
        {
            Assert.That(EvBattery.Need(Car(900), 10_000), Is.EqualTo(EvNeed.None));
            Assert.That(EvBattery.Need(Car(450), 10_000), Is.EqualTo(EvNeed.TopUp));
            Assert.That(EvBattery.Need(Car(200), 10_000), Is.EqualTo(EvNeed.Urgent));
            Assert.That(EvBattery.Need(Car(100), 50_000), Is.EqualTo(EvNeed.OutOfRange));
        }

        [Test]
        public void AcChargesAtTheCarsDrawUntilFull()
        {
            // 7.4 kW for an hour: 7.4 kWh, about 41 km.
            Assert.That(EvBattery.Charge(10_000, EvBattery.DefaultCapacityWh, ChargerKind.AcSlow, 3600), Is.EqualTo(7_400));

            // 22 kW posts give a car with an 11 kW onboard charger 11 kWh an hour.
            Assert.That(EvBattery.Charge(10_000, EvBattery.DefaultCapacityWh, ChargerKind.AcFast, 3600), Is.EqualTo(11_000));

            // Never past full.
            Assert.That(EvBattery.Charge(75_000, EvBattery.DefaultCapacityWh, ChargerKind.AcSlow, 3600), Is.EqualTo(600));
        }

        [Test]
        public void DcSlowsDownAbove80Percent()
        {
            long cap = EvBattery.DefaultCapacityWh;
            long to80 = EvBattery.SecondsTo(cap / 10, cap, ChargerKind.DcFast, 800);
            long to100 = EvBattery.SecondsTo(cap / 10, cap, ChargerKind.DcFast, 1000);

            // 10 to 80 %: 52.9 kWh at 50 kW, a little over an hour; the last 20 % take almost as long again.
            Assert.That(to80, Is.EqualTo(3811).Within(2));
            Assert.That(to100 - to80, Is.EqualTo(3267).Within(2));
            Assert.That(EvBattery.Charge(cap / 10, cap, ChargerKind.DcFast, to80), Is.EqualTo(cap * 8 / 10 - cap / 10).Within(1));

            // 150 kW: the car takes 120 kW, so 10 to 80 % in under half an hour.
            Assert.That(EvBattery.SecondsTo(cap / 10, cap, ChargerKind.DcHigh, 800), Is.LessThan(30 * 60));
        }

        [Test]
        public void DwellIsTheErrandOrTheChargeAndNeverPastTheBaysLimit()
        {
            EvCar low = Car(100);

            // At the destination: the errand, cut to the bay's limit.
            Assert.That(EvBattery.DwellSeconds(low, ChargerKind.AcSlow, 2 * 3600, enRoute: false), Is.EqualTo(2 * 3600));
            Assert.That(EvBattery.DwellSeconds(low, ChargerKind.DcFast, 3 * 3600, enRoute: false), Is.EqualTo(60 * 60));

            // A stop on the way: until 80 % on DC, at most the bay's limit.
            long dc = EvBattery.DwellSeconds(low, ChargerKind.DcHigh, 0, enRoute: true);
            Assert.That(dc, Is.EqualTo(System.Math.Min(30 * 60, 5 * 60 + EvBattery.SecondsTo(low.ChargeWh, low.CapacityWh, ChargerKind.DcHigh, 800))));
            EvCar half = Car(500);
            Assert.That(EvBattery.DwellSeconds(half, ChargerKind.DcFast, 0, enRoute: true),
                Is.EqualTo(5 * 60 + EvBattery.SecondsTo(half.ChargeWh, half.CapacityWh, ChargerKind.DcFast, 800)));
            Assert.That(EvBattery.DwellSeconds(low, ChargerKind.AcSlow, 0, enRoute: true),
                Is.EqualTo(5 * 60 + EvBattery.SecondsTo(low.ChargeWh, low.CapacityWh, ChargerKind.AcSlow, 900)));
        }

        [Test]
        public void FeesFollowTheTariffOfTheCharger()
        {
            TransportRules rules = TransportRules.Default();
            Assert.That(EvBattery.FeeCents(10_000, ChargerKind.AcSlow, rules), Is.EqualTo(350));
            Assert.That(EvBattery.FeeCents(10_000, ChargerKind.DcHigh, rules), Is.EqualTo(550));
        }

        [Test]
        public void TheFleetReusesIdleCarsAndAddsOnlyWhenAllAreOut()
        {
            TransportRules rules = TransportRules.Default();
            var fleet = new EvFleet();
            EvCar a = fleet.Take(0, 7, rules, cityHasChargers: true);
            EvCar b = fleet.Take(0, 7, rules, cityHasChargers: true);
            Assert.That(fleet.Cars.Count, Is.EqualTo(2));
            Assert.That(a, Is.Not.SameAs(b));

            fleet.Release(a, 0);
            Assert.That(fleet.Take(TicksPerHour, 3, rules, cityHasChargers: true), Is.SameAs(a));
            Assert.That(fleet.Cars.Count, Is.EqualTo(2));
            Assert.That(fleet.Stats.Trips, Is.EqualTo(3));
        }

        [Test]
        public void TheSameSeedGivesTheSameCars()
        {
            TransportRules rules = TransportRules.Default();
            var one = new EvFleet(42);
            var two = new EvFleet(42);
            for (int i = 0; i < 50; i++)
            {
                EvCar x = one.Add(rules);
                EvCar y = two.Add(rules);
                Assert.That((x.ChargeWh, x.HomeCharger, x.WorkCharger), Is.EqualTo((y.ChargeWh, y.HomeCharger, y.WorkCharger)));
                Assert.That(x.Permille, Is.InRange(350, 950));
            }
        }

        [Test]
        public void SharesOfHomeAndWorkChargersFollowTheRuleset()
        {
            TransportRules rules = TransportRules.Default();
            var fleet = new EvFleet();
            int home = 0, work = 0;
            for (int i = 0; i < 2000; i++)
            {
                EvCar car = fleet.Add(rules);
                home += car.HomeCharger ? 1 : 0;
                work += car.WorkCharger ? 1 : 0;
            }

            Assert.That(home / 20.0, Is.EqualTo(rules.HomeChargerPercent).Within(4));
            Assert.That(work / 20.0, Is.EqualTo(rules.WorkChargerPercent).Within(4));
        }

        [Test]
        public void AWallboxRefillsTheCarOvernightTo90Percent()
        {
            var fleet = new EvFleet();
            EvCar car = Car(200, home: true);
            fleet.ChargeWhileIdle(car, 10 * TicksPerHour, cityHasChargers: true);
            Assert.That(car.Permille, Is.EqualTo(900));
            Assert.That(fleet.Stats.HomeWh, Is.EqualTo(EvBattery.DefaultCapacityWh * 900 / 1000 - EvBattery.DefaultCapacityWh * 200 / 1000).Within(1));

            // A few minutes at home do not count.
            EvCar brief = Car(200, home: true);
            fleet.ChargeWhileIdle(brief, 10UL * 60 * (ulong)SimConstants.TicksPerSecond, cityHasChargers: true);
            Assert.That(brief.Permille, Is.EqualTo(200));
        }

        [Test]
        public void WithoutAWallboxCarsNeedTheCitysChargers()
        {
            var fleet = new EvFleet();
            EvCar car = Car(200);
            fleet.ChargeWhileIdle(car, 24 * TicksPerHour, cityHasChargers: true);
            Assert.That(car.Permille, Is.EqualTo(200));

            // A city with no chargers at all: they charge outside it.
            fleet.ChargeWhileIdle(car, 24 * TicksPerHour, cityHasChargers: false);
            Assert.That(car.Permille, Is.EqualTo(800));
            Assert.That(fleet.Stats.ElsewhereWh, Is.GreaterThan(0));
        }

        [Test]
        public void WorkChargersFillLongStaysOnly()
        {
            var fleet = new EvFleet();
            EvCar car = Car(300, work: true);
            fleet.ChargeAtWork(car, 3600);
            Assert.That(car.Permille, Is.EqualTo(300));
            fleet.ChargeAtWork(car, 8 * 3600);
            Assert.That(car.Permille, Is.EqualTo(900));

            EvCar none = Car(300);
            fleet.ChargeAtWork(none, 8 * 3600);
            Assert.That(none.Permille, Is.EqualTo(300));
        }

        [Test]
        public void RecoveryLeavesTheCarWithAThirdAndIdle()
        {
            var fleet = new EvFleet();
            EvCar car = Car(0);
            car.State = EvState.Stranded;
            fleet.Recover(car, 5);
            Assert.That(car.Permille, Is.EqualTo(300));
            Assert.That(car.State, Is.EqualTo(EvState.Idle));
            Assert.That(car.IdleSince, Is.EqualTo(5));
        }

        [Test]
        public void TheGridKnowsWhatPluggedInCarsDraw()
        {
            Assert.That(ChargingGrid.IsPowered(7), Is.True, "before the first solve every charger counts as powered");
            ChargingGrid.Plug(7, 7400);
            ChargingGrid.Plug(7, 7400);
            ChargingGrid.Plug(9, 50_000);
            Assert.That(ChargingGrid.WattsOn(7), Is.EqualTo(14_800));
            Assert.That(ChargingGrid.TotalWatts, Is.EqualTo(64_800));
            ChargingGrid.Unplug(7, 7400);
            ChargingGrid.Unplug(9, 50_000);
            Assert.That(ChargingGrid.WattsOn(9), Is.Zero);
            Assert.That(ChargingGrid.TotalWatts, Is.EqualTo(7400));

            ChargingGrid.SetPower(new long[] { 7 });
            Assert.That(ChargingGrid.IsPowered(7), Is.False);
            Assert.That(ChargingGrid.IsPowered(9), Is.True);
        }

        static ParkingPlace Charger(ParkingSupply supply, long key, double x, double z, ChargerKind kind, long laneKey = 0)
        {
            ParkingPlace p = supply.Add(ParkingPlaceKind.Kerb, key, x, z, 2);
            p.Use = BayUse.EvCharging;
            p.Charger = kind;
            p.LaneKey = laneKey;
            p.DriveLane = 1;
            return p;
        }

        [Test]
        public void AStopOnTheWayAddsLeastToTheTripAndPrefersDc()
        {
            var supply = new ParkingSupply();
            Charger(supply, -1, 5000, 3000, ChargerKind.AcSlow);    // well off the line
            ParkingPlace onLine = Charger(supply, -2, 5000, 0, ChargerKind.AcFast);
            ParkingPlace dc = Charger(supply, -3, 5000, 1500, ChargerKind.DcFast);
            Charger(supply, -4, 9000, 0, ChargerKind.DcHigh);         // beyond reach of the start

            ParkingPlace stop = supply.ChargingStop(0, 0, 10_000, 0, 8000, p => p.CanCharge);
            Assert.That(stop, Is.SameAs(dc));

            // Not one with no power.
            ChargingGrid.SetPower(new long[] { 0 });
            Assert.That(supply.ChargingStop(0, 0, 10_000, 0, 8000, p => p.CanCharge), Is.Null);
            ChargingGrid.Clear();

            // Nor a full one.
            supply.Reserve(dc);
            supply.Reserve(dc);
            Assert.That(supply.ChargingStop(0, 0, 10_000, 0, 8000, p => p.CanCharge), Is.SameAs(onLine));
        }

        [Test]
        public void OrdinaryCarsDoNotFindChargingBays()
        {
            var supply = new ParkingSupply();
            Charger(supply, -1, 0, 0, ChargerKind.AcSlow);
            Assert.That(supply.NearestFree(0, 0, 100), Is.Null);
            Assert.That(supply.Nearest(0, 0, 100, p => p.CanCharge), Is.Not.Null);
        }
    }
}
