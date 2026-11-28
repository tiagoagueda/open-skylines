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
    /// queued as the player's own action.
    /// </summary>
    public sealed partial class Plugin
    {
        List<PluginPanelDefinition> m_Panels = new List<PluginPanelDefinition>();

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
            Action<ISimCommand> sink = m_Sandbox.CommandSink;
            bool refused = false;
            LuaValue[] returned;
            m_Sandbox.CommandSink = _ => refused = true;
            try
            {
                m_Sandbox.Enter(clock);
                returned = m_Sandbox.Call(panel.Draw, what);
            }
            finally
            {
                m_Sandbox.CommandSink = sink;
            }

            if (refused)
            {
                throw new ScriptException($"{FullId}: {what} may not call game.command; do it from a button's on_click");
            }

            try
            {
                return PluginPanelContent.ReadItems(returned.Length > 0 ? returned[0] : LuaValue.Nil, $"{FullId}: {what}");
            }
            catch (PanelContentException e)
            {
                throw new ScriptException(e.Message, e);
            }
        }

        /// <summary>
        /// Runs a button's on_click. The commands it issues go to
        /// <paramref name="sink"/>: the player's queue
        /// (<see cref="CommandQueue.Enqueue(ISimCommand)"/>), so pressing it is
        /// a player action, recorded, replayed, saved and governed like any
        /// other. Throws <see cref="ScriptException"/> when it fails; then
        /// none of its commands are issued.
        /// </summary>
        public void ClickPanelItem(PanelItem item, in SimClock clock, Action<ISimCommand> sink)
        {
            if (item == null || item.Kind != PanelItemKind.Button || item.OnClick.Type != LuaValueType.Function)
            {
                return;
            }

            Action<ISimCommand> previous = m_Sandbox.CommandSink;
            // Collected first: an on_click that fails half way issues nothing.
            var issued = new List<ISimCommand>();
            m_Sandbox.CommandSink = issued.Add;
            try
            {
                m_Sandbox.Enter(clock);
                m_Sandbox.Call(item.OnClick, "on_click");
            }
            finally
            {
                m_Sandbox.CommandSink = previous;
            }

            foreach (ISimCommand command in issued)
            {
                sink?.Invoke(command);
            }
        }
    }
}
