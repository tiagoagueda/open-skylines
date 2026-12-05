using System.Collections.Generic;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Roads;
using OpenSquare.Presentation.Tools;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// Clearing an area on the toolbar (issue #689): the tool, and its panel
    /// with what to take (roads, buildings, props, trees, utilities, underground), how
    /// many of each the rectangle holds, and the button that confirms.
    /// </summary>
    public static class AreaBulldozeHud
    {
        const string PanelId = "area-bulldoze";

        static PanelFrame s_Frame;

        public static void Register(AreaBulldozeTool tool)
        {
            // Registered again (a new HUD or language): the old panel leaves the screen.
            s_Frame?.Close();
            s_Frame?.Root.RemoveFromHierarchy();
            s_Frame?.Dispose();
            s_Frame = null;
            if (tool == null) return;

            HudRegistry.Register(new HudTool
            {
                // Not "road.": each thing removed is checked against the office that may remove it.
                Id = "bulldoze.area", Group = "Roads", Order = 0, Name = "Clear an area", Icon = IconKind.Bulldoze, LucideIcon = "square-dashed",
                IsActive = () => tool != null && tool.Active,
                Toggle = () => tool.SetActive(!tool.Active),
                Hint = () => tool.Hint(),
            });

            var frame = new PanelFrame(PanelId, HudSlot.Selected, IconKind.Bulldoze, "Clear an area", pinnable: false, scroll: false);
            s_Frame = frame;

            var kinds = new List<(DemolitionFilter kind, Button button)>();
            var row = Ui.Box("os-row", "os-wrap-items");
            void Kind(DemolitionFilter kind)
            {
                var button = new Button(() => tool.Toggle(kind));
                kinds.Add((kind, button));
                row.Add(button);
            }

            Kind(DemolitionFilter.Roads);
            Kind(DemolitionFilter.Buildings);
            Kind(DemolitionFilter.Props);
            Kind(DemolitionFilter.Trees);
            Kind(DemolitionFilter.Utilities);
            Kind(DemolitionFilter.Underground);
            frame.Body.Add(row);

            Label summary = Ui.Raw(string.Empty, "os-note", "os-wrap");
            frame.Body.Add(summary);
            var buttons = Ui.Box("os-row");
            Button remove = Ui.Button("Remove", tool.Confirm, "os-primary");
            buttons.Add(remove);
            buttons.Add(Ui.Button("Cancel", tool.Clear));
            frame.Body.Add(buttons);

            void Show()
            {
                foreach ((DemolitionFilter kind, Button button) in kinds)
                {
                    button.text = tool.Found == null ? Name(kind) : Translations.T("{0} ({1})", Name(kind), tool.Found.Count(kind));
                    button.SetSelected(tool.Takes(kind));
                }

                summary.text = Summary(tool);
                buttons.SetShown(tool.Waiting);
                remove.SetEnabled(tool.Chosen.Count > 0);
            }

            bool shown = false;
            void Follow()
            {
                if (tool == null || s_Frame != frame) return;
                if (tool.Active == shown) return;
                shown = tool.Active;
                if (shown)
                {
                    Show();
                    frame.Open();
                }
                else
                {
                    frame.Close();
                }
            }

            // Closed by its button, or by another panel taking the slot: the tool goes with it.
            frame.Closed += () =>
            {
                shown = false;
                if (tool != null) tool.SetActive(false);
            };
            tool.Changed += () =>
            {
                if (s_Frame == frame) Show();
            };
            frame.Root.schedule.Execute(Follow).Every(150);
            HudRegistry.Register(new HudPanel { Id = PanelId, Root = frame.Root });
        }

        static string Name(DemolitionFilter kind) => kind switch
        {
            DemolitionFilter.Roads => Translations.T("Roads"),
            DemolitionFilter.Buildings => Translations.T("Buildings"),
            DemolitionFilter.Props => Translations.T("Props"),
            DemolitionFilter.Trees => Translations.T("Trees"),
            DemolitionFilter.Utilities => Translations.T("Utilities"),
            _ => Translations.T("Underground"),
        };

        static string Summary(AreaBulldozeTool tool)
        {
            if (!tool.Waiting) return Translations.T("Choose what to take, then drag a rectangle on the map.");
            var lines = new List<string>
            {
                tool.Chosen.Count > 0
                    ? Translations.T("To remove: {0}. There is no undo.", tool.Chosen.Count)
                    : Translations.T("Nothing of what is chosen is inside."),
            };
            if (tool.LeftOut > 0) lines.Add(Translations.T("{0} more are over the limit of one go: drag again for them.", tool.LeftOut));
            if (tool.NotAllowed > 0) lines.Add(Translations.T("{0} are not your office's to remove.", tool.NotAllowed));
            if (tool.Found.Hidden > 0) lines.Add(Translations.T("{0} lie right on something else and stay this time.", tool.Found.Hidden));
            return string.Join("\n", lines);
        }
    }
}
