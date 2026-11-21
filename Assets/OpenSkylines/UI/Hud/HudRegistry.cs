using System;
using System.Collections.Generic;
using UnityEngine.UIElements;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.UI
{
    /// <summary>
    /// A button on the in-game toolbar. Tools that exist register one; new
    /// systems (zoning, utilities, transit lines...) add theirs the same way,
    /// so the toolbar grows without editing the HUD.
    /// </summary>
    public sealed class HudTool
    {
        public string Id;

        /// <summary>Toolbar group id: "Roads", "Terrain", "Planning"... Not shown.</summary>
        public string Group;

        /// <summary>Tooltip, in English; the HUD translates it.</summary>
        [Localised] public string Name;

        public IconKind Icon;

        /// <summary>Keyboard shortcut shown on the button, if any.</summary>
        public string Key;

        /// <summary>
        /// Feature id a scenario can lock (Core.Rules.Features: "tool.terraform",
        /// "service.police"...); empty when the tool is never locked. A locked
        /// tool stays on the toolbar, greyed, so the player sees what is to come.
        /// </summary>
        public string Feature = string.Empty;

        public Func<bool> IsActive = () => false;

        /// <summary>Called when the button is clicked: turn the tool on, or off when it is on.</summary>
        public Action Toggle = () => { };

        /// <summary>One line telling the player what to do, while the tool is on, already translated.</summary>
        public Func<string> Hint = () => null;

        /// <summary>Order of the group on the toolbar (lower first).</summary>
        public int Order;
    }

    /// <summary>
    /// A map mode the overlay menu offers. Overlays whose system does not
    /// exist yet are listed as coming, so the player sees what is planned.
    /// </summary>
    public sealed class HudOverlay
    {
        public string Id;

        /// <summary>Name, in English (shown as the tooltip, translated).</summary>
        [Localised] public string Name;

        public IconKind Icon = IconKind.Layers;

        /// <summary>When it is not available: which milestone brings it, in English (translated when shown).</summary>
        [Localised] public string Coming;

        public Func<bool> IsShown = () => false;
        public Action<bool> Show = _ => { };

        public bool Available => string.IsNullOrEmpty(Coming);
    }

    /// <summary>
    /// A panel another system shows over the city (politics, budgets,
    /// advisors). The HUD hosts it in its own layer, so it blocks the tools
    /// under it and follows the interface size; the owner builds the
    /// element, styles it with its own classes and shows or hides it.
    /// </summary>
    public sealed class HudPanel
    {
        public string Id;
        public VisualElement Root;
    }

    public static class HudRegistry
    {
        static readonly List<HudTool> s_Tools = new List<HudTool>();
        static readonly List<HudOverlay> s_Overlays = new List<HudOverlay>();
        static readonly List<HudPanel> s_Panels = new List<HudPanel>();

        public static event Action Changed;

        public static IReadOnlyList<HudTool> Tools => s_Tools;
        public static IReadOnlyList<HudOverlay> Overlays => s_Overlays;
        public static IReadOnlyList<HudPanel> Panels => s_Panels;

        /// <summary>Adds or replaces (same id) a toolbar button.</summary>
        public static void Register(HudTool tool)
        {
            s_Tools.RemoveAll(t => t.Id == tool.Id);
            s_Tools.Add(tool);
            Changed?.Invoke();
        }

        /// <summary>Removes a toolbar button (a zone type that no longer exists, for example).</summary>
        public static void Unregister(string toolId)
        {
            if (s_Tools.RemoveAll(t => t.Id == toolId) > 0) Changed?.Invoke();
        }

        /// <summary>Adds or replaces (same id) an overlay.</summary>
        public static void Register(HudOverlay overlay)
        {
            int i = s_Overlays.FindIndex(o => o.Id == overlay.Id);
            if (i >= 0) s_Overlays[i] = overlay;
            else s_Overlays.Add(overlay);
            Changed?.Invoke();
        }

        /// <summary>Adds or replaces (same id) a panel.</summary>
        public static void Register(HudPanel panel)
        {
            s_Panels.RemoveAll(p => p.Id == panel.Id);
            s_Panels.Add(panel);
            Changed?.Invoke();
        }

        public static void Clear()
        {
            s_Tools.Clear();
            s_Overlays.Clear();
            s_Panels.Clear();
            Changed?.Invoke();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Tools.Clear();
            s_Overlays.Clear();
            s_Panels.Clear();
            Changed = null;
        }
    }
}
