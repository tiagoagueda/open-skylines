using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Routing;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Parking rules by zone (issue #183), the Unity-free parts: what a district's
    /// charge, time limit and residents' permits allow and cost, which bays they
    /// cover, how drivers weigh a charge against a walk, the prices mode choice
    /// sees, and the rules in saved games.
    /// </summary>
    public class ParkingZonesTests
    {
        static readonly ParkingZoneRules ResidentsOnly = new ParkingZoneRules(ParkingZoneRules.CityFee, 0, ParkingPermits.ResidentsOnly, 3_650);

        [Test]
        public void NoRulesAreTheCitysChargeWithNoLimitAndNoPermits()
        {
            ParkingZoneRules none = ParkingZoneRules.Default;
            Assert.That(none.Any, Is.False);
            Assert.That(none.Allows(resident: false, stayHours: 24), Is.True);
            Assert.That(none.HourlyFee(120, resident: false), Is.EqualTo(120), "the city's kerb charge");
            Assert.That(none.HourlyFee(120, resident: true), Is.EqualTo(120), "no permits: residents pay too");
            Assert.That(none.ToString(), Is.EqualTo("none"));
            Assert.That(new ParkingZoneRules(-5, -10, ParkingPermits.None, 999).Equals(none), Is.True, "negatives and a permit price without a scheme come to nothing");
        }

        [Test]
        public void ATimeLimitKeepsLongStaysOutButNotResidentsWithPermits()
        {
            var limited = new ParkingZoneRules(150, 120, ParkingPermits.None);
            Assert.That(limited.Allows(false, 2), Is.True, "exactly the limit");
            Assert.That(limited.Allows(false, 2.5), Is.False);
            Assert.That(limited.Allows(true, 8), Is.False, "no permits: residents keep to it too");

            var exempt = new ParkingZoneRules(150, 120, ParkingPermits.ResidentsExempt, 1_200);
            Assert.That(exempt.Allows(true, 12), Is.True, "a resident's permit has no limit");
            Assert.That(exempt.Allows(false, 3), Is.False);
            Assert.That(exempt.HourlyFee(0, resident: true), Is.EqualTo(0), "and parks free");
            Assert.That(exempt.HourlyFee(0, resident: false), Is.EqualTo(150), "the zone's own charge over the city's");
            Assert.That(exempt.Charge(0, false, 1.5), Is.EqualTo(225));
            Assert.That(exempt.Charge(0, true, 1.5), Is.EqualTo(0));
        }

        [Test]
        public void AResidentsOnlyZoneIsClosedToEveryoneElse()
        {
            Assert.That(ResidentsOnly.Allows(resident: true, stayHours: 12), Is.True);
            Assert.That(ResidentsOnly.Allows(resident: false, stayHours: 0.25), Is.False);
            Assert.That(ResidentsOnly.HasPermits, Is.True);
        }

        [Test]
        public void APermitsYearlyPriceIsPaidDayByDayToTheCent()
        {
            var rules = new ParkingZoneRules(ParkingZoneRules.CityFee, 0, ParkingPermits.ResidentsExempt, 1_000);
            long year = 0;
            for (long day = 0; day < ParkingZoneRules.DaysPerYear; day++)
            {
                long cents = rules.PermitCentsOnDay(day);
                Assert.That(cents, Is.InRange(2, 3));
                year += cents;
            }

            Assert.That(year, Is.EqualTo(1_000), "365 days add up to the yearly price");
            Assert.That(rules.PermitCentsOnDay(400), Is.EqualTo(rules.PermitCentsOnDay(35)), "every year the same");
            Assert.That(ParkingZoneRules.Default.PermitCentsOnDay(3), Is.EqualTo(0));
        }

        [Test]
        public void ParkingPoliciesInForceOverrideTheDistrictsOwnRules()
        {
            var own = new ParkingZoneRules(100, 60, ParkingPermits.ResidentsExempt, 2_000);
            Assert.That(own.WithPolicies(null, null, 0), Is.EqualTo(own), "no policy: the district's own");

            ParkingZoneRules charged = own.WithPolicies(150, null, 0);
            Assert.That(charged.FeePerHourCents, Is.EqualTo(150));
            Assert.That(charged.MaxStayMinutes, Is.EqualTo(60));
            Assert.That(charged.Permits, Is.EqualTo(ParkingPermits.ResidentsExempt), "a policy without a scheme keeps the district's");
            Assert.That(charged.PermitCentsPerYear, Is.EqualTo(2_000));

            ParkingZoneRules strict = ParkingZoneRules.Default.WithPolicies(null, 120, 2);
            Assert.That(strict.FeePerHourCents, Is.EqualTo(ParkingZoneRules.CityFee));
            Assert.That(strict.MaxStayMinutes, Is.EqualTo(120));
            Assert.That(strict.Permits, Is.EqualTo(ParkingPermits.ResidentsOnly));
            Assert.That(ParkingZoneRules.Default.WithPolicies(99_999, 99_999, 7).Check(), Is.Null, "kept within range");
        }

        [Test]
        public void RulesOutOfRangeAreRefused()
        {
            Assert.That(new ParkingZoneRules(150, 120, ParkingPermits.ResidentsExempt, 1_200).Check(), Is.Null);
            Assert.That(new ParkingZoneRules(ParkingZoneRules.MaxFeePerHourCents + 1, 0, ParkingPermits.None).Check(), Is.Not.Null);
            Assert.That(new ParkingZoneRules(100, ParkingZoneRules.MaxStayLimitMinutes + 1, ParkingPermits.None).Check(), Is.Not.Null);
            Assert.That(new ParkingZoneRules(100, 0, ParkingPermits.ResidentsOnly, ParkingZoneRules.MaxPermitCentsPerYear + 1).Check(), Is.Not.Null);
            Assert.That(new ParkingZoneRules(100, 0, (ParkingPermits)9).Check(), Is.Not.Null);
        }

        /// <summary>A kerb stretch, a car park and a building's yard at x = 50 (district 1), and a kerb at x = 250 (district 2).</summary>
        static ParkingSupply Supply()
        {
            var s = new ParkingSupply();
            s.Add(ParkingPlaceKind.Kerb, -10, 50, 0, 10);
            ParkingPlace carPark = s.Add(ParkingPlaceKind.CarPark, 77, 52, 0, 24);
            s.Add(ParkingPlaceKind.Kerb, -11, 250, 0, 10);
            ParkingPlace loading = s.Add(ParkingPlaceKind.Kerb, -12, 55, 0, 2);
            loading.Use = BayUse.Loading;
            s.AddBuilding(new BuildingBays { Building = 9, EntranceX = 48, EntranceZ = 0, Yard = 4, Footprint = new BuildingFootprint(48, 10, 0, -1, 5, 5) });
            carPark.FeePerHourCents = 100;
            foreach (ParkingPlace p in s.Places) p.DriveLane = 0;
            return s;
        }

        static byte DistrictAt(double x, double z) => x < 200 ? (byte)1 : (byte)2;

        [Test]
        public void ZoneRulesCoverTheGeneralKerbBaysOfTheirDistrictOnly()
        {
            ParkingSupply s = Supply();
            var zones = new ParkingZoneSet();
            var rules = new ParkingZoneRules(250, 60, ParkingPermits.ResidentsExempt, 1_200);
            zones.Set(1, rules);
            s.ApplyZones(DistrictAt, zones.Of);
            uint revision = s.ZoneRevision;

            ParkingPlace kerb = s.ByKey(-10), carPark = s.ByKey(77), far = s.ByKey(-11), loading = s.ByKey(-12);
            Assert.That(kerb.District, Is.EqualTo((byte)1));
            Assert.That(kerb.Zone, Is.EqualTo(rules));
            Assert.That(kerb.HourlyFee(), Is.EqualTo(250));
            Assert.That(kerb.HourlyFee(resident: true), Is.EqualTo(0));
            Assert.That(kerb.OpenTo(resident: false, stayHours: 2), Is.False);
            Assert.That(kerb.IsResident(1), Is.True);
            Assert.That(kerb.IsResident(0), Is.False, "nobody lives in no district");

            Assert.That(carPark.District, Is.EqualTo((byte)1));
            Assert.That(carPark.Zoned, Is.False);
            Assert.That(carPark.HourlyFee(), Is.EqualTo(100), "a car park keeps its tariff");
            Assert.That(carPark.OpenTo(false, 9), Is.True);
            Assert.That(loading.Zoned, Is.False, "reserved bays keep their use");
            Assert.That(far.District, Is.EqualTo((byte)2));
            Assert.That(far.Zone.Any, Is.False, "district 2 has no rules");
            Assert.That(s.BuildingPlace(9, false).Zoned, Is.False, "a building's own bays are private");
            Assert.That(s.DistrictAt(260, 0), Is.EqualTo((byte)2));

            s.ApplyZones(DistrictAt, zones.Of);
            Assert.That(s.ZoneRevision, Is.EqualTo(revision), "nothing changed");
            zones.Set(1, ParkingZoneRules.Default);
            s.ApplyZones(DistrictAt, zones.Of);
            Assert.That(s.ZoneRevision, Is.Not.EqualTo(revision));
            Assert.That(kerb.Zone.Any, Is.False, "the rules taken away");
            Assert.That(zones.Count, Is.EqualTo(0));
        }

        [Test]
        public void DriversWalkFurtherToParkCheaperForALongStay()
        {
            var s = new ParkingSupply();
            ParkingPlace near = s.Add(ParkingPlaceKind.Kerb, -1, 20, 0, 10);
            Assert.That(near.Zoned, Is.True);
            ParkingPlace further = s.Add(ParkingPlaceKind.Kerb, -2, 300, 0, 10);
            foreach (ParkingPlace p in s.Places) p.DriveLane = 0;
            var zones = new ParkingZoneSet();
            zones.Set(1, new ParkingZoneRules(150, 0, ParkingPermits.None));
            s.ApplyZones((x, z) => x < 100 ? (byte)1 : (byte)0, zones.Of);

            Assert.That(s.Cheapest(0, 0, 400, p => true, p => p.ChargeFor(false, 8.5), 2)[0], Is.SameAs(further), "€12.75 for a working day: the free kerb 280 m further");
            Assert.That(s.Cheapest(0, 0, 400, p => true, p => p.ChargeFor(false, 0.5), 2)[0], Is.SameAs(near), "75 cents for half an hour: the kerb at the door");
            Assert.That(s.Cheapest(0, 0, 400, p => true, null, 2)[0], Is.SameAs(near), "no charges: nearest first");
            Assert.That(s.Cheapest(0, 0, 100, p => true, p => p.ChargeFor(false, 8.5), 2), Has.Count.EqualTo(1), "only within the walk");
            Assert.That(ParkingChoice.Cost(100, 50), Is.EqualTo(200));
        }

        [Test]
        public void ModeChoiceSeesTheZonesChargeAndNotItsResidentsOnlyKerbs()
        {
            ParkingSupply s = Supply();
            var prices = new ParkingPrices(s);
            Assert.That(prices.CentsPerHourAt(50f, 0f), Is.EqualTo(0f), "the kerb is free before the zone charges");
            Assert.That(prices.AnyCharge, Is.True, "the car park charges");

            var zones = new ParkingZoneSet();
            zones.Set(1, new ParkingZoneRules(250, 0, ParkingPermits.None));
            s.ApplyZones(DistrictAt, zones.Of);
            Assert.That(prices.CentsPerHourAt(50f, 0f), Is.EqualTo(250f));

            zones.Set(1, ResidentsOnly);
            s.ApplyZones(DistrictAt, zones.Of);
            Assert.That(prices.CentsPerHourAt(50f, 0f), Is.EqualTo(100f), "visitors cannot use the kerb: the car park next to it");
        }

        [Test]
        public void TheRulesAndWhatTheyDidAreSavedAndDeletedDistrictsLoseThem()
        {
            var zones = new ParkingZoneSet();
            Assert.That(zones.Set(0, ResidentsOnly), Is.False, "land in no district has no rules");
            Assert.That(zones.Set(3, ResidentsOnly), Is.True);
            Assert.That(zones.Set(3, ResidentsOnly), Is.False, "nothing changed");
            zones.Set(7, new ParkingZoneRules(200, 90, ParkingPermits.ResidentsExempt, 2_400));
            zones.Stats.SkippedPermits = 4;
            zones.Stats.SkippedTimeLimit = 5;
            zones.Stats.CarsCharged = 6;
            zones.Stats.ChargesCents = 1_234;
            zones.Stats.PermitParkings = 7;
            zones.Stats.PermitCents = 89;

            var bytes = new MemoryStream();
            using (var w = new BinaryWriter(bytes, System.Text.Encoding.UTF8, leaveOpen: true)) zones.Write(w);
            var back = new ParkingZoneSet();
            bytes.Position = 0;
            using (var r = new BinaryReader(bytes)) back.Read(r);
            Assert.That(back.Count, Is.EqualTo(2));
            Assert.That(back.Of(3), Is.EqualTo(ResidentsOnly));
            Assert.That(back.Of(7), Is.EqualTo(new ParkingZoneRules(200, 90, ParkingPermits.ResidentsExempt, 2_400)));
            Assert.That(back.Of(4).Any, Is.False);
            Assert.That(back.Stats.SkippedPermits, Is.EqualTo(4));
            Assert.That(back.Stats.SkippedTimeLimit, Is.EqualTo(5));
            Assert.That(back.Stats.CarsCharged, Is.EqualTo(6));
            Assert.That(back.Stats.ChargesCents, Is.EqualTo(1_234));
            Assert.That(back.Stats.PermitParkings, Is.EqualTo(7));
            Assert.That(back.Stats.PermitCents, Is.EqualTo(89));

            var again = new MemoryStream();
            using (var w = new BinaryWriter(again, System.Text.Encoding.UTF8, leaveOpen: true)) back.Write(w);
            Assert.That(again.ToArray(), Is.EqualTo(bytes.ToArray()), "the same rules save to the same bytes");

            Assert.That(back.Retain(id => id == 7), Is.EqualTo(1));
            Assert.That(back.Of(3).Any, Is.False, "district 3 was deleted");
            Assert.That(back.Of(7).Any, Is.True);
        }
    }
}
