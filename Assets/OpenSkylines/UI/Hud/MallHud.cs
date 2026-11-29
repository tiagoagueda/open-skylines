using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Underground;
using OpenSkylines.Presentation.Tools;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Underground shopping malls (issue #572): a toolbar tool and its panel.
    /// The panel picks the type, the shopping levels and how the dig is kept
    /// dry below the water table (<see cref="GroundMitigation"/>), and says
    /// what it costs where the pointer is, or why it cannot go there; a click
    /// on the map builds it (<see cref="MallTool"/>).
    /// </summary>
    public static class MallHud
    {
        static MallTool s_Tool;
        static bool s_Open;
        static VisualElement s_Panel, s_Types, s_Levels, s_Mitigations;
        static Label s_Status, s_Message;
        static string s_Built = "";

        public static void Register(MallTool tool)
        {
            if (tool == null) return;
            s_Tool = tool;
            HudRegistry.Register(new HudTool
            {
                Id = "zoning.build.mall", Group = "Zoning", Order = 60, Name = "Underground mall", Icon = IconKind.Building,
                IsActive = () => s_Open,
                Toggle = () =>
                {
                    s_Open = !s_Open;
                    s_Tool.Arm(s_Open ? s_Tool.TypeId ?? UndergroundMalls.Types[0].Id : null);
                },
                Hint = () => s_Tool.Armed
                    ? Translations.T("Click under a street or square to build it. R turns it. Right click to stop.")
                    : Translations.T("Pick a mall in the panel, then click the map."),
            });

            if (s_Panel == null) BuildPanel();
            HudRegistry.Register(new HudPanel { Id = "malls", Root = s_Panel });
        }

        static void BuildPanel()
        {
            s_Panel = Ui.Box("os-panel", "os-malls", "os-col", "os-hidden");
            var header = Ui.Box("os-row", "os-legend-header");
            header.Add(new Icon(IconKind.Building));
            header.Add(Ui.Text("Underground mall", "os-legend-title", "os-grow"));
            header.Add(Ui.IconButton(IconKind.Close, "Hide", () => { s_Open = false; s_Tool?.Arm(null); }, "os-quiet"));
            s_Panel.Add(header);

            s_Types = Ui.Box("os-col");
            s_Panel.Add(s_Types);
            s_Panel.Add(Ui.Text("SHOPPING LEVELS", "os-h3"));
            s_Levels = Ui.Box("os-row");
            s_Panel.Add(s_Levels);
            s_Panel.Add(Ui.Text("BELOW THE WATER TABLE", "os-h3"));
            s_Mitigations = Ui.Box("os-col");
            s_Panel.Add(s_Mitigations);
            s_Status = Ui.Raw(string.Empty, "os-dim");
            s_Panel.Add(s_Status);
            s_Message = Ui.Raw(string.Empty, "os-note");
            s_Message.SetShown(false);
            s_Panel.Add(s_Message);
            s_Panel.schedule.Execute(Refresh).Every(250);
        }

        static void Refresh()
        {
            s_Panel.SetShown(s_Open);
            if (!s_Open || s_Tool == null) return;

            MallType type = UndergroundMalls.Type(s_Tool.TypeId);
            string built = (s_Tool.TypeId ?? string.Empty) + "|" + s_Tool.Levels + "|" + (int)s_Tool.Mitigation;
            if (built != s_Built)
            {
                s_Built = built;
                Rebuild(type);
            }

            if (!s_Tool.HasHover || type == null)
            {
                s_Status.text = Translations.T("Point at a street or square.");
            }
            else if (s_Tool.Preview != null)
            {
                s_Status.text = Translations.T(s_Tool.Preview);
            }
            else
            {
                string wet = s_Tool.PreviewWetMm > 0
                    ? Translations.T("Its floor is {0} below the water table.", Core.Setup.DisplayUnits.StripWidth(System.Math.Round(s_Tool.PreviewWetMm / 100.0) / 10.0))
                    : Translations.T("Its floor is above the water table.");
                s_Status.text = Translations.T("{0} shops for {1}. {2}", type.Units(s_Tool.Levels), MunicipalBudget.Money(s_Tool.PreviewCents), wet);
            }

            Commands.PlaceUndergroundMallCommand last = s_Tool.Last;
            bool refused = last != null && last.Reason != null;
            s_Message.SetShown(refused);
            if (refused) s_Message.text = Translations.T(last.Reason);
        }

        static void Rebuild(MallType type)
        {
            s_Types.Clear();
            foreach (MallType t in UndergroundMalls.Types)
            {
                string id = t.Id;
                var b = new Button(() => s_Tool.Arm(id)) { text = Translations.T(t.Name) };
                b.AddToClassList("os-button");
                b.SetSelected(type != null && id == type.Id);
                s_Types.Add(b);
            }

            s_Levels.Clear();
            if (type != null)
            {
                int levels = type.ClampLevels(s_Tool.Levels);
                for (int n = type.MinLevels; n <= type.MaxLevels; n++)
                {
                    int chosen = n;
                    var b = new Button(() => s_Tool.Levels = chosen) { text = n.ToString(Translations.Culture) };
                    b.AddToClassList("os-button");
                    b.SetSelected(n == levels);
                    s_Levels.Add(b);
                }
            }

            s_Mitigations.Clear();
            for (GroundMitigation m = GroundMitigation.Auto; m <= GroundMitigations.Last; m++)
            {
                GroundMitigation chosen = m;
                var b = new Button(() => s_Tool.Mitigation = chosen) { text = Translations.T(GroundMitigations.Name(m)) };
                b.AddToClassList("os-button");
                b.SetSelected(m == s_Tool.Mitigation);
                s_Mitigations.Add(b);
            }
        }
    }
}
