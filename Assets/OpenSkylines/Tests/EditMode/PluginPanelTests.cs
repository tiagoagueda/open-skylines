using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Scripting;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// A plugin's UI panels (#367, docs/MODDING.md "Plugin panels") through
    /// <see cref="Plugin"/>: declared in its table, drawn in its sandbox
    /// without commands, buttons whose on_click queues commands for the player.
    /// </summary>
    public class PluginPanelTests
    {
        const string Source = @"
return {
  permissions = { 'game.pace' },
  panels = {
    {
      id = 'pace',
      title = 'Calendar pace',
      draw = function()
        return {
          { type = 'heading', text = 'Day {0}', args = { game.date().day } },
          { type = 'button', text = 'Weeks', on_click = function() game.command('set_calendar_pace', { pace = 'week' }) end },
          { type = 'button', text = 'Broken', on_click = function()
              game.command('set_calendar_pace', { pace = 'week' })
              error('half way')
            end },
        }
      end,
    },
    { id = 'meddler', title = 'Meddler', draw = function() game.command('set_calendar_pace', { pace = 'week' }) return {} end },
    { id = 'bad', title = 'Bad', draw = function() return { { type = 'chart' } } end },
  },
}";

        static SimClock Start => SimClock.Create(1, GameCalendar.DefaultStartMs);

        [Test]
        public void PanelsAreReadWithThePlugin()
        {
            using Plugin p = Plugin.FromSource("a.mod", Source, "plugins/pace.lua", Start);
            Assert.That(p.Panels.Count, Is.EqualTo(3));
            Assert.That(p.Panels[0].Id, Is.EqualTo("pace"));
            Assert.That(p.Panels[0].Title, Is.EqualTo("Calendar pace"));

            using Plugin none = Plugin.FromSource("a.mod", "return { }", "plugins/none.lua", Start);
            Assert.That(none.Panels, Is.Empty);
        }

        [Test]
        public void ABrokenPanelDeclarationLeavesThePluginOut()
        {
            var e = Assert.Throws<ScriptException>(() =>
                Plugin.FromSource("a.mod", "return { panels = { { id = 'x', title = 'X' } } }", "plugins/x.lua", Start));
            Assert.That(e.Message, Does.Contain("'draw' must be a function"));
        }

        [Test]
        public void DrawingReadsTheWorldAndReturnsTheLines()
        {
            using Plugin p = Plugin.FromSource("a.mod", Source, "plugins/pace.lua", Start);
            List<PanelItem> items = p.DrawPanel(p.Panels[0], Start);
            Assert.That(items.Count, Is.EqualTo(3));
            Assert.That(items[0].Kind, Is.EqualTo(PanelItemKind.Heading));
            Assert.That(items[0].Args, Is.EqualTo(new object[] { (double)Start.Date.Day }));
        }

        [Test]
        public void DrawingMayNotIssueCommands()
        {
            var commands = new List<ISimCommand>();
            using Plugin p = Plugin.FromSource("a.mod", Source, "plugins/pace.lua", Start);
            p.Sandbox.CommandSink = commands.Add;
            var e = Assert.Throws<ScriptException>(() => p.DrawPanel(p.Panels[1], Start));
            Assert.That(e.Message, Does.Contain("may not call game.command"));
            Assert.That(commands, Is.Empty);
            Assert.That(p.Sandbox.CommandSink, Is.EqualTo((System.Action<ISimCommand>)commands.Add), "the plugin's own sink is put back");
        }

        [Test]
        public void MalformedLinesAreAScriptError()
        {
            using Plugin p = Plugin.FromSource("a.mod", Source, "plugins/pace.lua", Start);
            var e = Assert.Throws<ScriptException>(() => p.DrawPanel(p.Panels[2], Start));
            Assert.That(e.Message, Does.Contain("unknown type 'chart'"));
        }

        [Test]
        public void AButtonQueuesItsCommandsForThePlayer()
        {
            var rules = new List<ISimCommand>();
            var player = new List<ISimCommand>();
            using Plugin p = Plugin.FromSource("a.mod", Source, "plugins/pace.lua", Start);
            p.Sandbox.CommandSink = rules.Add;
            List<PanelItem> items = p.DrawPanel(p.Panels[0], Start);

            p.ClickPanelItem(items[1], Start, player.Add);

            Assert.That(player.Count, Is.EqualTo(1));
            Assert.That(player[0], Is.InstanceOf<SetCalendarPaceCommand>());
            Assert.That(rules, Is.Empty, "a click is the player's action, not the rules'");
        }

        [Test]
        public void AButtonThatFailsIssuesNothing()
        {
            var player = new List<ISimCommand>();
            using Plugin p = Plugin.FromSource("a.mod", Source, "plugins/pace.lua", Start);
            List<PanelItem> items = p.DrawPanel(p.Panels[0], Start);

            var e = Assert.Throws<ScriptException>(() => p.ClickPanelItem(items[2], Start, player.Add));
            Assert.That(e.Message, Does.Contain("half way"));
            Assert.That(player, Is.Empty);
        }
    }
}
