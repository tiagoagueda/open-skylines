using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Services;
using OpenSkylines.Scripting;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The sandbox's limits on what scripts may do and use (issues #509 to
    /// #513): no commands while content is read, nor from a ruleset outside
    /// its calendar hooks; pcall loops stop; a plugin's allowance per tick
    /// and handlers turned off after repeated stops, saved; panels and tools
    /// in a Lua state of their own; notification events without display text.
    /// </summary>
    public class ScriptBudgetTests
    {
        static SimClock Clock => SimClock.Create(42, GameCalendar.DefaultStartMs);

        static SimClock DayStart(int year, int month, int day)
        {
            SimClock c = SimClock.Create(42, GameCalendar.ToMilliseconds(year, month, day) - 500);
            c.Advance();
            return c;
        }

        [TearDown]
        public void TearDown()
        {
            Plugins.Clear();
            PluginEvents.Reset();
        }

        // ---- #509: content and rulesets may not act while they are read ----

        [TestCase("game.command('set_calendar_pace', { pace = 'week' }) return {}")]
        [TestCase("pcall(game.command, 'set_calendar_pace', { pace = 'week' }) return {}")]
        public void ContentFilesMayNotIssueCommandsWhileRead(string source)
        {
            var e = Assert.Throws<ScriptException>(() => EconomyContent.AddSource(new GoodsCatalog(), "a.mod", source, "economy/goods.lua", Clock));
            Assert.That(e.Message, Does.Contain("may not call game.command"), "goods");
            e = Assert.Throws<ScriptException>(() => EconomyContent.FiscalFromSource("a.mod", source, "economy/fiscal.lua", Clock));
            Assert.That(e.Message, Does.Contain("may not call game.command"), "fiscal profiles");
            e = Assert.Throws<ScriptException>(() => ServiceContent.AddSource(new ServiceRegistry(), "a.mod", source, "services/x.lua", Clock));
            Assert.That(e.Message, Does.Contain("may not call game.command"), "services");
            e = Assert.Throws<ScriptException>(() => Ruleset.FromSource("a.mod", source.Replace("return {}", "return { id = 'x' }"), "r.lua", Clock).Dispose());
            Assert.That(e.Message, Does.Contain("may not call game.command"), "rulesets, chosen or not");
            e = Assert.Throws<ScriptException>(() => Scenario.FromSource("a.mod", source.Replace("return {}", "return { id = 's' }"), "s.lua", Clock).Dispose());
            Assert.That(e.Message, Does.Contain("may not call game.command"), "scenarios");
        }

        [Test]
        public void ARulesetActsOnlyFromItsCalendarHooks()
        {
            const string source = @"return { id = 'x',
                taxes = { { id = 'income', base = 'taxable_income', default_rate = 0.05, max_rate = 0.1 } },
                tax_due = function(id, base, rate) game.command('post_notification', { title = 'taxed' }) return 0 end,
                on_new_day = function() game.command('post_notification', { title = 'day' }) end }";
            using Ruleset r = Ruleset.FromSource("a.mod", source, "r.lua", Clock);
            var commands = new List<ISimCommand>();
            r.Sandbox.CommandSink = commands.Add;

            var e = Assert.Throws<ScriptException>(() => r.TaxDue("income", 100_00, 500, Clock));
            Assert.That(e.Message, Does.Contain("not allowed here"), "tax_due runs in the middle of the economy, often");
            Assert.Throws<ScriptException>(() => r.Sandbox.Run("game.command('post_notification', { title = 'x' })", "outside"));
            Assert.That(commands, Is.Empty);

            r.RunCalendarHooks(DayStart(2026, 3, 2));
            Assert.That(commands.Count, Is.EqualTo(1), "a calendar hook may act");
            Assert.That(r.Sandbox.CommandsOpen, Is.False, "and closes again after");
        }

        // ---- #510: the budget holds whatever catches the error ----

        [TestCase("while true do pcall(function() while true do end end) end")]
        [TestCase("while true do coroutine.resume(coroutine.create(function() while true do end end)) end")]
        public void ALoopOfPcallsStops(string source)
        {
            using var s = new LuaSandbox("test.mod") { Log = _ => { }, InstructionBudget = 200_000, WallClockMs = 0 };
            s.Enter(Clock);
            var e = Assert.Throws<ScriptException>(() => s.Run(source, "loop"));
            Assert.That(e.Stop, Is.EqualTo(LuaStop.Instructions));
            Assert.That(s.Run("return 1 + 1", "after")[0].Read<double>(), Is.EqualTo(2), "the sandbox still works");
        }

        // ---- #512: an allowance per tick, and handlers off after repeated stops ----

        const string Heavy = @"
return {
  on_event = function(e) local n = 0 for i = 1, 1200000 do n = n + 1 end end,
}";

        static List<PluginEvent> Events(int count)
        {
            PluginEvents.BeginTick(Clock.CalendarMs);
            for (int i = 0; i < count; i++) PluginEvents.Publish(PluginEvents.DisasterImpact).Set("id", i);
            return PluginEvents.EndTick();
        }

        [Test]
        public void APluginsHandlersShareOneAllowancePerTick()
        {
            using Plugin p = Plugin.FromSource("a.mod", Heavy, "plugins/heavy.lua", Clock);
            var failures = new List<ScriptException>();
            List<PluginEvent> events = Events(6);
            foreach (PluginEvent e in events)
            {
                try
                {
                    p.RunEvent(e, Clock);
                }
                catch (ScriptException x)
                {
                    failures.Add(x);
                }
            }

            Assert.That(failures, Is.Not.Empty, $"six handlers of over 2 million instructions each do not fit in {Plugin.TickBudget}");
            Assert.That(failures.TrueForAll(f => f.OverBudget), Is.True);

            SimClock next = Clock;
            next.Advance();
            Assert.DoesNotThrow(() => p.RunEvent(events[0], next), "the next tick has its own allowance");
        }

        [Test]
        public void HandlersThatKeepRunningOverAreTurnedOffAndThatIsSaved()
        {
            using Plugin p = Plugin.FromSource("a.mod", "return { on_event = function(e) while true do end end }", "plugins/stuck.lua", Clock);
            List<PluginEvent> events = Events(1);
            SimClock clock = Clock;
            var messages = new List<string>();
            for (int i = 0; i < Plugin.MaxBudgetFailures; i++)
            {
                clock.Advance();
                messages.Add(Assert.Throws<ScriptException>(() => p.RunEvent(events[0], clock)).Message);
            }

            Assert.That(p.HandlersOff, Is.True);
            Assert.That(messages[messages.Count - 1], Does.Contain("are off"));
            Assert.That(p.ListensTo(PluginEvents.DisasterImpact), Is.False, "the bus no longer calls it");
            clock.Advance();
            Assert.DoesNotThrow(() => p.RunEvent(events[0], clock));

            var bytes = new MemoryStream();
            PluginSaveSection.WriteTo(new BinaryWriter(bytes), new[] { p });
            using Plugin loaded = Plugin.FromSource("a.mod", "return { on_event = function(e) while true do end end }", "plugins/stuck.lua", Clock);
            bytes.Position = 0;
            PluginSaveSection.Apply(PluginSaveSection.ReadFrom(new BinaryReader(bytes)), new[] { loaded });
            Assert.That(loaded.HandlersOff, Is.True, "a loaded game, or a joiner, calls the same handlers");
        }

        [Test]
        public void ABrokenPluginsSaveEntryIsRefused()
        {
            var bytes = new MemoryStream();
            new BinaryWriter(bytes).Write(int.MaxValue);
            bytes.Position = 0;
            Assert.Throws<InvalidDataException>(() => PluginSaveSection.ReadFrom(new BinaryReader(bytes)));
        }

        [Test]
        public void APluginWhoseStateGrowsPastTheCapIsStoppedAndItsStateRebuilt()
        {
            using Plugin p = Plugin.FromSource("a.mod", "return { on_event = function(e) big = big or {} for i = 1, 600000 do big[i] = i end end }",
                "plugins/hoard.lua", Clock);
            p.Sandbox.MemoryCap = 1 << 20;
            var e = Assert.Throws<ScriptException>(() => p.RunEvent(Events(1)[0], Clock));
            Assert.That(e.Stop, Is.EqualTo(LuaStop.Memory), e.Message);
            Assert.That(p.HandlersOff, Is.True, "stopped at once");
            Assert.That(p.Sandbox.Globals["big"].Type, Is.EqualTo(Lua.LuaValueType.Nil), "a fresh state: what it grew is let go");
            Assert.That(p.Sandbox.EstimateMemory(), Is.LessThan(1 << 20));
        }

        [Test]
        public void ConcatenationInASandboxIsBounded()
        {
            using var s = new LuaSandbox("test.mod") { Log = _ => { } };
            s.Enter(Clock);
            var e = Assert.Throws<ScriptException>(() => s.Run("local t = 'x' for i = 1, 40 do t = t .. t end", "double"));
            Assert.That(e.Message, Does.Contain("'..'"));
            Assert.That(s.Run("return 'a' .. 1 .. 'b'", "small")[0].Read<string>(), Is.EqualTo("a1b"));
        }

        // ---- #513: panels and tools keep their own Lua state ----

        [Test]
        public void ToolsAndPanelsDoNotShareGlobalsWithTheHooks()
        {
            const string source = @"
return {
  on_event = function(e) game.log('seen ' .. tostring(seen)) end,
  tools = { { id = 't', on_click = function() seen = true end } },
  panels = { { id = 'p', title = 'P', draw = function() seen = true return {} end } },
}";
            var log = new List<string>();
            using Plugin p = Plugin.FromSource("a.mod", source, "plugins/split.lua", Clock);
            p.Sandbox.Log = log.Add;
            Assert.That(p.UiSandbox, Is.Not.SameAs(p.Sandbox));

            p.Tools[0].Click(Clock, 0, 0, 0, default, 1, _ => { });
            p.DrawPanel(p.Panels[0], Clock);
            p.RunEvent(Events(1)[0], Clock);

            Assert.That(log, Is.EqualTo(new[] { "seen nil" }), "what the player's machine did in its UI never reaches the hooks");
        }

        [Test]
        public void NotificationEventsCarryNoDisplayText()
        {
            PluginEvents.BeginTick(Clock.CalendarMs);
            var n = new Core.Notifications.Notification(1, Clock.CalendarMs, Core.Notifications.NotificationArea.General,
                Core.Notifications.Importance.Warning, "Título", "Corpo", new Unity.Mathematics.float3(float.NaN), "finance");
            PluginEvent e = PluginEventDelivery.PublishNotification(n);
            PluginEvents.EndTick();
            Assert.That(e, Is.Not.Null);
            Assert.That(e.Fields.Any(f => f.Key == "title"), Is.False, "in the player's language");
            Assert.That(e.Fields.Any(f => f.Key == "body"), Is.False);
            Assert.That(e.Fields.First(f => f.Key == "source").Value, Is.EqualTo("finance"));
            Assert.That(e.Fields.First(f => f.Key == "message").Value, Is.EqualTo(""), "posted as plain text: no id");
        }

        [Test]
        public void NotificationsPostedAsLocalTextCarryTheirMessageIdIntoEventsAndSaves()
        {
            Core.Notifications.NotificationFeed.Clear();
            PluginEvents.BeginTick(Clock.CalendarMs);
            Core.Notifications.Notification n = Core.Notifications.NotificationFeed.Post(Clock.CalendarMs, Core.Notifications.NotificationArea.Finance,
                Core.Notifications.Importance.Warning, new Core.Politics.LocalText("Not done"), null, null, "finance");
            PluginEvent e = PluginEventDelivery.PublishNotification(n);
            PluginEvents.EndTick();
            Assert.That(n.MessageId, Is.EqualTo("Not done"));
            Assert.That(e.Fields.First(f => f.Key == "message").Value, Is.EqualTo("Not done"), "the English id, the same in every language");
            Assert.That(e.Fields.First(f => f.Key == "args").Value, Is.EqualTo(0L));

            var section = new Core.Saving.NotificationSaveSection();
            var bytes = new MemoryStream();
            section.Write(new Core.Saving.SaveWriter(default, bytes, new List<string>()));
            Core.Notifications.NotificationFeed.Clear();
            bytes.Position = 0;
            section.Read(new Core.Saving.SaveReader(default, bytes, section.Version, null, new List<string>()));
            Assert.That(Core.Notifications.NotificationFeed.Items[0].MessageId, Is.EqualTo("Not done"), "saved with the timeline");
            Core.Notifications.NotificationFeed.Clear();
        }
    }
}
