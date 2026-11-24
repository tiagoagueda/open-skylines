using NUnit.Framework;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Gas, district heating and fibre: what buildings ask of them, the catalogue, how they are routed and what a cut costs.</summary>
    public class EnergyNetworksModelTests
    {
        static readonly WeatherSample Winter = new WeatherSample(50, 500);   // 5 °C
        static readonly WeatherSample Summer = new WeatherSample(250, 100);  // 25 °C

        [Test]
        public void HomesNeedHeatWhenItIsColdAndHotWaterAllYear()
        {
            long winter = DemandModel.HeatWatts(ConsumerCategory.Residential, 10, Winter);
            long summer = DemandModel.HeatWatts(ConsumerCategory.Residential, 10, Summer);
            Assert.That(summer, Is.EqualTo(10 * 250), "hot water only");
            Assert.That(winter, Is.EqualTo(10 * (250 + 105 * 180 / 10)), "and 10.5 °C of space heating");
            Assert.That(DemandModel.HeatingOn(Winter), Is.True);
            Assert.That(DemandModel.HeatingOn(Summer), Is.False);

            Assert.That(DemandModel.GasWatts(ConsumerCategory.Residential, 10, Winter, gasHeating: true), Is.EqualTo(winter + 10 * DemandModel.CookingWattsPerHome));
            Assert.That(DemandModel.GasWatts(ConsumerCategory.Residential, 10, Winter, gasHeating: false), Is.EqualTo(10 * DemandModel.CookingWattsPerHome), "cooking only");
            Assert.That(DemandModel.GasWatts(ConsumerCategory.Commercial, 10, Winter, gasHeating: false), Is.Zero);
        }

        [Test]
        public void HeatingByGasOrDistrictHeatTakesTheColdOffTheElectricityMeter()
        {
            long electric = DemandModel.Demand(UtilityKind.Power, ConsumerCategory.Residential, 100, 0, Winter);
            long other = DemandModel.Demand(UtilityKind.Power, ConsumerCategory.Residential, 100, 0, DemandModel.WithoutElectricHeating(Winter));
            Assert.That(other, Is.LessThan(electric));
            Assert.That(DemandModel.Demand(UtilityKind.Power, ConsumerCategory.Residential, 100, 0, DemandModel.WithoutElectricHeating(Summer)),
                Is.EqualTo(DemandModel.Demand(UtilityKind.Power, ConsumerCategory.Residential, 100, 0, Summer)), "no difference when nobody heats");
        }

        [Test]
        public void EveryHomeIsAFibreLineAndEveryTenJobsAnother()
        {
            Assert.That(DemandModel.FibrePremises(ConsumerCategory.Residential, 24), Is.EqualTo(24));
            Assert.That(DemandModel.FibrePremises(ConsumerCategory.Commercial, 45), Is.EqualTo(5));
            Assert.That(DemandModel.FibrePremises(ConsumerCategory.Industrial, 3), Is.EqualTo(1));
        }

        [Test]
        public void TheCatalogueHasMainsCablesPipesAndTheirSources()
        {
            foreach (UtilityKind kind in new[] { UtilityKind.Gas, UtilityKind.Fibre, UtilityKind.Heating })
            {
                Assert.That(UtilityCatalog.IsFlow(kind), Is.True);
                Assert.That(UtilityCatalog.Lines, Has.Some.Matches<LineType>(l => l.Kind == kind && l.ServiceConnections), $"{kind}: lines buildings connect to");
                Assert.That(UtilityCatalog.Facilities, Has.Some.Matches<FacilityType>(f => f.Kind == kind &&
                    (f.Role == FacilityRole.OutsideConnection || f.Role == FacilityRole.Producer)), $"{kind}: a source");
            }

            // The road supplements lay these sizes (RoadSupplements): each finds its line.
            Assert.That(UtilityCatalog.ForModule(UtilityKind.Gas, 110)?.Id, Is.EqualTo("gas.pipe_110"));
            Assert.That(UtilityCatalog.ForModule(UtilityKind.Fibre, 1)?.Id, Is.EqualTo("fibre.cable_96"));
            Assert.That(UtilityCatalog.ForModule(UtilityKind.Heating, 200)?.Id, Is.EqualTo("heat.pipe_200"));
            Assert.That(UtilityCatalog.IsFlow(UtilityKind.Water), Is.False);
        }

        [Test]
        public void AGasMainTooSmallForItsStreetLeavesTheStreetWithoutGas()
        {
            PowerResult Street(long mainWatts)
            {
                var g = new UtilityGraph(UtilityKind.Gas);
                int gate = g.AddNode(0, 1), street = g.AddNode(0, 2);
                g.AddSource(gate, 200_000_000);
                g.AddLine(gate, street, mainWatts, 500);
                g.AddConsumer(street, 3_000_000);
                g.AddConsumer(street, 3_000_000);
                return PowerSolver.Solve(g);
            }

            Assert.That(Street(12_000_000).Count(PowerService.On), Is.EqualTo(2), "a 110 mm main (12 MW) feeds both blocks");
            Assert.That(Street(4_000_000).Count(PowerService.On), Is.Zero, "a 63 mm main (4 MW) loses its pressure for the whole street");
        }

        [Test]
        public void ColdHomesAndNoBroadbandAreFelt()
        {
            var field = new SanitationField();
            var now = new SanitationSources();
            now.AddBuilding(10f, 10f, 10, false, 0, false, 0, heatCut: true, noBroadband: true);
            field.Step(now, 6 * 3600);
            Assert.That(field.Level(10f, 10f, Nuisance.HeatCut), Is.GreaterThan(900), "cold within hours");
            Assert.That(field.Level(10f, 10f, Nuisance.NoBroadband), Is.LessThan(50), "missing fibre is felt slowly");
            for (int day = 0; day < 90; day++)
            {
                field.Step(now, 86_400);
            }

            Assert.That(field.Level(10f, 10f, Nuisance.NoBroadband), Is.GreaterThan(900), "within a season");
            var levels = new int[SanitationField.NuisanceCount];
            levels[(int)Nuisance.NoBroadband] = 1000;
            HomeHazards h = SanitationField.HazardsOf(levels);
            Assert.That(h.QualityPenalty, Is.EqualTo(4), "a small thing next to a cold home");
            Assert.That(h.LandValuePermille, Is.EqualTo(940));
        }
    }
}
