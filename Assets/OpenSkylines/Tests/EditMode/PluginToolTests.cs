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
    /// <summary>Plugins' toolbar tools (#366, docs/MODDING.md "Plugin tools"): reading, callbacks, commands, errors.</summary>
    public class PluginToolTests
    {
        static SimClock Start => SimClock.Create(1, GameCalendar.DefaultStartMs);

        const int Player = 2;

        static Plugin Read(string source) => Plugin.FromSource("a.mod", source, "plugins/tools.lua", Start);

        static string Titles(IEnumerable<ISimCommand> commands) =>
            string.Join("|", commands.OfType<PostNotificationCommand>().Select(c => c.Title));

        const string Survey = @"
return {
  tools = {
    {
      id = 'survey', name = 'Survey', hint = 'Click a spot.', icon = 'map-pin', radius = 25.5,
      permission = 'planning.zone', feature = 'tool.survey',
      on_click = function(at, keys)
        game.command('post_notification', { title = 'at ' .. at.x .. ',' .. at.y .. ',' .. at.z .. (keys.shift and ' shift' or '') })
      end,
      on_hover = function(at) return 'height ' .. at.y end,
    },
    {
      id = 'measure', shape = 'line', group = 'Roads',
      on_line = function(from, to, keys)
        game.command('post_notification', { title = 'line ' .. from.x .. '>' .. to.x })
      end,
    },
    {
      id = 'mark-area', shape = 'area',
      on_area = function(area, keys)
        game.command('post_notification', { title = 'area ' .. area.min_x .. ',' .. area.min_z .. ',' .. area.max_x .. ',' .. area.max_z })
      end,
    },
  },
}";

        [Test]
        public void ReadsToolsInOrderWithTheirSettings()
        {
            using Plugin p = Read(Survey);
            Assert.That(p.Tools.Select(t => t.Id), Is.EqualTo(new[] { "survey", "measure", "mark-area" }));

            PluginTool survey = p.Tools[0];
            Assert.That(survey.HudId, Is.EqualTo("plugin.a.mod/tools/survey"));
            Assert.That(survey.Name, Is.EqualTo("Survey"));
            Assert.That(survey.Hint, Is.EqualTo("Click a spot."));
            Assert.That(survey.Icon, Is.EqualTo("map-pin"));
            Assert.That(survey.Shape, Is.EqualTo(PluginToolShape.Point));
            Assert.That(survey.RadiusM, Is.EqualTo(25.5f).Within(1e-4));
            Assert.That(survey.Permission, Is.EqualTo("planning.zone"));
            Assert.That(survey.Feature, Is.EqualTo("tool.survey"));
            Assert.That(survey.Group, Is.EqualTo(PluginToolRules.DefaultGroup));
            Assert.That(survey.HasHover);

            PluginTool measure = p.Tools[1];
            Assert.That(measure.Name, Is.EqualTo("measure"), "the name defaults to the id");
            Assert.That(measure.Shape, Is.EqualTo(PluginToolShape.Line));
            Assert.That(measure.Group, Is.EqualTo("Roads"));
            Assert.That(measure.Hint, Is.Null);
            Assert.That(measure.HasHover, Is.False);
            Assert.That(p.Tools[2].Shape, Is.EqualTo(PluginToolShape.Area));
        }

        [Test]
        public void APluginWithoutToolsHasNone()
        {
            using Plugin p = Read("return { }");
            Assert.That(p.Tools, Is.Empty);
        }

        [Test]
        public void CallbacksGetTheMapPointsAndTheirCommandsGoToTheSink()
        {
            using Plugin p = Read(Survey);
            var queued = new List<ISimCommand>();
            var fromRules = new List<ISimCommand>();
            p.Sandbox.CommandSink = fromRules.Add;

            p.Tools[0].Click(Start, 10, 2, -3, new PluginToolKeys(true, false, false), Player, queued.Add);
            p.Tools[1].Line(Start, 1, 0, 1, 5, 0, 5, default, Player, queued.Add);
            p.Tools[2].Area(Start, 8, 0, -2, 4, 0, 6, default, Player, queued.Add);

            Assert.That(Titles(queued), Is.EqualTo("at 10,2,-3 shift|line 1>5|area 4,-2,8,6"), "the area comes square to the map, smallest corner first");
            Assert.That(fromRules, Is.Empty, "a tool's commands are the player's, never the plugin's own sink");
            Assert.That(p.Sandbox.CommandSink, Is.EqualTo((System.Action<ISimCommand>)fromRules.Add), "the plugin's sink is put back");
        }

        [Test]
        public void HoverReturnsTextAndMayNotIssueCommands()
        {
            using Plugin p = Read(Survey);
            Assert.That(p.Tools[0].HoverText(Start, 0, 7, 0, Player), Is.EqualTo("height 7"));
            Assert.That(p.Tools[1].HoverText(Start, 0, 7, 0, Player), Is.Null, "no on_hover: no text");

            using Plugin bad = Read(@"return { tools = { { id = 't', on_click = function() end,
                on_hover = function() game.command('post_notification', { title = 'x' }) end } } }");
            var queued = new List<ISimCommand>();
            bad.Sandbox.CommandSink = queued.Add;
            var e = Assert.Throws<ScriptException>(() => bad.Tools[0].HoverText(Start, 0, 0, 0, Player));
            Assert.That(e.Message, Does.Contain("on_hover"));
            Assert.That(queued, Is.Empty);
        }

        [Test]
        public void AFailingCallbackIssuesNothing()
        {
            using Plugin p = Read(@"return { tools = { { id = 't', on_click = function()
                game.command('post_notification', { title = 'first' })
                error('broken')
              end } } }");
            var queued = new List<ISimCommand>();
            var e = Assert.Throws<ScriptException>(() => p.Tools[0].Click(Start, 0, 0, 0, default, Player, queued.Add));
            Assert.That(e.Message, Does.Contain("broken"));
            Assert.That(queued, Is.Empty, "a callback that fails half way queues none of its commands");

            // It still works next time: the tool stays.
            Assert.Throws<ScriptException>(() => p.Tools[0].Click(Start, 0, 0, 0, default, Player, queued.Add));
        }

        [Test]
        public void ToolsKeepTheSameMathRandomAsEveryEntryAtThatTick()
        {
            const string source = @"return { tools = { { id = 't', on_click = function()
                game.command('post_notification', { title = tostring(math.random(1, 1000000)) })
              end } } }";
            using Plugin a = Read(source);
            using Plugin b = Read(source);
            var first = new List<ISimCommand>();
            var second = new List<ISimCommand>();
            a.Tools[0].Click(Start, 0, 0, 0, default, Player, first.Add);
            b.Tools[0].Click(Start, 0, 0, 0, default, Player, second.Add);
            Assert.That(Titles(first), Is.EqualTo(Titles(second)), "seeded from the world, the plugin and the tick");
        }

        [TestCase("return { tools = { { on_click = function() end } } }", "'id'")]
        [TestCase("return { tools = { { id = 'Bad Id', on_click = function() end } } }", "tool id")]
        [TestCase("return { tools = { { id = 't', on_click = function() end }, { id = 't', on_click = function() end } } }", "used twice")]
        [TestCase("return { tools = { { id = 't', shape = 'circle', on_click = function() end } } }", "shape")]
        [TestCase("return { tools = { { id = 't' } } }", "on_click")]
        [TestCase("return { tools = { { id = 't', shape = 'line', on_click = function() end } } }", "on_line")]
        [TestCase("return { tools = { { id = 't', radius = -1, on_click = function() end } } }", "radius")]
        [TestCase("return { tools = { { id = 't', on_click = 3 } } }", "function")]
        [TestCase("return { tools = 'survey' }", "tools")]
        public void MistakesAreReportedWithTheFile(string source, string expected)
        {
            var e = Assert.Throws<ScriptException>(() => Read(source).Dispose());
            Assert.That(e.Message, Does.Contain("a.mod: plugins/tools.lua"));
            Assert.That(e.Message, Does.Contain(expected));
        }

        [Test]
        public void APluginMayAddAtMostSixteenTools()
        {
            string tools = string.Join(",", Enumerable.Range(0, PluginToolRules.MaxToolsPerPlugin + 1)
                .Select(i => $"{{ id = 't{i}', on_click = function() end }}"));
            var e = Assert.Throws<ScriptException>(() => Read($"return {{ tools = {{ {tools} }} }}").Dispose());
            Assert.That(e.Message, Does.Contain("at most"));
        }

        [Test]
        public void ABrokenToolLeavesItsPluginOutAndPluginsChangedIsRaised()
        {
            using ModPackage package = ModPackage.FromMemory(
                "id = \"a.mod\"\nversion = \"1.0.0\"\nkind = [\"lua\"]\nplugins = [\"plugins/good.lua\", \"plugins/bad.lua\"]\n",
                new Dictionary<string, string>
                {
                    ["plugins/good.lua"] = "return { tools = { { id = 'ok', on_click = function() end } } }",
                    ["plugins/bad.lua"] = "return { tools = { { id = 'no' } } }",
                });
            int changes = 0;
            void Count() => changes++;
            Plugins.Changed += Count;
            try
            {
                var errors = new List<string>();
                Plugins.Load(new[] { package }, Start, errors);
                Assert.That(Plugins.Loaded.Select(p => p.FullId), Is.EqualTo(new[] { "a.mod/good" }));
                Assert.That(Plugins.Loaded[0].Tools.Select(t => t.HudId), Is.EqualTo(new[] { "plugin.a.mod/good/ok" }));
                Assert.That(errors.Count, Is.EqualTo(1), string.Join("\n", errors));
                Assert.That(changes, Is.GreaterThanOrEqualTo(1));
                int before = changes;
                Plugins.Clear();
                Assert.That(changes, Is.EqualTo(before + 1));
            }
            finally
            {
                Plugins.Changed -= Count;
                Plugins.Clear();
            }
        }
    }
}
