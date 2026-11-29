using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Simulation.Zoning;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The soil fertility map mode (issue #120): the derived
    /// <c>soil-fertility</c> number layer (<see cref="SoilFertility"/>) from
    /// pale sand (poor) to deep green (prime farmland), with a legend whose
    /// note gives the soil where the camera looks: its class, what it is by
    /// nature and what farming has worn out. It only reads the layer, which
    /// <see cref="SoilFertilitySession"/> keeps.
    /// </summary>
    public static class SoilFertilityOverlay
    {
        static MapLegend s_Legend;
        static NumberRamp s_Ramp;
        static bool s_Wanted;

        static NumberLayer Layer() => SoilFertilitySession.Layer();

        static bool Shown =>
            s_Wanted && MapSession.HasMap && TerrainRenderer.Overlay == null
            && TerrainRenderer.NumberOverlay != null && TerrainRenderer.NumberOverlay.Name == SoilFertility.LayerName;

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "soil", Name = "Soil fertility", Icon = IconKind.Farm,
                IsShown = () => Shown,
                Show = Show,
            });

            s_Ramp ??= SoilFertility.Ramp();
            if (s_Legend == null)
            {
                s_Legend = new MapLegend(IconKind.Farm, "Soil fertility", () => Show(false), lens: "soil");
                s_Legend.SetEntries(NumberLegend.Entries(s_Ramp, Label, rows: 5,
                    hiddenName: Translations.T(SoilFertility.Label(FertilityClass.Unfit))));
                s_Legend.Root.schedule.Execute(Refresh).Every(500);
                s_Legend.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "soil.legend", Root = s_Legend.Root });
        }

        static void Show(bool shown)
        {
            if (shown)
            {
                if (!MapSession.HasMap) return;
                s_Wanted = true;
                TerrainRenderer.Overlay = null;
                TerrainRenderer.ShowNumbers(Layer(), s_Ramp);
            }
            else
            {
                bool wasShown = Shown;
                s_Wanted = false;
                if (wasShown) TerrainRenderer.HideNumbers();
            }

            Refresh();
        }

        static void Refresh()
        {
            // Another map, or a load replaced the layer: follow it while the mode is wanted.
            // Only then is the layer brought up to date (the game may be paused).
            NumberLayer layer = s_Wanted ? Layer() : null;
            if (s_Wanted && layer != null && TerrainRenderer.Overlay == null && TerrainRenderer.NumberOverlay != layer
                && (TerrainRenderer.NumberOverlay == null || TerrainRenderer.NumberOverlay.Name == SoilFertility.LayerName))
            {
                TerrainRenderer.ShowNumbers(layer, s_Ramp);
            }

            if (s_Wanted && !Shown) s_Wanted = false; // another map mode took the ground
            bool shown = Shown;
            s_Legend.Root.SetShown(shown);
            if (!shown) return;

            s_Legend.SetNote(Note(layer));
            s_Legend.Refresh();
        }

        static string Label(float value) =>
            Translations.T("{0} out of 100: {1}", DisplayUnits.Number(value * 100f, "0"), Translations.T(SoilFertility.Label(SoilFertility.ClassOf(value))));

        static string Note(NumberLayer layer)
        {
            if (layer == null) return "";
            float2 at = ViewCentre();
            float here = layer.Sample(at.x, at.y);
            TerrainMap map = MapSession.Current;
            float natural = SoilFertility.Natural(map.NumberLayers).Sample(at.x, at.y);
            NumberLayer depletion = SoilFertility.ExistingDepletion(map.NumberLayers);
            float worn = depletion == null ? 0f : depletion.Sample(at.x, at.y);
            string note = Translations.T("Where the camera looks: {0} ({1} out of 100; {2} by nature).",
                Translations.T(SoilFertility.Label(SoilFertility.ClassOf(here))), DisplayUnits.Number(here * 100f, "0"),
                DisplayUnits.Number(natural * 100f, "0"));
            if (worn >= 0.01f) note += "\n" + Translations.T("Farming has worn out {0} points; left fallow, the soil wins back half in {1} years.",
                DisplayUnits.Number(worn * 100f, "0"), Mathf.RoundToInt(SoilFertility.RecoveryHalfLifeYears));
            return note;
        }

        /// <summary>Where the camera looks on the ground.</summary>
        static float2 ViewCentre()
        {
            Camera camera = Camera.main;
            if (camera == null) return float2.zero;
            if (MapSession.HasMap && MapSession.Current.Raycast(camera.transform.position, camera.transform.forward, camera.farClipPlane, out float3 hit)) return hit.xz;
            return new float2(camera.transform.position.x, camera.transform.position.z);
        }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Legend = null;
            s_Ramp = null;
            s_Wanted = false;
        }
    }
}
