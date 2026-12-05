using System;
using System.Collections.Generic;
using OpenSquare.Commands;
using OpenSquare.Core;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Modding;
using OpenSquare.Core.Notifications;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Rules;
using OpenSquare.Presentation.Tools;
using OpenSquare.Scripting;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.UI
{
    /// <summary>
    /// Puts the Lua plugins' tools (#366, <see cref="PluginTool"/>) on the
    /// toolbar: one button each, in the plugin's group (the "Plugins" menu by
    /// default), and hands the pointer to <see cref="ScriptedTool"/> while
    /// one is on. What the player does on the map goes to the plugin; the
    /// commands it issues are queued as the player's
    /// (<see cref="CommandQueue.Enqueue(ISimCommand)"/>), so offices and
    /// votes apply as to any tool. Rebuilt whenever the plugins change
    /// (<see cref="Plugins.Changed"/>). A failing callback is logged, shown
    /// as the tool's hint, posted to the timeline once per message and
    /// recorded against its package for the Content page.
    /// </summary>
    public static class PluginToolsHud
    {
        static ScriptedTool s_Tool;
        static readonly List<string> s_Registered = new List<string>();
        static readonly Dictionary<string, string> s_Errors = new Dictionary<string, string>(StringComparer.Ordinal);
        static readonly HashSet<string> s_Reported = new HashSet<string>(StringComparer.Ordinal);

        public static void Register(ScriptedTool tool)
        {
            s_Tool = tool;
            Plugins.Changed -= Rebuild;
            if (tool == null) return;
            Plugins.Changed += Rebuild;
            Rebuild();
        }

        static void Rebuild()
        {
            foreach (string id in s_Registered)
            {
                HudRegistry.Unregister(id);
                ToolPermissions.Unregister(id);
            }

            s_Registered.Clear();
            s_Errors.Clear();
            if (s_Tool != null && s_Tool.Armed != null && PluginToolRules.IsPluginTool(s_Tool.Armed.Id)) s_Tool.Arm(null);
            if (s_Tool == null) return;

            int inDefaultGroup = 0;
            foreach (Plugin plugin in Plugins.Loaded)
            {
                foreach (PluginTool tool in plugin.Tools)
                {
                    Add(tool);
                    if (tool.Group == PluginToolRules.DefaultGroup) inDefaultGroup++;
                }
            }

            // The plugins' tools (and panels, PluginPanelsHud) fold into one "Plugins" button with a submenu.
            if (inDefaultGroup > 0 && HudRegistry.MenuOf(PluginToolRules.DefaultGroup) == null)
            {
                HudRegistry.Register(new HudMenu { Group = PluginToolRules.DefaultGroup, Name = "Plugins", Icon = IconKind.Package });
            }
        }

        static void Add(PluginTool tool)
        {
            PluginTool t = tool;
            var spec = new ScriptedToolSpec
            {
                Id = t.HudId,
                Shape = t.Shape,
                RadiusM = t.RadiusM,
                Click = (at, keys) => Run(t, clock => t.Click(clock, at.x, at.y, at.z, keys, Player, Enqueue)),
                Hover = t.HasHover ? at => Hover(t, at) : (Func<float3, string>)null,
            };
            if (t.Shape == PluginToolShape.Line)
            {
                spec.Drag = (from, to, keys) => Run(t, clock => t.Line(clock, from.x, from.y, from.z, to.x, to.y, to.z, keys, Player, Enqueue));
            }
            else if (t.Shape == PluginToolShape.Area)
            {
                spec.Drag = (from, to, keys) => Run(t, clock => t.Area(clock, from.x, from.y, from.z, to.x, to.y, to.z, keys, Player, Enqueue));
            }

            if (!string.IsNullOrEmpty(t.Permission)) ToolPermissions.Register(t.HudId, t.Permission);
            HudRegistry.Register(new HudTool
            {
                Id = t.HudId,
                Group = t.Group,
                Order = PluginToolRules.DefaultOrder,
                Name = t.Name,
                Icon = IconKind.Package,
                LucideIcon = t.Icon,
                Feature = t.Feature,
                IsActive = () => s_Tool != null && s_Tool.Armed != null && s_Tool.Armed.Id == t.HudId,
                Toggle = () =>
                {
                    if (s_Tool == null) return;
                    bool on = s_Tool.Armed != null && s_Tool.Armed.Id == t.HudId;
                    s_Errors.Remove(t.HudId);
                    s_Tool.Arm(on ? null : spec);
                },
                Hint = () => Hint(t),
            });
            s_Registered.Add(t.HudId);
        }

        /// <summary>The player at this keyboard, whose action using a tool is.</summary>
        static int Player => GovernanceSession.LocalPlayer;

        static void Enqueue(ISimCommand command) => CommandQueue.Enqueue(command, Player);

        static string Hint(PluginTool t)
        {
            if (s_Errors.TryGetValue(t.HudId, out string error)) return Translations.T("{0} failed: {1}", Translations.TP(t.Plugin.PackageId, t.Name), error);
            string hover = s_Tool?.HoverText;
            if (!string.IsNullOrEmpty(hover)) return hover;
            if (!string.IsNullOrEmpty(t.Hint)) return Translations.TP(t.Plugin.PackageId, t.Hint); // its own translations first (#821)
            switch (t.Shape)
            {
                case PluginToolShape.Line: return Translations.T("Drag across the map. Right click to stop.");
                case PluginToolShape.Area: return Translations.T("Drag out an area on the map. Right click to stop.");
                default: return Translations.T("Click the map. Right click to stop.");
            }
        }

        static void Run(PluginTool t, Action<SimClock> act)
        {
            if (!TryClock(out SimClock clock, out EntityManager em)) return;
            RulesQueries.IsUnlocked = id => RulesStateAccess.IsUnlocked(em, id);
            try
            {
                act(clock);
                s_Errors.Remove(t.HudId);
            }
            catch (ScriptException e)
            {
                Report(t, e, clock);
            }
        }

        static string Hover(PluginTool t, float3 at)
        {
            if (s_Errors.ContainsKey(t.HudId) || !TryClock(out SimClock clock, out EntityManager em)) return null;
            RulesQueries.IsUnlocked = id => RulesStateAccess.IsUnlocked(em, id);
            try
            {
                return t.HoverText(clock, at.x, at.y, at.z, Player);
            }
            catch (ScriptException e)
            {
                // Hover stops for this tool until it is turned on again; clicks still go through.
                Report(t, e, clock);
                return null;
            }
        }

        static void Report(PluginTool t, ScriptException e, in SimClock clock)
        {
            s_Errors[t.HudId] = e.Message;
            if (!s_Reported.Add(e.Message)) return;
            UnityEngine.Debug.LogError(e.Message);
            ModRuntimeErrors.Record(t.Plugin.PackageId, "plugins", e.Message); // shown next to its package on the Content page (#406)
            NotificationFeed.Post(clock.CalendarMs, NotificationArea.General, Importance.Warning,
                Translations.T("Plugin tool {0} failed", Translations.TP(t.Plugin.PackageId, t.Name)), e.Message, source: "plugins");
        }

        static bool TryClock(out SimClock clock, out EntityManager em)
        {
            clock = default;
            em = default;
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return false;
            em = world.EntityManager;
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            if (q.CalculateEntityCount() != 1) return false;
            clock = q.GetSingleton<SimClock>();
            return true;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Tool = null;
            s_Registered.Clear();
            s_Errors.Clear();
            s_Reported.Clear();
        }
    }
}
