using System;
using System.Collections.Generic;
using System.Linq;
using Lua;
using NUnit.Framework;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Politics.Policies;
using OpenSkylines.Scripting;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The Unity-free half of the plugin API (#365, docs/PLUGINS.md): its
    /// version, declared permissions, the data behind the queries and the
    /// conversion to Lua. Runs in Unity and with
    /// <c>dotnet test DotNet/OpenSkylines.Pure.sln</c>; the Lua side is in PluginTests.
    /// </summary>
    public class PluginApiTests
    {
        [Test]
        public void TheApiVersionIsOneTheResolverAccepts()
        {
            Assert.That(GameVersion.SupportedApis, Has.Member(PluginApi.Version));
            Assert.That(PluginApi.Level, Is.GreaterThanOrEqualTo(1));
            Assert.That(PluginApi.Levels.Select(l => l.level), Is.EqualTo(Enumerable.Range(1, PluginApi.Level)), "every level says what it added, in order");
        }

        [Test]
        public void GrantsCoverWhatTheyNameAndNothingElse()
        {
            PluginGrants g = PluginGrants.Parse(new[] { "finance.taxes", "game.*", "finance.taxes" });
            Assert.That(g.Declared, Is.EqualTo(new[] { "finance.taxes", "game.*" }), "sorted, without repeats");
            Assert.That(g.Covers(Permissions.FinanceTaxes), Is.True);
            Assert.That(g.Covers(Permissions.GamePace), Is.True);
            Assert.That(g.Covers(Permissions.FinanceLoans), Is.False);
            Assert.That(g.FirstUndeclared(new[] { Permissions.GameWeather, Permissions.FinanceFees, Permissions.RoadsBuild }), Is.EqualTo(Permissions.FinanceFees));
            Assert.That(g.FirstUndeclared(Array.Empty<string>()), Is.Null, "a command that needs nothing is always fine");
            Assert.That(PluginGrants.None.Covers(Permissions.GamePace), Is.False);
            Assert.That(PluginGrants.Parse(null), Is.SameAs(PluginGrants.None));
        }

        [TestCase("*", "not allowed")]
        [TestCase("Finance.Taxes", "not a permission")]
        [TestCase("finance.", "not a permission")]
        public void GrantsRefuseEverythingAndNonsense(string grant, string expected)
        {
            var e = Assert.Throws<ArgumentException>(() => PluginGrants.Parse(new[] { grant }));
            Assert.That(e.Message, Does.Contain(expected));
        }

        [Test]
        public void TaxesFeesAndLoansReadTheBudgetInScriptUnits()
        {
            var rules = new FixedFiscalRules();
            var budget = new MunicipalBudget(rules, 0);
            Assert.That(budget.SetTaxRate("income", 450), Is.Null);
            Assert.That(budget.SetFee("waste", 12_50), Is.Null);

            var taxes = PluginQueries.Taxes(budget).Cast<Dictionary<string, object>>().ToList();
            Assert.That(taxes.Select(t => t["id"]), Is.EqualTo(rules.TaxList.Select(t => t.Id).OrderBy(id => id, StringComparer.Ordinal)), "in id order");
            Dictionary<string, object> income = taxes.Single(t => (string)t["id"] == "income");
            Assert.That(income["rate"], Is.EqualTo(0.045));
            Assert.That(income["max"], Is.EqualTo(0.08));
            Assert.That(income["set_by"], Is.EqualTo("municipality"));

            var fee = (Dictionary<string, object>)PluginQueries.Fees(budget).Single();
            Assert.That(fee["amount"], Is.EqualTo(12.5));
            Assert.That(fee["max"], Is.EqualTo(30.0));

            Assert.That(PluginQueries.Loans(budget), Is.Empty);
            Assert.That(PluginQueries.Taxes(null), Is.Empty, "no economy yet: nothing, not an error");
        }

        [Test]
        public void PoliciesAreListedByIdThenDistrict()
        {
            var book = new PolicyBook();
            book.Enact("speed_30", 3, 30, 10);
            book.Enact("bike_lanes", 0, 0, 11);
            book.Enact("speed_30", 1, 30, 12);

            List<object> list = PluginQueries.Policies(book);
            Assert.That(list.Cast<Dictionary<string, object>>().Select(p => $"{p["id"]}@{p["district"]}"),
                Is.EqualTo(new[] { "bike_lanes@0", "speed_30@1", "speed_30@3" }));
        }

        [Test]
        public void WithNoGovernmentTheActorMayDoEverything()
        {
            Assert.That(PluginQueries.May(null, GovernanceActors.LocalPlayer, Permissions.FinanceTaxes), Is.True);
            Assert.That(PluginQueries.PermissionsOf(null, 0), Is.EqualTo(Permissions.Builtin));
            Dictionary<string, object> actor = PluginQueries.Actor(null, 0);
            Assert.That(actor["host"], Is.True);
            Assert.That(actor["offices"], Is.Empty);
        }

        [Test]
        public void TheActorIsAskedThroughItsOffices()
        {
            var state = new GovernanceState(GovernanceDefaults.Minimal(), VacancyPolicy.AppointerActs);
            state.SyncElection(0, true);
            Assert.That(PluginQueries.May(state, 0, Permissions.FinanceTaxes), Is.True, "the mayor of the minimal hierarchy may do everything");
            Assert.That(PluginQueries.May(state, 5, Permissions.FinanceTaxes), Is.False, "someone with no office may do nothing");
            Assert.That(PluginQueries.PermissionsOf(state, 5), Is.Empty);
            Assert.That(PluginQueries.Actor(state, 0)["offices"], Is.Not.Empty);
            Assert.That(PluginQueries.Actor(state, 5)["host"], Is.False);
        }

        [Test]
        public void PlainValuesBecomeLuaTables()
        {
            LuaValue v = LuaData.ToLua(new Dictionary<string, object>
            {
                ["name"] = "x",
                ["count"] = 3,
                ["ok"] = true,
                ["list"] = new List<object> { 1.5, "two" },
                ["none"] = null,
            });
            Assert.That(v.TryRead(out LuaTable t), Is.True);
            Assert.That(t["name"].Read<string>(), Is.EqualTo("x"));
            Assert.That(t["count"].Read<double>(), Is.EqualTo(3));
            Assert.That(t["ok"].Read<bool>(), Is.True);
            Assert.That(t["none"].Type, Is.EqualTo(LuaValueType.Nil));
            LuaTable list = t["list"].Read<LuaTable>();
            Assert.That(list.ArrayLength, Is.EqualTo(2));
            Assert.That(list[1.0].Read<double>(), Is.EqualTo(1.5));
            Assert.That(list[2.0].Read<string>(), Is.EqualTo("two"));
            Assert.Throws<ArgumentException>(() => LuaData.ToLua(new object()));
        }
    }
}
