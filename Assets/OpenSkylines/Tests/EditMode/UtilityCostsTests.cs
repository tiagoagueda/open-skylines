using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>What the utilities cost the city to keep and run, and what it does not pay for.</summary>
    public class UtilityCostsTests
    {
        static readonly RoadCostRules Roads = new RoadCostRules();

        static UtilityMonthlyCosts Month(UtilityRules rules, IEnumerable<(LineType, double)> lines, IEnumerable<FacilityRun> facilities,
            UtilityOperator op = UtilityOperator.Direct) =>
            UtilityCosts.Month(lines, facilities, rules, Roads, _ => op);

        static FacilityRun Run(string id, long draw = 0, long output = 0) =>
            new FacilityRun { Type = UtilityCatalog.Facility(id), PowerDrawW = draw, Output = output };

        [Test]
        public void LinesCostAShareOfTheirBuildingCostAYear()
        {
            LineType cable = UtilityCatalog.Line("power.lv_cable");
            UtilityMonthlyCosts m = Month(UtilityRules.Default(), new[] { (cable, 1000.0) }, new FacilityRun[0]);
            long yearly = cable.CostCentsPerKm * Roads.UtilitiesUpkeepBp / RoadCostRules.BasisPoints;
            Assert.That(m.UpkeepCents, Is.EqualTo(yearly / 12).Within(1), "1 % a year, as for mains under roads");
            Assert.That(m.RunningCents, Is.Zero, "a cable needs no staff, energy or fuel");
            Assert.That(m.Paid, Is.EqualTo(1));
        }

        [Test]
        public void WorksPayStaffAndTheElectricityTheyDraw()
        {
            UtilityMonthlyCosts pump = UtilityCosts.FacilityMonth(Run("water.pump", draw: 100_000));
            Assert.That(pump.EnergyCents, Is.EqualTo((long)(100 * UtilityCosts.HoursPerMonth * UtilityCosts.ElectricityCentsPerKwh)), "100 kW for a month at 15 cents a kWh");

            UtilityMonthlyCosts treatment = UtilityCosts.FacilityMonth(Run("sewage.treatment_large"));
            Assert.That(treatment.StaffCents, Is.EqualTo(15 * UtilityCosts.StaffCentsPerYear / 12).Within(1));
            Assert.That(treatment.UpkeepCents, Is.GreaterThan(0));
        }

        [Test]
        public void HeatingPlantsBurnFuelForTheHeatTheyGive()
        {
            UtilityMonthlyCosts idle = UtilityCosts.FacilityMonth(Run("heat.boiler_plant"));
            UtilityMonthlyCosts busy = UtilityCosts.FacilityMonth(Run("heat.boiler_plant", output: 10_000_000));
            Assert.That(idle.FuelCents, Is.Zero);
            Assert.That(busy.FuelCents, Is.EqualTo((long)(10_000 * UtilityCosts.HoursPerMonth / UtilityCosts.GasBoilerEfficiency * UtilityCosts.GasCentsPerKwh)).Within(1));
            Assert.That(UtilityCosts.FacilityMonth(Run("power.waste_to_energy", output: 10_000_000)).FuelCents, Is.Zero, "it burns the city's waste");
        }

        [Test]
        public void TheCityPaysOnlyForWhatItOwnsAndRunsItself()
        {
            // The state owns the grid and generation; the city the rest.
            UtilityRules rules = UtilityRules.FromOwners((network, part) =>
                network == "power" && (part == "generation" || part == "transmission" || part == "high") ? UtilityOwner.State : UtilityOwner.Municipal);
            LineType hv = UtilityCatalog.Line("power.hv_overhead");
            LineType main = UtilityCatalog.Line("water.pipe_150");
            FacilityRun[] works = { Run("power.grid_hv"), Run("power.solar"), Run("water.pump") };

            UtilityMonthlyCosts m = Month(rules, new[] { (hv, 2000.0), (main, 1000.0) }, works);
            Assert.That(m.Paid, Is.EqualTo(3), "the water main, the city's own solar farm and the pump");
            Assert.That(m.NotPaid, Is.EqualTo(2), "the state's line and its grid connection");

            UtilityMonthlyCosts conceded = Month(rules, new[] { (main, 1000.0) }, new[] { Run("water.pump", draw: 50_000) }, UtilityOperator.Concession);
            Assert.That(conceded.TotalCents, Is.Zero, "a concessionaire pays its own way");
        }

        [Test]
        public void OutsideConnectionsAndStandInsCostNothing()
        {
            UtilityMonthlyCosts m = Month(UtilityRules.Default(), new (LineType, double)[0],
                new[] { Run("water.bulk_connection"), Run("sewage.connection"), Run("demand.homes") });
            Assert.That(m.TotalCents, Is.Zero);
        }
    }
}
