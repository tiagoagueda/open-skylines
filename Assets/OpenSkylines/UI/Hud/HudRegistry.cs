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

        /// <summary>A Lucide icon by name, used instead of <see cref="Icon"/> when set (a plugin's tool names its own).</summary>
        public string LucideIcon;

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
    /// Folds a toolbar group into one button that opens a submenu above the
    /// toolbar: the group's tools in the first row, then the rows of
    /// <see cref="HudMenuOption"/>s registered for it (road presets, brush
    /// size...). The button shows the pictogram of the group's tool that is
    /// on, or <see cref="Icon"/> when none is.
    /// </summary>
    public sealed class HudMenu
    {
        /// <summary>The <see cref="HudTool.Group"/> this button stands for.</summary>
        public string Group;

        /// <summary>Tooltip, in English; the HUD translates it.</summary>
        [Localised] public string Name;

        public IconKind Icon;
    }

    /// <summary>
    /// A choice in a group's submenu that is not a tool of its own: a road
    /// preset, a road's vertical mode, the brush size. Options with the same
    /// <see cref="Row"/> share a row, rows ordered by their lowest
    /// <see cref="Order"/>.
    /// </summary>
    public sealed class HudMenuOption
    {
        public string Id;

        /// <summary>The <see cref="HudMenu.Group"/> whose submenu shows it.</summary>
        public string Group;

        /// <summary>Row id inside the submenu ("presets", "brush"...). Not shown.</summary>
        public string Row;

        public int Order;

        /// <summary>Tooltip, in English; the HUD translates it.</summary>
        [Localised] public string Name;

        public IconKind Icon;

        /// <summary>A Lucide icon by name, used instead of <see cref="Icon"/> when set (content such as presets names its own).</summary>
        public string LucideIcon;

        /// <summary>Feature id a scenario can lock, as on <see cref="HudTool.Feature"/>.</summary>
        public string Feature = string.Empty;

        /// <summary>Lit when it returns true (the preset in use). Null for a plain button.</summary>
        public Func<bool> IsSelected;

        /// <summary>Called when clicked. Null makes it a read-out, not a button.</summary>
        public Action Select;

        /// <summary>A number or short value shown beside the pictogram (the brush size), already formatted.</summary>
        public Func<string> Value;

        /// <summary>
        /// The permission choosing it needs, when it is not its tool id's
        /// (state road presets need state.roads). Null: <see cref="Core.Politics.ToolPermissions"/> by id.
        /// </summary>
        public Func<string> Permission;

        /// <summary>
        /// Set for an option shown greyed because something else locks it (an
        /// asset an achievement unlocks): says what unlocks it, translated.
        /// Such an option cannot be chosen.
        /// </summary>
        public Func<string> LockedWhy;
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
        static readonly List<HudMenu> s_Menus = new List<HudMenu>();
        static readonly List<HudMenuOption> s_Options = new List<HudMenuOption>();

        public static event Action Changed;

        /// <summary>
        /// Says whether the HUD element with this id (a tool, a submenu option,
        /// a panel, or "overlays" and "speed" for those buttons) should be lit
        /// up to draw the eye; set by a tutorial (<see cref="TutorialHud"/>),
        /// null when nothing is lit. A folded menu lights up when one of its
        /// tools does.
        /// </summary>
        public static Func<string, bool> Highlight;

        /// <summary>True when <see cref="Highlight"/> lights up <paramref name="id"/>.</summary>
        public static bool IsHighlighted(string id) => Highlight != null && Highlight(id);

        public static IReadOnlyList<HudTool> Tools => s_Tools;
        public static IReadOnlyList<HudOverlay> Overlays => s_Overlays;
        public static IReadOnlyList<HudPanel> Panels => s_Panels;
        public static IReadOnlyList<HudMenu> Menus => s_Menus;
        public static IReadOnlyList<HudMenuOption> Options => s_Options;

        /// <summary>The submenu a group is folded into, or null when its tools sit on the toolbar.</summary>
        public static HudMenu MenuOf(string group) => s_Menus.Find(m => m.Group == group);

        /// <summary>Folds a group into one button with a submenu (replaces the group's earlier menu).</summary>
        public static void Register(HudMenu menu)
        {
            s_Menus.RemoveAll(m => m.Group == menu.Group);
            s_Menus.Add(menu);
            Changed?.Invoke();
        }

        /// <summary>Adds or replaces (same id) a submenu option.</summary>
        public static void Register(HudMenuOption option)
        {
            int i = s_Options.FindIndex(o => o.Id == option.Id);
            if (i >= 0) s_Options[i] = option;
            else s_Options.Add(option);
            Changed?.Invoke();
        }

        /// <summary>Removes a submenu option.</summary>
        public static void UnregisterOption(string optionId)
        {
            if (s_Options.RemoveAll(o => o.Id == optionId) > 0) Changed?.Invoke();
        }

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
            s_Menus.Clear();
            s_Options.Clear();
            Changed?.Invoke();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Tools.Clear();
            s_Overlays.Clear();
            s_Panels.Clear();
            s_Menus.Clear();
            s_Options.Clear();
            Changed = null;
            Highlight = null;
        }
    }
}
