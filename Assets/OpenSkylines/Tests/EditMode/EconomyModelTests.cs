using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>The economy model on its own: plain C#, a small hand-made catalogue, stand-in services.</summary>
    public class EconomyModelTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);
        const long Hour = EconomyMath.MsPerHour;

        /// <summary>Grain from farms, bread from bakeries, sold in shops; offices sell business services.</summary>
        static GoodsCatalog SmallCatalog()
        {
            var c = new GoodsCatalog();
            c.Add(new GoodDef { Id = "grain", Sector = GoodSector.Primary, Cargo = CargoClass.Bulk, WorldPriceCents = 230_00 });
            c.Add(new GoodDef { Id = "bread", Cargo = CargoClass.General, WorldPriceCents = 3000_00, HouseholdMicroPerPersonDay = 1000, IncomeElasticityMilli = 300, Necessity = 5 });
            c.Add(new GoodDef { Id = "advice", Sector = GoodSector.Service, Cargo = CargoClass.None, Unit = "h", WorldPriceCents = 60_00 });
            var farm = new IndustryDef { Id = "farm", LandUse = "agricultural", SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 2 };
            farm.Outputs.Add(new GoodRate(0, 1000));
            c.Add(farm);
            var bakery = new IndustryDef { Id = "bakery", SkillMixMilli = new[] { 500, 500, 0, 0 }, StartWorkers = 4 };
            bakery.Inputs.Add(new GoodRate(0, 400));
            bakery.Inputs.Add(new GoodRate(2, 100));
            bakery.Outputs.Add(new GoodRate(1, 250));
            c.Add(bakery);
            var shop = new IndustryDef { Id = "shop", Kind = IndustryKind.Retail, LandUse = "commercial", SkillMixMilli = new[] { 1000, 0, 0, 0 }, SalesCentsPerWorkerDay = 600_00, StartWorkers = 3 };
            shop.Sells.Add(1);
            c.Add(shop);
            var office = new IndustryDef { Id = "office", Kind = IndustryKind.Office, LandUse = "commercial", SkillMixMilli = new[] { 0, 0, 1000, 0 }, StartWorkers = 2 };
            office.Outputs.Add(new GoodRate(2, 3500));
            c.Add(office);
            return c;
        }

        static EconomyWorld World(GoodsCatalog catalog, int households = 400, bool links = true, uint seed = 11)
        {
            var services = new EconomyServices
            {
                Households = new SyntheticHouseholds(households, new MapPoint(0, 0), 1500, seed),
                Sites = new VirtualSites(),
            };
            if (links)
            {
                var c = new FixedConnections();
                c.Set(new[] { new ExternalLinkView { Id = 1, Mode = TransportMode.Road, Position = new MapPoint(-5000, 0), RegionId = 0 } });
                services.Connections = c;
            }

            return new EconomyWorld(catalog, new FixedFiscalRules(), services, seed, Start);
        }

        static void RunHours(EconomyWorld w, long hours)
        {
            long now = w.NowMs;
            for (long h = 0; h < hours; h++) w.Step(now += Hour);
        }

        [Test]
        public void MoneyMathIsExactAndBig()
        {
            Assert.That(EconomyMath.Value(2500, 3000_00), Is.EqualTo(7500_00), "2.5 t at 3000 a tonne");
            Assert.That(EconomyMath.MulDiv(long.MaxValue / 2, 4, 8), Is.EqualTo(long.MaxValue / 4));
            Assert.That(EconomyMath.Sqrt(99_999_999L * 99_999_999L), Is.EqualTo(99_999_999L));
            Assert.That(new MapPoint(0, 0).DistanceTo(new MapPoint(3000, 4000)), Is.EqualTo(5000));
            Assert.That(MunicipalBudget.Annuity(1_200_00, 0, 12), Is.EqualTo(100_00));
        }

        [Test]
        public void CatalogRejectsBadIndustries()
        {
            GoodsCatalog c = SmallCatalog();
            Assert.Throws<System.ArgumentException>(() => c.Add(new GoodDef { Id = "grain", WorldPriceCents = 1 }), "duplicate id");
            Assert.Throws<System.ArgumentException>(() => c.Add(new IndustryDef { Id = "nothing", SkillMixMilli = new[] { 1000, 0, 0, 0 } }), "makes nothing");
            var badMix = new IndustryDef { Id = "badmix", SkillMixMilli = new[] { 500, 0, 0, 0 } };
            badMix.Outputs.Add(new GoodRate(0, 1));
            Assert.Throws<System.ArgumentException>(() => c.Add(badMix), "skill shares must add up to 1");
            var serviceShop = new IndustryDef { Id = "serviceshop", Kind = IndustryKind.Retail, SkillMixMilli = new[] { 1000, 0, 0, 0 }, SalesCentsPerWorkerDay = 1 };
            serviceShop.Sells.Add(2);
            Assert.Throws<System.ArgumentException>(() => c.Add(serviceShop), "services are not stocked");
        }

        [Test]
        public void ContentReaderBuildsTheCatalog()
        {
            var root = new Dictionary<string, object>
            {
                ["goods"] = new List<object>
                {
                    new Dictionary<string, object> { ["id"] = "ore", ["sector"] = "primary", ["cargo"] = "bulk", ["price"] = 120.0 },
                    new Dictionary<string, object> { ["id"] = "tools", ["price"] = 9.99, ["household"] = 0.0001 },
                },
                ["industries"] = new List<object>
                {
                    new Dictionary<string, object>
                    {
                        ["id"] = "smithy", ["skills"] = new Dictionary<string, object> { ["basic"] = 0.25, ["skilled"] = 0.75 },
                        ["inputs"] = new Dictionary<string, object> { ["ore"] = 0.5 },
                        ["outputs"] = new Dictionary<string, object> { ["tools"] = 0.02 },
                        ["workers"] = new Dictionary<string, object> { ["min"] = 1.0, ["max"] = 9.0, ["start"] = 2.0 },
                    },
                },
            };
            var c = new GoodsCatalog();
            GoodsContentReader.Read(c, root, "test");
            Assert.That(c.Good("tools").WorldPriceCents, Is.EqualTo(999));
            Assert.That(c.Good("tools").HouseholdMicroPerPersonDay, Is.EqualTo(100));
            IndustryDef smithy = c.Industry("smithy");
            Assert.That(smithy.SkillMixMilli, Is.EqualTo(new[] { 250, 750, 0, 0 }));
            Assert.That(smithy.Inputs.Single().MuPerWorkerDay, Is.EqualTo(500));
            Assert.That(smithy.StartWorkers, Is.EqualTo(2));

            root["industries"] = new List<object> { new Dictionary<string, object> { ["id"] = "x", ["outputs"] = new Dictionary<string, object> { ["gold"] = 1.0 } } };
            var ex = Assert.Throws<GoodsContentReader.ContentException>(() => GoodsContentReader.Read(new GoodsCatalog(), root, "test"));
            StringAssert.Contains("gold", ex.Message);
        }

        [Test]
        public void SameSeedSameEconomy()
        {
            string Run()
            {
                EconomyWorld w = World(SmallCatalog());
                RunHours(w, 24 * 120);
                return string.Join(";", w.Firms.Select(f => $"{f.Industry.Id}{f.Id}:{f.Workers}:{f.Cash}:{string.Join(",", f.Stock)}"))
                       + "|" + w.Budget.BalanceCents + "|" + string.Join(",", w.Labour.Select(l => l.WageCents));
            }

            string first = Run();
            Assert.That(first.Length, Is.GreaterThan(10));
            Assert.That(Run(), Is.EqualTo(first));
        }

        [Test]
        public void HouseholdDemandFoundsShopsAndMakers()
        {
            EconomyWorld w = World(SmallCatalog());
            RunHours(w, 24 * 31 * 8);
            List<Firm> firms = w.ActiveFirms.ToList();
            Assert.That(firms.Any(f => f.Industry.Id == "shop"), "bread bought outside is room for a shop");
            Assert.That(firms.Any(f => f.Industry.Id == "bakery"), "bread the shops import is room for a bakery");
            Assert.That(firms.Sum(f => f.Workers), Is.GreaterThan(0));
            Assert.That(w.GoodsLastMonth[1].SoldToHouseholdsMu, Is.GreaterThan(0), "households buy bread locally");
        }

        [Test]
        public void BuyersTakeTheCheapestDeliveredOffer()
        {
            GoodsCatalog c = SmallCatalog();
            EconomyWorld w = World(c, households: 0);
            var sites = (VirtualSites)w.Services.Sites;
            sites.TryFindSite("agricultural", 0, 100, null, new MapPoint(100, 0), out FirmSite farmSite);
            Firm farm = w.Found(c.Industry("farm"), farmSite);
            farm.Stock[0] = 50_000;
            sites.TryFindSite("industrial", 0, 100, null, new MapPoint(200, 0), out FirmSite bakerySite);
            Firm bakery = w.Found(c.Industry("bakery"), bakerySite);
            // Staff the bakery by hand: there are no households.
            for (int i = 0; i < 4; i++) bakery.Employees.Add(new Employee { PersonId = -100 - i, HouseholdId = -1, Skill = SkillLevel.Basic, RegionId = -1 });

            RunHours(w, 48);
            Assert.That(farm.Stock[0], Is.LessThan(50_000), "the farm next door beats grain from 5 km away");
            Assert.That(w.GoodsThisMonth[0].ImportedMu, Is.EqualTo(0));

            RunHours(w, 24);
            Assert.That(bakery.Stock[0] + bakery.InTransit[0], Is.GreaterThan(0), "the grain arrives");
            Assert.That(w.GoodsThisMonth[2].ImportedMu, Is.GreaterThan(0), "with no office, business services come from outside, without a link");
        }

        [Test]
        public void WagesRiseWhenJobsGoUnfilled()
        {
            GoodsCatalog c = SmallCatalog();
            EconomyWorld w = World(c, households: 30, links: false);
            long before = w.Labour[2].WageCents;
            var sites = (VirtualSites)w.Services.Sites;
            for (int i = 0; i < 6; i++)
            {
                sites.TryFindSite("commercial", 0, 100, null, new MapPoint(0, 0), out FirmSite site);
                Firm office = w.Found(c.Industry("office"), site);
                office.TargetWorkers = 40;
                office.Cash = 1_000_000_000_00;
            }

            RunHours(w, 24 * 70);
            Assert.That(w.Labour[2].Vacancies, Is.GreaterThan(0));
            Assert.That(w.Labour[2].WageCents, Is.GreaterThan(before), "a shortage of graduates raises their wage");
            Assert.That(w.Labour[0].WageCents, Is.GreaterThanOrEqualTo(new FixedFiscalRules().MinimumWageMonthCents), "never below the minimum wage");
        }

        [Test]
        public void TaxRatesStayWithinTheRules()
        {
            var b = new MunicipalBudget(new FixedFiscalRules(), Start);
            Assert.That(b.TaxRateBp("income"), Is.EqualTo(300));
            Assert.That(b.SetTaxRate("income", 900), Is.Not.Null, "above the legal maximum");
            Assert.That(b.SetTaxRate("income", 450), Is.Null);
            Assert.That(b.TaxRateBp("income"), Is.EqualTo(450));
            Assert.That(b.SetTaxRate("vat", 100), Is.Not.Null, "no such tax");
            Assert.That(b.SetFee("waste", 40_00), Is.Not.Null);
            Assert.That(b.SetFee("waste", 12_00), Is.Null);
        }

        [Test]
        public void LoansRespectTheDebtLimitAndRepay()
        {
            var rules = new FixedFiscalRules { StartingCashCents = 1_000_000_00 };
            var b = new MunicipalBudget(rules, Start) { MinimumDebtLimitCents = 2_000_000_00 };
            Assert.That(b.TakeLoan(3_000_000_00, 10, Start), Is.Not.Null, "over the limit");
            int cheap = b.OfferedRateBp(100_000_00);
            int dear = b.OfferedRateBp(1_900_000_00);
            Assert.That(dear, Is.GreaterThan(cheap), "banks charge more near the limit");
            Assert.That(b.TakeLoan(1_200_000_00, 2, Start), Is.Null);
            Assert.That(b.BalanceCents, Is.EqualTo(2_200_000_00));
            Assert.That(b.DebtCents, Is.EqualTo(1_200_000_00));

            long now = Start;
            for (int m = 0; m < 24; m++) b.CloseMonth(now += 31 * EconomyMath.MsPerDay, 0, _ => true);
            Assert.That(b.Loans, Is.Empty, "repaid after 24 instalments");
            long interest = b.History.Sum(h => h.Expenses.Where(e => e.Key.StartsWith("interest:")).Sum(e => e.Value));
            Assert.That(interest, Is.GreaterThan(0));
        }

        [Test]
        public void GrantsAreDecidedAndClawedBack()
        {
            var b = new MunicipalBudget(new FixedFiscalRules(), Start);
            long cash = b.BalanceCents;
            Assert.That(b.ApplyForGrant("urban_mobility", 10_000, Start), Is.Null);
            Assert.That(b.ApplyForGrant("urban_mobility", 10_000, Start), Is.Not.Null, "one open application at a time");

            long now = Start;
            b.CloseMonth(now += 31 * EconomyMath.MsPerDay, 10_000, _ => true);
            b.CloseMonth(now += 31 * EconomyMath.MsPerDay, 10_000, _ => true);
            Grant g = b.Grants.Single();
            Assert.That(g.Status, Is.EqualTo(GrantStatus.Approved));
            Assert.That(b.History.Last().Income["grant:urban_mobility"], Is.EqualTo(2_000_000_00));

            b.ReportProject("transit", 1_000_000_00);
            Assert.That(g.Status, Is.EqualTo(GrantStatus.Approved), "the grant expects 2 000 000 / 60 % spent");
            for (int m = 0; m < 37; m++) b.CloseMonth(now += 31 * EconomyMath.MsPerDay, 10_000, _ => true);
            Assert.That(g.Status, Is.EqualTo(GrantStatus.ClawedBack));

            var b2 = new MunicipalBudget(new FixedFiscalRules(), Start);
            b2.ApplyForGrant("urban_mobility", 10_000, Start);
            now = Start;
            b2.CloseMonth(now += 31 * EconomyMath.MsPerDay, 10_000, _ => true);
            b2.CloseMonth(now += 31 * EconomyMath.MsPerDay, 10_000, _ => true);
            b2.ReportProject("transit", 3_400_000_00);
            Assert.That(b2.Grants.Single().Status, Is.EqualTo(GrantStatus.Completed));
            Assert.That(cash, Is.GreaterThan(0));
        }

        /// <summary>Issue #300: grants named tags no building ever reported, so every one was clawed back.</summary>
        [Test]
        public void BuildingWhatAGrantFundsMeetsIt()
        {
            var rules = new FixedFiscalRules();
            rules.GrantList.Add(new GrantRule { Id = "water_network", Name = "Water and sanitation fund", AmountCents = 3_000_000_00, CoFundingBp = 2500, DeadlineMonths = 48, Requires = "water" });
            var b = new MunicipalBudget(rules, Start);
            Assert.That(b.ApplyForGrant("urban_mobility", 10_000, Start), Is.Null);
            Assert.That(b.ApplyForGrant("water_network", 10_000, Start), Is.Null);
            long now = Start;
            b.CloseMonth(now += 31 * EconomyMath.MsPerDay, 10_000, _ => true);
            b.CloseMonth(now += 31 * EconomyMath.MsPerDay, 10_000, _ => true);
            Grant transit = b.Grants.Single(g => g.Rule.Id == "urban_mobility");
            Grant water = b.Grants.Single(g => g.Rule.Id == "water_network");
            Assert.That(transit.Status, Is.EqualTo(GrantStatus.Approved));
            Assert.That(water.Status, Is.EqualTo(GrantStatus.Approved));

            // Car parks, power lines and plain roads are not what either grant funds.
            b.ReportProject(5_000_000_00, ProjectTags.ForTransport(TransportFacilityKind.ParkingGarage));
            b.ReportProject(5_000_000_00, ProjectTags.ForUtility(UtilityLayer.PowerMediumVoltage));
            b.ReportProject(5_000_000_00, ProjectTags.ForRoad(false));
            Assert.That(transit.SpentCents, Is.Zero);
            Assert.That(water.SpentCents, Is.Zero);

            // A bus depot and tram track are transit; a treatment works and a main are water.
            b.ReportProject(2_000_000_00, ProjectTags.ForTransport(TransportFacilityKind.BusDepot));
            b.ReportProject(1_400_000_00, ProjectTags.ForRoad(true));
            Assert.That(transit.Status, Is.EqualTo(GrantStatus.Completed));
            b.ReportProject(3_000_000_00, ProjectTags.ForUtility(UtilityLayer.WaterSources));
            b.ReportProject(1_000_000_00, ProjectTags.ForUtility(UtilityLayer.WaterDistribution));
            Assert.That(water.Status, Is.EqualTo(GrantStatus.Completed));
            Assert.That(water.SpentCents, Is.EqualTo(4_000_000_00), "each cost counts once");

            for (int m = 0; m < 50; m++) b.CloseMonth(now += 31 * EconomyMath.MsPerDay, 10_000, _ => true);
            Assert.That(b.Grants.Count(g => g.Status == GrantStatus.ClawedBack), Is.Zero, "nothing paid back");
        }

        [Test]
        public void TaxesAndTransfersReachTheBudget()
        {
            EconomyWorld w = World(SmallCatalog());
            RunHours(w, 24 * 31 * 4);
            BudgetMonth m = w.Budget.History.Last();
            Assert.That(m.Income.ContainsKey("transfer:general_fund"));
            Assert.That(m.Income.ContainsKey("tax:property_residential"));
            Assert.That(m.Income.ContainsKey("fee:waste"));
            Assert.That(m.CurrentRevenue, Is.GreaterThan(0));
            Assert.That(w.Budget.DebtLimitCents, Is.GreaterThan(0));
        }

        [Test]
        public void StateTaxesLeaveOnlyTheMunicipalShare()
        {
            var rules = new FixedFiscalRules();
            rules.TaxList.Add(new TaxRate { Id = "vat", Name = "VAT", Base = TaxBase.Sales, RateBp = 2300, MinRateBp = 2300, MaxRateBp = 2300, SetByState = true, MunicipalShareBp = 0 });
            rules.TaxList.Add(new TaxRate { Id = "irs_share", Name = "IRS share", Base = TaxBase.IncomeTaxCollected, RateBp = 500, MaxRateBp = 500, MunicipalShareBp = 10_000 });
            var services = new EconomyServices { Households = new SyntheticHouseholds(300, new MapPoint(0, 0), 1000, 5), Sites = new VirtualSites() };
            var c = new FixedConnections();
            c.Set(new[] { new ExternalLinkView { Id = 1, Mode = TransportMode.Road, Position = new MapPoint(-3000, 0) } });
            services.Connections = c;
            var w = new EconomyWorld(SmallCatalog(), rules, services, 5, Start);
            Assert.That(w.Budget.SetTaxRate("vat", 2000), Is.Not.Null, "the state sets VAT");
            RunHours(w, 24 * 31 * 6);
            Assert.That(w.Budget.History.Any(m => m.Income.ContainsKey("tax:vat")), Is.False, "none of the VAT reaches the municipality");
            Assert.That(w.Budget.History.Any(m => m.Income.ContainsKey("tax:irs_share")), "a share of the state's income tax does");
        }

        [Test]
        public void TheStatesTaxesNeedTheStatesPermission()
        {
            // Issue #329: state.taxes for a rate the state sets, finance.taxes for the municipality's.
            var rules = new FixedFiscalRules();
            rules.TaxList.Add(new TaxRate { Id = "vat", Name = "VAT", Base = TaxBase.Sales, RateBp = 2300, MinRateBp = 0, MaxRateBp = 10_000, SetByState = true });
            rules.TaxList.Add(new TaxRate { Id = "income", Name = "Local income tax", Base = TaxBase.Income, RateBp = 300, MaxRateBp = 800, MunicipalShareBp = 10_000 });
            Assert.That(MunicipalBudget.IsStateTax(rules, "vat"), Is.True);
            Assert.That(MunicipalBudget.IsStateTax(rules, "income"), Is.False);
            Assert.That(MunicipalBudget.IsStateTax(rules, "nothing"), Is.False);
            Assert.That(MunicipalBudget.IsStateTax(null, "vat"), Is.False, "no economy: no state taxes");
            Assert.That(MunicipalBudget.TaxPermission(rules, "vat"), Is.EqualTo(OpenSkylines.Core.Politics.Permissions.StateTaxes));
            Assert.That(MunicipalBudget.TaxPermission(rules, "income"), Is.EqualTo(OpenSkylines.Core.Politics.Permissions.FinanceTaxes));

            bool god = MunicipalBudget.GodMode;
            try
            {
                MunicipalBudget.GodMode = false;
                Assert.That(MunicipalBudget.PlayerSets(rules, "vat"), Is.False, "the state sets VAT");
                Assert.That(MunicipalBudget.PlayerSets(rules, "income"), Is.True);
                MunicipalBudget.GodMode = true;
                Assert.That(MunicipalBudget.PlayerSets(rules, "vat"), Is.True, "god mode: the player is the state");
            }
            finally
            {
                MunicipalBudget.GodMode = god;
            }

            // The rate the state chose reaches the budget the way a municipal one does.
            var b = new MunicipalBudget(rules, Start);
            b.SyncTaxRate("vat", 2100);
            Assert.That(b.TaxRateBp("vat"), Is.EqualTo(2100));
        }

        [Test]
        public void ASavedEconomyPlaysOnTheSame()
        {
            static byte[] Save(EconomyWorld world)
            {
                using var stream = new System.IO.MemoryStream();
                using (var w = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, true)) world.Write(w);
                return stream.ToArray();
            }

            GoodsCatalog catalog = SmallCatalog();
            EconomyWorld original = World(catalog, households: 300);
            RunHours(original, 24 * 45 + 7);
            byte[] saved = Save(original);

            // Load into a fresh economy whose services are the defaults: the stand-ins come back from the save.
            var loaded = new EconomyWorld(catalog, new FixedFiscalRules(), new EconomyServices(), original.Seed, 0);
            using (var r = new System.IO.BinaryReader(new System.IO.MemoryStream(saved))) loaded.Read(r);
            Assert.That(Save(loaded), Is.EqualTo(saved), "reading and writing again gives the same bytes");
            Assert.That(loaded.Services.Households, Is.TypeOf<SyntheticHouseholds>());

            RunHours(original, 24 * 70);
            RunHours(loaded, 24 * 70);
            Assert.That(Save(loaded), Is.EqualTo(Save(original)), "the loaded game goes on exactly like the original");
            Assert.That(original.ActiveFirms.Count(), Is.GreaterThan(0));
        }

        [Test]
        public void EachClosedMonthIsKeptInTheHistoryAndSaved()
        {
            EconomyWorld w = World(SmallCatalog());
            RunHours(w, 24 * (31 + 28 + 31 + 30) + 5); // 1 January to 1 May: four months close
            Assert.That(w.History.Count, Is.EqualTo(4));
            int first = (int)GameCalendar.MonthNumber(Start);
            Assert.That(w.History.Select(m => m.Month), Is.EqualTo(new[] { first, first + 1, first + 2, first + 3 }));
            Assert.That(w.History.Max(m => m.Firms), Is.GreaterThan(0));
            Assert.That(w.History.Max(m => m.Employed + m.InCommuters), Is.GreaterThan(0));

            using var stream = new System.IO.MemoryStream();
            using (var writer = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, true)) w.Write(writer);
            var loaded = new EconomyWorld(SmallCatalog(), new FixedFiscalRules(), new EconomyServices(), w.Seed, 0);
            stream.Position = 0;
            using (var reader = new System.IO.BinaryReader(stream)) loaded.Read(reader);
            Assert.That(loaded.History.Select(m => (m.Month, m.Firms, m.Employed, m.InCommuters, m.Vacancies, m.Seekers, m.ImportValueCents)),
                Is.EqualTo(w.History.Select(m => (m.Month, m.Firms, m.Employed, m.InCommuters, m.Vacancies, m.Seekers, m.ImportValueCents))));
        }

        /// <summary>One worker who can be made to leave, as the people model reports deaths and moves.</summary>
        sealed class OneWorker : IHouseholdDirectory
        {
            public bool Hired;
            public int FirmId = -1;
            public bool Left;
            public int Population => Left ? 0 : 1;
            public void GetHouseholds(List<HouseholdView> into) { }
            public void GetJobSeekers(List<JobSeeker> into)
            {
                if (!Hired && !Left) into.Add(new JobSeeker { PersonId = 7, HouseholdId = 0, Skill = SkillLevel.Professional, Home = new MapPoint(0, 0) });
            }

            public void Credit(int householdId, long cents, MoneyReason reason) { }
            public bool TryDebit(int householdId, long cents, MoneyReason reason) => true;
            public void SetEmployment(long personId, int firmId, MapPoint workplace, long monthlyWageCents)
            {
                Hired = firmId >= 0;
                FirmId = firmId;
            }

            public void TakeLeavers(List<JobLeaver> into)
            {
                if (Left && Hired)
                {
                    into.Add(new JobLeaver { PersonId = 7, FirmId = FirmId });
                    Hired = false;
                }
            }
        }

        [Test]
        public void JobsOfPeopleWhoLeaveAreFreed()
        {
            GoodsCatalog c = SmallCatalog();
            var people = new OneWorker();
            var w = new EconomyWorld(c, new FixedFiscalRules(), new EconomyServices { Households = people, Sites = new VirtualSites() }, 3, Start);
            ((VirtualSites)w.Services.Sites).TryFindSite("commercial", 0, 100, null, new MapPoint(100, 0), out FirmSite site);
            Firm office = w.Found(c.Industry("office"), site);
            RunHours(w, 25);
            Assert.That(office.Employees.Any(e => e.PersonId == 7), "hired on the first day");

            people.Left = true;
            RunHours(w, 24);
            Assert.That(office.Employees.Any(e => e.PersonId == 7), Is.False, "the job is free again the day after they left");
        }

        /// <summary>Professionals looking for work at given homes, hired by the economy.</summary>
        sealed class Seekers : IHouseholdDirectory
        {
            public readonly List<JobSeeker> All = new List<JobSeeker>();
            public readonly HashSet<long> Hired = new HashSet<long>();
            public int Population => All.Count;
            public void GetHouseholds(List<HouseholdView> into) { }
            public void GetJobSeekers(List<JobSeeker> into) => into.AddRange(All.Where(j => !Hired.Contains(j.PersonId)));
            public void Credit(int householdId, long cents, MoneyReason reason) { }
            public bool TryDebit(int householdId, long cents, MoneyReason reason) => true;
            public void SetEmployment(long personId, int firmId, MapPoint workplace, long monthlyWageCents)
            {
                if (firmId >= 0) Hired.Add(personId);
                else Hired.Remove(personId);
            }

            public void TakeLeavers(List<JobLeaver> into) { }
        }

        /// <summary>Commutes as the stand-in's, but nobody gets out of the block at (0, 0): a quarter cut off from the roads. Counts the questions.</summary>
        sealed class CutOffBlock : ITravelTimes
        {
            public int Calls;
            public int CommuteSeconds(MapPoint from, MapPoint to)
            {
                Calls++;
                return from.Equals(new MapPoint(0, 0)) ? -1 : new StraightLineTravel().CommuteSeconds(from, to);
            }
        }

        /// <summary>
        /// Issue #441: a vacancy tries the nearest seekers first and stops at the
        /// first who can get there, and asks the travel times once per home and
        /// workplace a day. Thirty people next door live in a block cut off from
        /// the roads; five further away can come. The two hired are the nearest
        /// who can come (lowest person ids at equal distance), as before, but the
        /// day asks two questions rather than one per seeker tried per hire.
        /// </summary>
        [Test]
        public void HiringAsksAboutEachHomeOnceAndStopsAtTheFirstWhoCanCome()
        {
            GoodsCatalog c = SmallCatalog();
            var people = new Seekers();
            for (int k = 0; k < 30; k++) people.All.Add(new JobSeeker { PersonId = 100 + k, HouseholdId = k, Skill = SkillLevel.Professional, Home = new MapPoint(0, 0) });
            for (int k = 0; k < 5; k++) people.All.Add(new JobSeeker { PersonId = 200 + k, HouseholdId = 30 + k, Skill = SkillLevel.Professional, Home = new MapPoint(3000, 0) });
            var travel = new CutOffBlock();
            var w = new EconomyWorld(c, new FixedFiscalRules(), new EconomyServices { Households = people, Sites = new VirtualSites(), Travel = travel }, 3, Start);
            ((VirtualSites)w.Services.Sites).TryFindSite("commercial", 0, 100, null, new MapPoint(100, 0), out FirmSite site);
            Firm office = w.Found(c.Industry("office"), site);
            RunHours(w, 1);
            Assert.That(office.Employees.Select(e => e.PersonId), Is.EquivalentTo(new long[] { 200, 201 }), "the nearest two who can get there");
            Assert.That(travel.Calls, Is.EqualTo(2), "one question for the cut-off block, one for the block that can come");
            Assert.That(w.CommuteQueries, Is.EqualTo(2));
        }

        /// <summary>The cut-off quarter is now everything west of x = 500, home by home; answers one at a time or many at once.</summary>
        sealed class CutOffQuarter : ITravelTimes, ICommutesTo
        {
            public bool Many = true;
            public int Calls, Batches;
            static int Time(MapPoint from, MapPoint to) => from.X <= 500 ? -1 : new StraightLineTravel().CommuteSeconds(from, to);

            public int CommuteSeconds(MapPoint from, MapPoint to)
            {
                Calls++;
                return Time(from, to);
            }

            public void CommuteSecondsTo(MapPoint to, IReadOnlyList<MapPoint> froms, int maxSeconds, int[] seconds)
            {
                Batches++;
                for (int i = 0; i < froms.Count; i++) seconds[i] = Time(froms[i], to);
            }
        }

        /// <summary>
        /// Issue #550: a workplace refused by its nearest candidates asks about
        /// everyone in reach in one search backwards from it (after
        /// <see cref="EconomyWorld.BatchAfterRefusals"/> refusals), and hires
        /// exactly whom asking one by one hires.
        /// </summary>
        [Test]
        public void AWorkplaceRefusedByItsNeighboursAsksAboutEveryoneInOneSearch()
        {
            Firm Hire(CutOffQuarter travel, out EconomyWorld w)
            {
                GoodsCatalog c = SmallCatalog();
                var people = new Seekers();
                for (int k = 0; k < 20; k++) people.All.Add(new JobSeeker { PersonId = 100 + k, HouseholdId = k, Skill = SkillLevel.Professional, Home = new MapPoint(k * 20, 0) });
                for (int k = 0; k < 5; k++) people.All.Add(new JobSeeker { PersonId = 200 + k, HouseholdId = 30 + k, Skill = SkillLevel.Professional, Home = new MapPoint(3000 + k * 10, 0) });
                ITravelTimes asked = travel.Many ? travel : new OneByOne(travel);
                w = new EconomyWorld(c, new FixedFiscalRules(), new EconomyServices { Households = people, Sites = new VirtualSites(), Travel = asked }, 3, Start);
                ((VirtualSites)w.Services.Sites).TryFindSite("commercial", 0, 100, null, new MapPoint(100, 0), out FirmSite site);
                Firm office = w.Found(c.Industry("office"), site);
                RunHours(w, 1);
                return office;
            }

            var batched = new CutOffQuarter();
            Firm a = Hire(batched, out EconomyWorld wa);
            var single = new CutOffQuarter { Many = false };
            Firm b = Hire(single, out _);
            Assert.That(a.Employees.Select(e => e.PersonId), Is.EqualTo(b.Employees.Select(e => e.PersonId)), "the same people");
            Assert.That(a.Employees.Select(e => e.PersonId), Is.EquivalentTo(new long[] { 200, 201 }));
            Assert.That(batched.Batches, Is.EqualTo(1), "one search for the rest");
            Assert.That(batched.Calls, Is.EqualTo(EconomyWorld.BatchAfterRefusals), "the first refusals one by one");
            Assert.That(single.Calls, Is.EqualTo(22), "one by one: each home once, the twenty cut off and the two hired");
            Assert.That(wa.CommuteBatches, Is.EqualTo(1));
        }

        /// <summary>Hides <see cref="ICommutesTo"/>: one question at a time.</summary>
        sealed class OneByOne : ITravelTimes
        {
            readonly ITravelTimes m_Inner;
            public OneByOne(ITravelTimes inner) => m_Inner = inner;
            public int CommuteSeconds(MapPoint from, MapPoint to) => m_Inner.CommuteSeconds(from, to);
        }

        /// <summary>Issue #557: several people leaving one firm on one day all leave it, and nobody else does.</summary>
        [Test]
        public void SeveralLeaversOfOneFirmAllLeave()
        {
            GoodsCatalog c = SmallCatalog();
            var people = new Seekers();
            for (int k = 0; k < 6; k++) people.All.Add(new JobSeeker { PersonId = 300 + k, HouseholdId = k, Skill = SkillLevel.Professional, Home = new MapPoint(500, 0) });
            var leavers = new Leaving(people);
            var w = new EconomyWorld(c, new FixedFiscalRules(), new EconomyServices { Households = leavers, Sites = new VirtualSites() }, 3, Start);
            var sites = (VirtualSites)w.Services.Sites;
            sites.TryFindSite("commercial", 0, 100, null, new MapPoint(100, 0), out FirmSite first);
            Firm a = w.Found(c.Industry("office"), first);
            sites.TryFindSite("commercial", 0, 100, null, new MapPoint(200, 0), out FirmSite second);
            Firm b = w.Found(c.Industry("office"), second);
            RunHours(w, 1);
            Assert.That(a.Employees.Count + b.Employees.Count, Is.EqualTo(4), "two each");
            long[] left = a.Employees.Select(e => e.PersonId).ToArray();
            long stays = b.Employees[0].PersonId;
            foreach (long id in left) leavers.Leave(id, a.Id);
            leavers.Leave(stays, a.Id); // a stale report: they work at the other firm
            RunHours(w, 24);
            Assert.That(a.Employees.Select(e => e.PersonId), Has.No.Member(left[0]).And.No.Member(left[1]), "both left the first firm");
            Assert.That(b.Employees.Select(e => e.PersonId), Has.Member(stays), "a report for another firm moves nobody");
        }

        /// <summary><see cref="Seekers"/> that also report leavers.</summary>
        sealed class Leaving : IHouseholdDirectory
        {
            readonly Seekers m_People;
            readonly List<JobLeaver> m_Left = new List<JobLeaver>();
            public Leaving(Seekers people) => m_People = people;

            /// <summary>Reports the person left their job at <paramref name="firmId"/> (they leave town, so they look for no other).</summary>
            public void Leave(long personId, int firmId) => m_Left.Add(new JobLeaver { PersonId = personId, FirmId = firmId });

            public int Population => m_People.Population;
            public void GetHouseholds(List<HouseholdView> into) => m_People.GetHouseholds(into);
            public void GetJobSeekers(List<JobSeeker> into) => m_People.GetJobSeekers(into);

            public void Credit(int householdId, long cents, MoneyReason reason) { }
            public bool TryDebit(int householdId, long cents, MoneyReason reason) => true;
            public void SetEmployment(long personId, int firmId, MapPoint workplace, long monthlyWageCents) => m_People.SetEmployment(personId, firmId, workplace, monthlyWageCents);
            public void TakeLeavers(List<JobLeaver> into)
            {
                into.AddRange(m_Left); // they stay counted as hired here, so they look for no other job
                m_Left.Clear();
            }
        }

        [Test]
        public void UnlimitedMoneyNeverRunsOut()
        {
            var b = new MunicipalBudget(new FixedFiscalRules { StartingCashCents = 0 }, Start) { UnlimitedMoney = true };
            b.Pay("construction:roads", 1_000_000_000_00);
            Assert.That(b.BalanceCents, Is.EqualTo(0));
            Assert.That(b.CanAfford(long.MaxValue));
            Assert.That(b.Current.Expenses["construction:roads"], Is.EqualTo(1_000_000_000_00), "still shown in the ledger");
        }

        [Test]
        public void FreightTakesTheTripTime()
        {
            var f = new DirectFreight();
            f.Dispatch(new Shipment { Id = 1, From = new MapPoint(0, 0), To = new MapPoint(10_000, 0), Mode = TransportMode.Road, DispatchedMs = 0 });
            var done = new List<long>();
            f.CollectDelivered(DirectFreight.LoadingMs, done);
            Assert.That(done, Is.Empty);
            f.CollectDelivered(2 * EconomyMath.MsPerHour, done);
            Assert.That(done, Is.EqualTo(new[] { 1L }));
        }

        [Test]
        public void NoResourceNoQuarry()
        {
            var sites = new VirtualSites();
            Assert.That(sites.TryFindSite("industrial", 2, 100, "aggregates", new MapPoint(0, 0), out _), Is.False);
            sites.Resources.Add("aggregates");
            Assert.That(sites.TryFindSite("industrial", 2, 100, "aggregates", new MapPoint(0, 0), out _), Is.True);
        }

        [Test]
        public void UnlimitedResourcesLetAQuarryOpenAnywhere()
        {
            GoodsCatalog c = SmallCatalog();
            c.Add(new GoodDef { Id = "aggregates", Sector = GoodSector.Primary, Cargo = CargoClass.Bulk, WorldPriceCents = 15_00 });
            var quarry = new IndustryDef { Id = "quarry", Resource = "aggregates", PollutionClass = 2, SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 2 };
            quarry.Outputs.Add(new GoodRate(3, 30_000));
            c.Add(quarry);
            EconomyWorld w = World(c);

            Assert.That(w.UnlimitedResources, Is.False, "off unless the game chose the cheat");
            Assert.That(w.ResourceNeeded(quarry), Is.EqualTo("aggregates"));
            Assert.That(w.Services.Sites.TryFindSite(quarry.LandUse, quarry.PollutionClass, 100, w.ResourceNeeded(quarry), new MapPoint(0, 0), out _), Is.False, "no deposit on the map");

            w.UnlimitedResources = true;
            Assert.That(w.ResourceNeeded(quarry), Is.Null);
            Assert.That(w.ResourceNeeded(c.Industry("farm")), Is.Null, "industries without a resource are unchanged");
            Assert.That(w.Services.Sites.TryFindSite(quarry.LandUse, quarry.PollutionClass, 100, w.ResourceNeeded(quarry), new MapPoint(0, 0), out _), Is.True);
        }
    }
}
