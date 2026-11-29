using OpenSkylines.Core.Air;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Simulation.Air;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The air pollution map mode (issue #112): the saved number layer
    /// <see cref="AirPollution.LayerName"/> tinting the ground, pale yellow to
    /// deep purple with the fine particles the city puts in the air, with a
    /// legend in µg/m³ and a note of the wind and of where last hour's
    /// emissions came from. Only reads the simulation.
    /// </summary>
    public static class AirPollutionOverlay
    {
        /// <summary>Hidden at or below 2 µg/m³; the deepest colour from the European index's "extremely poor" (75).</summary>
        static readonly NumberRamp s_Ramp = NumberRamp.Intensity(high: 75f, low: 2f);

        static MapLegend s_Legend;

        static bool Shown => TerrainRenderer.NumberOverlay != null && TerrainRenderer.NumberOverlay.Name == AirPollution.LayerName;

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "pollution", Name = "Air pollution", Icon = IconKind.Pollution,
                IsShown = () => Shown,
                Show = Show,
            });

            if (s_Legend == null)
            {
                s_Legend = new MapLegend(IconKind.Pollution, "Air pollution", () => Show(false), lens: "pollution");
                s_Legend.Root.schedule.Execute(Refresh).Every(500);
                s_Legend.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "pollution.legend", Root = s_Legend.Root });
        }

        static void Show(bool shown)
        {
            if (shown)
            {
                NumberLayer layer = AirPollutionSession.Layer;
                if (layer == null) return;
                TerrainRenderer.ShowNumbers(layer, s_Ramp);
                // Worded on each showing, so a change of language is followed.
                s_Legend.SetEntries(NumberLegend.Entries(s_Ramp, v => Translations.T("{0} µg/m³", Mathf.RoundToInt(v)), rows: 5, hiddenName: Translations.T("Clean air")));
            }
            else if (Shown)
            {
                TerrainRenderer.HideNumbers();
            }

            Refresh();
        }

        static void Refresh()
        {
            bool shown = Shown && MapSession.HasMap;
            s_Legend.Root.SetShown(shown);
            if (!shown) return;

            // A new map (or a layer remade with new settings) is shown in place of the old one.
            NumberLayer layer = AirPollutionSession.Layer;
            if (layer != null && TerrainRenderer.NumberOverlay != layer) TerrainRenderer.ShowNumbers(layer, s_Ramp);

            s_Legend.SetNote(Note());
            s_Legend.Refresh();
        }

        static string Note()
        {
            if (AirPollutionSession.LastHour == long.MinValue) return Translations.T("The air is measured once the game's first hour has passed.");

            AirWeather w = AirPollutionSession.LastWeather;
            string wind = w.WindSpeed < 0.5f
                ? Translations.T("Calm air: pollution stays where it is made.")
                : Translations.T("Wind {0} from the {1}.", DisplayUnits.Speed(w.WindSpeed * 3.6), Direction(w.WindFrom));

            float[] g = AirPollutionSession.LastGrams;
            float total = 0f;
            foreach (float grams in g) total += grams;
            if (!(total > 0f)) return wind + "\n" + Translations.T("Nothing was emitted last hour.");

            int Share(AirSourceKind k) => (int)k < g.Length ? Mathf.RoundToInt(100f * g[(int)k] / total) : 0;
            string shares = Translations.T("Last hour: traffic {0} %, industry {1} %, power {2} %, heating {3} %.",
                Share(AirSourceKind.Traffic), Share(AirSourceKind.Industry), Share(AirSourceKind.Power), Share(AirSourceKind.Heating));

            // Wildfire smoke (issue #580), only while something burns.
            if (Share(AirSourceKind.Fire) > 0) shares += " " + Translations.T("Wildfire smoke {0} %.", Share(AirSourceKind.Fire));
            return wind + "\n" + shares;
        }

        /// <summary>The direction the wind comes from, to the nearest of eight points.</summary>
        static string Direction(float degrees)
        {
            switch (AirPollution.CompassPoint(degrees) / 2 % 8)
            {
                case 0: return Translations.T("north");
                case 1: return Translations.T("north-east");
                case 2: return Translations.T("east");
                case 3: return Translations.T("south-east");
                case 4: return Translations.T("south");
                case 5: return Translations.T("south-west");
                case 6: return Translations.T("west");
                default: return Translations.T("north-west");
            }
        }

#if UNITY_5_3_OR_NEWER
        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_Legend = null;
#endif
    }
}
