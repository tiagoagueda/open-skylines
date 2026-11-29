using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Simulation.Utilities;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The water pollution map mode (issue #114): sewage in the rivers, lakes
    /// and sea, from the <see cref="SurfaceWaterPollution"/> layer, tinting the
    /// water from pale (traces) through ochre (unfit for bathing) and brown
    /// (intakes need heavy treatment) to near black (intakes shut), with a
    /// legend. It only reads the layer, which the utility system steps.
    /// </summary>
    public static class WaterPollutionOverlay
    {
        /// <summary>Stops at the thresholds that matter; values between blend, traces below the first are not drawn.</summary>
        static readonly NumberRamp s_Ramp = NumberRamp.Of(
            5f,
            (5f, 0xD8EBB0),
            (SurfaceWaterPollution.BathingLimitPpm, 0xD9B44A),
            (SurfaceWaterPollution.HeavyTreatmentPpm, 0x9A5B1E),
            (SurfaceWaterPollution.IntakeClosePpm, 0x3E2410));

        static MapLegend s_Legend;
        static NumberLayer s_Shown;

        static bool Shown => s_Shown != null && TerrainRenderer.NumberOverlay == s_Shown && TerrainRenderer.Overlay == null;

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "water-pollution", Name = "Water pollution", Icon = IconKind.Sewage,
                IsShown = () => Shown,
                Show = Show,
            });

            if (s_Legend == null)
            {
                s_Legend = new MapLegend(IconKind.Sewage, "Water pollution", () => Show(false), lens: "water-pollution");
                s_Legend.SetEntries(Entries());
                s_Legend.Root.schedule.Execute(Refresh).Every(500);
                s_Legend.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "water-pollution.legend", Root = s_Legend.Root });
        }

        static void Show(bool shown)
        {
            if (shown)
            {
                SurfaceWaterPollution model = WaterPollutionSession.Current;
                if (model == null) return;
                s_Shown = model.Layer;
                TerrainRenderer.ShowNumbers(s_Shown, s_Ramp);
            }
            else if (Shown)
            {
                TerrainRenderer.HideNumbers(s_Shown);
                s_Shown = null;
            }

            Refresh();
        }

        /// <summary>Follows a load (another layer object) while shown, and keeps the note current.</summary>
        static void Refresh()
        {
            bool shown = Shown && MapSession.HasMap;
            s_Legend.Root.SetShown(shown);
            if (!shown) return;

            NumberLayer layer = WaterPollutionSession.Current?.Layer;
            if (layer != null && layer != s_Shown)
            {
                s_Shown = layer;
                TerrainRenderer.ShowNumbers(layer, s_Ramp);
            }

            long spilled = UtilityStatus.SewageOverflow;
            s_Legend.SetNote(spilled > 0
                ? Translations.T("Untreated sewage going into the water now: {0}.", Core.Setup.DisplayUnits.SmallFlow((spilled + 500) / 1000, "#,0"))
                : Translations.T("No untreated sewage going into the water now."));
            s_Legend.Refresh();
        }

        static Color Swatch(float ppm) => NumberLegend.ColourOf(s_Ramp.Rgb(ppm));

        static IEnumerable<MapLegend.Entry> Entries()
        {
            yield return new MapLegend.Entry { Colour = Swatch(SurfaceWaterPollution.IntakeClosePpm), Name = Translations.T("Intakes shut (2 % sewage)") };
            yield return new MapLegend.Entry { Colour = Swatch(SurfaceWaterPollution.HeavyTreatmentPpm), Name = Translations.T("Intakes give less, treating costs twice as much") };
            yield return new MapLegend.Entry { Colour = Swatch(SurfaceWaterPollution.BathingLimitPpm), Name = Translations.T("Unfit for bathing; spoils the shore") };
            yield return new MapLegend.Entry { Colour = Swatch(5f), Name = Translations.T("Traces of sewage") };
            yield return new MapLegend.Entry { Colour = new Color(0, 0, 0, 0), Name = Translations.T("Clean water, or land") };
        }

#if UNITY_5_3_OR_NEWER
        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Legend = null;
            s_Shown = null;
        }
#endif
    }
}
