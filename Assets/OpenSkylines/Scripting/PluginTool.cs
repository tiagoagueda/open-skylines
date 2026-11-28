using System;
using System.Collections.Generic;
using Lua;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// A tool a Lua plugin adds to the toolbar (issue #366): an entry of the
    /// plugin table's <c>tools</c> list. While it is on, the game handles the
    /// pointer and calls the plugin with what the player did on the map: a
    /// click (<c>on_click(at, keys)</c>), a dragged line
    /// (<c>on_line(from, to, keys)</c>) or a dragged rectangle
    /// (<c>on_area(area, keys)</c>), and <c>on_hover(at)</c> for the line
    /// shown under the pointer.
    /// <code>
    /// tools = {
    ///   {
    ///     id = "survey",                      -- a-z, 0-9, _ and -; unique in the plugin
    ///     name = "Survey",                    -- toolbar tooltip (the package's languages translate it)
    ///     hint = "Click a spot to survey it.",-- shown while the tool is on (optional)
    ///     icon = "map-pin",                   -- a Lucide icon name (optional)
    ///     shape = "point",                    -- point (default), line or area
    ///     radius = 50,                        -- ring drawn at the pointer, metres (optional)
    ///     group = "Plugins",                  -- toolbar group (optional)
    ///     permission = "planning.zone",       -- greyed for offices without it (optional)
    ///     feature = "tool.survey",            -- a scenario can lock it (optional)
    ///     on_click = function(at, keys) game.command(...) end,
    ///     on_hover = function(at) return "Ground at " .. at.y .. " m" end,  -- optional
    ///   },
    /// }
    /// </code>
    /// The callbacks act for the player at the keyboard: their
    /// <c>game.command</c>s are queued as that player's and refused when
    /// the player's office may not issue them, exactly as a game tool's
    /// would be. <c>on_hover</c> may not issue commands. A failing callback
    /// throws <see cref="ScriptException"/>; the tool stays on the toolbar.
    /// Like every plugin hook, a tool keeps no state of its own between calls.
    /// </summary>
    public sealed class PluginTool
    {
        public Plugin Plugin { get; }
        public string Id { get; }

        /// <summary>The toolbar id: <c>plugin.package/plugin/tool</c>.</summary>
        public string HudId { get; }

        public string Name { get; private set; }

        /// <summary>The line shown while it is on, or null for the game's line for its shape.</summary>
        public string Hint { get; private set; }

        /// <summary>A Lucide icon name, or null for the default.</summary>
        public string Icon { get; private set; }

        public PluginToolShape Shape { get; private set; }

        /// <summary>Ring drawn at the pointer, metres; 0 for none.</summary>
        public float RadiusM { get; private set; }

        public string Group { get; private set; }

        /// <summary>The permission the HUD greys it without, or null.</summary>
        public string Permission { get; private set; }

        /// <summary>The feature a scenario locks it with, or empty.</summary>
        public string Feature { get; private set; } = string.Empty;

        LuaValue m_Act;
        LuaValue m_Hover;

        public bool HasHover => m_Hover.Type == LuaValueType.Function;

        PluginTool(Plugin plugin, string id)
        {
            Plugin = plugin;
            Id = id;
            HudId = PluginToolRules.HudId(plugin.FullId, id);
        }

        /// <summary>Reads a plugin table's <c>tools</c> list. Throws <see cref="ScriptException"/> on the first mistake.</summary>
        internal static List<PluginTool> ReadAll(Plugin plugin, LuaTableReader table)
        {
            var tools = new List<PluginTool>();
            foreach (LuaTableReader t in table.List("tools"))
            {
                if (tools.Count == PluginToolRules.MaxToolsPerPlugin)
                {
                    throw table.Error($"a plugin may add at most {PluginToolRules.MaxToolsPerPlugin} tools");
                }

                string id = t.String("id");
                if (!PluginToolRules.IsValidId(id))
                {
                    throw t.Error($"tool id '{id}' must be 1 to {PluginToolRules.MaxIdLength} of a-z, 0-9, '_' and '-', starting with a letter");
                }

                if (tools.Exists(other => other.Id == id))
                {
                    throw t.Error($"tool id '{id}' is used twice");
                }

                var tool = new PluginTool(plugin, id)
                {
                    Name = t.String("name", id),
                    Hint = t.String("hint", null),
                    Icon = t.String("icon", null),
                    Group = t.String("group", PluginToolRules.DefaultGroup),
                    Permission = t.String("permission", null),
                    Feature = t.String("feature", string.Empty),
                };

                string shape = t.String("shape", "point");
                if (!PluginToolRules.TryParseShape(shape, out PluginToolShape parsed))
                {
                    throw t.Error($"'shape' must be point, line or area, not \"{shape}\"");
                }

                tool.Shape = parsed;
                long radiusCm = t.Fixed("radius", 100, 0, 0, (long)(PluginToolRules.MaxRadiusM * 100));
                tool.RadiusM = radiusCm / 100f;

                string callback = PluginToolRules.Callback(parsed);
                tool.m_Act = t.Function(callback);
                if (tool.m_Act.Type != LuaValueType.Function)
                {
                    throw t.Error($"a {shape} tool needs a function '{callback}'");
                }

                foreach (string other in new[] { "on_click", "on_line", "on_area" })
                {
                    if (other != callback && t.Has(other))
                    {
                        throw t.Error($"a {shape} tool calls '{callback}', not '{other}' (set shape to match)");
                    }
                }

                tool.m_Hover = t.Function("on_hover");
                tools.Add(tool);
            }

            return tools;
        }

        /// <summary>
        /// A click on the map, for a point tool, by <paramref name="player"/>
        /// (the actor its <c>game.can</c> and queries answer for). The
        /// commands it issues go to <paramref name="sink"/>: that player's
        /// queue (<see cref="CommandQueue.Enqueue(ISimCommand, int)"/>), so
        /// using the tool is a player action, recorded, saved and governed
        /// like any other. Throws <see cref="ScriptException"/> when it fails; then
        /// none of its commands are issued.
        /// </summary>
        public void Click(in SimClock clock, double x, double y, double z, PluginToolKeys keys, int player, Action<ISimCommand> sink)
        {
            Require(PluginToolShape.Point);
            Act(clock, "on_click", player, sink, Point(x, y, z), Keys(keys));
        }

        /// <summary>A drag from one point to another, for a line tool; commands go to <paramref name="sink"/> as for <see cref="Click"/>.</summary>
        public void Line(in SimClock clock, double x1, double y1, double z1, double x2, double y2, double z2, PluginToolKeys keys, int player, Action<ISimCommand> sink)
        {
            Require(PluginToolShape.Line);
            Act(clock, "on_line", player, sink, Point(x1, y1, z1), Point(x2, y2, z2), Keys(keys));
        }

        /// <summary>A rectangle dragged between two corners, for an area tool; commands go to <paramref name="sink"/> as for <see cref="Click"/>.</summary>
        public void Area(in SimClock clock, double x1, double y1, double z1, double x2, double y2, double z2, PluginToolKeys keys, int player, Action<ISimCommand> sink)
        {
            Require(PluginToolShape.Area);
            PluginToolRules.AreaBounds(x1, z1, x2, z2, out double minX, out double minZ, out double maxX, out double maxZ);
            var area = new LuaTable();
            area["min_x"] = minX;
            area["min_z"] = minZ;
            area["max_x"] = maxX;
            area["max_z"] = maxZ;
            area["from"] = Point(x1, y1, z1);
            area["to"] = Point(x2, y2, z2);
            Act(clock, "on_area", player, sink, area, Keys(keys));
        }

        /// <summary>
        /// What on_hover says about a point: a line of text, or null when the
        /// tool has no on_hover or it returned nothing. It may not issue commands.
        /// </summary>
        public string HoverText(in SimClock clock, double x, double y, double z, int player)
        {
            if (!HasHover)
            {
                return null;
            }

            // The plugin's UI state (#513), within its allowance per frame (#512).
            LuaSandbox sandbox = Plugin.UiSandbox;
            Action<ISimCommand> sink = sandbox.CommandSink;
            bool refused = false;
            sandbox.CommandSink = _ => refused = true;
            LuaValue[] result;
            try
            {
                using (sandbox.ActFor(player))
                {
                    sandbox.Enter(clock);
                    LuaTable at = Point(x, y, z);
                    result = Plugin.RunUi(() => sandbox.Call(m_Hover, Id + ".on_hover", at));
                }
            }
            finally
            {
                sandbox.CommandSink = sink;
            }

            if (refused)
            {
                throw new ScriptException($"{Plugin.FullId}: {Id}.on_hover may not call game.command; act in {PluginToolRules.Callback(Shape)}");
            }

            if (result.Length == 0 || result[0].Type == LuaValueType.Nil)
            {
                return null;
            }

            return LuaSandbox.ToDisplayString(result[0]);
        }

        void Require(PluginToolShape shape)
        {
            if (Shape != shape)
            {
                throw new InvalidOperationException($"{HudId} is a {Shape} tool, not a {shape} tool");
            }
        }

        void Act(in SimClock clock, string what, int player, Action<ISimCommand> sink, params LuaValue[] args)
        {
            // The plugin's UI state (#513): what a tool keeps never reaches the hooks, which run on every machine.
            LuaSandbox sandbox = Plugin.UiSandbox;
            Action<ISimCommand> previous = sandbox.CommandSink;
            // Collected first: a callback that fails half way issues nothing.
            var issued = new List<ISimCommand>();
            sandbox.CommandSink = issued.Add;
            try
            {
                // The player's own action: game.can and the actor query answer for them (docs/PLUGINS.md).
                using (sandbox.ActFor(player))
                {
                    sandbox.Enter(clock);
                    Plugin.RunUi(() => sandbox.Call(m_Act, Id + "." + what, args));
                }
            }
            finally
            {
                sandbox.CommandSink = previous;
            }

            foreach (ISimCommand command in issued)
            {
                sink?.Invoke(command);
            }
        }

        static LuaTable Point(double x, double y, double z)
        {
            var t = new LuaTable();
            t["x"] = x;
            t["y"] = y;
            t["z"] = z;
            return t;
        }

        static LuaTable Keys(PluginToolKeys keys)
        {
            var t = new LuaTable();
            t["shift"] = keys.Shift;
            t["ctrl"] = keys.Ctrl;
            t["alt"] = keys.Alt;
            return t;
        }

        public override string ToString() => HudId;
    }

    public sealed partial class Plugin
    {
        List<PluginTool> m_Tools = new List<PluginTool>();

        /// <summary>The tools this plugin adds to the toolbar (#366), in the order it lists them.</summary>
        public IReadOnlyList<PluginTool> Tools => m_Tools;

        void ReadTools(LuaTableReader reader) => m_Tools = PluginTool.ReadAll(this, reader);
    }
}
