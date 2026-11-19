using System.Collections.Generic;
using System.IO;
using System.Linq;
using Lua;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Scripting;
using UnityEngine;

namespace OpenSkylines.Tests
{
    public class ScriptingTests
    {
        static SimClock ClockAt(ulong tick, uint seed = 42) =>
            new SimClock { Tick = tick, WorldSeed = seed, CalendarMs = GameCalendar.DefaultStartMs, PreviousCalendarMs = GameCalendar.DefaultStartMs, Pace = CalendarPace.DayPerHour };

        static LuaSandbox Sandbox(List<ISimCommand> commands = null, List<string> log = null)
        {
            var s = new LuaSandbox("test.mod") { CommandSink = c => commands?.Add(c), Log = m => log?.Add(m) };
            s.Enter(ClockAt(10));
            return s;
        }

        [Test]
        public void SandboxRunsLua()
        {
            using LuaSandbox s = Sandbox();
            LuaValue[] r = s.Run("local t = {} for i = 1, 10 do t[#t + 1] = i * i end return t[10], string.upper('ok')", "test");
            Assert.That(r[0].Read<double>(), Is.EqualTo(100));
            Assert.That(r[1].Read<string>(), Is.EqualTo("OK"));
        }

        [TestCase("os")]
        [TestCase("io")]
        [TestCase("debug")]
        [TestCase("require")]
        [TestCase("dofile")]
        [TestCase("loadfile")]
        [TestCase("load")]
        [TestCase("collectgarbage")]
        [TestCase("package")]
        public void SandboxHasNoWayOut(string global)
        {
            using LuaSandbox s = Sandbox();
            LuaValue[] r = s.Run($"return {global} == nil", "test");
            Assert.That(r[0].Read<bool>(), Is.True, $"{global} must not be reachable");
        }

        [Test]
        public void StringDumpIsRemoved()
        {
            using LuaSandbox s = Sandbox();
            Assert.That(s.Run("return string.dump == nil", "test")[0].Read<bool>(), Is.True);
        }

        [Test]
        public void RandomIsSeededByWorldPackageAndTick()
        {
            string draw = "local t = {} for i = 1, 5 do t[i] = math.random(1, 1000000) end return table.concat(t, ',')";
            using LuaSandbox a = Sandbox();
            using LuaSandbox b = Sandbox();
            a.Enter(ClockAt(7));
            b.Enter(ClockAt(7));
            string first = a.Run(draw, "a")[0].Read<string>();
            Assert.That(b.Run(draw, "b")[0].Read<string>(), Is.EqualTo(first), "same seed, package and tick");

            a.Enter(ClockAt(7));
            Assert.That(a.Run(draw, "a")[0].Read<string>(), Is.EqualTo(first), "reseeded on entry");

            a.Enter(ClockAt(8));
            Assert.That(a.Run(draw, "a")[0].Read<string>(), Is.Not.EqualTo(first), "a new tick gives new numbers");

            a.Enter(ClockAt(7));
            a.Run("math.randomseed(123)", "a");
            a.Enter(ClockAt(7));
            Assert.That(a.Run(draw, "a")[0].Read<string>(), Is.EqualTo(first), "math.randomseed has no effect");

            double f = a.Run("return math.random()", "a")[0].Read<double>();
            Assert.That(f, Is.GreaterThanOrEqualTo(0).And.LessThan(1));
        }

        [Test]
        public void RunawayScriptsAreStoppedEvenInsidePcall()
        {
            using LuaSandbox s = Sandbox();
            s.InstructionBudget = 100_000;
            Assert.Throws<ScriptException>(() => s.Run("while true do end", "loop"));
            Assert.Throws<ScriptException>(() => s.Run("pcall(function() while true do end end) return 1", "sneaky"));
            Assert.That(s.Run("return 1 + 1", "after")[0].Read<double>(), Is.EqualTo(2), "the sandbox still works afterwards");
        }

        [Test]
        public void ErrorsBecomeScriptExceptions()
        {
            using LuaSandbox s = Sandbox();
            Assert.Throws<ScriptException>(() => s.Run("error('boom')", "err"));
            Assert.Throws<ScriptException>(() => s.Run("this is not lua", "syntax"));
        }

        [Test]
        public void ScriptsActOnlyThroughCommands()
        {
            var commands = new List<ISimCommand>();
            var log = new List<string>();
            using LuaSandbox s = Sandbox(commands, log);
            s.Run("game.command('set_calendar_pace', { pace = 'week' }) print('done', game.tick())", "cmd");
            Assert.That(commands.Count, Is.EqualTo(1));
            Assert.That(((SetCalendarPaceCommand)commands[0]).Pace, Is.EqualTo(CalendarPace.WeekPerHour));
            Assert.That(log, Is.EqualTo(new[] { "done\t10" }));

            Assert.Throws<ScriptException>(() => s.Run("game.command('set_calendar_pace', { pace = 'year' })", "bad"));
            Assert.Throws<ScriptException>(() => s.Run("game.command('delete_everything', {})", "unknown"));
            Assert.That(commands.Count, Is.EqualTo(1));
        }

        [Test]
        public void SortedPairsHasAFixedOrder()
        {
            using LuaSandbox s = Sandbox();
            string r = s.Run("local t = { b = 1, a = 2, [3] = 'x', [1] = 'y', c = 3 } local o = {} for k in sortedpairs(t) do o[#o + 1] = tostring(k) end return table.concat(o, ',')", "sp")[0].Read<string>();
            Assert.That(r, Is.EqualTo("1,3,a,b,c"));
        }

        [Test]
        public void FixedPointConversionRoundsHalfToEven()
        {
            Assert.That(ScriptValues.ToFixed(0.0035, 10_000), Is.EqualTo(35));
            Assert.That(ScriptValues.ToFixed(2.5, 1), Is.EqualTo(2));
            Assert.That(ScriptValues.ToFixed(3.5, 1), Is.EqualTo(4));
            Assert.That(ScriptValues.ToFixed(-1.25, 100), Is.EqualTo(-125));
        }

        static ModPackage CoreRules() => ModPackage.Open(Path.Combine(Application.streamingAssetsPath, "Packages", "core.rules"));

        [Test]
        public void DefaultRulesetLoadsFromTheBasePackage()
        {
            using ModPackage package = CoreRules();
            ModResolution resolution = ModResolver.Resolve(new[] { package }, new[] { new ModRequest("core.rules") });
            Assert.That(resolution.Success, Is.True, string.Join("; ", resolution.Errors));
            Assert.That(resolution.ModdedKinds, Is.EqualTo(ModKind.None));

            List<Ruleset> rulesets = Ruleset.LoadAll(resolution.LoadOrder, ClockAt(0));
            try
            {
                Ruleset rules = Rules.Choose(rulesets, null, null, out bool imposed);
                Assert.That(imposed, Is.False);
                Assert.That(rules.FullId, Is.EqualTo(Rules.DefaultRulesetId));
                Assert.That(rules.ElectionTermYears, Is.EqualTo(4));
                Assert.That(rules.Tax("property_residential").DefaultRateBp, Is.EqualTo(40));
                Assert.That(rules.LandUse("residential_high").MaxHeightCm, Is.EqualTo(6000));
                Assert.That(rules.LandUse("residential_low").MaxFloorAreaRatioMilli, Is.EqualTo(600));
                Assert.That(rules.LandUse("industrial_heavy").MaxPollutionClass, Is.EqualTo(3));
                Assert.That(rules.LandUse("protected").Group, Is.EqualTo(LandUseGroup.Protected));
                Assert.That(rules.TaxDue("property_residential", 20_000_000, 40, ClockAt(0)), Is.EqualTo(80_000));
            }
            finally
            {
                rulesets.ForEach(r => r.Dispose());
            }
        }

        [Test]
        public void NewGameActivatesTheDefaultRules()
        {
            var errors = new List<string>();
            try
            {
                Assert.That(GameContent.StartGame(new[] { new ModRequest("core.rules") }, null, null, errors), Is.True, string.Join("; ", errors));
                Assert.That(Rules.Current.FullId, Is.EqualTo(Rules.DefaultRulesetId));
                Assert.That(Rules.ImposedByScenario, Is.False);
                Assert.That(GameContent.Loaded.ToRecord().Serialise(), Is.EqualTo("core.rules 1.1.0\n"));

                Assert.That(GameContent.StartGame(new[] { new ModRequest("core.rules") }, "core.rules/missing", null, errors), Is.False);
            }
            finally
            {
                Rules.Clear();
            }
        }

        const string Custom = @"
return {
  id = 'portugal', name = 'Portugal',
  election_term_years = 4,
  taxes = { { id = 'imi', default_rate = 0.003, min_rate = 0.003, max_rate = 0.0045 } },
  land_use_classes = { { id = 'urbano', group = 'mixed', max_height_m = 25.5 } },
  tax_due = function(id, base, rate) return math.max(0, base - 1000) * rate end,
  on_new_month = function(date) game.command('set_calendar_pace', { pace = 'month' }) end,
}";

        [Test]
        public void ScenarioRulesetWinsAndHooksRun()
        {
            var clock = ClockAt(0);
            using Ruleset fallback = Ruleset.FromSource("core.rules", "return { id = 'default' }", "default.lua", clock);
            using Ruleset custom = Ruleset.FromSource("someone.portugal", Custom, "pt.lua", clock);
            var available = new[] { fallback, custom };

            Assert.That(Rules.Choose(available, "someone.portugal/portugal", "core.rules/default", out bool imposed), Is.SameAs(custom));
            Assert.That(imposed, Is.True);
            Assert.That(Rules.Choose(available, null, "someone.portugal/portugal", out imposed), Is.SameAs(custom));
            Assert.That(imposed, Is.False);
            Assert.Throws<ScriptException>(() => Rules.Choose(available, "missing/rules", null, out _));

            Assert.That(custom.LandUse("urbano").MaxHeightCm, Is.EqualTo(2550));
            // The hook works in euros: (110 000 - 1 000) * 0.003 = 327 euros.
            Assert.That(custom.TaxDue("imi", 11_000_000, 30, clock), Is.EqualTo(32_700));

            var commands = new List<ISimCommand>();
            custom.Sandbox.CommandSink = commands.Add;
            SimClock monthStart = SimClock.Create(1, GameCalendar.ToMilliseconds(2026, 1, 31, 23, 59, 59) + 500);
            monthStart.Advance();
            custom.RunCalendarHooks(monthStart);
            Assert.That(commands.Count, Is.EqualTo(1));
            monthStart.Advance();
            custom.RunCalendarHooks(monthStart);
            Assert.That(commands.Count, Is.EqualTo(1), "hooks run once per boundary");
        }

        [TestCase("return 5", "must return a table")]
        [TestCase("return { }", "'id'")]
        [TestCase("return { id = 'x', land_use_classes = { { id = 'a', group = 'castle' } } }", "group")]
        [TestCase("return { id = 'x', taxes = { { id = 't', max_rate = 2 } } }", "max_rate")]
        [TestCase("return { id = 'x', taxes = { { id = 't' }, { id = 't' } } }", "twice")]
        public void BadRulesetsExplainWhatIsWrong(string source, string expected)
        {
            var e = Assert.Throws<ScriptException>(() => Ruleset.FromSource("a.mod", source, "r.lua", ClockAt(0)));
            Assert.That(e.Message, Does.Contain(expected));
        }
    }
}
