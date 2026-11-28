using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Air;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Dispatched power plants (issue #247): merit order, ramp rates, fuel, emissions and their place in the power solve.</summary>
    public class PowerPlantsTests
    {
        static readonly RoadCostRules Prices = new RoadCostRules();

        static FacilityType Type(string id) => UtilityCatalog.Facility(id);

        const long TenMinutes = 10 * 60_000;

        [Test]
        public void EveryPlantTypeIsDispatchedWithItsFuel()
        {
            string[] ids = { "power.gas_ccgt", "power.gas_peaker", "power.coal", "power.nuclear", "power.biomass", "power.large_hydro" };
            foreach (string id in ids)
            {
                FacilityType t = Type(id);
                Assert.That(t, Is.Not.Null, id);
                Assert.That(PowerPlants.IsDispatched(t), Is.True, id);
                Assert.That(t.Fuel, Is.Not.EqualTo(PlantFuel.None), id);
                Assert.That(t.RampPermillePerMinute, Is.GreaterThan(0), id);
                if (t.Fuel != PlantFuel.Water) Assert.That(t.EfficiencyPermille, Is.InRange(200, 650), id);
            }

            Assert.That(Type("power.coal").Site, Is.EqualTo(SiteRequirement.AnyWater), "coal plants need cooling water");
            Assert.That(Type("power.nuclear").Site, Is.EqualTo(SiteRequirement.AnyWater), "so do reactors");
            Assert.That(Type("power.large_hydro").Output, Is.EqualTo(OutputProfile.Reservoir));
            Assert.That(PowerPlants.IsDispatched(Type("power.solar")), Is.False, "the sun is not dispatched");
            Assert.That(PowerPlants.IsDispatched(Type("power.waste_to_energy")), Is.False, "waste burns as it comes");
        }

        [Test]
        public void TheMeritOrderFollowsFuelAndCarbon()
        {
            long M(string id) => PowerPlants.MeritCentsPerMwh(Type(id), Prices);
            long import = PowerPlants.ImportMeritCentsPerMwh(Prices);

            Assert.That(import, Is.EqualTo(Prices.BulkElectricityCentsPerKwh * 1000));
            Assert.That(M("power.nuclear"), Is.LessThan(M("power.large_hydro")), "uranium is cheapest");
            Assert.That(M("power.large_hydro"), Is.LessThan(import), "stored water before buying in");
            Assert.That(M("power.gas_ccgt"), Is.LessThan(M("power.gas_peaker")), "the efficient gas plant before the peaker");
            Assert.That(M("power.coal"), Is.GreaterThan(M("power.gas_ccgt")), "coal's CO2 allowances put it behind combined cycle");
            Assert.That(M("power.gas_peaker"), Is.GreaterThan(import), "peakers run only when the grid cannot bring in more");
            Assert.That(PowerPlants.MeritCentsPerMwh(Type("power.solar"), Prices), Is.Zero);

            // A combined-cycle plant: gas at 4 c/kWh plus 202 g of CO2 at €80 a tonne, through 52 %.
            Assert.That(M("power.gas_ccgt"), Is.EqualTo((long)System.Math.Round((4.0 * 1000 + 202 * 8.0) * 1000 / 520)));
        }

        [Test]
        public void AColdPlantComesOnAtItsMinimumLoadThenRamps()
        {
            FacilityType ccgt = Type("power.gas_ccgt");
            long cold = PowerPlants.Available(ccgt, 0, TenMinutes, 1000, false);
            Assert.That(cold, Is.EqualTo(ccgt.Capacity * ccgt.MinLoadPermille / 1000), "a cold plant at its minimum stable load");

            long next = PowerPlants.Available(ccgt, cold, TenMinutes, 1000, false);
            Assert.That(next, Is.EqualTo(cold + ccgt.Capacity * ccgt.RampPermillePerMinute / 1000 * 10), "4 % a minute for ten minutes");
            Assert.That(PowerPlants.Available(ccgt, next, TenMinutes, 1000, false), Is.EqualTo(ccgt.Capacity), "never above its rating");

            FacilityType coal = Type("power.coal");
            long coalUp = PowerPlants.Available(coal, coal.Capacity / 2, TenMinutes, 1000, false) - coal.Capacity / 2;
            long peakerUp = PowerPlants.Available(Type("power.gas_peaker"), 0, 60_000, 1000, false);
            Assert.That(coalUp * 1000 / coal.Capacity, Is.EqualTo(200), "coal: 2 % a minute");
            Assert.That(peakerUp, Is.GreaterThan(0), "a peaker starts within the minute");
        }

        [Test]
        public void WithoutGasOrWaterAPlantGivesNothing()
        {
            Assert.That(PowerPlants.Available(Type("power.gas_ccgt"), 50_000_000, TenMinutes, 1000, fuelShort: true), Is.Zero);
            Assert.That(PowerPlants.Available(Type("power.coal"), 0, TenMinutes, 1000, fuelShort: true), Is.GreaterThan(0), "coal is bought in, not piped");

            FacilityType hydro = Type("power.large_hydro");
            Assert.That(PowerPlants.Available(hydro, hydro.Capacity, TenMinutes, 500, false), Is.EqualTo(hydro.Capacity / 2), "half the water, half the rating");
            Assert.That(PowerPlants.Available(hydro, 0, TenMinutes, 0, false), Is.Zero, "an empty reservoir");
            Assert.That(PowerPlants.ReservoirWater(0f, 0f, 350), Is.EqualTo(UtilityCatalog.SeasonalPermille(OutputProfile.LakeLevel, 350)),
                "until dams have reservoirs (issue #396), a reservoir is a lake");
        }

        [Test]
        public void FuelAndEmissionsFollowOutput()
        {
            FacilityType coal = Type("power.coal");
            long fuel = PowerPlants.FuelWatts(coal, 36_000_000);
            Assert.That(fuel, Is.EqualTo(100_000_000), "36 % efficient");
            Assert.That(PowerPlants.Co2GramsPerHour(coal, 36_000_000), Is.EqualTo(34_100_000), "341 g of CO2 a kWh of coal");
            Assert.That(PowerPlants.Co2GramsPerHour(Type("power.biomass"), 10_000_000), Is.Zero, "biomass counts as neutral");
            Assert.That(PowerPlants.FuelWatts(Type("power.large_hydro"), 40_000_000), Is.Zero, "water is not burnt");

            // A month of coal: 100 MW of fuel for 730 hours at 1.5 c/kWh, plus the allowances.
            double kwh = 100_000 * 730.0;
            Assert.That(PowerPlants.MonthFuelCents(coal, 36_000_000, 730), Is.EqualTo(kwh * 1.5 + kwh * 341 / 1e6 * 8_000).Within(1));
            // A gas plant's gas is bought at the city gate; it pays only its allowances here.
            FacilityType ccgt = Type("power.gas_ccgt");
            double gasKwh = PowerPlants.FuelWatts(ccgt, 52_000_000) / 1000.0 * 730;
            Assert.That(PowerPlants.MonthFuelCents(ccgt, 52_000_000, 730), Is.EqualTo(gasKwh * 202 / 1e6 * 8_000).Within(1));

            var run = new FacilityRun { Type = coal, Output = 36_000_000 };
            Assert.That(UtilityCosts.FacilityMonth(run).FuelCents, Is.EqualTo((long)System.Math.Round(PowerPlants.MonthFuelCents(coal, 36_000_000, UtilityCosts.HoursPerMonth))));
            Assert.That(UtilityCosts.FacilityMonth(new FacilityRun { Type = coal }).FuelCents, Is.Zero, "an idle plant burns nothing");
            Assert.That(UtilityCosts.Staff(coal), Is.GreaterThan(UtilityCosts.Staff(Type("power.gas_peaker"))));
        }

        [Test]
        public void SmokeFollowsLoad()
        {
            FacilityType coal = Type("power.coal");
            float full = AirPollution.FacilityGrams("power.coal", 20f, out AirSourceKind kind);
            Assert.That(kind, Is.EqualTo(AirSourceKind.Power));
            Assert.That(full, Is.GreaterThan(AirPollution.FacilityGrams("power.gas_ccgt", 20f, out _)), "coal is dirtier than gas");
            Assert.That(PowerPlants.AirGrams(coal, full, coal.Capacity / 2), Is.EqualTo(full / 2).Within(0.01f));
            Assert.That(PowerPlants.AirGrams(coal, full, 0), Is.Zero, "a cold plant gives off nothing");
            Assert.That(AirPollution.FacilityGrams("power.nuclear", 20f, out _), Is.Zero);
        }

        [Test]
        public void TheSolverTakesTheCheapestSourcesFirst()
        {
            var g = new UtilityGraph(UtilityKind.Power);
            int a = g.AddNode(0);
            int b = g.AddNode(0);
            g.AddLine(a, b, 1_000_000_000, 100);
            int dear = g.AddSource(a, 100_000_000);
            g.SetMerit(dear, 20_000);
            int cheap = g.AddSource(b, 30_000_000);
            g.SetMerit(cheap, 1_000);
            int grid = g.AddSource(a, 100_000_000);
            g.SetMerit(grid, 10_000);
            g.AddConsumer(b, 50_000_000);
            g.AddConsumer(a, 40_000_000);

            PowerResult r = PowerSolver.Solve(g);
            Assert.That(r.SourceOutput[cheap], Is.EqualTo(30_000_000), "the cheapest runs flat out");
            Assert.That(r.SourceOutput[grid], Is.EqualTo(60_000_000), "then the next dearer, for what is left");
            Assert.That(r.SourceOutput[dear], Is.Zero, "the dearest is not needed");
            Assert.That(r.Consumer.All(c => c == PowerService.On), Is.True);
        }

        [Test]
        public void ADearPlantCoversWhatTheLinesFromACheapOneCannot()
        {
            // The cheap source sits behind a 10 MW line: the dear one next to the load makes up the rest.
            var g = new UtilityGraph(UtilityKind.Power);
            int far = g.AddNode(0);
            int town = g.AddNode(0);
            g.AddLine(far, town, 10_000_000, 1000);
            int cheap = g.AddSource(far, 50_000_000);
            int dear = g.AddSource(town, 50_000_000);
            g.SetMerit(dear, 15_000);
            g.AddConsumer(town, 25_000_000);

            PowerResult r = PowerSolver.Solve(g);
            Assert.That(r.SourceOutput[cheap], Is.EqualTo(10_000_000));
            Assert.That(r.SourceOutput[dear], Is.EqualTo(15_000_000));
            Assert.That(r.LinkTripped.Any(t => t), Is.False, "nothing is overloaded");
        }
    }
}
