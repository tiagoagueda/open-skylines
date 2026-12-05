using System.Collections.Generic;
using System.Linq;
using OpenSquare.Commands;
using OpenSquare.Core;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Modding;
using OpenSquare.Core.Setup;
using OpenSquare.Scripting;
using Unity.Entities;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// Hosts the loaded plugins' UI panels (issue #367, docs/MODDING.md
    /// "Plugin panels"). Every panel gets a button in the toolbar's Plugins
    /// group (folded into one button with a submenu) and a panel in the HUD's
    /// layer, built from the lines its draw function returns: drawn again
    /// every <see cref="PluginPanelDefinition.RefreshSeconds"/> while open,
    /// and rebuilt only when what it shows changed. One plugin panel is open
    /// at a time. A button's on_click runs in the plugin's sandbox with its
    /// commands queued as the player's (<see cref="CommandQueue.Enqueue(ISimCommand)"/>).
    /// A draw or click that fails shows the message in the panel, is logged
    /// and recorded against the package; the game carries on.
    /// </summary>
    public static class PluginPanelsHud
    {
        /// <summary>The toolbar group, shared with plugin tools (#366).</summary>
        public const string Group = "Plugins";

        /// <summary>Every plugin panel's toolbar and panel id starts with this.</summary>
        public const string IdPrefix = "plugin-panel.";

        sealed class Entry
        {
            public Plugin Plugin;
            public PluginPanelDefinition Panel;
            public string Id;
            public VisualElement Root, Body;
            public Label Title, Error;
            public string Signature;
            public List<PanelItem> Items = new List<PanelItem>();
            public double NextDraw;
        }

        static readonly List<Entry> s_Entries = new List<Entry>();
        static readonly HashSet<string> s_Reported = new HashSet<string>();
        static Entry s_Open;

        /// <summary>The id of the toolbar button and HUD panel of a plugin's panel.</summary>
        public static string HudId(Plugin plugin, PluginPanelDefinition panel) => IdPrefix + plugin.FullId + "/" + panel.Id;

        /// <summary>Registers a button and a panel for every panel of the loaded plugins. Called when the HUD is built.</summary>
        public static void Register()
        {
            s_Entries.Clear();
            s_Open = null;
            int order = 0;
            foreach (Plugin plugin in Plugins.Loaded)
            {
                foreach (PluginPanelDefinition panel in plugin.Panels)
                {
                    var e = new Entry { Plugin = plugin, Panel = panel, Id = HudId(plugin, panel) };
                    Build(e);
                    s_Entries.Add(e);
                    InspectPanel.Windows.Add(e.Id); // a window, not a tool that takes clicks on the city
                    HudRegistry.Register(new HudTool
                    {
                        Id = e.Id, Group = Group, Order = 95 + order++, Name = panel.Title, Icon = IconKind.Package,
                        IsActive = () => s_Open == e,
                        Toggle = () => SetOpen(s_Open == e ? null : e),
                    });
                    HudRegistry.Register(new HudPanel { Id = e.Id, Root = e.Root });
                }
            }

            if (s_Entries.Count > 0 && HudRegistry.MenuOf(Group) == null)
            {
                HudRegistry.Register(new HudMenu { Group = Group, Name = "Plugins", Icon = IconKind.Package });
            }
        }

        /// <summary>Opens the panel with this <see cref="HudId"/>, or closes every plugin panel with null.</summary>
        public static void Open(string hudId) => SetOpen(s_Entries.FirstOrDefault(e => e.Id == hudId));

        static void SetOpen(Entry e)
        {
            if (s_Open != null) s_Open.Root.SetShown(false);
            s_Open = e;
            if (e == null) return;
            e.Root.SetShown(true);
            e.NextDraw = 0;
            Refresh(e);
        }

        static void Build(Entry e)
        {
            e.Root = Ui.Box("os-panel", "os-plugin-panel", "os-col", "os-hidden");
            var header = Ui.Box("os-row", "os-legend-header");
            header.Add(LucideIcons.Shapes.ContainsKey(e.Panel.Icon ?? string.Empty) ? new Icon(e.Panel.Icon) : new Icon(IconKind.Package));
            // The plugin's own English, translated through the game's and its package's language files.
            e.Title = Ui.Raw(Translations.TP(e.Plugin.PackageId, e.Panel.Title), "os-legend-title", "os-grow");
            header.Add(e.Title);
            header.Add(Ui.IconButton(IconKind.Close, "Hide", () => SetOpen(null), "os-quiet"));
            e.Root.Add(header);

            e.Body = new ScrollView(ScrollViewMode.Vertical);
            e.Body.AddToClassList("os-plugin-panel-body");
            e.Root.Add(e.Body);

            e.Error = Ui.Raw(string.Empty, "os-note", "os-plugin-panel-error");
            e.Error.SetShown(false);
            e.Root.Add(e.Error);

            e.Root.schedule.Execute(() => Refresh(e)).Every(100);
        }

        static void Refresh(Entry e)
        {
            if (s_Open != e) return;
            double now = UnityEngine.Time.realtimeSinceStartupAsDouble;
            if (now < e.NextDraw) return;
            e.NextDraw = now + e.Panel.RefreshSeconds;
            if (!TryClock(out SimClock clock)) return;
            e.Title.text = Translations.TP(e.Plugin.PackageId, e.Panel.Title); // follows a change of language

            List<PanelItem> items;
            try
            {
                items = e.Plugin.DrawPanel(e.Panel, clock);
            }
            catch (ScriptException x)
            {
                Fail(e, x.Message);
                return;
            }

            e.Error.SetShown(false);
            e.Items = items; // the latest on_click functions, even when the lines look the same
            string signature = PluginPanelContent.Signature(items);
            signature = Translations.Language + "|" + signature; // a new language redraws the lines too
            if (signature == e.Signature) return;
            e.Signature = signature;
            e.Body.Clear();
            for (int i = 0; i < items.Count; i++)
            {
                e.Body.Add(Line(e, items[i], i));
            }
        }

        static VisualElement Line(Entry e, PanelItem item, int index)
        {
            switch (item.Kind)
            {
                case PanelItemKind.Heading:
                    return WithIcon(item, Ui.Raw(Text(e, item.Text, item.Args), "os-h3"));
                case PanelItemKind.Text:
                {
                    Label text = Ui.Raw(Text(e, item.Text, item.Args), "os-plugin-panel-text");
                    if (!item.Enabled) text.AddToClassList("os-note");
                    return WithIcon(item, text);
                }
                case PanelItemKind.Value:
                {
                    var row = Ui.Box("os-row", "os-plugin-panel-row");
                    AddIcon(row, item);
                    row.Add(Ui.Raw(Text(e, item.Text, item.Args), "os-grow", "os-shrink"));
                    Label value = Ui.Raw(FormatValue(item), "os-stat-value");
                    if (item.Tone != null) value.AddToClassList("os-plugin-tone-" + item.Tone);
                    row.Add(value);
                    return row;
                }
                case PanelItemKind.Bar:
                {
                    var box = Ui.Box("os-col", "os-plugin-panel-row");
                    var top = Ui.Box("os-row");
                    AddIcon(top, item);
                    top.Add(Ui.Raw(Text(e, item.Text, item.Args), "os-grow", "os-shrink"));
                    top.Add(Ui.Raw(DisplayUnits.Permille((int)System.Math.Round(item.Value * 1000)), "os-dim"));
                    box.Add(top);
                    var bar = Ui.Box("os-plugin-bar");
                    var fill = Ui.Box("os-plugin-bar-fill");
                    if (item.Tone != null) fill.AddToClassList("os-plugin-tone-" + item.Tone);
                    fill.style.width = Length.Percent((float)(item.Value * 100)); // computed from the data
                    bar.Add(fill);
                    box.Add(bar);
                    return box;
                }
                case PanelItemKind.Button:
                {
                    // Pictogram and words as children, so they sit side by side.
                    var b = new Button(() => Click(e, index));
                    b.AddToClassList("os-button");
                    b.AddToClassList("os-plugin-panel-button");
                    b.SetEnabled(item.Enabled);
                    AddIcon(b, item);
                    b.Add(Ui.Raw(Text(e, item.Text, item.Args)));
                    return b;
                }
                case PanelItemKind.Toggle:
                {
                    // Inputs (#587): the plugin keeps the value in its UI state; a button acts on it.
                    var toggle = new Toggle(Text(e, item.Text, item.Args)) { value = e.Plugin.PanelInputValue(e.Panel, item) is bool on && on };
                    toggle.AddToClassList("os-plugin-panel-input");
                    toggle.SetEnabled(item.Enabled);
                    toggle.RegisterValueChangedCallback(ev => Changed(e, item, ev.newValue));
                    return WithIcon(item, toggle);
                }
                case PanelItemKind.Slider:
                {
                    double start = e.Plugin.PanelInputValue(e.Panel, item) is double d ? d : item.Min;
                    var slider = new Slider(Text(e, item.Text, item.Args), (float)item.Min, (float)item.Max) { value = (float)start, showInputField = true };
                    slider.AddToClassList("os-plugin-panel-input");
                    slider.SetEnabled(item.Enabled);
                    slider.RegisterValueChangedCallback(ev => Changed(e, item, (double)ev.newValue));
                    return WithIcon(item, slider);
                }
                case PanelItemKind.Input:
                {
                    var field = new TextField(Text(e, item.Text, item.Args), item.MaxLength, false, false, '*')
                    {
                        value = e.Plugin.PanelInputValue(e.Panel, item) as string ?? string.Empty,
                    };
                    field.AddToClassList("os-plugin-panel-input");
                    field.SetEnabled(item.Enabled);
                    field.RegisterValueChangedCallback(ev => Changed(e, item, ev.newValue));
                    return WithIcon(item, field);
                }
                default:
                    return Ui.Box("os-plugin-separator");
            }
        }

        static void Click(Entry e, int index)
        {
            if (index >= e.Items.Count || e.Items[index].Kind != PanelItemKind.Button || !TryClock(out SimClock clock)) return;
            try
            {
                e.Plugin.ClickPanelItem(e.Items[index], clock, CommandQueue.Enqueue, e.Panel);
            }
            catch (ScriptException x)
            {
                Fail(e, x.Message);
                return;
            }

            e.NextDraw = 0; // show what the click changed as soon as the command has run
        }

        /// <summary>The player changed an input: the plugin keeps the value and its on_change runs (#587).</summary>
        static void Changed(Entry e, PanelItem item, object value)
        {
            if (!TryClock(out SimClock clock)) return;
            try
            {
                e.Plugin.SetPanelInput(e.Panel, item, value, clock);
            }
            catch (ScriptException x)
            {
                Fail(e, x.Message);
                return;
            }

            e.NextDraw = 0; // the panel may show something else for the new value
        }

        static void Fail(Entry e, string message)
        {
            e.Error.text = Translations.T("This plugin's panel failed: {0}", message);
            e.Error.SetShown(true);
            if (!s_Reported.Add(message)) return;
            UnityEngine.Debug.LogError(message);
            ModRuntimeErrors.Record(e.Plugin.PackageId, "plugins", message); // shown next to its package on the Content page
        }

        // The plugin's package's own translations first (#821), then the game's, then the English.
        static string Text(Entry e, string english, object[] args)
        {
            string package = e.Plugin.PackageId;
            if (args.Length == 0) return Translations.TP(package, english);
            var shown = new object[args.Length];
            for (int i = 0; i < args.Length; i++)
            {
                shown[i] = args[i] is double d ? DisplayUnits.Number(d, "#,0.##") : args[i];
            }

            return Translations.TP(package, english, shown);
        }

        static string FormatValue(PanelItem item)
        {
            double v = item.Value;
            switch (item.Format)
            {
                case "integer": return DisplayUnits.Number(System.Math.Round(v));
                case "money": return DisplayUnits.Money(v);
                case "percent": return DisplayUnits.Permille((int)System.Math.Round(v * 1000));
                case "length": return DisplayUnits.Length(v);
                case "area": return DisplayUnits.Area(v);
                case "speed": return DisplayUnits.Speed(v);
                case "temperature": return DisplayUnits.Temperature(v);
                case "text": return item.ValueText ?? string.Empty;
                default: return DisplayUnits.Number(v, "#,0.##");
            }
        }

        static VisualElement WithIcon(PanelItem item, VisualElement line)
        {
            if (item.Icon == null || !LucideIcons.Shapes.ContainsKey(item.Icon)) return line;
            var row = Ui.Box("os-row");
            AddIcon(row, item);
            line.AddToClassList("os-grow");
            line.AddToClassList("os-shrink");
            row.Add(line);
            return row;
        }

        static void AddIcon(VisualElement row, PanelItem item)
        {
            if (item.Icon == null || !LucideIcons.Shapes.ContainsKey(item.Icon)) return;
            var icon = new Icon(item.Icon);
            icon.AddToClassList("os-icon-sm");
            icon.AddToClassList("os-lead-sm");
            row.Add(icon);
        }

        static bool TryClock(out SimClock clock)
        {
            clock = default;
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return false;
            using EntityQuery q = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            if (q.CalculateEntityCount() != 1) return false;
            clock = q.GetSingleton<SimClock>();
            return true;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Entries.Clear();
            s_Reported.Clear();
            s_Open = null;
        }
    }
}
