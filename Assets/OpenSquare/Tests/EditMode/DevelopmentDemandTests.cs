using System.Linq;
using NUnit.Framework;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Transport;
using OpenSquare.Core.Zoning;

namespace OpenSquare.Tests
{
    /// <summary>Development driven by demand (issue #258): the demand model, and firms telling it what premises they lack.</summary>
    public class DevelopmentDemandTests
    {
        const int Housing = DevelopmentDemand.Housing, Shops = DevelopmentDemand.Shops, Offices = DevelopmentDemand.Offices, Industry = DevelopmentDemand.Industry;

        static DevelopmentDemand.Inputs City(int households = 1000, int homes = 1000, int vacant = 0, int attraction = 60) => new DevelopmentDemand.Inputs
        {
            Households = households,
            Homes = homes,
            VacantHomes = vacant,
            Attraction = attraction,
            PremisesWantedM2 = new long[DevelopmentDemand.UseCount],
            PremisesVacantM2 = new long[DevelopmentDemand.UseCount],
            PremisesBuildingM2 = new long[DevelopmentDemand.UseCount],
        };

        [Test]
        public void AnAttractiveCityWithNoEmptyHomesWantsHomes()
        {
            DevelopmentDemand d = DevelopmentDemand.Compute(City());
            // 1000 households at 60 attraction: 24 would arrive; 40 homes kept empty for moves.
            Assert.That(d.WouldBeArrivals, Is.EqualTo(24));
            Assert.That(d.Wanted[Housing], Is.EqualTo(24 + 40));
            Assert.That(d.Shortfall[Housing], Is.EqualTo(64));
            Assert.That(d.Permille[Housing], Is.EqualTo(1000));
        }

        [Test]
        public void TheDifficultyScalesArrivalsAndBusinessSpace()
        {
            DevelopmentDemand.Inputs input = City();
            input.PremisesWantedM2[Shops] = 1000;
            input.DemandPercent = 100;
            Assert.That(DevelopmentDemand.Compute(input).Wanted[Shops], Is.EqualTo(1000));

            input.DemandPercent = 150;
            DevelopmentDemand more = DevelopmentDemand.Compute(input);
            Assert.That(more.WouldBeArrivals, Is.EqualTo(36));
            Assert.That(more.Wanted[Shops], Is.EqualTo(1500));

            input.DemandPercent = 50;
            DevelopmentDemand less = DevelopmentDemand.Compute(input);
            Assert.That(less.WouldBeArrivals, Is.EqualTo(12));
            Assert.That(less.Wanted[Shops], Is.EqualTo(500));
        }

        [Test]
        public void EmptyAndRisingHomesMeetTheNeed()
        {
            DevelopmentDemand.Inputs input = City(vacant: 30);
            input.HomesBuilding = 20;
            DevelopmentDemand d = DevelopmentDemand.Compute(input);
            Assert.That(d.Shortfall[Housing], Is.EqualTo(14));
            Assert.That(d.Permille[Housing], Is.EqualTo(14 * 1000 / 64));

            input.VacantHomes = 200;
            Assert.That(DevelopmentDemand.Compute(input).Permille[Housing], Is.EqualTo(0), "plenty empty: nothing to build");
        }

        [Test]
        public void NobodyComesToAnUnattractiveCityButTheHomelessStillNeedHomes()
        {
            DevelopmentDemand.Inputs input = City(attraction: DevelopmentDemand.MinAttraction - 1, vacant: 40);
            Assert.That(DevelopmentDemand.Compute(input).WouldBeArrivals, Is.EqualTo(0));
            Assert.That(DevelopmentDemand.Compute(input).Permille[Housing], Is.EqualTo(0));
            input.Homeless = 10;
            Assert.That(DevelopmentDemand.Compute(input).Shortfall[Housing], Is.EqualTo(10));
        }

        [Test]
        public void AnEmptyMapStillDrawsAFewHouseholds()
        {
            DevelopmentDemand d = DevelopmentDemand.Compute(City(households: 0, homes: 0));
            Assert.That(d.WouldBeArrivals, Is.EqualTo(DevelopmentDemand.MinArrivals));
            Assert.That(d.Permille[Housing], Is.EqualTo(1000));
            Assert.That(d.Permille[Shops], Is.EqualTo(0), "no firm and no job seeker asks for shops");
        }

        [Test]
        public void FirmsLookingForPremisesAndJobSeekersAskForBusinessFloorSpace()
        {
            DevelopmentDemand.Inputs input = City();
            input.PremisesWantedM2[Offices] = 500;
            input.JobSeekers = 120;
            input.OpenJobs = 20;
            DevelopmentDemand d = DevelopmentDemand.Compute(input);
            // 100 idle seekers × 25 m², split 40 % shops, 20 % offices, 40 % industry.
            Assert.That(d.Wanted[Shops], Is.EqualTo(1000));
            Assert.That(d.Wanted[Offices], Is.EqualTo(500 + 500));
            Assert.That(d.Wanted[Industry], Is.EqualTo(1000));
            Assert.That(d.Permille[Offices], Is.EqualTo(1000));

            input.PremisesVacantM2[Industry] = 600;
            input.PremisesBuildingM2[Industry] = 300;
            Assert.That(DevelopmentDemand.Compute(input).Permille[Industry], Is.EqualTo(100), "empty and rising premises count against it");
        }

        [Test]
        public void EachBuildingStartedTakesItsShareOffTheDemand()
        {
            DevelopmentDemand.Inputs input = City();
            input.PremisesWantedM2[Shops] = 400;
            DevelopmentDemand d = DevelopmentDemand.Compute(input);
            var mixed = new long[] { 700, 300, 0, 0, 0 };
            int before = d.ForMix(mixed);
            Assert.That(before, Is.EqualTo(1000));

            d.Supply(32, new long[] { 0, 200, 0, 0, 0 });
            Assert.That(d.Shortfall[Housing], Is.EqualTo(32));
            Assert.That(d.Permille[Housing], Is.EqualTo(500));
            Assert.That(d.Permille[Shops], Is.EqualTo(500));
            Assert.That(d.ForMix(mixed), Is.EqualTo(500));

            d.Supply(100, new long[] { 0, 1000, 0, 0, 0 });
            Assert.That(d.ForMix(mixed), Is.EqualTo(0), "the need is met: developers stop");
            Assert.That(d.ForMix(new long[] { 0, 0, 0, 1000, 0 }), Is.EqualTo(0), "nobody asks for industry");
            Assert.That(d.ForMix(new long[5]), Is.EqualTo(0), "a zone that grows nothing");
        }

        [Test]
        public void WithNoCityToAskEverythingIsWanted()
        {
            DevelopmentDemand d = DevelopmentDemand.Everything();
            Assert.That(d.Unconstrained, Is.True);
            d.Supply(1_000_000, new long[] { 0, 1_000_000, 1_000_000, 1_000_000, 1_000_000 });
            Assert.That(d.ForMix(new long[] { 500, 500, 0, 0, 0 }), Is.EqualTo(1000));
        }

        // ---------------- The main reason (issue #678) ----------------

        [Test]
        public void ACityNobodyWantsToMoveToSaysWhetherJobsOrLifeKeepThemAway()
        {
            DevelopmentDemand.Inputs input = City(attraction: DevelopmentDemand.MinAttraction - 1);
            input.ReferenceUnemploymentPermille = 60;
            input.UnemploymentPermille = 200; // 35 points off
            input.ReferenceQualityOfLife = 60;
            input.QualityOfLife = 50; // 10 points off
            Assert.That(DevelopmentDemand.Compute(input).MainReason(), Is.EqualTo(DemandReason.NewcomersWantJobs));

            input.UnemploymentPermille = 80; // 5 off
            Assert.That(DevelopmentDemand.Compute(input).MainReason(out int use), Is.EqualTo(DemandReason.NewcomersWantQualityOfLife));
            Assert.That(use, Is.EqualTo(Housing));
        }

        [Test]
        public void HomesAreExplainedByTheLargestPartOfWhatIsWanted()
        {
            // 24 would arrive, 40 homes kept empty for moves.
            Assert.That(DevelopmentDemand.Compute(City()).MainReason(), Is.EqualTo(DemandReason.EmptyHomesForMoves));
            Assert.That(DevelopmentDemand.Compute(City(households: 0, homes: 0)).MainReason(), Is.EqualTo(DemandReason.HouseholdsMovingIn));
            DevelopmentDemand.Inputs input = City();
            input.Homeless = 100;
            Assert.That(DevelopmentDemand.Compute(input).MainReason(), Is.EqualTo(DemandReason.HomelessHouseholds));
        }

        [Test]
        public void BusinessDemandSaysNoJobsOrWhichPremisesFirmsLack()
        {
            DevelopmentDemand.Inputs input = City(vacant: 100); // homes are plentiful
            input.PremisesWantedM2[Shops] = 3000;
            input.JobSeekers = 40; // 400 m² of shops
            Assert.That(DevelopmentDemand.Compute(input).MainReason(out int use), Is.EqualTo(DemandReason.NoShops));
            Assert.That(use, Is.EqualTo(Shops));

            input.PremisesWantedM2[Shops] = 100;
            input.JobSeekers = 400; // 4000 m² of shops and of industry: shops come first on an equal shortfall
            Assert.That(DevelopmentDemand.Compute(input).MainReason(), Is.EqualTo(DemandReason.NoJobs));

            input.JobSeekers = 0;
            input.PremisesWantedM2[Industry] = 5000;
            Assert.That(DevelopmentDemand.Compute(input).MainReason(), Is.EqualTo(DemandReason.NoIndustry), "equal demand: the larger shortfall");
        }

        [Test]
        public void TheReasonFollowsWhatIsBuiltAndIsNoneWithoutACity()
        {
            Assert.That(DevelopmentDemand.Compute(City(vacant: 100)).MainReason(), Is.EqualTo(DemandReason.EnoughBuilt));
            DevelopmentDemand.Inputs input = City();
            input.PremisesWantedM2[Offices] = 200;
            DevelopmentDemand d = DevelopmentDemand.Compute(input);
            input.PremisesWantedM2[Offices] = 0; // the caller's array is its own
            d.Supply(1000, new long[5]);
            Assert.That(d.MainReason(), Is.EqualTo(DemandReason.NoOffices), "homes are met by today's sites");
            Assert.That(DevelopmentDemand.Everything().MainReason(), Is.EqualTo(DemandReason.None));
        }

        [Test]
        public void TaxesOverTheNeutralRateWeighOnArrivalsAndSpace()
        {
            Assert.That(DevelopmentDemand.TaxFactorPermille(0), Is.EqualTo(1000), "not given is neutral");
            Assert.That(DevelopmentDemand.TaxFactorPermille(1000), Is.EqualTo(1000));
            Assert.That(DevelopmentDemand.TaxFactorPermille(2000), Is.EqualTo(800));
            Assert.That(DevelopmentDemand.TaxFactorPermille(5000), Is.EqualTo(800), "capped at twice the neutral rate");
            Assert.That(DevelopmentDemand.TaxFactorPermille(500), Is.EqualTo(1100), "lighter taxes bring a few more");

            DevelopmentDemand.Inputs input = City(households: 10_000, homes: 1000);
            Assert.That(DevelopmentDemand.Compute(input).WouldBeArrivals, Is.EqualTo(240));
            input.ResidentTaxPermille = 2000;
            Assert.That(DevelopmentDemand.Compute(input).WouldBeArrivals, Is.EqualTo(192));

            input = City();
            input.PremisesWantedM2[Shops] = 1000;
            long neutral = DevelopmentDemand.Compute(input).Wanted[Shops];
            input.BusinessTaxPermille = 2000;
            Assert.That(DevelopmentDemand.Compute(input).Wanted[Shops], Is.EqualTo(neutral * 8 / 10));
        }

        [Test]
        public void TaxesAreNamedWhenTheyAreWhatKeepsDemandDown()
        {
            DevelopmentDemand.Inputs input = City(households: 10_000, homes: 1000, vacant: 1000);
            Assert.That(DevelopmentDemand.Compute(input).MainReason(), Is.EqualTo(DemandReason.EnoughBuilt));
            input.ResidentTaxPermille = 1200;
            Assert.That(DevelopmentDemand.Compute(input).MainReason(), Is.EqualTo(DemandReason.EnoughBuilt), "a few percent is not the reason");
            input.ResidentTaxPermille = 2000;
            Assert.That(DevelopmentDemand.Compute(input).MainReason(out int use), Is.EqualTo(DemandReason.TaxesOnHouseholds));
            Assert.That(use, Is.EqualTo(Housing));

            input = City(households: 10_000, homes: 1000);
            input.ResidentTaxPermille = 2000;
            Assert.That(DevelopmentDemand.Compute(input).MainReason(), Is.EqualTo(DemandReason.HouseholdsMovingIn), "much is still wanted: taxes are not the reason");

            input = City(vacant: 100);
            input.PremisesWantedM2[Shops] = 100_000;
            input.PremisesVacantM2[Shops] = 79_000;
            input.BusinessTaxPermille = 2000;
            Assert.That(DevelopmentDemand.Compute(input).MainReason(out use), Is.EqualTo(DemandReason.TaxesOnBusiness));
            Assert.That(use, Is.EqualTo(Shops));
        }

        [Test]
        public void TaxPressureIsTheMeanOfTheRatesAgainstTheirNeutral()
        {
            var none = new TaxPressure();
            Assert.That(none.Permille, Is.EqualTo(1000));
            var p = new TaxPressure();
            p.Add(500, 500);
            p.Add(300, 200);
            p.Add(900, 0); // no neutral rate to compare with
            Assert.That(p.Permille, Is.EqualTo(1250));
            p.Add(10_000, 100);
            Assert.That(p.Permille, Is.EqualTo((1000 + 1500 + 2000) / 3));
        }

        // ---------------- The economy's side ----------------

        /// <summary>A town without any premises: every firm that wants to open finds nowhere.</summary>
        sealed class NoSites : IFirmSites
        {
            public bool TryFindSite(string landUse, int pollutionClass, int minFloorAreaM2, string resource, MapPoint near, out FirmSite site)
            {
                site = default;
                return false;
            }

            public bool TryGetSite(int siteId, out FirmSite site)
            {
                site = default;
                return false;
            }

            public void Occupy(int siteId, int firmId) { }
            public void Vacate(int siteId) { }
        }

        static GoodsCatalog ShopsAndOffices()
        {
            var c = new GoodsCatalog();
            c.Add(new GoodDef { Id = "bread", Cargo = CargoClass.General, WorldPriceCents = 3000_00, HouseholdMicroPerPersonDay = 1000, IncomeElasticityMilli = 300, Necessity = 5 });
            var shop = new IndustryDef { Id = "shop", Kind = IndustryKind.Retail, LandUse = "commercial", SkillMixMilli = new[] { 1000, 0, 0, 0 }, SalesCentsPerWorkerDay = 600_00, StartWorkers = 3 };
            shop.Sells.Add(0);
            c.Add(shop);
            return c;
        }

        static EconomyWorld Town(IFirmSites sites)
        {
            var connections = new FixedConnections();
            connections.Set(new[] { new ExternalLinkView { Id = 1, Mode = TransportMode.Road, Position = new MapPoint(-5000, 0), RegionId = 0 } });
            var services = new EconomyServices
            {
                Households = new SyntheticHouseholds(400, new MapPoint(0, 0), 1500, 7),
                Sites = sites,
                Connections = connections,
            };
            return new EconomyWorld(ShopsAndOffices(), new FixedFiscalRules(), services, 7, GameCalendar.ToMilliseconds(2026, 1, 1));
        }

        static void RunHours(EconomyWorld w, long hours)
        {
            long now = w.NowMs;
            for (long h = 0; h < hours; h++) w.Step(now += EconomyMath.MsPerHour);
        }

        [Test]
        public void ShopsThatFindNoPremisesAreCountedAsDemandAndSaved()
        {
            Assert.That(EconomyWorld.PremisesUse(new IndustryDef { Kind = IndustryKind.Office, LandUse = "commercial" }), Is.EqualTo(EconomyWorld.PremisesOffices));
            Assert.That(EconomyWorld.PremisesUse(new IndustryDef { Kind = IndustryKind.Service, LandUse = "commercial" }), Is.EqualTo(EconomyWorld.PremisesShops));
            Assert.That(EconomyWorld.PremisesUse(new IndustryDef { LandUse = "agricultural" }), Is.EqualTo(EconomyWorld.PremisesFarming));
            Assert.That(EconomyWorld.PremisesUse(new IndustryDef { LandUse = "industrial" }), Is.EqualTo(EconomyWorld.PremisesIndustry));

            EconomyWorld w = Town(new NoSites());
            RunHours(w, 24 * 95);
            Assert.That(w.ActiveFirms.Count(), Is.EqualTo(0));
            Assert.That(w.PremisesWantedM2(EconomyWorld.PremisesShops), Is.GreaterThan(0), "the shops that would open asked for floor space");
            Assert.That(w.PremisesWantedM2(EconomyWorld.PremisesIndustry), Is.EqualTo(0));

            using var stream = new System.IO.MemoryStream();
            using (var writer = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, true)) w.Write(writer);
            var loaded = new EconomyWorld(ShopsAndOffices(), new FixedFiscalRules(), new EconomyServices(), w.Seed, 0);
            stream.Position = 0;
            using (var reader = new System.IO.BinaryReader(stream)) loaded.Read(reader);
            Assert.That(loaded.PremisesWantedM2(EconomyWorld.PremisesShops), Is.EqualTo(w.PremisesWantedM2(EconomyWorld.PremisesShops)));
        }

        [Test]
        public void FirmsWithRoomAskForNothing()
        {
            EconomyWorld w = Town(new VirtualSites());
            RunHours(w, 24 * 95);
            Assert.That(w.PremisesWantedM2(EconomyWorld.PremisesShops), Is.EqualTo(0));
        }
    }
}
