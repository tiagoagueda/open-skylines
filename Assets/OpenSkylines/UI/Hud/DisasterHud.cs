using OpenSkylines.Commands;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Presentation.Tools;
using OpenSkylines.Simulation.Disasters;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// God mode's disaster trigger (issue #343): a toolbar tool, shown only
    /// with the <c>GodModeDisasters</c> cheat, and its panel: every disaster
    /// kind (realistic or not), a severity, set off where the player clicks
    /// (<see cref="DisasterTool"/>) or where the kind would happen, and the
    /// disasters going on, each with a button to end it.
    /// </summary>
    public static class DisasterHud
    {
        static DisasterTool s_Tool;
        static bool s_Open;
        static VisualElement s_Panel, s_Kinds, s_Active;
        static Label s_SeverityLabel, s_Message;
        static Slider s_Severity;
        static string s_BuiltArmed = "";
        static int s_BuiltActive = -1;

        public static void Register(DisasterTool tool)
        {
            if (tool == null || !(GameSetup.Current?.Has(Cheats.GodModeDisasters) ?? false)) return;
            s_Tool = tool;
            HudRegistry.Register(new HudTool
            {
                Id = "god.disasters", Group = "City", Order = 90, Name = "Disasters (god mode)", Icon = IconKind.Critical,
                IsActive = () => s_Open,
                Toggle = () =>
                {
                    s_Open = !s_Open;
                    if (!s_Open) s_Tool.Arm(null);
                },
                Hint = () => s_Tool.Armed
                    ? Translations.T("Click the map to set off {0} there. Right click to stop.", KindName(s_Tool.KindId))
                    : Translations.T("Pick a disaster in the panel, then click the map."),
            });

            if (s_Panel == null) BuildPanel();
            HudRegistry.Register(new HudPanel { Id = "disasters", Root = s_Panel });
        }

        static string KindName(string id)
        {
            DisasterKind k = DisasterRegistry.Default.Get(id);
            return k == null ? id : Translations.T(k.Name);
        }

        static void BuildPanel()
        {
            s_Panel = Ui.Box("os-panel", "os-disasters", "os-col", "os-hidden");
            var header = Ui.Box("os-row", "os-legend-header");
            header.Add(new Icon(IconKind.Critical));
            header.Add(Ui.Text("Disasters", "os-legend-title", "os-grow"));
            header.Add(Ui.IconButton(IconKind.Close, "Hide", () => { s_Open = false; s_Tool?.Arm(null); }, "os-quiet"));
            s_Panel.Add(header);

            s_Kinds = Ui.Box("os-col");
            s_Panel.Add(s_Kinds);

            s_Severity = new Slider(0f, 1f) { value = s_Tool != null ? s_Tool.Severity : 0.5f };
            s_Severity.AddToClassList("os-grow");
            s_SeverityLabel = Ui.Raw(string.Empty, "os-dim");
            s_SeverityLabel.AddToClassList("os-slider-value");
            s_Severity.RegisterValueChangedCallback(e =>
            {
                if (s_Tool != null) s_Tool.Severity = (float)System.Math.Round(e.newValue, 2);
                ShowSeverity();
            });
            s_Panel.Add(Ui.Field("Severity", Ui.Box("os-row").With(s_Severity, s_SeverityLabel)));
            ShowSeverity();

            s_Panel.Add(Ui.Button("Where it would happen", () => s_Tool?.TriggerWhereItWould()));
            s_Message = Ui.Raw(string.Empty, "os-note");
            s_Message.SetShown(false);
            s_Panel.Add(s_Message);

            s_Panel.Add(Ui.Text("GOING ON", "os-h3"));
            s_Active = Ui.Box("os-col");
            s_Panel.Add(s_Active);
            s_Panel.schedule.Execute(Refresh).Every(250);
        }

        static void ShowSeverity() => s_SeverityLabel.text = DisplayUnits.Number(s_Tool != null ? s_Tool.Severity : 0.5, "0.00");

        static void Refresh()
        {
            s_Panel.SetShown(s_Open);
            if (!s_Open || s_Tool == null) return;

            string armed = s_Tool.KindId ?? string.Empty;
            if (s_Kinds.childCount == 0 || armed != s_BuiltArmed)
            {
                s_BuiltArmed = armed;
                s_Kinds.Clear();
                foreach (DisasterKind k in DisasterRegistry.Default.All)
                {
                    string id = k.Id;
                    var b = new Button(() => s_Tool.Arm(s_Tool.KindId == id ? null : id))
                    {
                        text = k.GodModeOnly ? Translations.T("{0} (god mode only)", Translations.T(k.Name)) : Translations.T(k.Name),
                    };
                    b.AddToClassList("os-button");
                    b.SetSelected(id == armed);
                    s_Kinds.Add(b);
                }
            }

            TriggerDisasterCommand last = s_Tool.Last;
            bool refused = last != null && last.Done && last.Reason != null;
            s_Message.SetShown(refused);
            if (refused) s_Message.text = Translations.T(last.Reason);

            DisasterScheduler s = DisasterSession.Scheduler;
            int active = s == null ? 0 : s.Active.Count * 31 + (s.Active.Count > 0 ? s.Active[s.Active.Count - 1].Id + (int)s.Active[s.Active.Count - 1].Phase : 0);
            if (active == s_BuiltActive) return;
            s_BuiltActive = active;
            s_Active.Clear();
            if (s == null || s.Active.Count == 0)
            {
                s_Active.Add(Ui.Text("No disaster is going on.", "os-dim"));
                return;
            }

            foreach (Disaster d in s.Active)
            {
                int id = d.Id;
                var row = Ui.Box("os-row");
                string phase = d.Phase == DisasterPhase.Warning ? Translations.T("coming")
                    : d.Phase == DisasterPhase.Impact ? Translations.T("striking")
                    : Translations.T("in its aftermath");
                row.Add(Ui.Raw(Translations.T("{0}, severity {1}: {2}", d.Name, DisplayUnits.Number(d.Severity, "0.00"), phase), "os-grow"));
                row.Add(Ui.IconButton(IconKind.Close, "End it now", () => CommandQueue.Enqueue(new EndDisasterCommand(id)), "os-quiet"));
                s_Active.Add(row);
            }
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Tool = null;
            s_Open = false;
            s_Panel = s_Kinds = s_Active = null;
            s_SeverityLabel = s_Message = null;
            s_Severity = null;
            s_BuiltArmed = "";
            s_BuiltActive = -1;
        }
    }
}
