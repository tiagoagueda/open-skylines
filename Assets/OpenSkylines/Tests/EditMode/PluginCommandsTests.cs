using System.Collections.Generic;
using System.IO;
using System.Linq;
using Lua;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Sky;
using OpenSkylines.Scripting;
using UnityEngine;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The plugin API's Lua side (#365, docs/PLUGINS.md): declared
    /// permissions, who a plugin's commands are issued by, rules-only
    /// commands, game.can, game.query and the API version.
    /// </summary>
    public class PluginCommandsTests
    {
        static SimClock Start => SimClock.Create(1, GameCalendar.DefaultStartMs);

        static SimClock NewDay()
        {
            SimClock day = SimClock.Create(1, GameCalendar.ToMilliseconds(2026, 1, 1, 23, 59, 59) + 500);
            day.Advance();
            return day;
        }

        static Plugin Load(string source, List<ISimCommand> commands = null)
        {
            Plugin p = Plugin.FromSource("a.mod", source, "plugins/p.lua", Start);
            p.Sandbox.CommandSink = c => commands?.Add(c);
            p.Sandbox.Log = _ => { };
            return p;
        }

        static LuaValue[] Run(Plugin p, string chunk)
        {
            p.Sandbox.Enter(Start);
            return p.Sandbox.Run(chunk, "test");
        }

        [SetUp]
        public void SetUp() => GovernanceSession.EndGame();

        [TearDown]
        public void TearDown()
        {
            ScriptWorld.Reset();
            GovernanceSession.EndGame();
        }

        [Test]
        public void APluginMayIssueOnlyWhatItDeclares()
        {
            var commands = new List<ISimCommand>();
            using Plugin undeclared = Load("return { on_new_day = function() game.command('set_calendar_pace', { pace = 'week' }) end }", commands);
            var e = Assert.Throws<ScriptException>(() => undeclared.RunCalendarHooks(NewDay()));
            Assert.That(e.Message, Does.Contain("game.pace"));
            Assert.That(commands, Is.Empty, "refused before it is queued");

            using Plugin declared = Load("return { permissions = { 'game.*' }, on_new_day = function() game.command('set_calendar_pace', { pace = 'week' }) end }", commands);
            declared.RunCalendarHooks(NewDay());
            Assert.That(commands.Single(), Is.InstanceOf<SetCalendarPaceCommand>());
            Assert.That(declared.Grants.Declared, Is.EqualTo(new[] { "game.*" }));
        }

        [Test]
        public void CommandsThatNeedNoPermissionNeedNoDeclaration()
        {
            var commands = new List<ISimCommand>();
            using Plugin p = Load("return { on_new_day = function() game.command('post_notification', { title = 'hi' }) end }", commands);
            p.RunCalendarHooks(NewDay());
            Assert.That(commands.Single(), Is.InstanceOf<PostNotificationCommand>());
        }

        [Test]
        public void UnlockingIsTheRulesAlone()
        {
            using Plugin p = Load("return { }");
            var e = Assert.Throws<ScriptException>(() => Run(p, "game.command('unlock', { feature = 'transport.metro' })"));
            Assert.That(e.Message, Does.Contain("rulesets and scenarios only"));

            var commands = new List<ISimCommand>();
            using var rules = new LuaSandbox("a.rules") { CommandSink = commands.Add, Log = _ => { } };
            rules.Enter(Start);
            rules.Run("game.command('unlock', { feature = 'transport.metro' })", "test");
            Assert.That(commands.Single(), Is.InstanceOf<UnlockFeatureCommand>());
        }

        [Test]
        public void APluginsChangesGoThroughPoliticsTheRulesDoNot()
        {
            var commands = new List<ISimCommand>();
            using Plugin p = Load("return { permissions = { 'finance.*', 'politics.propose' } }", commands);
            Run(p, "game.command('set_fee', { fee = 'waste', amount = 12.5 }) game.command('take_loan', { amount = 1000000, years = 10 }) game.command('enact_policy', { policy = 'speed_30', district = 2 })");
            Assert.That(commands.Count, Is.EqualTo(3));
            var fee = (SetFeeCommand)commands[0];
            Assert.That(fee.AmountCents, Is.EqualTo(1250));
            Assert.That(fee.Approved, Is.False, "a plugin's fee goes to the vote a player's would");
            Assert.That(((TakeLoanCommand)commands[1]).Approved, Is.False);
            var policy = (EnactPolicyCommand)commands[2];
            Assert.That(policy.District, Is.EqualTo(2));
            Assert.That(policy.Value, Is.Null);

            var fromRules = new List<ISimCommand>();
            using var rules = new LuaSandbox("a.rules") { CommandSink = fromRules.Add, Log = _ => { } };
            rules.Enter(Start);
            rules.Run("game.command('set_fee', { fee = 'waste', amount = 12.5 })", "test");
            Assert.That(((SetFeeCommand)fromRules.Single()).Approved, Is.True, "the rules need no vote");
        }

        [Test]
        public void WeatherWordsAreSnakeCase()
        {
            var commands = new List<ISimCommand>();
            using Plugin p = Load("return { permissions = { 'game.weather' } }", commands);
            Run(p, "game.command('set_weather', { weather = 'heavy_rain', hours = 6 })");
            var w = (SetWeatherCommand)commands.Single();
            Assert.That(w.Weather, Is.EqualTo(WeatherOverride.HeavyRain));
            Assert.That(w.Hours, Is.EqualTo(6));
            Assert.Throws<ScriptException>(() => Run(p, "game.command('set_weather', { weather = 'locusts' })"));
        }

        [Test]
        public void APluginActsForTheHostOrThePlayerWhoStartedIt()
        {
            using Plugin p = Load("return { }");
            Assert.That(p.Sandbox.Actor, Is.EqualTo(GovernanceActors.LocalPlayer), "no government: the local player number");
            using (p.Sandbox.ActFor(3))
            {
                Assert.That(p.Sandbox.Actor, Is.EqualTo(3));
                using (p.Sandbox.ActFor(4))
                {
                    Assert.That(p.Sandbox.Actor, Is.EqualTo(4));
                }

                Assert.That(p.Sandbox.Actor, Is.EqualTo(3));
            }

            Assert.That(p.Sandbox.Actor, Is.EqualTo(GovernanceActors.LocalPlayer));
            using var rules = new LuaSandbox("a.rules");
            Assert.That(rules.Actor, Is.EqualTo(GovernanceActors.Rules), "rulesets and scenarios are the rules");
        }

        [Test]
        public void CanSaysWhyNot()
        {
            using Plugin p = Load("return { permissions = { 'game.pace' } }");
            LuaValue[] r = Run(p, "return game.can('set_calendar_pace', { pace = 'week' })");
            Assert.That(r[0].Read<bool>(), Is.True);

            r = Run(p, "return game.can('set_weather', { weather = 'rain' })");
            Assert.That(r[0].Read<bool>(), Is.False);
            Assert.That(r[1].Read<string>(), Does.Contain("game.weather"));

            r = Run(p, "return game.can('set_calendar_pace', { pace = 'fortnight' })");
            Assert.That(r[0].Read<bool>(), Is.False, "bad arguments are a no too, not an error");

            r = Run(p, "return game.can('no_such_command')");
            Assert.That(r[1].Read<string>(), Does.Contain("unknown command"));
        }

        [Test]
        public void CanAsksTheActorsOffices()
        {
            GovernanceState state = GovernanceSession.Start(GovernanceDefaults.Minimal(), VacancyPolicy.AppointerActs);
            state.SyncElection(0, true);
            using Plugin p = Load("return { permissions = { 'game.pace' } }");
            Assert.That(Run(p, "return game.can('set_calendar_pace', { pace = 'week' })")[0].Read<bool>(), Is.True, "the host is the mayor");
            using (p.Sandbox.ActFor(7))
            {
                LuaValue[] r = Run(p, "return game.can('set_calendar_pace', { pace = 'week' })");
                Assert.That(r[0].Read<bool>(), Is.False, "player 7 holds no office");
                Assert.That(Run(p, "return game.query('may', { permission = 'game.pace' })")[0].Read<bool>(), Is.False);
            }
        }

        [Test]
        public void QueriesAnswerWithPlainTables()
        {
            using Plugin p = Load("return { permissions = { 'finance.taxes' } }");
            LuaValue[] r = Run(p, @"
local api = game.query('api')
local commands = {}
for _, name in ipairs(game.query('commands')) do commands[name] = true end
local declared = game.query('declared')
return api.version, api.level, game.api.version, commands.set_fee == true, commands.unlock == nil, declared[1],
  game.query('may', { permission = 'finance.taxes' }), game.query('may', { permission = 'finance.loans' }), #game.query('taxes')");
            Assert.That(r[0].Read<string>(), Is.EqualTo(PluginApi.Version));
            Assert.That(r[1].Read<double>(), Is.EqualTo(PluginApi.Level));
            Assert.That(r[2].Read<string>(), Is.EqualTo(PluginApi.Version));
            Assert.That(r[3].Read<bool>(), Is.True);
            Assert.That(r[4].Read<bool>(), Is.True, "plugins are not offered the rules' commands");
            Assert.That(r[5].Read<string>(), Is.EqualTo("finance.taxes"));
            Assert.That(r[6].Read<bool>(), Is.True);
            Assert.That(r[7].Read<bool>(), Is.False, "not declared");
            Assert.That(r[8].Read<double>(), Is.EqualTo(PluginQueries.Taxes(Core.Economy.EconomySession.Current?.Budget).Count));

            var e = Assert.Throws<ScriptException>(() => Run(p, "game.query('secrets')"));
            Assert.That(e.Message, Does.Contain("unknown query"));
        }

        [TestCase("return { api_level = 9999 }", "level 9999")]
        [TestCase("return { permissions = { '*' } }", "not allowed")]
        [TestCase("return { permissions = 'game.pace' }", "permissions")]
        [TestCase("game.command('post_notification', { title = 'x' }) return { }", "may not call game.command")]
        public void BadPluginsExplainWhatIsWrong(string source, string expected)
        {
            var e = Assert.Throws<ScriptException>(() => Plugin.FromSource("a.mod", source, "plugins/p.lua", Start));
            Assert.That(e.Message, Does.Contain(expected));
        }

        [Test]
        public void PluginDocsCoverEveryQueryAndCommand()
        {
            string doc = File.ReadAllText(Path.Combine(Application.dataPath, "..", "docs", "PLUGINS.md"));
            foreach (string name in ScriptQueries.Names)
            {
                Assert.That(doc, Does.Contain($"`{name}`"), $"docs/PLUGINS.md must describe the query {name}");
            }

            foreach (string name in ScriptCommands.NamesFor(ScriptCaller.Plugin))
            {
                Assert.That(doc, Does.Contain($"`{name}`"), $"docs/PLUGINS.md must list the command {name}");
            }

            foreach (string name in PluginEvents.Names)
            {
                Assert.That(doc, Does.Contain($"`{name}`"), $"docs/PLUGINS.md must list the event {name}");
            }

            Assert.That(doc, Does.Contain($"level {PluginApi.Level}"), "docs/PLUGINS.md must describe the current API level");
        }
    }
}
