using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Scripting;

namespace OpenSkylines.Tests
{
    /// <summary>General Lua plugins (docs/MODDING.md, "Plugins"): manifest entry, load order, lifecycle, errors.</summary>
    public class PluginTests
    {
        const string Hello = @"
return {
  name = 'Hello',
  permissions = { 'game.pace' },
  on_load = function() game.log('load') end,
  on_new_day = function(date) game.log('day ' .. date.day) end,
  on_new_month = function(date) game.command('set_calendar_pace', { pace = 'week' }) end,
  on_unload = function() game.log('unload') end,
}";

        static SimClock Start => SimClock.Create(1, GameCalendar.DefaultStartMs);

        static ModPackage Package(string id, string plugins, Dictionary<string, string> files) =>
            ModPackage.FromMemory($"id = \"{id}\"\nversion = \"1.0.0\"\nkind = [\"lua\"]\nplugins = [{plugins}]\n", files);

        [TearDown]
        public void TearDown() => Plugins.Clear();

        [Test]
        public void PluginIdDefaultsToTheFileName()
        {
            Assert.That(Plugin.DefaultId("plugins/hello.lua"), Is.EqualTo("hello"));
            using Plugin p = Plugin.FromSource("a.mod", "return { }", "plugins/hello.lua", Start);
            Assert.That(p.FullId, Is.EqualTo("a.mod/hello"));
            using Plugin named = Plugin.FromSource("a.mod", "return { id = 'other', name = 'Other' }", "plugins/hello.lua", Start);
            Assert.That(named.FullId, Is.EqualTo("a.mod/other"));
            Assert.That(named.Name, Is.EqualTo("Other"));
        }

        [Test]
        public void LifecycleRunsLoadHooksAndUnload()
        {
            var log = new List<string>();
            var commands = new List<ISimCommand>();
            using Plugin p = Plugin.FromSource("a.mod", Hello, "plugins/hello.lua", Start);
            p.Sandbox.Log = log.Add;
            p.Sandbox.CommandSink = commands.Add;

            p.Load(Start);
            SimClock monthStart = SimClock.Create(1, GameCalendar.ToMilliseconds(2026, 1, 31, 23, 59, 59) + 500);
            monthStart.Advance();
            p.RunCalendarHooks(monthStart);
            monthStart.Advance();
            p.RunCalendarHooks(monthStart);
            p.Unload(Start);

            Assert.That(log, Is.EqualTo(new[] { "load", "day 1", "unload" }), "hooks run once per boundary");
            Assert.That(commands.Count, Is.EqualTo(1));
        }

        [Test]
        public void LoadAndUnloadMayNotIssueCommands()
        {
            var commands = new List<ISimCommand>();
            using Plugin p = Plugin.FromSource("a.mod", "return { permissions = { 'game.pace' }, on_load = function() game.command('set_calendar_pace', { pace = 'week' }) end }", "p.lua", Start);
            p.Sandbox.CommandSink = commands.Add;
            var e = Assert.Throws<ScriptException>(() => p.Load(Start));
            Assert.That(e.Message, Does.Contain("on_load"));
            Assert.That(commands, Is.Empty, "the refused command is not queued");
        }

        [Test]
        public void PluginsLoadInPackageOrderAndBrokenOnesAreLeftOut()
        {
            using ModPackage first = Package("a.first", "\"plugins/z.lua\", \"plugins/a.lua\"", new Dictionary<string, string>
            {
                ["plugins/z.lua"] = "return { }",
                ["plugins/a.lua"] = "return { }",
            });
            using ModPackage second = Package("b.second", "\"plugins/syntax.lua\", \"plugins/fails.lua\", \"plugins/missing.lua\", \"plugins/ok.lua\"", new Dictionary<string, string>
            {
                ["plugins/syntax.lua"] = "return {",
                ["plugins/fails.lua"] = "return { on_load = function() error('boom') end }",
                ["plugins/ok.lua"] = "return { }",
            });

            var errors = new List<string>();
            Plugins.Load(new[] { first, second }, Start, errors);

            Assert.That(Plugins.Loaded.Select(p => p.FullId), Is.EqualTo(new[] { "a.first/z", "a.first/a", "b.second/ok" }));
            Assert.That(errors.Count, Is.EqualTo(3), string.Join("\n", errors));
            Assert.That(errors.Any(e => e.Contains("boom")));
            Assert.That(Plugins.Errors, Is.EqualTo(errors));
        }

        [Test]
        public void AFailingHookIsReportedAndTheOthersStillRun()
        {
            using ModPackage package = Package("a.mod", "\"plugins/bad.lua\", \"plugins/good.lua\"", new Dictionary<string, string>
            {
                ["plugins/bad.lua"] = "return { on_new_day = function() error('broken') end }",
                ["plugins/good.lua"] = "return { on_new_day = function() game.log('ran') end }",
            });
            Plugins.Load(new[] { package }, Start);
            var log = new List<string>();
            Plugins.Loaded[1].Sandbox.Log = log.Add;

            var failures = new List<string>();
            SimClock day = SimClock.Create(1, GameCalendar.ToMilliseconds(2026, 1, 1, 23, 59, 59) + 500);
            day.Advance();
            Plugins.RunCalendarHooks(day, (p, e) => failures.Add(p.FullId));

            Assert.That(failures, Is.EqualTo(new[] { "a.mod/bad" }));
            Assert.That(log, Is.EqualTo(new[] { "ran" }));
            Assert.That(Plugins.Loaded.Count, Is.EqualTo(2), "a failing plugin keeps running, as it would after loading a save");
        }

        [Test]
        public void ClearCallsUnloadLastLoadedFirst()
        {
            using ModPackage package = Package("a.mod", "\"plugins/one.lua\", \"plugins/two.lua\"", new Dictionary<string, string>
            {
                ["plugins/one.lua"] = "return { on_unload = function() game.log('one') end }",
                ["plugins/two.lua"] = "return { on_unload = function() game.log('two') end }",
            });
            Plugins.Load(new[] { package }, Start);
            var log = new List<string>();
            foreach (Plugin p in Plugins.Loaded) p.Sandbox.Log = log.Add;

            Plugins.Clear();

            Assert.That(log, Is.EqualTo(new[] { "two", "one" }));
            Assert.That(Plugins.Loaded, Is.Empty);
        }
    }
}
