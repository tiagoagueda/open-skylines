using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Terrain;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The land value map mode (issue #109): the derived <c>land-value</c>
    /// number layer (<see cref="LandValue"/>, € per m² of land) tinting the
    /// ground from pale to deep green, with a legend whose note gives the
    /// value where the camera looks. It only reads the layer: the simulation
    /// keeps it up to date (<c>LandValueSession</c>), so opening the map mode
    /// never changes what the city computes.
    /// </summary>
    public static class LandValueOverlay
    {
        static bool s_On;
        static MapLegend s_Legend;
        static NumberRamp s_Ramp;

        static NumberLayer Layer => MapSession.HasMap ? MapSession.Current.NumberLayers.Get(LandValue.LayerName) : null;

        /// <summary>Whether the map mode is up: switched on, and no other overlay has taken the ground since.</summary>
        static bool Shown =>
            s_On && TerrainRenderer.Overlay == null &&
            (TerrainRenderer.NumberOverlay == null || TerrainRenderer.NumberOverlay.Name == LandValue.LayerName);

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "landvalue", Name = "Land value", Icon = IconKind.LandValue,
                IsShown = () => Shown,
                Show = Show,
            });

            // Ordinary plots in the middle of the ramp, the best at twice that.
            s_Ramp ??= NumberRamp.Goodness(high: 2f * LandValue.ReferenceEurosPerM2, low: 0f);
            if (s_Legend == null)
            {
                s_Legend = new MapLegend(IconKind.LandValue, "Land value", () => Show(false));
                s_Legend.SetEntries(NumberLegend.Entries(s_Ramp, Label, rows: 5, hiddenName: Translations.T("No road near: not building land")));
                s_Legend.Root.schedule.Execute(Refresh).Every(250);
                s_Legend.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "landvalue.legend", Root = s_Legend.Root });
        }

        static void Show(bool shown)
        {
            if (shown)
            {
                if (!MapSession.HasMap) return;
                s_On = true;
                TerrainRenderer.Overlay = null;
                TerrainRenderer.HideNumbers();
                Draw();
            }
            else
            {
                bool wasShown = Shown;
                s_On = false;
                if (wasShown) TerrainRenderer.HideNumbers();
            }

            Refresh();
        }

        /// <summary>Tints the ground with the layer, once the simulation has made it.</summary>
        static void Draw()
        {
            NumberLayer layer = Layer;
            if (layer != null && TerrainRenderer.NumberOverlay != layer) TerrainRenderer.ShowNumbers(layer, s_Ramp);
        }

        /// <summary>Keeps the tint on the current layer (a load or a new map replaces it) and the note on where the camera looks.</summary>
        static void Refresh()
        {
            if (s_On && !Shown) s_On = false; // another map mode took the ground
            bool shown = Shown && MapSession.HasMap;
            s_Legend.Root.SetShown(shown);
            if (!shown) return;

            Draw();
            s_Legend.SetNote(Note());
            s_Legend.Refresh();
        }

        static string Label(float euros) => Translations.T("{0} per m²", DisplayUnits.Money(euros));

        static string Note()
        {
            NumberLayer layer = Layer;
            if (layer == null || layer.IsEmpty) return Translations.T("No building land yet. Land along roads gets a value from what is near it: services, parks, water and views raise it, noise and dirty air lower it.");
            float2 at = ViewCentre();
            float here = layer.Sample(at.x, at.y);
            if (!(here > 0f)) return Translations.T("Where the camera looks: no road near, so no building land.");
            return Translations.T("Where the camera looks: {0} per m², {1} of an ordinary plot. Rents and what developers pay follow it.",
                DisplayUnits.Money(here), DisplayUnits.Permille((int)math.round(here / LandValue.ReferenceEurosPerM2 * 1000f)));
        }

        /// <summary>Where the camera looks on the ground.</summary>
        static float2 ViewCentre()
        {
            Camera camera = Camera.main;
            if (camera == null) return float2.zero;
            if (MapSession.HasMap && MapSession.Current.Raycast(camera.transform.position, camera.transform.forward, camera.farClipPlane, out float3 hit)) return hit.xz;
            return new float2(camera.transform.position.x, camera.transform.position.z);
        }

#if UNITY_5_3_OR_NEWER
        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_On = false;
            s_Legend = null;
            s_Ramp = null;
        }
#endif
    }
}
