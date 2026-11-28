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
            // Its gas comes through the city gate (issue #251): here only the allowances for its CO2.
            double gasKwh = 10_000 * UtilityCosts.HoursPerMonth / 0.92;
            Assert.That(busy.FuelCents, Is.EqualTo((long)(gasKwh * PowerPlants.Co2GramsPerKwhFuel(PlantFuel.Gas) / 1_000_000.0 * PowerPlants.CarbonCentsPerTonne)).Within(2));
            Assert.That(UtilityCosts.FacilityMonth(Run("heat.biomass_plant", output: 10_000_000)).FuelCents,
                Is.EqualTo((long)(10_000 * UtilityCosts.HoursPerMonth / UtilityCosts.BiomassEfficiency * UtilityCosts.BiomassCentsPerKwh)).Within(1), "wood chips are bought in");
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
        public void TheCityPaysTheRulesetsShareOfARegionalNetwork()
        {
            // Issue #578 (from #21): bulk water is an intermunicipal company's; the ruleset may give the city a share of its costs.
            UtilityRules rules = UtilityRules.FromOwners((network, part) =>
                network == "water" && part == "bulk" ? UtilityOwner.Regional : UtilityOwner.Municipal);
            LineType bulk = UtilityCatalog.Line("water.pipe_600");
            Assert.That(bulk.Layer, Is.EqualTo(UtilityLayer.WaterBulk));
            var lines = new[] { (bulk, 2000.0) };
            FacilityRun[] works = { Run("water.bulk_connection", output: 1_000) };

            UtilityMonthlyCosts none = Month(rules, lines, works);
            Assert.That(none.UpkeepCents, Is.Zero, "by default the regional body keeps its own mains");
            long full = UtilityCosts.LineUpkeepCents(bulk, 2000, Roads);
            Assert.That(full, Is.GreaterThan(0));

            rules.RegionalCostShareBp = 2_500;
            UtilityMonthlyCosts share = Month(rules, lines, works);
            Assert.That(share.UpkeepCents, Is.EqualTo(full / 4).Within(1), "a quarter of the main's upkeep");
            Assert.That(share.RegionalCents, Is.EqualTo(share.UpkeepCents), "shown as the region's share");
            Assert.That(none.RegionalCents, Is.Zero);
            Assert.That(share.NotPaid, Is.EqualTo(none.NotPaid), "still the region's");
            Assert.That(share.WaterBoughtCents, Is.EqualTo(none.WaterBoughtCents), "the connection sells by the unit as before");
        }

        [Test]
        public void OutsideConnectionsAndStandInsCostNothing()
        {
            UtilityMonthlyCosts m = Month(UtilityRules.Default(), new (LineType, double)[0],
                new[] { Run("water.bulk_connection"), Run("sewage.connection"), Run("demand.homes") });
            Assert.That(m.TotalCents, Is.Zero);
        }

        [Test]
        public void TheCityPaysForWhatItBuysThroughOutsideConnections()
        {
            // 1 MW from the grid, 100 L/s of bulk water and 2 MW of gas, all into the city's own networks.
            FacilityRun[] connections =
            {
                Run("power.grid_hv", output: 1_000_000), Run("water.bulk_connection", output: 100_000), Run("gas.city_gate", output: 2_000_000),
            };
            UtilityMonthlyCosts m = Month(UtilityRules.Default(), new (LineType, double)[0], connections);

            double kwh = 1000 * UtilityCosts.HoursPerMonth;
            double m3 = 0.1 * 3600 * UtilityCosts.HoursPerMonth;
            Assert.That(m.PowerBoughtKwh, Is.EqualTo((long)kwh));
            Assert.That(m.PowerBoughtCents, Is.EqualTo((long)(kwh * Roads.BulkElectricityCentsPerKwh)).Within(1), "10 cents a kWh");
            Assert.That(m.WaterBoughtM3, Is.EqualTo((long)m3));
            Assert.That(m.WaterBoughtCents, Is.EqualTo((long)(m3 * Roads.BulkWaterCentsPerM3)).Within(1), "60 cents a m³");
            Assert.That(m.GasBoughtKwh, Is.EqualTo((long)(2 * kwh)));
            Assert.That(m.GasBoughtCents, Is.EqualTo((long)(2 * kwh * Roads.BulkGasCentsPerKwh)).Within(1), "4 cents a kWh");
            Assert.That(m.BoughtCents, Is.EqualTo(m.PowerBoughtCents + m.WaterBoughtCents + m.GasBoughtCents));
            Assert.That(m.TotalCents, Is.EqualTo(m.BoughtCents), "the connections themselves cost the city nothing to keep");
            Assert.That(m.RunningCents, Is.Zero, "bought in, not run");
            Assert.That(m.NotPaid, Is.EqualTo(3));

            UtilityMonthlyCosts idle = Month(UtilityRules.Default(), new (LineType, double)[0], new[] { Run("power.grid_hv") });
            Assert.That(idle.BoughtCents, Is.Zero, "nothing drawn, nothing bought");
        }

        [Test]
        public void BulkSupplyPricesComeFromTheRuleset()
        {
            var prices = new RoadCostRules { BulkElectricityCentsPerKwh = 20, BulkWaterCentsPerM3 = 100, BulkGasCentsPerKwh = 8 };
            UtilityMonthlyCosts power = UtilityCosts.BoughtMonth(Run("power.grid_mv", output: 1_000_000), prices);
            Assert.That(power.PowerBoughtCents, Is.EqualTo((long)(1000 * UtilityCosts.HoursPerMonth * 20)).Within(1));
            UtilityMonthlyCosts water = UtilityCosts.BoughtMonth(Run("water.bulk_connection", output: 1_000), prices);
            Assert.That(water.WaterBoughtCents, Is.EqualTo((long)(0.001 * 3600 * UtilityCosts.HoursPerMonth * 100)).Within(1), "1 L/s for a month at €1 a m³");
            UtilityMonthlyCosts gas = UtilityCosts.BoughtMonth(Run("gas.city_gate", output: 1_000_000), prices);
            Assert.That(gas.GasBoughtCents, Is.EqualTo((long)(1000 * UtilityCosts.HoursPerMonth * 8)).Within(1));
        }

        [Test]
        public void WhoeverRunsTheNetworkAConnectionFeedsBuysWhatComesIn()
        {
            Assert.That(UtilityCosts.SupplyLayer(UtilityCatalog.Facility("power.grid_hv")), Is.EqualTo(UtilityLayer.PowerHighVoltage));
            Assert.That(UtilityCosts.SupplyLayer(UtilityCatalog.Facility("gas.city_gate")), Is.EqualTo(UtilityLayer.GasDistribution));

            // High voltage and bulk water are the state's: it buys its own; the city still buys at the 15 kV feeder.
            UtilityRules rules = UtilityRules.FromOwners((network, part) =>
                (network == "power" && (part == "transmission" || part == "high")) || (network == "water" && part == "bulk")
                    ? UtilityOwner.State : UtilityOwner.Municipal);
            UtilityMonthlyCosts m = Month(rules, new (LineType, double)[0],
                new[] { Run("power.grid_hv", output: 1_000_000), Run("water.bulk_connection", output: 100_000), Run("power.grid_mv", output: 500_000) });
            Assert.That(m.WaterBoughtCents, Is.Zero);
            Assert.That(m.PowerBoughtKwh, Is.EqualTo((long)(500 * UtilityCosts.HoursPerMonth)), "only the feeder into the city's medium voltage");

            // Bulk water run by an intermunicipal company (as in Portugal): the city pays its share.
            UtilityRules intermunicipal = UtilityRules.FromOwners((network, part) =>
                network == "water" && part == "bulk" ? UtilityOwner.Regional : UtilityOwner.Municipal);
            UtilityMonthlyCosts shared = Month(intermunicipal, new (LineType, double)[0],
                new[] { Run("water.bulk_connection", output: 100_000) });
            Assert.That(shared.WaterBoughtCents, Is.GreaterThan(0), "an intermunicipal company's water is the city's to pay for");

            UtilityMonthlyCosts conceded = Month(UtilityRules.Default(), new (LineType, double)[0],
                new[] { Run("power.grid_mv", output: 500_000) }, UtilityOperator.Concession);
            Assert.That(conceded.BoughtCents, Is.Zero, "a concessionaire buys its own");

            UtilityMonthlyCosts others = Month(UtilityRules.Default(), new (LineType, double)[0],
                new[] { Run("sewage.connection", output: 100_000), Run("fibre.exchange", output: 1_000) });
            Assert.That(others.BoughtCents, Is.Zero, "sewage and telecom are not bought by the unit");
        }
    }
}
