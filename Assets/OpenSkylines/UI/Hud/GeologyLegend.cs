using System;
using System.Linq;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Tools;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The legend of the geology map mode: every unit with its colour, and the
    /// unit under the pointer. In the scenario editor (F9) the rows are
    /// brushes: click one, then paint; below them the strata depth and water
    /// table brushes with the value each paints, the brush size and undo
    /// (Ctrl+Z). In a game it is a key only: the ground is what it is.
    /// </summary>
    public static class GeologyLegend
    {
        public static VisualElement Build(GeologyTool tool)
        {
            var legend = new MapLegend(IconKind.Geology, "Geology", () => tool.Show(false), lens: "geology");
            bool? editor = null;

            var tools = Ui.Box("os-row", "os-mt-s");
            tools.Add(Ui.IconButton(IconKind.Minus, "Smaller brush ([)", () => tool.ResizeBrush(false), "os-quiet"));
            Label size = Ui.Raw(string.Empty, "os-legend-name", "os-grow");
            tools.Add(size);
            tools.Add(Ui.IconButton(IconKind.Plus, "Larger brush (])", () => tool.ResizeBrush(true), "os-quiet"));
            Button undo = Ui.IconButton(IconKind.Restore, "Undo the last change (Ctrl+Z)", () => tool.Undo(), "os-quiet");
            tools.Add(undo);
            legend.AddBelow(tools);

            // Per-cell strata depths and water table (issue #132): pick, step the value, paint.
            var overrides = Ui.Box("os-mt-s");
            Label strataValue = Ui.Raw(string.Empty, "os-legend-name", "os-grow");
            Label waterValue = Ui.Raw(string.Empty, "os-legend-name", "os-grow");
            Button strataPick = OverrideRow(overrides, tool, GeologyEdit.Strata, Ui.Button("Strata depth", () => tool.PickOverride(tool.OverrideBrush == GeologyEdit.Strata ? (GeologyEdit?)null : GeologyEdit.Strata), "os-quiet"), strataValue);
            Button waterPick = OverrideRow(overrides, tool, GeologyEdit.WaterTable, Ui.Button("Water table", () => tool.PickOverride(tool.OverrideBrush == GeologyEdit.WaterTable ? (GeologyEdit?)null : GeologyEdit.WaterTable), "os-quiet"), waterValue);
            legend.AddBelow(overrides);
            Label under = Ui.Raw(string.Empty, "os-note", "os-legend-note");
            legend.AddBelow(under);
            legend.AddBelow(ExtractionPermitsView.LegendSection(tool));   // asking for, seeing and giving up permits (#614)

            void Refresh()
            {
                legend.Root.SetShown(tool != null && tool.Shown);
                if (tool == null || !tool.Shown) return;

                // The scenario editor can be switched on and off (F9) while the legend is up: rows become brushes or plain.
                if (editor != GeologyTool.CanPaint)
                {
                    editor = GeologyTool.CanPaint;
                    bool paint = editor.Value;
                    legend.SetEntries(GeologyUnits.All.Select(unit => new MapLegend.Entry
                    {
                        Colour = GeologyLayer.Colour(unit),
                        Name = Translations.T(GeologyUnits.Label(unit)),
                        IsPicked = paint ? (Func<bool>)(() => tool.Brush == unit) : null,
                        Pick = paint ? (Action)(() => tool.Pick(tool.Brush == unit ? (GeologyUnit?)null : unit)) : null,
                    }));
                    legend.SetNote(paint
                        ? Translations.T("Pick a unit, then paint on the map; [ and ] change the brush size.")
                        : Translations.T("The ground under the map. It can be repainted only in the scenario editor."));
                    tools.SetShown(paint);
                    overrides.SetShown(paint);
                }

                size.text = DisplayUnits.Length(tool.Radius);
                undo.SetEnabled(tool.CanUndo);
                strataPick.SetSelected(tool.OverrideBrush == GeologyEdit.Strata);
                waterPick.SetSelected(tool.OverrideBrush == GeologyEdit.WaterTable);
                strataValue.text = Value(GeologyEdit.Strata, tool.Code(GeologyEdit.Strata));
                waterValue.text = Value(GeologyEdit.WaterTable, tool.Code(GeologyEdit.WaterTable));
                GeologyUnit? hovered = tool.Hovered;
                under.text = hovered != null ? Translations.T("Under the pointer: {0}", Translations.T(GeologyUnits.Label(hovered.Value))) : string.Empty;
                GroundColumn column = tool.HoveredColumn;
                if (column != null && tool.OverrideBrush == GeologyEdit.WaterTable)
                {
                    under.text += "\n" + Translations.T("Water table {0} down", DisplayUnits.Length(column.OriginalSurfaceY - column.WaterTableY));
                }
                else if (column != null && tool.OverrideBrush == GeologyEdit.Strata)
                {
                    under.text += "\n" + Translations.T("Rock from {0} down", DisplayUnits.Length(column.DepthToRock()));
                }

                under.SetShown(hovered != null);
                legend.Refresh();
            }

            legend.Root.schedule.Execute(Refresh).Every(200);
            Refresh();
            return legend.Root;
        }

        /// <summary>One override brush row: the pick button, then smaller, the value it paints, larger.</summary>
        static Button OverrideRow(VisualElement parent, GeologyTool tool, GeologyEdit edit, Button pick, Label value)
        {
            var row = Ui.Box("os-row");
            row.Add(pick);
            row.Add(Ui.IconButton(IconKind.Minus, "Less", () => tool.StepCode(edit, false), "os-quiet"));
            row.Add(value);
            row.Add(Ui.IconButton(IconKind.Plus, "More", () => tool.StepCode(edit, true), "os-quiet"));
            parent.Add(row);
            return pick;
        }

        /// <summary>What an override brush paints, in words.</summary>
        static string Value(GeologyEdit edit, byte code)
        {
            if (code == GeologyOverrides.Natural) return Translations.T("As the unit has it");
            return edit == GeologyEdit.Strata
                ? Translations.T("{0} × as thick", GeologyOverrides.StrataScale(code).ToString("0.##", System.Globalization.CultureInfo.CurrentCulture))
                : Translations.T("{0} down", DisplayUnits.Length(GeologyOverrides.WaterTableDepth(code)));
        }
    }
}
