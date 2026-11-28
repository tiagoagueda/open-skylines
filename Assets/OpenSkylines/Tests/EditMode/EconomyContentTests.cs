using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Scripting;
using OpenSkylines.UI;
using OpenSkylines.UI.Economy;
using UnityEngine;

namespace OpenSkylines.Tests
{
    /// <summary>The shipped goods and ruleset, loaded the way a game loads them.</summary>
    public class EconomyContentTests
    {
        static SimClock Clock => SimClock.Create(42, GameCalendar.DefaultStartMs);

        static string Packages => Path.Combine(Application.streamingAssetsPath, "Packages");

        static GoodsCatalog BaseCatalog()
        {
            var catalog = new GoodsCatalog();
            string path = Path.Combine(Packages, "core.economy", "economy", "goods.lua");
            EconomyContent.AddSource(catalog, "core.economy", File.ReadAllText(path), "economy/goods.lua", Clock);
            return catalog;
        }

        static Ruleset DefaultRules() =>
            Ruleset.FromSource("core.rules", File.ReadAllText(Path.Combine(Packages, "core.rules", "rulesets", "default.lua")), "rulesets/default.lua", Clock);

        [Test]
        public void BaseGoodsAndIndustriesLoad()
        {
            GoodsCatalog c = BaseCatalog();
            Assert.That(c.Goods.Count(g => !g.IsPrivateService && g.Id != EconomyWorld.HaulageGoodId), Is.InRange(20, 30), "the design asks for about 20 to 30 basic goods");
            Assert.That(c.Industry("haulier").IsHaulier, "hauliers run fleets (issue #301)");
            Assert.That(c.Goods.Where(g => g.IsPrivateService).Select(g => g.Private.Effect),
                Is.EquivalentTo(new[] { "school", "healthcare", "safety" }), "private schools, clinics and security (issue #298)");
            Assert.That(c.Good("crude_oil").Pipeline, Is.EqualTo("crude"), "crude oil goes by crude oil pipelines (issue #255)");
            Assert.That(c.Good("fuel").Pipeline, Is.EqualTo("products"), "fuel by oil products pipelines");
            Assert.That(c.Industries.Count, Is.GreaterThanOrEqualTo(25));
            Assert.That(c.Goods.Where(g => g.IsConsumer).Select(g => g.Id), Does.Contain("food").And.Contain("personal_services"));
            foreach (GoodDef g in c.Goods)
            {
                Assert.That(LucideIcons.Shapes.ContainsKey(g.Icon), $"{g.Id}: icon '{g.Icon}' is not generated");
                Assert.That(c.Offering(g.Index).Any(), $"no industry offers {g.Id}");
            }
        }

        [Test]
        public void EveryIndustryAddsRealisticValue()
        {
            GoodsCatalog c = BaseCatalog();
            foreach (IndustryDef i in c.Industries.Where(i => i.Kind != IndustryKind.Retail))
            {
                long added = i.Outputs.Sum(r => EconomyMath.Value(r.MuPerWorkerDay, c.Goods[r.Good].WorldPriceCents))
                             - i.Inputs.Sum(r => EconomyMath.Value(r.MuPerWorkerDay, c.Goods[r.Good].WorldPriceCents));
                Assert.That(added, Is.InRange(50_00, 1_000_00), $"{i.Id} adds {added / 100} a worker a day");
            }
        }

        [Test]
        public void BaseIndustriesKeepOpeningHours()
        {
            GoodsCatalog c = BaseCatalog();
            Assert.That(c.Industry("nightlife").Hours.Nightlife && c.Industry("nightlife").Hours.PastMidnight, "bars and clubs open past midnight");
            Assert.That(c.Industry("refinery").Hours.AlwaysOpen);
            Assert.That(c.Industry("supermarket").Hours.OpensOn(6), "supermarkets open on Sunday");
            Assert.That(c.Industry("general_store").Hours, Is.EqualTo(OpeningHours.For(IndustryKind.Retail)));
        }

        static System.Collections.Generic.List<FiscalProfile> Profiles() =>
            EconomyContent.FiscalFromSource("core.economy", File.ReadAllText(Path.Combine(Packages, "core.economy", "economy", "fiscal.lua")), "economy/fiscal.lua", Clock);

        static Ruleset PortugalRules() =>
            Ruleset.FromSource("core.rules-portugal", File.ReadAllText(Path.Combine(Packages, "core.rules-portugal", "rulesets", "portugal.lua")), "rulesets/portugal.lua", Clock);

        [Test]
        public void DefaultRulesSetEveryTaxLocally()
        {
            using Ruleset r = DefaultRules();
            var rules = new RulesetFiscalRules(r, FiscalProfile.For(Profiles(), r.FullId), Clock);
            Assert.That(rules.Taxes.All(t => !t.SetByState && t.MunicipalShareBp == 10_000), "the default ruleset sets every tax locally");
            Assert.That(rules.Taxes.Select(t => t.Base).Distinct(), Is.EquivalentTo(new[] { TaxBase.Property, TaxBase.Income, TaxBase.BusinessProfit, TaxBase.Sales, TaxBase.RoomPrice, TaxBase.PropertyTransfer }));
            Assert.That(rules.Taxes.Single(t => t.Id == "property_residential").Scope, Is.EqualTo(PropertyScope.Homes));
            Assert.That(rules.Taxes.Single(t => t.Id == "property_transfer").Base, Is.EqualTo(TaxBase.PropertyTransfer), "charged on home sales (issue #275)");
            Assert.That(rules.Fees.Single().AmountCents, Is.EqualTo(8_00));
            Assert.That(rules.Transfers.Single().PerResidentPerYearCents, Is.EqualTo(150_00));
            Assert.That(rules.Grants.Count, Is.GreaterThanOrEqualTo(1));
            Assert.That(rules.MinimumWageMonthCents, Is.EqualTo(870_00));
            Assert.That(rules.TaxDue("income", 1_000_00, 300), Is.EqualTo(30_00));
            Assert.That(rules.DebtLimitCents(new long[] { 1_000_000_00 }), Is.GreaterThan(0));
        }

        [Test]
        public void PortugalSharesStateTaxes()
        {
            using Ruleset r = PortugalRules();
            FiscalProfile profile = FiscalProfile.For(Profiles(), r.FullId);
            Assert.That(profile.Ruleset, Is.EqualTo(r.FullId), "Portugal has its own fiscal profile");
            var rules = new RulesetFiscalRules(r, profile, Clock);
            TaxRate iva = rules.Taxes.Single(t => t.Id == "iva");
            Assert.That(iva.SetByState && iva.MunicipalShareBp == 0 && iva.Base == TaxBase.Sales);
            Assert.That(rules.Taxes.Single(t => t.Id == "irs_participation").Base, Is.EqualTo(TaxBase.IncomeTaxCollected));
            Assert.That(rules.Taxes.Single(t => t.Id == "imi_urban").Scope, Is.EqualTo(PropertyScope.Urban));
            Assert.That(rules.Taxes.Single(t => t.Id == "imi_rural").Scope, Is.EqualTo(PropertyScope.Rural));
            TaxRate imt = rules.Taxes.Single(t => t.Id == "imt");
            Assert.That(imt.Base, Is.EqualTo(TaxBase.PropertyTransfer));
            Assert.That(imt.SetByState && imt.MunicipalShareBp == 10_000, "the state sets IMT, the municipality receives it in full");
            // IMT on a 200 000 € own home has its own brackets: 200 000 x 7 % - 10 022.42 = 3 977.58 €; other urban property pays 6.5 %.
            Assert.That(rules.TransferTaxDue("imt", 20_000_000, imt.RateBp, true), Is.EqualTo(397_758));
            Assert.That(rules.TransferTaxDue("imt", 20_000_000, imt.RateBp, false), Is.EqualTo(1_300_000));
            Assert.That(rules.StateIncomeTaxBp, Is.GreaterThan(0));
            Assert.That(rules.MinimumWageMonthCents, Is.EqualTo(920_00));
        }

        [Test]
        public void TaxHookShapesWhatIsDue()
        {
            const string source = @"return { id = 'allowance', taxes = { { id = 'income', base = 'taxable_income', default_rate = 0.05, max_rate = 0.1 } },
                tax_due = function(id, base, rate) return math.max(0, base - 500) * rate end }";
            using Ruleset r = Ruleset.FromSource("test.rules", source, "test", Clock);
            var rules = new RulesetFiscalRules(r, new FiscalProfile(), Clock);
            Assert.That(rules.Taxes.Single().Base, Is.EqualTo(TaxBase.Income));
            Assert.That(rules.TaxDue("income", 1_500_00, 500), Is.EqualTo(50_00), "the first 500 is free");
        }

        [Test]
        public void EconomyRunsOnTheShippedContent()
        {
            using Ruleset r = DefaultRules();
            var services = new EconomyServices
            {
                Households = new SyntheticHouseholds(500, new MapPoint(0, 0), 1500, 3),
                Connections = new FixedConnections(),
            };
            ((FixedConnections)services.Connections).Set(new[] { new ExternalLinkView { Id = 1, Mode = TransportMode.Road, Position = new MapPoint(4000, 0) } });
            var world = new EconomyWorld(BaseCatalog(), new RulesetFiscalRules(r, FiscalProfile.For(Profiles(), r.FullId), Clock), services, 3, GameCalendar.DefaultStartMs);
            long now = world.NowMs;
            for (int h = 0; h < 24 * 31 * 3; h++) world.Step(now += EconomyMath.MsPerHour);
            Assert.That(world.ActiveFirms.Count(), Is.GreaterThan(0));
            Assert.That(world.Budget.History.Count, Is.EqualTo(3));
            Assert.That(world.Budget.History.Last().Income.Keys, Has.Some.StartsWith("tax:"));
        }

        [Test]
        public void EconomyConsoleCommandsAreDocumented()
        {
            EconomyConsole.RegisterAll();
            string doc = File.ReadAllText(Path.Combine(Application.dataPath, "..", "docs", "COMMANDS.md"));
            foreach (string name in new[] { "budget", "tax", "fee", "loan", "grant", "incentive", "economy", "goods", "firms" })
            {
                Assert.That(ConsoleCommands.All.Any(c => c.Name == name), $"{name} is registered");
                StringAssert.Contains("`" + name, doc, $"docs/COMMANDS.md does not describe '{name}'");
            }
        }
    }
}
