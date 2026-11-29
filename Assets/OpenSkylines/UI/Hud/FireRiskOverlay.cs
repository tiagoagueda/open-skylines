using System.Collections.Generic;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Simulation.Services;
using OpenSkylines.Simulation.Zoning;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The fire risk map mode (issues #125, #347): how readily fire carries
    /// through each patch of ground (greenery and buildings close together),
    /// from pale yellow to deep purple, or (picked in the legend) the
    /// wildfires: where they burn and the burnt ground growing back. The
    /// legend says today's fire danger. It shows the layers
    /// <see cref="FireRiskSession"/> and <see cref="WildfireSystem"/> keep; it only reads them.
    /// </summary>
    public static class FireRiskOverlay
    {
        static readonly NumberRamp s_Ramp = NumberRamp.Intensity(1f, 0.05f);
        static readonly NumberRamp s_FireRamp = NumberRamp.Intensity(1f, 0.02f);
        static MapLegend s_Legend;
        static bool s_Fires;
        static bool s_Wanted;
        static int s_LegendFor = -1;

        static NumberLayer Layer()
        {
            if (!MapSession.HasMap) return null;
            NumberLayerSet set = MapSession.Current.NumberLayers;
            return s_Fires ? FireRisk.Wildfire(set) : FireRisk.Layer(set);
        }

        static NumberRamp Ramp => s_Fires ? s_FireRamp : s_Ramp;

        static bool Shown =>
            s_Wanted && MapSession.HasMap && TerrainRenderer.Overlay == null
            && TerrainRenderer.NumberOverlay != null && TerrainRenderer.NumberOverlay == Layer();

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "fire-risk", Name = "Fire risk and wildfires", Icon = IconKind.Gas,
                IsShown = () => Shown,
                Show = Show,
            });

            if (s_Legend == null)
            {
                s_Legend = new MapLegend(IconKind.Gas, "Fire risk and wildfires", () => Show(false), lens: "fire-risk");
                s_Legend.Root.schedule.Execute(Refresh).Every(500);
                s_Legend.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "fire-risk.legend", Root = s_Legend.Root });
        }

        static void Show(bool shown)
        {
            if (shown)
            {
                if (!MapSession.HasMap) return;
                s_Wanted = true;
                Rebuild();
                TerrainRenderer.ShowNumbers(Layer(), Ramp);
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

        /// <summary>Brings the risk up to date (outside a tick too: the game may be paused).</summary>
        static void Rebuild()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world != null && world.IsCreated) FireRiskSession.Layer(world.EntityManager);
        }

        static void Refresh()
        {
            // Another map, or the layer replaced: follow it while the mode is wanted.
            if (s_Wanted && MapSession.HasMap && TerrainRenderer.Overlay == null && TerrainRenderer.NumberOverlay != Layer()
                && (TerrainRenderer.NumberOverlay == null || TerrainRenderer.NumberOverlay.Name == FireRisk.LayerName || TerrainRenderer.NumberOverlay.Name == FireRisk.WildfireLayer))
            {
                TerrainRenderer.ShowNumbers(Layer(), Ramp);
            }

            bool shown = Shown;
            if (!shown) s_Wanted = s_Wanted && TerrainRenderer.Overlay == null && TerrainRenderer.NumberOverlay == null;
            s_Legend.Root.SetShown(shown);
            if (!shown) return;

            Rebuild();
            int legendFor = s_Fires ? 1 : 0;
            if (s_LegendFor != legendFor)
            {
                s_LegendFor = legendFor;
                s_Legend.SetEntries(Entries());
            }

            s_Legend.SetNote(Note());
            s_Legend.Refresh();
        }

        static string Note()
        {
            string danger = Translations.T("Fire danger today: {0}.", WildfireSystem.DangerName(FireRisk.ClassOf(DangerNow())));
            if (s_Fires)
            {
                Core.Services.Wildfires fires = WildfireSession.Current;
                string burning = fires.ActiveCount > 0
                    ? Translations.T("Wildfires burning: {0}, over {1}.", fires.ActiveCount, Core.Setup.DisplayUnits.Area(fires.BurningCount * FireRisk.CellMetres * FireRisk.CellMetres))
                    : Translations.T("No wildfire burns now. Burnt ground shows until it grows back.");
                return burning + "\n" + danger;
            }

            NumberLayer layer = Layer();
            string what = layer == null || layer.IsEmpty
                ? Translations.T("Nothing here carries fire yet: woods, fields and close-built blocks do.")
                : Translations.T("How readily fire carries: woods and dry grass, and buildings wall to wall. Roads and water are firebreaks.");
            return what + "\n" + danger;
        }

        static float DangerNow()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            return world != null && world.IsCreated ? FireRiskSession.DangerNow(world.EntityManager) : 0f;
        }

        static IEnumerable<MapLegend.Entry> Entries()
        {
            if (s_Fires)
            {
                yield return Swatch(NumberLegend.ColourOf(s_FireRamp.Rgb(1f)), Translations.T("Burning"));
                yield return Swatch(NumberLegend.ColourOf(s_FireRamp.Rgb(0.5f)), Translations.T("Burnt"));
                yield return Swatch(NumberLegend.ColourOf(s_FireRamp.Rgb(0.1f)), Translations.T("Growing back"));
            }
            else
            {
                foreach (MapLegend.Entry e in NumberLegend.Entries(s_Ramp, v => Translations.T("{0} %", Mathf.RoundToInt(v * 100f)), 5, Translations.T("None")))
                {
                    yield return e;
                }
            }

            string shows = s_Fires ? Translations.T("Wildfires") : Translations.T("Fire risk");
            yield return new MapLegend.Entry
            {
                Colour = new Color(0, 0, 0, 0),
                Name = Translations.T("Showing: {0} (click to switch)", shows),
                IsPicked = () => false,
                Pick = () =>
                {
                    s_Fires = !s_Fires;
                    Rebuild();
                    TerrainRenderer.ShowNumbers(Layer(), Ramp);
                },
            };
        }

        static MapLegend.Entry Swatch(Color colour, string name) => new MapLegend.Entry { Colour = colour, Name = name };

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Legend = null;
            s_Fires = false;
            s_Wanted = false;
            s_LegendFor = -1;
        }
    }
}
