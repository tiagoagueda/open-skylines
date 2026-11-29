using System.Collections.Generic;
using OpenSkylines.Commands;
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
    /// The ground contamination map mode (issue #113): the saved
    /// <c>ground-contamination</c> number layer (<see cref="GroundContamination"/>)
    /// tinting the ground from sand to dark earth, with a legend. The legend's
    /// note says how contaminated the ground is where the camera looks and
    /// what cleaning it up would cost; its last row cleans it up
    /// (<see cref="CleanUpContaminationCommand"/>). It only reads the layer;
    /// before anything has contaminated the ground there is no layer and the
    /// map is plain.
    /// </summary>
    public static class ContaminationOverlay
    {
        /// <summary>Radius cleaned around where the camera looks, metres.</summary>
        public const float CleanUpRadius = 50f;

        static bool s_On;
        static MapLegend s_Legend;
        static NumberRamp s_Ramp;

        static NumberLayer Layer => MapSession.HasMap ? GroundContamination.Existing(MapSession.Current.NumberLayers) : null;

        /// <summary>Whether the map mode is up: switched on, and no other overlay has taken the ground since.</summary>
        static bool Shown =>
            s_On && TerrainRenderer.Overlay == null &&
            (TerrainRenderer.NumberOverlay == null || TerrainRenderer.NumberOverlay.Name == GroundContamination.LayerName);

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "contamination", Name = "Ground contamination", Icon = IconKind.Pollution,
                IsShown = () => Shown,
                Show = Show,
            });

            s_Ramp ??= GroundContamination.Ramp();
            if (s_Legend == null)
            {
                s_Legend = new MapLegend(IconKind.Pollution, "Ground contamination", () => Show(false), lens: "contamination");
                s_Legend.SetEntries(Entries());
                s_Legend.Root.schedule.Execute(Refresh).Every(250);
                s_Legend.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "contamination.legend", Root = s_Legend.Root });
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

        /// <summary>Tints the ground with the layer, or nothing while there is none (it appears with the first source).</summary>
        static void Draw()
        {
            NumberLayer layer = Layer;
            if (layer != null)
            {
                if (TerrainRenderer.NumberOverlay != layer) TerrainRenderer.ShowNumbers(layer, s_Ramp);
            }
            else if (TerrainRenderer.NumberOverlay != null && TerrainRenderer.NumberOverlay.Name == GroundContamination.LayerName)
            {
                TerrainRenderer.HideNumbers();
            }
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

        static IEnumerable<MapLegend.Entry> Entries()
        {
            foreach (MapLegend.Entry e in NumberLegend.Entries(s_Ramp, Label, rows: 5, hiddenName: Translations.T(GroundContamination.Label(ContaminationLevel.Clean))))
            {
                yield return e;
            }

            yield return new MapLegend.Entry
            {
                Colour = new Color(0, 0, 0, 0),
                Name = Translations.T("Clean up where the camera looks ({0} around)", DisplayUnits.Length(CleanUpRadius)),
                IsPicked = () => false,
                Pick = CleanUpHere,
            };
        }

        static string Label(float value) =>
            Translations.T("{0} × the intervention value: {1}", DisplayUnits.Number(value / GroundContamination.Intervention, "0.0"),
                Translations.T(GroundContamination.Label(GroundContamination.LevelOf(value))));

        static string Note()
        {
            NumberLayer layer = Layer;
            if (layer == null || layer.IsEmpty) return Translations.T("No contaminated ground yet. Industry, waste plants and fuel stores contaminate the ground around them over the years.");
            float2 at = ViewCentre();
            float here = layer.Sample(at.x, at.y);
            long cost = GroundContamination.Quote(layer, at.x, at.y, CleanUpRadius, out _, out int cells);
            string level = Translations.T(GroundContamination.Label(GroundContamination.LevelOf(here)));
            if (cells == 0) return Translations.T("Where the camera looks: {0}. Nothing to clean up.", level);
            return Translations.T("Where the camera looks: {0}. Cleaning up {1} around costs {2}.", level, DisplayUnits.Length(CleanUpRadius),
                DisplayUnits.Money(cost / 100.0));
        }

        static void CleanUpHere()
        {
            if (!MapSession.HasMap) return;
            CommandQueue.Enqueue(new CleanUpContaminationCommand(ViewCentre(), CleanUpRadius));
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
