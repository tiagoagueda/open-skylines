using NUnit.Framework;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>District heating fed by the waste heat of plants and industry (issue #250).</summary>
    public class WasteHeatTests
    {
        static FacilityType Exchanger => UtilityCatalog.Facility(WasteHeat.ExchangerTypeId);

        static WasteHeatExchanger At(float x, long capacity = 20_000_000) => new WasteHeatExchanger(x, 0f, 10f, capacity);

        [Test]
        public void TheExchangerIsAHeatingProducerWithoutFuel()
        {
            FacilityType x = Exchanger;
            Assert.That(x, Is.Not.Null);
            Assert.That(x.Kind, Is.EqualTo(UtilityKind.Heating));
            Assert.That(x.Layer, Is.EqualTo(UtilityLayer.HeatingProduction));
            Assert.That(x.Role, Is.EqualTo(FacilityRole.Producer));
            Assert.That(x.HeatRecovery, Is.True);
            Assert.That(UtilityCosts.FacilityMonth(new FacilityRun { Type = x, Output = 10_000_000 }).FuelCents, Is.Zero, "the heat would be lost anyway");
            Assert.That(UtilityCatalog.Facility("power.waste_to_energy").WasteHeatPermille, Is.GreaterThan(1000), "a waste-to-energy plant gives more heat than power");
        }

        [Test]
        public void PlantsGiveHeatByWhatTheyGenerate()
        {
            FacilityType wte = UtilityCatalog.Facility("power.waste_to_energy");
            Assert.That(WasteHeat.FromPlant(wte, 0), Is.Zero, "idle or cut, nothing");
            Assert.That(WasteHeat.FromPlant(wte, 5_000_000), Is.EqualTo(5_000_000L * wte.WasteHeatPermille / 1000));
            Assert.That(WasteHeat.FromPlant(UtilityCatalog.Facility("power.solar"), 5_000_000), Is.Zero, "no heat from panels");
            Assert.That(WasteHeat.FromIndustry(1_000_000), Is.EqualTo(1_000_000L * WasteHeat.IndustryPermille / 1000));
            Assert.That(WasteHeat.FromIndustry(-5), Is.Zero);
        }

        [Test]
        public void OnlySourcesWithinReachCount()
        {
            var near = new WasteHeatSource(10f + WasteHeat.Reach + 50f, 0f, 60f, 4_000_000);    // the gap between the sites is under the reach
            var far = new WasteHeatSource(10f + WasteHeat.Reach + 200f, 0f, 60f, 4_000_000);
            Assert.That(WasteHeat.Available(new[] { At(0f) }, new[] { near })[0], Is.EqualTo(4_000_000));
            Assert.That(WasteHeat.Available(new[] { At(0f) }, new[] { far })[0], Is.Zero);
        }

        [Test]
        public void AnExchangerPassesAtMostItsRating()
        {
            var plant = new WasteHeatSource(50f, 0f, 60f, 30_000_000);
            var factory = new WasteHeatSource(0f, 40f, 0f, 2_000_000);
            Assert.That(WasteHeat.Available(new[] { At(0f) }, new[] { plant, factory })[0], Is.EqualTo(20_000_000));
            Assert.That(WasteHeat.Available(new[] { At(0f, 40_000_000) }, new[] { plant, factory })[0], Is.EqualTo(32_000_000), "plant and industry add up");
        }

        [Test]
        public void EachSourcesHeatIsSharedOutOnceInOrder()
        {
            var plant = new WasteHeatSource(0f, 0f, 60f, 25_000_000);
            long[] got = WasteHeat.Available(new[] { At(20f), At(-20f) }, new[] { plant });
            Assert.That(got[0], Is.EqualTo(20_000_000), "the first takes what it can");
            Assert.That(got[1], Is.EqualTo(5_000_000), "the second what is left");
            Assert.That(WasteHeat.Available(new[] { At(20f), At(-20f) }, new[] { plant }), Is.EqualTo(got), "the same every time");
        }

        [Test]
        public void WasteHeatIsDrawnOnBeforeTheBoilers()
        {
            long boiler = WasteHeat.HeatMeritCentsPerMwh(UtilityCatalog.Facility("heat.boiler_plant"));
            Assert.That(WasteHeat.HeatMeritCentsPerMwh(Exchanger), Is.Zero);
            Assert.That(WasteHeat.HeatMeritCentsPerMwh(UtilityCatalog.Facility("heat.biomass_plant")), Is.GreaterThan(0).And.LessThan(boiler), "wood chips before gas");

            // A boiler and an exchanger on one pipe: the exchanger gives what it has, the boiler only the rest.
            var g = new UtilityGraph(UtilityKind.Heating);
            int a = g.AddNode(0);
            int c = g.AddNode(0);
            g.AddLine(a, c, 100_000_000, 100);
            int burner = g.AddSource(a, 30_000_000);
            g.SetMerit(burner, boiler);
            int recovered = g.AddSource(a, 8_000_000);
            g.AddConsumer(c, 10_000_000);
            PowerResult r = PowerSolver.Solve(g, 0);
            Assert.That(r.SourceOutput[recovered], Is.EqualTo(8_000_000));
            Assert.That(r.SourceOutput[burner], Is.EqualTo(2_000_000));
        }

        [Test]
        public void NoSourcesNoHeat()
        {
            Assert.That(WasteHeat.Available(new[] { At(0f) }, new WasteHeatSource[0])[0], Is.Zero);
            Assert.That(WasteHeat.Available(new WasteHeatExchanger[0], new[] { new WasteHeatSource(0f, 0f, 0f, 1_000) }), Is.Empty);
        }
    }
}
