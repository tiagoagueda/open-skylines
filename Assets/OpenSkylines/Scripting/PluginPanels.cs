using System;
using System.Collections.Generic;
using Lua;
using OpenSkylines.Commands;
using OpenSkylines.Core;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// A plugin's UI panels (issue #367, docs/MODDING.md "Plugin panels"):
    /// declared under <c>panels</c> in the plugin's table, each with a draw
    /// function the HUD calls while the panel is open and that returns the
    /// panel's lines as data. Drawing may read the world but never change
    /// it; a button's on_click changes it only through <c>game.command</c>,
    /// queued as the player's own action. Toggles, sliders and inputs
    /// (#587) keep their values here, in the plugin's UI state only: draw,
    /// on_click and on_change get them as an <c>inputs</c> table, and only
    /// a button's on_click may act on them.
    /// </summary>
    public sealed partial class Plugin
    {
        List<PluginPanelDefinition> m_Panels = new List<PluginPanelDefinition>();

        /// <summary>The values of the panels' inputs, by panel id then input id: local to this machine's UI, never saved.</summary>
        readonly Dictionary<string, Dictionary<string, object>> m_Inputs = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);

        Dictionary<string, object> InputsOf(PluginPanelDefinition panel)
        {
            string id = panel?.Id ?? string.Empty;
            if (!m_Inputs.TryGetValue(id, out Dictionary<string, object> values))
            {
                values = new Dictionary<string, object>(StringComparer.Ordinal);
                m_Inputs[id] = values;
            }

            return values;
        }

        /// <summary>The panel's inputs as the table its functions get: input id to value.</summary>
        LuaTable InputsTable(PluginPanelDefinition panel)
        {
            var t = new LuaTable();
            foreach (KeyValuePair<string, object> v in InputsOf(panel))
            {
                t[v.Key] = ToLua(v.Value);
            }

            return t;
        }

        static LuaValue ToLua(object value)
        {
            switch (value)
            {
                case bool b: return b;
                case double d: return d;
                case string s: return s;
                default: return LuaValue.Nil;
            }
        }

        /// <summary>The value an input of a panel holds now: what the player set, or its default.</summary>
        public object PanelInputValue(PluginPanelDefinition panel, PanelItem item)
        {
            if (item == null || !item.IsInput) return null;
            return InputsOf(panel).TryGetValue(item.InputId, out object v) ? PluginPanelContent.Normalise(item, v) : item.Default;
        }

        /// <summary>
        /// The player changed an input: keeps the value (checked by
        /// <see cref="PluginPanelContent.Normalise"/>) and runs its on_change,
        /// if any, in the UI state. on_change may not issue commands: the
        /// player acts with a button. Throws <see cref="ScriptException"/> when it fails.
        /// </summary>
        public void SetPanelInput(PluginPanelDefinition panel, PanelItem item, object value, in SimClock clock)
        {
            if (item == null || !item.IsInput || !item.Enabled) return;
            object kept = PluginPanelContent.Normalise(item, value);
            Dictionary<string, object> values = InputsOf(panel);
            if (values.Count >= PluginPanelContent.MaxItems && !values.ContainsKey(item.InputId)) return;
            values[item.InputId] = kept;
            if (item.OnChange.Type != LuaValueType.Function) return;

            LuaSandbox ui = UiSandbox;
            Action<ISimCommand> sink = ui.CommandSink;
            bool refused = false;
            ui.CommandSink = _ => refused = true;
            LuaTable inputs = InputsTable(panel);
            LuaValue arg = ToLua(kept);
            try
            {
                ui.Enter(clock);
                RunUi(() => ui.Call(item.OnChange, $"input '{item.InputId}' on_change", arg, inputs));
            }
            finally
            {
                ui.CommandSink = sink;
            }

            if (refused)
            {
                throw new ScriptException($"{FullId}: input '{item.InputId}' on_change may not call game.command; act from a button's on_click");
            }
        }

        /// <summary>The panels this plugin declares, in the order it lists them.</summary>
        public IReadOnlyList<PluginPanelDefinition> Panels => m_Panels;

        void ReadPanels(LuaTable table)
        {
            try
            {
                m_Panels = PluginPanelContent.ReadPanels(table["panels"], $"{PackageId}: {Path}");
            }
            catch (PanelContentException e)
            {
                throw new ScriptException(e.Message, e);
            }
        }

        /// <summary>
        /// Calls a panel's draw function and reads the lines it returns.
        /// Throws <see cref="ScriptException"/> when it fails, returns
        /// something malformed or calls <c>game.command</c>: a panel may be
        /// drawn any number of times, or never, so drawing must not change the
        /// world.
        /// </summary>
        public List<PanelItem> DrawPanel(PluginPanelDefinition panel, in SimClock clock)
        {
            string what = $"panel '{panel.Id}' draw";
            // The panels' own Lua state (#513), within the plugin's allowance per frame (#512).
            LuaSandbox ui = UiSandbox;
            Action<ISimCommand> sink = ui.CommandSink;
            bool refused = false;
            LuaValue[] returned;
            ui.CommandSink = _ => refused = true;
            try
            {
                ui.Enter(clock);
                LuaTable inputs = InputsTable(panel);
                returned = RunUi(() => ui.Call(panel.Draw, what, inputs));
            }
            finally
            {
                ui.CommandSink = sink;
            }

            if (refused)
            {
                throw new ScriptException($"{FullId}: {what} may not call game.command; do it from a button's on_click");
            }

            List<PanelItem> items;
            try
            {
                items = PluginPanelContent.ReadItems(returned.Length > 0 ? returned[0] : LuaValue.Nil, $"{FullId}: {what}");
            }
            catch (PanelContentException e)
            {
                throw new ScriptException(e.Message, e);
            }

            // An input drawn for the first time starts at its default.
            Dictionary<string, object> values = InputsOf(panel);
            foreach (PanelItem item in items)
            {
                if (item.IsInput && !values.ContainsKey(item.InputId)) values[item.InputId] = item.Default;
            }

            return items;
        }

        /// <summary>
        /// Runs a button's on_click. The commands it issues go to
        /// <paramref name="sink"/>: the player's queue
        /// (<see cref="CommandQueue.Enqueue(ISimCommand)"/>), so pressing it is
        /// a player action, recorded, replayed, saved and governed like any
        /// other. Throws <see cref="ScriptException"/> when it fails; then
        /// none of its commands are issued.
        /// </summary>
        public void ClickPanelItem(PanelItem item, in SimClock clock, Action<ISimCommand> sink, PluginPanelDefinition panel = null)
        {
            if (item == null || item.Kind != PanelItemKind.Button || item.OnClick.Type != LuaValueType.Function)
            {
                return;
            }

            LuaSandbox ui = UiSandbox; // the panels' own Lua state (#513)
            Action<ISimCommand> previous = ui.CommandSink;
            // Collected first: an on_click that fails half way issues nothing.
            var issued = new List<ISimCommand>();
            ui.CommandSink = issued.Add;
            try
            {
                ui.Enter(clock);
                LuaTable inputs = InputsTable(panel); // the inputs' values, which it may act on (#587)
                RunUi(() => ui.Call(item.OnClick, "on_click", inputs));
            }
            finally
            {
                ui.CommandSink = previous;
            }

            foreach (ISimCommand command in issued)
            {
                sink?.Invoke(command);
            }
        }
    }
}
