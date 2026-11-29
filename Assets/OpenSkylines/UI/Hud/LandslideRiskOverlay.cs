using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Simulation.Disasters;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The landslide risk map mode (issue #124): the derived
    /// <c>landslide-risk</c> number layer (<see cref="LandslideRisk"/>) from
    /// pale yellow (low) to deep red-brown (very high), with a legend whose
    /// note gives the slope where the camera looks (its risk, what it would
    /// slide on and how close it is to going after the rain of the last
    /// days) and whether the landslide watch is out. It only reads the
    /// layer, which <see cref="LandslideSession"/> keeps.
    /// </summary>
    public static class LandslideRiskOverlay
    {
        static MapLegend s_Legend;
        static NumberRamp s_Ramp;
        static bool s_Wanted;

        static NumberLayer Layer() => LandslideSession.Layer();

        static bool Shown =>
            s_Wanted && MapSession.HasMap && TerrainRenderer.Overlay == null
            && TerrainRenderer.NumberOverlay != null && TerrainRenderer.NumberOverlay.Name == LandslideRisk.LayerName;

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "landslide", Name = "Landslide risk", Icon = IconKind.Mountain,
                IsShown = () => Shown,
                Show = Show,
            });

            s_Ramp ??= LandslideRisk.Ramp();
            if (s_Legend == null)
            {
                s_Legend = new MapLegend(IconKind.Mountain, "Landslide risk", () => Show(false), lens: "landslide");
                s_Legend.SetEntries(NumberLegend.Entries(s_Ramp, Label, rows: 5,
                    hiddenName: Translations.T(LandslideRisk.Label(LandslideRiskClass.None))));
                s_Legend.Root.schedule.Execute(Refresh).Every(500);
                s_Legend.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "landslide.legend", Root = s_Legend.Root });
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
            NumberLayer layer = s_Wanted ? Layer() : null;
            if (s_Wanted && layer != null && TerrainRenderer.Overlay == null && TerrainRenderer.NumberOverlay != layer
                && (TerrainRenderer.NumberOverlay == null || TerrainRenderer.NumberOverlay.Name == LandslideRisk.LayerName))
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

        static string Label(float value) => Translations.T(LandslideRisk.Label(LandslideRisk.ClassOf(value)));

        static string Note(NumberLayer layer)
        {
            if (layer == null) return "";
            float2 at = ViewCentre();
            float here = layer.Sample(at.x, at.y);
            string note = Translations.T("Where the camera looks: {0}.", Translations.T(LandslideRisk.Label(LandslideRisk.ClassOf(here))));

            LandslideHazard hazard = LandslideSession.Instance.Hazard;
            if (hazard != null)
            {
                hazard.CellOf(at.x, at.y, out int i, out int j);
                if (hazard.TryGet(i, j, out SlipSurface s))
                {
                    float now = LandslideRisk.FactorOfSafety(s, LandslideSession.Instance.WaterRise, 0f);
                    note += "\n" + Translations.T("It would slide on {0} {1} down; its factor of safety is {2} now ({3} soaked; under 1 it gives way).",
                        Translations.T(GroundMaterials.Label(s.Material)), DisplayUnits.Height(s.Depth), DisplayUnits.Number(now, "0.00"),
                        DisplayUnits.Number(LandslideRisk.FactorOfSafety(s, LandslideRisk.Soaked, 0f), "0.00"));
                }
            }

            float soil = LandslideSession.SoilWaterMm;
            if (soil >= 1f)
                note += "\n" + Translations.T("Rain soaked into the ground: {0}, the water table {1} higher.",
                    DisplayUnits.Millimetres(System.Math.Round(soil)), DisplayUnits.Height(LandslideSession.Instance.WaterRise));
            if (LandslideSession.WatchOn) note += "\n" + Translations.T("A landslide watch is out: the steepest soaked slopes are close to giving way.");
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
