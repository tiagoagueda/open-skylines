using System;
using System.Collections.Generic;
using System.Linq;
using Lua;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Scripting;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Plugin API level 2 through <see cref="Plugin"/> (#587,
    /// docs/PLUGINS.md): building commands with the player's checks, place
    /// queries' arguments, panel inputs kept in the UI state, the game's
    /// own queries and commands protected, and permissions read before a
    /// plugin is switched on.
    /// </summary>
    public class PluginApiLevel2Tests
    {
        static SimClock Start => SimClock.Create(1, GameCalendar.DefaultStartMs);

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

        [Test]
        public void APluginBuildsWithThePlayersCommands()
        {
            var commands = new List<ISimCommand>();
            using Plugin p = Load("return { permissions = { 'roads.build', 'planning.zone', 'services.build', 'buildings.demolish' } }", commands);
            Run(p, @"
                game.command('build_road', { from = { x = 0, y = 1, z = 0 }, to = { x = 100.004, y = 1, z = 0 } })
                game.command('zone', { at = { x = 50, y = 0, z = 20 }, radius = 30, zone = 'none' })
                game.command('place_service_building', { service = 'police', at = { x = 10, y = 0, z = 10 }, yaw = 90 })
                game.command('demolish_building', { at = { x = 5, y = 0, z = 5 } })");

            Assert.That(commands.Count, Is.EqualTo(4));
            var road = (BuildRoadCommand)commands[0];
            Assert.That(road.Curve.D.x, Is.EqualTo(100f).Within(0.001f), "rounded to centimetres at the boundary");
            var zone = (PaintZoneCommand)commands[1];
            Assert.That(zone.ZoneId, Is.Null, "'none' removes zoning");
            Assert.That(zone.Radius, Is.EqualTo(30f));
            var service = (PlaceServiceBuildingCommand)commands[2];
            Assert.That(service.Approved, Is.False, "a plugin's building goes through politics like a player's");
            Assert.That(service.Yaw, Is.EqualTo(90f));
            Assert.That(commands[3], Is.InstanceOf<DemolishBuildingCommand>());
        }

        [TestCase("game.command('build_road', { from = { x = 0, y = 0, z = 0 }, to = { x = 10, y = 0, z = 0 } })", "roads.build")]
        [TestCase("game.command('zone', { at = { x = 0, y = 0, z = 0 }, radius = 10, zone = 'none' })", "planning.zone")]
        public void BuildingNeedsItsPermissionDeclared(string chunk, string permission)
        {
            var commands = new List<ISimCommand>();
            using Plugin p = Load("return { }", commands);
            var e = Assert.Throws<ScriptException>(() => Run(p, chunk));
            Assert.That(e.Message, Does.Contain(permission));
            Assert.That(commands, Is.Empty);
        }

        [TestCase("game.command('build_road', { from = { x = 0, y = 0, z = 0 }, to = { x = 5000, y = 0, z = 0 } })", "at most")]
        [TestCase("game.command('build_road', { from = { x = 0, y = 0, z = 0 }, to = { x = 0, y = 0, z = 0 } })", "1 m apart")]
        [TestCase("game.command('build_road', { from = 3, to = { x = 1, z = 1 } })", "must be a place")]
        [TestCase("game.command('zone', { at = { x = 1e9, y = 0, z = 0 }, radius = 10, zone = 'none' })", "within")]
        [TestCase("game.command('zone', { at = { x = 0, y = 0, z = 0 }, radius = 5000, zone = 'none' })", "radius")]
        [TestCase("game.command('place_service_building', { service = 'police', at = { x = 0, y = 0, z = 0 }, yaw = 1000 })", "yaw")]
        public void BuildingArgumentsAreBounded(string chunk, string expected)
        {
            using Plugin p = Load("return { permissions = { 'roads.build', 'planning.zone', 'services.build' } }");
            var e = Assert.Throws<ScriptException>(() => Run(p, chunk));
            Assert.That(e.Message, Does.Contain(expected));
        }

        [TestCase("return game.query('buildings', { x = 0, z = 0, radius = 5000 })", "radius")]
        [TestCase("return game.query('households', { x = 0, z = 0, radius = 10, limit = 0 })", "limit")]
        [TestCase("return game.query('at', { x = 1e9, z = 0 })", "far outside")]
        public void PlaceQueriesBoundWhatTheyAreAsked(string chunk, string expected)
        {
            using Plugin p = Load("return { }");
            var e = Assert.Throws<ScriptException>(() => Run(p, chunk));
            Assert.That(e.Message, Does.Contain(expected));
        }

        [Test]
        public void EveryPlaceQueryIsKnown()
        {
            foreach (string name in PluginPlaceQueries.Names)
            {
                Assert.That(ScriptQueries.IsKnown(name), Is.True, name);
                Assert.That(ScriptQueries.IsBuiltIn(name), Is.True, name);
            }

            Assert.That(PluginApi.Level, Is.GreaterThanOrEqualTo(2));
        }

        [Test]
        public void TheGamesOwnQueriesAndCommandsCannotBeReplacedAndAModsCanBeRemoved()
        {
            Assert.Throws<ArgumentException>(() => ScriptQueries.Register("taxes", _ => null));
            Assert.Throws<ArgumentException>(() => ScriptCommands.Register("build_road", _ => null));
            Assert.That(ScriptQueries.Unregister("taxes"), Is.False);
            Assert.That(ScriptCommands.Unregister("set_fee"), Is.False);

            ScriptQueries.Register("test.mod.answer", _ => 42d);
            Assert.That(ScriptQueries.IsKnown("test.mod.answer"), Is.True);
            Assert.That(ScriptQueries.Unregister("test.mod.answer"), Is.True);
            Assert.That(ScriptQueries.IsKnown("test.mod.answer"), Is.False, "as when the C# plugin that added it unloads");
        }

        // ---- panel inputs ----

        const string Inputs = @"
return {
  permissions = { 'game.pace' },
  panels = {
    {
      id = 'p', title = 'P',
      draw = function(inputs)
        seen = inputs.fast
        return {
          { type = 'toggle', id = 'fast', label = 'Fast', value = false,
            on_change = function(v, all) changed = v end },
          { type = 'button', text = 'Go', on_click = function(inputs)
              if inputs.fast then game.command('set_calendar_pace', { pace = 'week' }) end
            end },
          { type = 'input', id = 'meddle', label = 'M',
            on_change = function() game.command('set_calendar_pace', { pace = 'week' }) end },
        }
      end,
    },
  },
}";

        [Test]
        public void InputsKeepTheirValueAndAButtonActsOnThem()
        {
            using Plugin p = Load(Inputs);
            PluginPanelDefinition panel = p.Panels[0];
            List<PanelItem> items = p.DrawPanel(panel, Start);
            Assert.That(p.PanelInputValue(panel, items[0]), Is.EqualTo(false), "the default until the player changes it");

            var player = new List<ISimCommand>();
            p.ClickPanelItem(items[1], Start, player.Add, panel);
            Assert.That(player, Is.Empty, "off: nothing to do");

            p.SetPanelInput(panel, items[0], true, Start);
            Assert.That(p.PanelInputValue(panel, items[0]), Is.EqualTo(true));
            Assert.That(p.UiSandbox.Globals["changed"].ToBoolean(), Is.True, "on_change ran with the new value");
            items = p.DrawPanel(panel, Start);
            Assert.That(p.UiSandbox.Globals["seen"].ToBoolean(), Is.True, "draw gets the inputs");
            Assert.That(p.PanelInputValue(panel, items[0]), Is.EqualTo(true), "kept across draws");

            p.ClickPanelItem(items[1], Start, player.Add, panel);
            Assert.That(player.Count, Is.EqualTo(1), "the button acts on what the player chose");
            Assert.That(p.Sandbox.Globals["changed"].Type, Is.EqualTo(LuaValueType.Nil), "only the UI state saw it");
        }

        [Test]
        public void OnChangeMayNotIssueCommands()
        {
            using Plugin p = Load(Inputs);
            List<PanelItem> items = p.DrawPanel(p.Panels[0], Start);
            var e = Assert.Throws<ScriptException>(() => p.SetPanelInput(p.Panels[0], items[2], "x", Start));
            Assert.That(e.Message, Does.Contain("on_change may not call game.command"));
        }

        [Test]
        public void ThePermissionsAPluginDeclaresAreReadBeforeItIsSwitchedOn()
        {
            Plugin.Declaration d = Plugin.Declarations(FakePackage("return { name = 'Roads', permissions = { 'roads.build', 'finance.*' } }")).Single();
            Assert.That(d.Error, Is.Null);
            Assert.That(d.Name, Is.EqualTo("Roads"));
            Assert.That(d.Permissions, Is.EqualTo(new[] { "finance.*", "roads.build" }));

            Plugin.Declaration bad = Plugin.Declarations(FakePackage("game.command('set_calendar_pace', { pace = 'week' }) return { }")).Single();
            Assert.That(bad.Error, Does.Contain("may not call game.command"), "reading it can do nothing");
        }

        /// <summary>A package with one plugin file, from memory.</summary>
        static ModPackage FakePackage(string source) =>
            ModPackage.FromMemory("id = \"a.fake\"\nversion = \"1.0.0\"\nkind = [\"lua\"]\nplugins = [\"plugins/p.lua\"]\n",
                new Dictionary<string, string> { ["plugins/p.lua"] = source });
    }
}
