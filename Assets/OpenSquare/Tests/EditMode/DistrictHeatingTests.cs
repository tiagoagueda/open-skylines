using System.Collections.Generic;
using NUnit.Framework;
using OpenSquare.Core.Networks;
using OpenSquare.Core.Utilities;

namespace OpenSquare.Tests
{
    /// <summary>District heating pipes losing heat to the ground, and boilers burning network gas (issue #251).</summary>
    public class DistrictHeatingTests
    {
        const int Frost = -50, Mild = 50, Summer = 220;

        [Test]
        public void TheWaterRunsHotterTheColderItIs()
        {
            Assert.That(DistrictHeating.SupplyDeci(Summer), Is.EqualTo(DistrictHeating.SummerSupplyDeci), "hot water only");
            Assert.That(DistrictHeating.SupplyDeci(Frost), Is.GreaterThan(DistrictHeating.SupplyDeci(Mild)));
            Assert.That(DistrictHeating.SupplyDeci(-400), Is.EqualTo(DistrictHeating.MaxSupplyDeci));
            Assert.That(DistrictHeating.ReturnDeci(Frost), Is.LessThan(DistrictHeating.SupplyDeci(Frost)));
            Assert.That(DistrictHeating.GroundDeci(Frost), Is.GreaterThan(Frost).And.LessThan(DistrictHeating.GroundMeanDeci), "the soil swings less than the air");
            Assert.That(DistrictHeating.GroundDeci(Summer), Is.LessThan(Summer).And.GreaterThan(DistrictHeating.GroundMeanDeci));
        }

        [Test]
        public void PipesLoseHeatByLengthSizeAndSeason()
        {
            Assert.That(DistrictHeating.DiameterMm(UtilityCatalog.Line("heat.pipe_100").Capacity), Is.EqualTo(100));
            Assert.That(DistrictHeating.DiameterMm(UtilityCatalog.Line("heat.pipe_200").Capacity), Is.EqualTo(200));
            Assert.That(DistrictHeating.DiameterMm(UtilityCatalog.Line("heat.pipe_400").Capacity), Is.EqualTo(394));

            long km = DistrictHeating.LossWatts(200, 1000, Mild);
            Assert.That(km, Is.InRange(20_000L, 40_000L), "a 200 mm pair loses some 30 kW a kilometre in winter");
            Assert.That(DistrictHeating.LossWatts(200, 2000, Mild), Is.EqualTo(2 * km).Within(1), "twice as long, twice the loss");
            Assert.That(DistrictHeating.LossWatts(400, 1000, Mild), Is.GreaterThan(km), "a bigger pipe loses more");
            Assert.That(DistrictHeating.LossWatts(200, 1000, Frost), Is.GreaterThan(km), "more in a frost");
            Assert.That(DistrictHeating.LossWatts(200, 1000, Summer), Is.LessThan(km), "less in summer");
            Assert.That(DistrictHeating.LossWatts(200, 0, Mild), Is.Zero);
        }

        [Test]
        public void ThePlantsMakeUpTheLossesAlongTheWay()
        {
            var g = new UtilityGraph(UtilityKind.Heating);
            int a = g.AddNode(0);
            int b = g.AddNode(0);
            g.AddLine(a, b, UtilityCatalog.Line("heat.pipe_200").Capacity, 3000);
            int plant = g.AddSource(a, 30_000_000);
            int homes = g.AddConsumer(b, 1_000_000);
            List<int> losses = DistrictHeating.AddPipeLosses(g, Mild);
            Assert.That(losses.Count, Is.EqualTo(2), "half at each end");

            PowerResult r = PowerSolver.Solve(g, 0);
            long lost = DistrictHeating.LossWatts(200, 3000, Mild);
            Assert.That(r.Consumer[homes], Is.EqualTo(PowerService.On));
            Assert.That(DistrictHeating.ServedLosses(g, r, losses), Is.EqualTo(lost));
            Assert.That(r.SourceOutput[plant], Is.EqualTo(1_000_000 + lost), "the plant sends out what the homes take and the pipe loses");
            Assert.That(PowerSolver.Solve(g, 0).SourceOutput[plant], Is.EqualTo(r.SourceOutput[plant]), "the same every time");
        }

        [Test]
        public void ServiceConnectionsAreNotPipesThatLoseHeat()
        {
            // A biomass plant, a 90 m pipe to the street, 350 m of 200 mm under it, and a house's
            // service connection as UtilitySystem.Builder.Attach makes it: a line without a limit.
            var g = new UtilityGraph(UtilityKind.Heating);
            int plantNode = g.AddNode(0);
            int junction = g.AddNode(0);
            int next = g.AddNode(0);
            int house = g.AddNode(0);
            g.AddLine(plantNode, junction, UtilityCatalog.Line("heat.pipe_200").Capacity, 90);
            g.AddLine(junction, next, UtilityCatalog.Line("heat.pipe_200").Capacity, 350);
            g.AddLine(next, house, UtilityGraph.Unlimited, 15);
            g.AddSource(plantNode, UtilityCatalog.Facility("heat.biomass_plant").Capacity);
            int home = g.AddConsumer(house, 12_000);
            List<int> losses = DistrictHeating.AddPipeLosses(g, 90);

            PowerResult r = PowerSolver.Solve(g, 0);
            Assert.That(r.Consumer[home], Is.EqualTo(PowerService.On), "a 10 MW plant heats one house on a mild January day");
            Assert.That(losses.Count, Is.EqualTo(4), "the two pipes lose heat, the service connection does not");
            Assert.That(DistrictHeating.ServedLosses(g, r, losses), Is.EqualTo(DistrictHeating.LossWatts(200, 90, 90) + DistrictHeating.LossWatts(200, 350, 90)));
        }

        [Test]
        public void OnlyTheGasBoilerBurnsNetworkGas()
        {
            FacilityType boiler = UtilityCatalog.Facility("heat.boiler_plant");
            Assert.That(DistrictHeating.BurnsNetworkGas(boiler), Is.True);
            Assert.That(DistrictHeating.BurnsNetworkGas(UtilityCatalog.Facility("heat.biomass_plant")), Is.False);
            Assert.That(DistrictHeating.BurnsNetworkGas(UtilityCatalog.Facility(WasteHeat.ExchangerTypeId)), Is.False);
            Assert.That(DistrictHeating.BurnsNetworkGas(UtilityCatalog.Facility("power.gas_ccgt")), Is.False, "a power plant draws its gas through PowerPlants");
            Assert.That(boiler.EfficiencyPermille, Is.EqualTo((int)System.Math.Round(UtilityCosts.GasBoilerEfficiency * 1000)));
            Assert.That(DistrictHeating.BoilerGasWatts(boiler, 9_200_000), Is.EqualTo(10_000_000), "92 % efficient");
            Assert.That(DistrictHeating.BoilerGasWatts(boiler, 0), Is.Zero);
        }

        [Test]
        public void ABoilerWithoutGasLeavesTheHeatToTheOthers()
        {
            var g = new UtilityGraph(UtilityKind.Heating);
            int a = g.AddNode(0);
            g.AddConsumer(a, 12_000_000);
            int boiler = g.AddSource(a, 30_000_000);
            g.SetMerit(boiler, WasteHeat.HeatMeritCentsPerMwh(UtilityCatalog.Facility("heat.boiler_plant")));
            int biomass = g.AddSource(a, 10_000_000);
            g.SetMerit(biomass, WasteHeat.HeatMeritCentsPerMwh(UtilityCatalog.Facility("heat.biomass_plant")));
            PowerResult before = PowerSolver.Solve(g, 0);
            Assert.That(before.SourceOutput[boiler], Is.EqualTo(2_000_000), "the boiler makes up what the chips cannot");

            Assert.That(DistrictHeating.CutSource(g, boiler), Is.True);
            Assert.That(DistrictHeating.CutSource(g, boiler), Is.False, "already out");
            PowerResult after = PowerSolver.Solve(g, 0);
            Assert.That(after.SourceOutput[boiler], Is.Zero);
            Assert.That(after.SourceOutput[biomass], Is.LessThanOrEqualTo(10_000_000));
            Assert.That(after.TotalServed, Is.LessThan(after.TotalDemand), "short of heat without the gas");
        }
    }
}
