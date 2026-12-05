using System;
using System.Collections.Generic;
using UnityEngine.UIElements;
using OpenSquare.Core.Localization;

namespace OpenSquare.UI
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

        // ---------- The entry as data (#600), for the build dock (#459) and the variant row (#601) ----------

        /// <summary>The dock's category (<see cref="HudTaxonomy.Categories"/>); filled from the group when null.</summary>
        public string Category;

        /// <summary>The tab inside the category ("electricity", "rail"); filled from the group when null.</summary>
        public string Tab;

        /// <summary>The family of variants this tool stands for ("power.wind", "transport.ferry"), or null when it has no variants.</summary>
        public string Family;

        /// <summary>Its picture until rendered thumbnails (#466): a Lucide icon's name; filled from the icon when null.</summary>
        public string Picture;

        /// <summary>What building with it costs now (the family's current pick), or null when it is free or the price depends on what is drawn.</summary>
        public Func<HudPrice> Price;

        /// <summary>
        /// Why it cannot be used anywhere on the map now, in English marked for
        /// translation, or null (issue #602, as <see cref="HudMenuOption.Refusal"/>):
        /// the button is greyed and its tooltip says why. Asked each frame, so keep it cheap.
        /// </summary>
        public Func<string> Refusal;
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

        /// <summary>
        /// Why it cannot be chosen right now (the date, who owns it, no such
        /// water on the map): marked English, the HUD translates it; null when
        /// it can. The button is greyed and its tooltip says why.
        /// </summary>
        public Func<string> Refusal;

        /// <summary>
        /// For an entry greyed because the thing is the state's: true while it can still be taken up, to draw or
        /// place what to ask the state for (issue #608, <see cref="Presentation.Tools.StateAsks"/>). Never opens a lock.
        /// </summary>
        public Func<bool> AsksState;

        // ---------- The entry as data (#600), as on HudTool ----------

        /// <summary>The dock's category; filled from the group when null.</summary>
        public string Category;

        /// <summary>The tab inside the category; filled from the group when null.</summary>
        public string Tab;

        /// <summary>The family of choices it is one of; filled from the group and row when null.</summary>
        public string Family;

        /// <summary>Its picture until rendered thumbnails (#466): a Lucide icon's name; filled from the icon when null.</summary>
        public string Picture;

        /// <summary>What choosing it costs to build, or null when it is free or the price depends on what is drawn.</summary>
        public Func<HudPrice> Price;

        // ---------- Named buttons, the variant row (#601) ----------

        /// <summary>
        /// Set to show the option as a named button: the pictogram, this text
        /// (already translated, numbers filled in) and the price under it. Its
        /// tooltip and the tool search use it instead of <see cref="Name"/>.
        /// </summary>
        public Func<string> Label;

        /// <summary>
        /// Whether the submenu shows it now (the variant row of the family in
        /// hand, <see cref="HudFamilyRow"/>); null: always. The tool search
        /// lists it either way.
        /// </summary>
        public Func<bool> Shown;

        /// <summary>The option's name as shown, translated: its <see cref="Label"/>, else its <see cref="Name"/>.</summary>
        public string Title() => Label != null ? Label() : Translations.T(Name);
    }

    /// <summary>
    /// The variant row (#601): a family's variants as named buttons in the
    /// group's submenu, shown while the family is in hand. Any tool with
    /// variants registers one: the utilities do (<see cref="UtilityHud"/>).
    /// </summary>
    public static class HudFamilyRow
    {
        /// <summary>
        /// Registers <paramref name="variants"/>, in their order, as the row of
        /// <paramref name="family"/> in <paramref name="group"/>'s submenu.
        /// Each needs an <see cref="HudMenuOption.Id"/> of its own, a
        /// <see cref="HudMenuOption.Name"/> or <see cref="HudMenuOption.Label"/>,
        /// IsSelected and Select; Price and Refusal where they apply.
        /// </summary>
        public static void Register(string group, string family, Func<bool> shown, IReadOnlyList<HudMenuOption> variants)
        {
            for (int i = 0; i < variants.Count; i++)
            {
                HudMenuOption option = variants[i];
                option.Group = group;
                option.Family = family;
                option.Row = "variants." + family;
                option.Order = i;
                option.Shown = shown;
                option.Label ??= () => Translations.T(option.Name);
                HudRegistry.Register(option);
            }
        }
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

        static string PictureOf(string lucide, IconKind icon) =>
            !string.IsNullOrEmpty(lucide) ? lucide : Icon.Lucide.TryGetValue(icon, out string name) ? name : null;

        /// <summary>Adds or replaces (same id) a submenu option.</summary>
        public static void Register(HudMenuOption option)
        {
            (string category, string tab) = HudTaxonomy.Of(option.Group);
            option.Category ??= category;
            option.Tab ??= tab;
            option.Family ??= HudTaxonomy.RowFamily(option.Group, option.Row);
            option.Picture ??= PictureOf(option.LucideIcon, option.Icon);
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
            (string category, string tab) = HudTaxonomy.Of(tool.Group);
            tool.Category ??= category;
            tool.Tab ??= tab;
            tool.Picture ??= PictureOf(tool.LucideIcon, tool.Icon);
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
