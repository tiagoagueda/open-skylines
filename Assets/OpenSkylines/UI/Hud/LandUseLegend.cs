using System;
using System.Linq;
using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Tools;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The legend of the land-use plan (L): every class with its colour on the
    /// map. In the scenario editor (F9) the rows are brushes: click one, then
    /// paint. In a game the plan changes only through politics, so the rows
    /// are a key and nothing more.
    /// </summary>
    public static class LandUseLegend
    {
        public static VisualElement Build(LandUseTool tool)
        {
            var legend = new MapLegend(IconKind.LandUse, "Land-use plan", () => tool.Show(false));
            bool? editor = null;

            void Refresh()
            {
                legend.Root.SetShown(tool != null && tool.Shown);
                if (tool == null || !tool.Shown) return;

                // The scenario editor can be switched on and off (F9) while the legend is up.
                if (editor != GameSession.IsScenarioEditor)
                {
                    editor = GameSession.IsScenarioEditor;
                    legend.SetEntries(((LandUse[])Enum.GetValues(typeof(LandUse))).Select(use => new MapLegend.Entry
                    {
                        Colour = LandUsePlan.Colour(use),
                        Name = Name(use),
                        IsPicked = editor.Value ? () => tool.Brush == use : (Func<bool>)null,
                        Pick = editor.Value ? () => tool.Pick(tool.Brush == use ? (LandUse?)null : use) : (Action)null,
                    }));
                    legend.SetNote(editor.Value
                        ? Translations.T("Pick a class, then paint on the map; [ and ] change the brush size.")
                        : Translations.T("What may be built where. In a game the plan changes only through politics."));
                }

                legend.Refresh();
            }

            legend.Root.schedule.Execute(Refresh).Every(200);
            Refresh();
            return legend.Root;
        }

        /// <summary>The class's name in the player's language.</summary>
        public static string Name(LandUse use) => use switch
        {
            LandUse.Residential => Translations.T("Residential"),
            LandUse.Commercial => Translations.T("Commercial"),
            LandUse.IndustrialLight => Translations.T("Light industry"),
            LandUse.IndustrialHeavy => Translations.T("Heavy industry"),
            LandUse.Agricultural => Translations.T("Agricultural"),
            LandUse.Natural => Translations.T("Natural"),
            LandUse.Protected => Translations.T("Protected reserve"),
            LandUse.Park => Translations.T("Park"),
            LandUse.Transport => Translations.T("Transport"),
            _ => Translations.T("Unplanned"),
        };
    }
}
