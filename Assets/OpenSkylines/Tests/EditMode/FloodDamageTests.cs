using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Flood damage by depth and use, and retention basins letting their water out (issue #241).</summary>
    public class FloodDamageTests
    {
        const long Day = 24L * 3600 * 1000;

        [Test]
        public void DamageGrowsWithDepthQuicklyAtFirstThenSlowly()
        {
            Assert.That(FloodDamage.Permille(DamageUse.Homes, 0), Is.Zero);
            Assert.That(FloodDamage.Permille(DamageUse.Homes, 250), Is.EqualTo(125), "straight between the curve's points");
            Assert.That(FloodDamage.Permille(DamageUse.Homes, 500), Is.EqualTo(250));
            Assert.That(FloodDamage.Permille(DamageUse.Homes, 1000), Is.EqualTo(400));
            Assert.That(FloodDamage.Permille(DamageUse.Homes, 9000), Is.EqualTo(1000));
            Assert.That(FloodDamage.Permille(DamageUse.Industry, 1000), Is.LessThan(FloodDamage.Permille(DamageUse.Commercial, 1000)));

            // The first half metre does more than the next.
            int first = FloodDamage.Permille(DamageUse.Commercial, 500);
            int second = FloodDamage.Permille(DamageUse.Commercial, 1000) - first;
            Assert.That(first, Is.GreaterThanOrEqualTo(second));

            // A 90 m² house under 30 cm: some thousands of euros.
            long house = FloodDamage.CostCents(DamageUse.Homes, 90, 300);
            Assert.That(house, Is.InRange(3_000_00, 8_000_00));
        }

        [Test]
        public void WaterGetsInAboveTheDoorstepAndNeverDeeperThanOnTheStreet()
        {
            Assert.That(FloodDamage.InsideDepthMm(10_000, 100, 10_000, false), Is.Zero, "10 cm stays outside");
            Assert.That(FloodDamage.InsideDepthMm(10_000, 300, 10_000, false), Is.EqualTo(150));
            Assert.That(FloodDamage.InsideDepthMm(10_000, 300, 11_000, false), Is.Zero, "a house up the slope stays dry");
            Assert.That(FloodDamage.InsideDepthMm(10_000, 300, 9_000, false), Is.EqualTo(300), "no deeper than the street");
            Assert.That(FloodDamage.InsideDepthMm(10_000, 0, 10_000, true), Is.EqualTo(FloodDamage.RainInMm), "rain through the roof");
        }

        [Test]
        public void AFloodIsChargedOnceByItsDeepestWaterAndRepairedAfterwards()
        {
            long now = 0;
            var r = new FloodDamageRecord();
            FloodCharge a = FloodDamage.Step(ref r, DamageUse.Commercial, 200, 200, now, basementBays: 10, streetWaterIn: true);
            Assert.That(a.DamageCents, Is.EqualTo(FloodDamage.CostCents(DamageUse.Commercial, 200, 200)));
            Assert.That(a.Vehicles, Is.EqualTo(5), "half the bays hold a car");
            Assert.That(a.VehicleCents, Is.EqualTo(5 * FloodDamage.CarCents));

            // The same water again costs nothing; deeper water costs the difference.
            FloodCharge same = FloodDamage.Step(ref r, DamageUse.Commercial, 200, 200, now += 600_000, 10, true);
            Assert.That(same.TotalCents, Is.Zero);
            FloodCharge deeper = FloodDamage.Step(ref r, DamageUse.Commercial, 200, 400, now += 600_000, 10, true);
            Assert.That(deeper.VehicleCents, Is.Zero, "the cars were already flooded");
            Assert.That(a.DamageCents + deeper.DamageCents, Is.EqualTo(FloodDamage.CostCents(DamageUse.Commercial, 200, 400)));
            Assert.That(r.ChargedCents, Is.EqualTo(a.TotalCents + deeper.TotalCents));

            // The water goes down: repairs run on, then the record is forgotten and the next flood is new.
            FloodCharge dry = FloodDamage.Step(ref r, DamageUse.Commercial, 200, 0, now += 600_000);
            Assert.That(dry.TotalCents, Is.Zero);
            Assert.That(FloodDamage.Repairing(r, now), Is.True);
            long repair = FloodDamage.RepairMs(DamageUse.Commercial, r.DamagePermille);
            Assert.That(repair, Is.InRange(FloodDamage.BuildingRepairMinDays * Day, FloodDamage.BuildingRepairMaxDays * Day));
            Assert.That(r.RepairUntilMs, Is.EqualTo(now - 600_000 + repair), "counted from the last step under water");

            FloodDamage.Step(ref r, DamageUse.Commercial, 200, 0, now + repair);
            Assert.That(r.ChargedDepthMm, Is.Zero, "repaired and forgotten");
            FloodCharge again = FloodDamage.Step(ref r, DamageUse.Commercial, 200, 200, now + repair + 1);
            Assert.That(again.DamageCents, Is.EqualTo(a.DamageCents), "a new flood is charged again");
        }

        [Test]
        public void StreetsTakeDamageOnlyFromTenCentimetres()
        {
            var r = new FloodDamageRecord();
            Assert.That(FloodDamage.Step(ref r, DamageUse.Road, 1000, 60, 0).TotalCents, Is.Zero);
            Assert.That(FloodDamage.Keep(r, 0), Is.False, "puddles leave nothing to repair");
            FloodCharge c = FloodDamage.Step(ref r, DamageUse.Road, 1000, 300, 0, basementBays: 50, streetWaterIn: true);
            Assert.That(c.DamageCents, Is.GreaterThan(0));
            Assert.That(c.Vehicles, Is.Zero, "streets have no basement car parks");
            Assert.That(FloodDamage.RepairMs(DamageUse.Road, 1000), Is.EqualTo(FloodDamage.RoadRepairMaxDays * Day));
        }

        [Test]
        public void FirmsWorkLessWhileTheirPremisesAreRepaired()
        {
            var shop = new IndustryDef { Id = "shop", Kind = IndustryKind.Retail, LandUse = "commercial" };
            var office = new IndustryDef { Id = "office", Kind = IndustryKind.Office, LandUse = "commercial" };
            SiteServices repairs = SiteServices.All;
            repairs.FloodDamagePermille = 100;
            Assert.That(FirmOutages.WorkPermille(shop, repairs), Is.EqualTo(600));
            Assert.That(FirmOutages.WorkPermille(office, repairs), Is.EqualTo(800));
            Assert.That(FirmOutages.Reason(shop, repairs), Is.EqualTo("flood repairs"));
            repairs.FloodDamagePermille = 300;
            Assert.That(FirmOutages.WorkPermille(shop, repairs), Is.Zero, "badly flooded shops shut");
            Assert.That(FirmOutages.Reason(shop, SiteServices.All), Is.Null);
        }

        // ---------------- basins

        [Test]
        public void ABasinLetsItsWaterOutThroughTheDrainsToAnOutfall()
        {
            var g = new DrainageGraph(UtilityKind.Storm);
            int basin = g.AddNode(10_000), river = g.AddNode(0);
            long pipe = UtilityCatalog.GravityCapacityMlPerS(300);
            g.AddPipe(basin, river, 300, pipe, 1000);
            int pond = g.AddOutlet(basin, DrainOutletKind.Storage, 1_000_000);
            int outfall = g.AddOutlet(river, DrainOutletKind.Outfall, 0);
            int release = g.AddRelease(basin, 150_000);
            DrainageResult r = DrainageSolver.Solve(g);
            Assert.That(r.InflowServed[release], Is.EqualTo(System.Math.Min(150_000, r.PipeCapacity[0])), "out through the pipe, as much as it carries");
            Assert.That(r.OutletFlow[pond], Is.Zero, "a basin never takes back its own water");
            Assert.That(r.OutletFlow[outfall], Is.EqualTo(r.InflowServed[release]));
            Assert.That(r.TotalReleased, Is.EqualTo(r.InflowServed[release]));
            Assert.That(r.TotalInflow, Is.Zero, "releases are not counted as runoff");
        }

        [Test]
        public void RainGetsThePipeBeforeABasinsRelease()
        {
            var g = new DrainageGraph(UtilityKind.Storm);
            int street = g.AddNode(10_000), river = g.AddNode(0);
            long pipe = UtilityCatalog.GravityCapacityMlPerS(300);
            g.AddPipe(street, river, 300, pipe, 1000);
            g.AddOutlet(river, DrainOutletKind.Outfall, 0);
            int rain = g.AddInflow(street, 10_000_000);
            int release = g.AddRelease(street, 150_000);
            DrainageResult r = DrainageSolver.Solve(g);
            Assert.That(r.InflowServed[rain], Is.EqualTo(r.PipeCapacity[0]), "the storm fills the pipe");
            Assert.That(r.InflowServed[release], Is.Zero, "the basin waits");
            Assert.That(r.Inflow[release], Is.EqualTo(DrainService.BackedUp));
        }

        [Test]
        public void ABasinWithNoWayOutKeepsItsWater()
        {
            var g = new DrainageGraph(UtilityKind.Storm);
            int basin = g.AddNode(10_000);
            g.AddOutlet(basin, DrainOutletKind.Storage, 1_000_000);
            int release = g.AddRelease(basin, 150_000);
            DrainageResult r = DrainageSolver.Solve(g);
            Assert.That(r.InflowServed[release], Is.Zero);
            Assert.That(r.OutletFlow.Sum(), Is.Zero);
        }

        [Test]
        public void ReleasesIntoASewerTakeOnlyWhatTheWorksHaveLeft()
        {
            var g = new DrainageGraph(UtilityKind.Sewage);
            int town = g.AddNode(10_000), works = g.AddNode(0);
            g.AddPipe(town, works, 1000, UtilityCatalog.GravityCapacityMlPerS(1000), 1000);
            int worksOutlet = g.AddOutlet(works, DrainOutletKind.Treatment, 400_000, overflow: true);
            int sewage = g.AddInflow(town, 300_000);
            int release = g.AddRelease(town, 150_000);
            DrainageResult r = DrainageSolver.Solve(g);
            Assert.That(r.InflowServed[sewage], Is.EqualTo(300_000));
            Assert.That(r.InflowServed[release], Is.EqualTo(100_000), "the works' spare capacity, never its overflow");
            Assert.That(r.OutletFlow[worksOutlet], Is.EqualTo(400_000));
            Assert.That(r.OutletOverflow[worksOutlet], Is.Zero);
        }
    }
}
