using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Simulation.Zoning;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The heat island map mode (issue #116): how much warmer than the open
    /// country each part of the city is on a still, clear day, from pale yellow
    /// to deep purple, with a legend that says how much of it today's weather
    /// lets through. It shows the layer <see cref="HeatIslandSession"/> keeps;
    /// it only reads it.
    /// </summary>
    public static class HeatIslandOverlay
    {
        static readonly NumberRamp s_Ramp = NumberRamp.Intensity(8f, 0.25f);
        static MapLegend s_Legend;
        static bool s_Wanted;
        static bool s_HasEntries;

        static NumberLayer Layer() => MapSession.HasMap ? HeatIsland.Layer(MapSession.Current.NumberLayers) : null;

        static bool Shown =>
            s_Wanted && MapSession.HasMap && TerrainRenderer.Overlay == null
            && TerrainRenderer.NumberOverlay != null && TerrainRenderer.NumberOverlay == Layer();

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "heat", Name = "Heat island", Icon = IconKind.Temperature,
                IsShown = () => Shown,
                Show = Show,
            });

            if (s_Legend == null)
            {
                s_Legend = new MapLegend(IconKind.Temperature, "Heat island", () => Show(false), lens: "heat");
                s_Legend.Root.schedule.Execute(Refresh).Every(500);
                s_Legend.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "heat.legend", Root = s_Legend.Root });
        }

        static void Show(bool shown)
        {
            if (shown)
            {
                if (!MapSession.HasMap) return;
                s_Wanted = true;
                Rebuild();
                TerrainRenderer.ShowNumbers(Layer(), s_Ramp);
            }
            else if (Shown)
            {
                s_Wanted = false;
                TerrainRenderer.HideNumbers(Layer());
            }
            else
            {
                s_Wanted = false;
            }

            Refresh();
        }

        /// <summary>Brings the layer up to date (outside a tick too: the game may be paused).</summary>
        static void Rebuild()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world != null && world.IsCreated) HeatIslandSession.Layer(world.EntityManager);
        }

        static void Refresh()
        {
            // Another map, or the layer replaced: follow it while the mode is wanted.
            if (s_Wanted && MapSession.HasMap && TerrainRenderer.Overlay == null && TerrainRenderer.NumberOverlay != Layer()
                && (TerrainRenderer.NumberOverlay == null || TerrainRenderer.NumberOverlay.Name == HeatIsland.LayerName))
            {
                TerrainRenderer.ShowNumbers(Layer(), s_Ramp);
            }

            bool shown = Shown;
            if (!shown) s_Wanted = s_Wanted && TerrainRenderer.Overlay == null && TerrainRenderer.NumberOverlay == null;
            s_Legend.Root.SetShown(shown);
            if (!shown) return;

            Rebuild();
            if (!s_HasEntries)
            {
                s_HasEntries = true;
                s_Legend.SetEntries(NumberLegend.Entries(s_Ramp, v => DisplayUnits.TemperatureRise(v), 5, Translations.T("As the country")));
            }

            s_Legend.SetNote(Note(Layer()));
            s_Legend.Refresh();
        }

        static string Note(NumberLayer layer)
        {
            if (layer == null || layer.IsEmpty) return Translations.T("No town to warm yet: buildings, roads and paving make the heat island.");
            layer.Range(out _, out float hottest);
            string reference = Translations.T("Warmer than the open country on a still, clear day. Hottest: {0}.", DisplayUnits.TemperatureRise(hottest));
            if (!WeatherReport.HasWeather) return reference;
            int percent = Mathf.RoundToInt(HeatIsland.WeatherFactor(WeatherReport.Current) * 100f);
            return reference + "\n" + Translations.T("Today's wind and cloud let {0} % of it through.", percent);
        }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Legend = null;
            s_Wanted = false;
            s_HasEntries = false;
        }
    }
}
