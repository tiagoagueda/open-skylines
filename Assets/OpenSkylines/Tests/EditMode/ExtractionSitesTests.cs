using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Extraction sites reach the deposits under them (issue #134, <see cref="ExtractionSites"/>).</summary>
    public class ExtractionSitesTests
    {
        const float Size = 8_000f;
        const float Ground = 120f;

        static ResourceDeposits Deposits(GeologyUnit unit) =>
            new ResourceDeposits(new GeologyModel(3, 0f, (x, z) => unit, (x, z) => Ground), new NumberLayerSet(0f, 0f, Size, Size, 8f));

        /// <summary>The centre of the first cell (by Z then X) holding some of a kind.</summary>
        static MapPoint Rich(ResourceDeposits deposits, ResourceKind kind)
        {
            NumberLayer grid = deposits.Grid;
            for (int j = 4; j < grid.CellsZ - 4; j += 7)
            {
                for (int i = 4; i < grid.CellsX - 4; i += 7)
                {
                    if (deposits.Original(kind, i, j) > 0f) return new MapPoint((int)grid.CellX(i), (int)grid.CellZ(j));
                }
            }

            Assert.Fail($"no {kind} anywhere");
            return default;
        }

        static void Survey(ResourceDeposits deposits, ResourceKind kind, MapPoint at, float radius)
        {
            foreach ((int i, int j) in deposits.CellsAround(at.X, at.Z, radius)) deposits.RecordSurvey(kind, i, j, 60);
        }

        [Test]
        public void ReachAndDepthFollowTheResource()
        {
            Assert.That(ExtractionReach.SiteRadius(0), Is.EqualTo(16f));
            Assert.That(ExtractionReach.Radius("aggregates", 31_416), Is.EqualTo(100f).Within(0.1f), "an open pit works the ground under its premises");
            Assert.That(ExtractionReach.Radius("oil_gas", 0), Is.GreaterThan(ExtractionReach.Radius("metal_ore", 0)), "wells drain a reservoir around them");
            Assert.That(ExtractionReach.Depth("clay"), Is.LessThan(ExtractionReach.Depth("aggregates")));
            Assert.That(float.IsPositiveInfinity(ExtractionReach.Depth("oil_gas")), "wells reach every depth");
            Assert.That(ExtractionReach.KindsFor("oil_gas", "crude_oil"), Is.EqualTo(new[] { ResourceKind.Oil }));
            Assert.That(ExtractionReach.KindsFor("oil_gas", "natural_gas"), Is.EqualTo(new[] { ResourceKind.NaturalGas }));
            Assert.That(ExtractionReach.KindsFor("aggregates", "aggregates"), Has.Member(ResourceKind.Limestone));
            Assert.That(ExtractionReach.KindsFor("fish", "fish"), Is.Empty);
        }

        [Test]
        public void ASiteOpensOnlyWhereASurveyShowsADeposit()
        {
            ResourceDeposits deposits = Deposits(GeologyUnit.Alluvium);
            var sites = new ExtractionSites(deposits);
            MapPoint at = Rich(deposits, ResourceKind.SandGravel);
            const int area = 20_000;

            Assert.That(sites.Reaches("aggregates", at, area), Is.False, "nobody has surveyed it");
            Assert.That(sites.Reaches("fish", at, area), Is.False, "not on the map");
            Survey(deposits, ResourceKind.SandGravel, at, ExtractionReach.Radius("aggregates", area));
            Assert.That(sites.Reaches("aggregates", at, area), Is.True);
            Assert.That(sites.Reaches("metal_ore", at, area), Is.False, "the survey found no ore in alluvium");
            Assert.That(sites.RemainingTonnes("fish", "fish", at, area), Is.EqualTo(double.PositiveInfinity), "fish never run out here");
        }

        [Test]
        public void ExtractionTakesWhatIsLeftInReachAndAboveTheFloorAndNoMore()
        {
            ResourceDeposits deposits = Deposits(GeologyUnit.Alluvium);
            var sites = new ExtractionSites(deposits);
            MapPoint at = Rich(deposits, ResourceKind.SandGravel);
            const int area = 20_000;
            float radius = ExtractionReach.Radius("aggregates", area);
            float floor = Ground - ExtractionReach.Depth("aggregates");
            Assert.That(ExtractionSites.FloorY(deposits, "aggregates", at), Is.EqualTo(floor));

            double expected = 0;
            foreach (ResourceKind kind in ResourceDeposits.ForIndustryResource("aggregates"))
            {
                foreach ((int i, int j) in deposits.CellsAround(at.X, at.Z, radius)) expected += deposits.RemainingBetween(kind, i, j, float.PositiveInfinity, floor);
            }

            double left = sites.RemainingTonnes("aggregates", "aggregates", at, area);
            Assert.That(left, Is.EqualTo(expected).Within(expected * 1e-6));
            Assert.That(left, Is.GreaterThan(1_000.0));

            double got = sites.Extract("aggregates", "aggregates", at, area, 1_000.0);
            Assert.That(got, Is.EqualTo(1_000.0).Within(1.0));
            Assert.That(sites.RemainingTonnes("aggregates", "aggregates", at, area), Is.EqualTo(left - 1_000.0).Within(left * 1e-4 + 1.0));

            // Without the RemainingTonnes before it, Extract works out the same; it never takes more than there is.
            double rest = sites.Extract("aggregates", "aggregates", at, area, left * 10);
            Assert.That(rest, Is.EqualTo(left - 1_000.0).Within(left * 1e-4 + 1.0));
            Assert.That(sites.RemainingTonnes("aggregates", "aggregates", at, area), Is.EqualTo(0.0).Within(left * 1e-4 + 1.0));
            Assert.That(sites.Extract("aggregates", "aggregates", at, area, 100.0), Is.EqualTo(0.0).Within(left * 1e-4 + 1.0));
        }

        [Test]
        public void TheSameMapTakesTheSameOnEveryRun()
        {
            float RunOnce()
            {
                ResourceDeposits deposits = Deposits(GeologyUnit.Alluvium);
                var sites = new ExtractionSites(deposits);
                MapPoint at = Rich(deposits, ResourceKind.SandGravel);
                for (int day = 0; day < 5; day++)
                {
                    sites.RemainingTonnes("aggregates", "aggregates", at, 20_000);
                    sites.Extract("aggregates", "aggregates", at, 20_000, 777.7);
                }

                float sum = 0f;
                foreach ((int i, int j) in deposits.CellsAround(at.X, at.Z, 200f)) sum += deposits.ExtractedAt(ResourceKind.SandGravel, i, j);
                return sum;
            }

            Assert.That(RunOnce(), Is.EqualTo(RunOnce()));
        }

        // ---- The economy's side -----------------------------------------------

        /// <summary>A pile of the resource, the same wherever the site is.</summary>
        sealed class Pile : INaturalResources
        {
            public double Tonnes;
            public bool Reaches(string resource, MapPoint at, int floorAreaM2) => Tonnes > 0;
            public double RemainingTonnes(string resource, string good, MapPoint at, int floorAreaM2) => Tonnes;

            public double Extract(string resource, string good, MapPoint at, int floorAreaM2, double tonnes)
            {
                double got = System.Math.Min(tonnes, Tonnes);
                Tonnes -= got;
                return got;
            }
        }

        static EconomyWorld Quarrying(Pile pile, out Firm quarry)
        {
            var c = new GoodsCatalog();
            c.Add(new GoodDef { Id = "aggregates", Sector = GoodSector.Primary, Cargo = CargoClass.Bulk, WorldPriceCents = 15_00 });
            var def = new IndustryDef { Id = "quarry", Resource = "aggregates", PollutionClass = 2, SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 2 };
            def.Outputs.Add(new GoodRate(0, 30_000));
            c.Add(def);
            var sites = new VirtualSites();
            sites.Resources.Add("aggregates");
            var services = new EconomyServices { Households = new SyntheticHouseholds(0, new MapPoint(0, 0), 1500, 5), Sites = sites, Resources = pile };
            var w = new EconomyWorld(c, new FixedFiscalRules(), services, 5, GameCalendar.ToMilliseconds(2026, 1, 1));
            sites.TryFindSite("industrial", 2, 100, "aggregates", new MapPoint(0, 0), out FirmSite site);
            quarry = w.Found(def, site);
            for (int i = 0; i < 2; i++) quarry.Employees.Add(new Employee { PersonId = -100 - i, HouseholdId = -1, Skill = SkillLevel.Basic, RegionId = -1 });
            return w;
        }

        /// <summary>Aggregates made over a day, milli-tonnes.</summary>
        static long Day(EconomyWorld w)
        {
            long before = w.GoodsThisMonth[0].ProducedMu;
            long now = w.NowMs;
            for (int h = 0; h < 24; h++) w.Step(now += EconomyMath.MsPerHour);
            return w.GoodsThisMonth[0].ProducedMu - before;
        }

        [Test]
        public void AQuarrySlowsOverItsLastYearAndStops()
        {
            // Two workers make 60 t a day: 21,900 t a year.
            var pile = new Pile { Tonnes = 1_000_000 };
            EconomyWorld w = Quarrying(pile, out Firm quarry);
            Assert.That(Day(w), Is.EqualTo(60_000), "full rate while a year of it is left");
            Assert.That(pile.Tonnes, Is.EqualTo(1_000_000 - 60.0).Within(1e-6), "what it made came out of the ground");

            pile.Tonnes = 21_900 / 2.0;
            long half = Day(w);
            Assert.That(half, Is.InRange(29_000, 30_001), "half a year left: half the rate");

            pile.Tonnes = 500;
            Assert.That(Day(w), Is.EqualTo(0), "under 5 % of its rate it does not pay to dig");
            Assert.That(pile.Tonnes, Is.EqualTo(500.0));
        }

        [Test]
        public void UnlimitedResourcesSkipDepletion()
        {
            var pile = new Pile { Tonnes = 0 };
            EconomyWorld w = Quarrying(pile, out _);
            Assert.That(Day(w), Is.EqualTo(0), "nothing left, nothing made");
            w.UnlimitedResources = true;
            Assert.That(Day(w), Is.EqualTo(60_000));
            Assert.That(pile.Tonnes, Is.EqualTo(0.0), "the cheat takes nothing out");
        }
    }
}
