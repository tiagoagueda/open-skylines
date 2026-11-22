using NUnit.Framework;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>Kerbside bay layouts, bays reserved for special uses, and chargers: the Unity-free parts.</summary>
    public class KerbParkingTests
    {
        [Test]
        public void ParallelKerbWithoutReservationsMatchesTheOldCount()
        {
            foreach (float metres in new[] { 0f, 5.4f, 55f, 100f, 237f })
            {
                Assert.That(default(KerbParking).Split(metres)[(int)BayUse.General], Is.EqualTo(ParkingSupply.KerbSpaces(metres)));
            }
        }

        [Test]
        public void AngledAndPerpendicularBaysHoldMoreCars()
        {
            int parallel = KerbParking.Of(ParkingLayout.Parallel).Split(100f)[0];
            int angled = KerbParking.Of(ParkingLayout.Angled).Split(100f)[0];
            int perpendicular = KerbParking.Of(ParkingLayout.Perpendicular).Split(100f)[0];
            Assert.That(parallel, Is.EqualTo(18));
            Assert.That(angled, Is.EqualTo(28));
            Assert.That(perpendicular, Is.EqualTo(40));
            Assert.That(KerbParking.StripWidth(ParkingLayout.Perpendicular), Is.GreaterThan(KerbParking.StripWidth(ParkingLayout.Angled)));
            Assert.That(KerbParking.StripWidth(ParkingLayout.Angled), Is.GreaterThan(KerbParking.StripWidth(ParkingLayout.Parallel)));
        }

        [Test]
        public void ReservedBaysComeOutOfTheKerbFirst()
        {
            KerbParking kerb = default(KerbParking).With(BayUse.Disabled, 1).With(BayUse.Loading, 1).With(BayUse.EvCharging, 2);
            int[] split = kerb.Split(100f);
            Assert.That(split[(int)BayUse.Disabled], Is.EqualTo(1));
            Assert.That(split[(int)BayUse.Loading], Is.EqualTo(1));
            Assert.That(split[(int)BayUse.EvCharging], Is.EqualTo(2));

            // 100 m less a 6.5 m disabled bay, a 10 m loading bay and two 5.5 m charging bays.
            Assert.That(split[(int)BayUse.General], Is.EqualTo(13));
            Assert.That(kerb.ReservedMetres(split), Is.EqualTo(27.5f).Within(1e-4f));

            // A short stretch still gets one bay of each use set.
            Assert.That(kerb.Split(30f)[(int)BayUse.Disabled], Is.EqualTo(1));
        }

        [Test]
        public void AShortKerbDropsTheLeastNeededReservationsFirst()
        {
            KerbParking kerb = default(KerbParking).With(BayUse.Ambulance, 1).With(BayUse.EvCharging, 1);
            int[] split = kerb.Split(9f);
            Assert.That(split[(int)BayUse.Ambulance], Is.EqualTo(1));
            Assert.That(split[(int)BayUse.EvCharging], Is.EqualTo(0));
            Assert.That(split[(int)BayUse.General], Is.EqualTo(0));
        }

        [Test]
        public void ReservationsAreClamped()
        {
            Assert.That(default(KerbParking).With(BayUse.Taxi, 99).Taxi, Is.EqualTo(KerbParking.MaxPerHundred));
            Assert.That(default(KerbParking).With(BayUse.Taxi, -3).Taxi, Is.EqualTo(0));
            Assert.That(default(KerbParking).With(BayUse.General, 5), Is.EqualTo(default(KerbParking)));
        }

        [Test]
        public void FasterChargersGiveMoreRangeForShorterStays()
        {
            for (int i = 1; i < Chargers.All.Length; i++)
            {
                ChargerKind slower = Chargers.All[i - 1], faster = Chargers.All[i];
                Assert.That(Chargers.PowerKw(faster), Is.GreaterThan(Chargers.PowerKw(slower)));
                Assert.That(Chargers.RangeKmPerHour(faster), Is.GreaterThan(Chargers.RangeKmPerHour(slower)));
                Assert.That(Chargers.MaxStayMinutes(faster), Is.LessThan(Chargers.MaxStayMinutes(slower)));
            }

            // 50 kW at 0.18 kWh/km: about 280 km of range an hour.
            Assert.That(Chargers.RangeKmPerHour(ChargerKind.DcFast), Is.EqualTo(277.8f).Within(0.1f));
            Assert.That(Chargers.NeedsMediumVoltage(ChargerKind.DcHigh), Is.True);
            Assert.That(Chargers.NeedsMediumVoltage(ChargerKind.AcFast), Is.False);
            Assert.That(Chargers.AverageWatts(ChargerKind.AcSlow), Is.EqualTo(2590));
        }

        [Test]
        public void PrivateCarsOnlyUseGeneralBays()
        {
            var supply = new ParkingSupply();
            ParkingPlace taxi = supply.Add(ParkingPlaceKind.Kerb, -10, 0, 0, 3);
            taxi.Use = BayUse.Taxi;
            taxi.DriveLane = 0;
            ParkingPlace general = supply.Add(ParkingPlaceKind.Kerb, -11, 50, 0, 2);
            general.DriveLane = 0;

            Assert.That(supply.NearestFree(0, 0, 200), Is.SameAs(general));
            Assert.That(supply.CapacityOf(ParkingPlaceKind.Kerb), Is.EqualTo(2));
            Assert.That(supply.BaysFor(BayUse.Taxi), Is.EqualTo(3));
        }

        [Test]
        public void ChangingAnythingChangesEquality()
        {
            KerbParking a = KerbParking.Of(ParkingLayout.Angled).With(BayUse.EvCharging, 2);
            KerbParking b = a;
            b.Charger = ChargerKind.DcFast;
            Assert.That(a, Is.Not.EqualTo(b));
            Assert.That(a.ToString(), Does.Contain("angled").And.Contain("evcharging"));
        }
    }
}
