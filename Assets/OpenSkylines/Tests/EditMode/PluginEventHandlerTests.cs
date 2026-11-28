using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Scripting;

namespace OpenSkylines.Tests
{
    /// <summary>Plugins' event handlers (issue #364, docs/MODDING.md "Plugin events"): on, on_event, what they get, errors.</summary>
    public class PluginEventHandlerTests
    {
        const string Listener = @"
return {
  permissions = { 'game.pace' },
  on = {
    building_finished = function(e) game.log('built ' .. e.zone .. ' ' .. e.homes .. ' ' .. e.date.year) end,
    disaster_impact = function(e) game.command('set_calendar_pace', { pace = 'week' }) end,
  },
  on_event = function(e) game.log('any ' .. e.name) end,
}";

        static SimClock Start => SimClock.Create(1, GameCalendar.ToMilliseconds(2027, 3, 4, 10, 0, 0));

        [TearDown]
        public void TearDown()
        {
            Plugins.Clear();
            PluginEvents.Reset();
        }

        static List<PluginEvent> Tick(System.Action publish)
        {
            PluginEvents.BeginTick(Start.CalendarMs);
            publish();
            return PluginEvents.EndTick();
        }

        [Test]
        public void HandlersGetTheirEventsInOrderAndMayIssueCommands()
        {
            var log = new List<string>();
            var commands = new List<ISimCommand>();
            using Plugin p = Plugin.FromSource("a.mod", Listener, "plugins/listener.lua", Start);
            p.Sandbox.Log = log.Add;
            p.Sandbox.CommandSink = commands.Add;
            Assert.That(p.HasEventHandlers, Is.True);
            Assert.That(p.ListensTo(PluginEvents.News), Is.True, "on_event hears everything");

            List<PluginEvent> events = Tick(() =>
            {
                PluginEventSources.BuildingFinished(Start.CalendarMs, 5, "residential", 2, 4, 0, 0, 0);
                PluginEvents.Publish(PluginEvents.DisasterImpact).Set("id", 1);
            });
            foreach (PluginEvent e in events) p.RunEvent(e, Start);

            Assert.That(log, Is.EqualTo(new[] { "built residential 4 2027", "any building_finished", "any disaster_impact" }),
                "the named handler first, then on_event, event by event");
            Assert.That(commands.Count, Is.EqualTo(1), "a handler may change the world, from the next tick");
        }

        [Test]
        public void APluginWithoutHandlersHearsNothing()
        {
            using Plugin p = Plugin.FromSource("a.mod", "return { on = { news = function(e) end } }", "p.lua", Start);
            Assert.That(p.ListensTo(PluginEvents.News), Is.True);
            Assert.That(p.ListensTo(PluginEvents.ElectionHeld), Is.False);
            using Plugin none = Plugin.FromSource("a.mod", "return { }", "q.lua", Start);
            Assert.That(none.HasEventHandlers, Is.False);
        }

        [Test]
        public void UnknownEventNamesAndNonFunctionsAreLoadErrors()
        {
            var e = Assert.Throws<ScriptException>(() => Plugin.FromSource("a.mod", "return { on = { bulding_finished = function() end } }", "p.lua", Start));
            Assert.That(e.Message, Does.Contain("bulding_finished"));
            Assert.That(e.Message, Does.Contain("building_finished"), "the message lists the real names");
            Assert.Throws<ScriptException>(() => Plugin.FromSource("a.mod", "return { on = { news = 3 } }", "p.lua", Start));
            Assert.Throws<ScriptException>(() => Plugin.FromSource("a.mod", "return { on_event = 'x' }", "p.lua", Start));
        }

        [Test]
        public void TheEventTableHasItsNameDateAndFields()
        {
            var e = new PluginEvent(PluginEvents.ElectionHeld, Start.CalendarMs, 0);
            e.Set("turnout", 12L).Set("player_won", true).Set("mayor_party_name", "Blue").Set("share", 0.25);
            Lua.LuaTable t = Plugin.ToLua(e);
            Assert.That(t["name"].Read<string>(), Is.EqualTo("election_held"));
            Assert.That(t["turnout"].Read<double>(), Is.EqualTo(12d));
            Assert.That(t["player_won"].Read<bool>(), Is.True);
            Assert.That(t["mayor_party_name"].Read<string>(), Is.EqualTo("Blue"));
            Assert.That(t["share"].Read<double>(), Is.EqualTo(0.25d));
            Lua.LuaTable date = t["date"].Read<Lua.LuaTable>();
            Assert.That(date["month"].Read<double>(), Is.EqualTo(3d));
            Assert.That(date["hour"].Read<double>(), Is.EqualTo(10d));
        }

        [Test]
        public void AFailingHandlerIsReportedAndTheOthersStillRun()
        {
            using ModPackage package = ModPackage.FromMemory("id = \"a.mod\"\nversion = \"1.0.0\"\nkind = [\"lua\"]\nplugins = [\"plugins/bad.lua\", \"plugins/good.lua\"]\n",
                new Dictionary<string, string>
                {
                    ["plugins/bad.lua"] = "return { on = { news = function(e) error('broken') end } }",
                    ["plugins/good.lua"] = "return { on = { news = function(e) game.log('heard ' .. e.id) end } }",
                });
            Plugins.Load(new[] { package }, Start);
            Assert.That(PluginEventDelivery.AnyListener(), Is.True);
            var log = new List<string>();
            foreach (Plugin p in Plugins.Loaded) p.Sandbox.Log = log.Add;

            var failed = new List<string>();
            List<PluginEvent> events = Tick(() => PluginEvents.Publish(PluginEvents.News).Set("id", 9));
            PluginEventDelivery.Deliver(events, Start, (p, x) => failed.Add(p.Id));
            PluginEventDelivery.Deliver(events, Start, (p, x) => failed.Add(p.Id));

            Assert.That(failed, Is.EqualTo(new[] { "bad", "bad" }), "it keeps its handlers, as after a load");
            Assert.That(log, Is.EqualTo(new[] { "heard 9", "heard 9" }));
        }
    }
}
