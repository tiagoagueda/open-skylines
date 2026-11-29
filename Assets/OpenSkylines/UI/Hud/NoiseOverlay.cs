using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Presentation.Terrain;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The noise map mode (issue #110): the city-wide traffic noise layer
    /// (<see cref="TrafficNoise.LayerName"/>) tinting the ground, pale yellow
    /// where it is just heard to deep purple at a motorway's edge, with a
    /// legend in decibels. Only reads the layer, which the simulation
    /// rebuilds (<c>NoiseSystem</c>).
    /// </summary>
    public static class NoiseOverlay
    {
        /// <summary>Hidden at or under 45 dB(A); 75 and over at the top of the ramp.</summary>
        static readonly NumberRamp s_Ramp = NumberRamp.Intensity(high: 75f, low: 45f);

        static MapLegend s_Legend;
        static NumberLayer s_NotedLayer;
        static uint s_NotedRevision;

        static bool Shown => TerrainRenderer.NumberOverlay != null && TerrainRenderer.Overlay == null &&
                             TerrainRenderer.NumberOverlay.Name == TrafficNoise.LayerName;

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "noise", Name = "Noise", Icon = IconKind.Sound,
                IsShown = () => Shown,
                Show = Show,
            });

            if (s_Legend == null)
            {
                s_Legend = new MapLegend(IconKind.Sound, "Noise", () => Show(false), lens: "noise");
                s_Legend.SetEntries(NumberLegend.Entries(s_Ramp, v => Translations.T("{0} dB", Mathf.RoundToInt(v)), 5, Translations.T("Quiet")));
                s_Legend.Root.schedule.Execute(Refresh).Every(250);
                s_Legend.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "noise.legend", Root = s_Legend.Root });
        }

        static void Show(bool shown)
        {
            if (shown)
            {
                if (!MapSession.HasMap) return;
                TerrainRenderer.ShowNumbers(TrafficNoise.Field(MapSession.Current.NumberLayers), s_Ramp);
            }
            else if (Shown)
            {
                TerrainRenderer.HideNumbers();
            }

            Refresh();
        }

        /// <summary>Follows the layer when it is replaced (another map, new settings) and keeps the note in step.</summary>
        static void Refresh()
        {
            bool shown = Shown && MapSession.HasMap;
            s_Legend.Root.SetShown(shown);
            if (!shown) return;

            NumberLayer layer = MapSession.Current.NumberLayers.Get(TrafficNoise.LayerName);
            if (layer != null && layer != TerrainRenderer.NumberOverlay)
            {
                TerrainRenderer.ShowNumbers(layer, s_Ramp);
            }

            if (layer == s_NotedLayer && layer != null && layer.Revision == s_NotedRevision)
            {
                s_Legend.Refresh();
                return;
            }

            s_NotedLayer = layer;
            s_NotedRevision = layer?.Revision ?? 0u;
            if (layer == null || layer.IsEmpty)
            {
                s_Legend.SetNote(Translations.T("No traffic heard yet: the map fills in over the first hours."));
            }
            else
            {
                layer.Range(out _, out float loudest);
                s_Legend.SetNote(Translations.T("Traffic and rail over about a day. Loudest: {0} dB.", Mathf.RoundToInt(loudest)));
            }

            s_Legend.Refresh();
        }

#if UNITY_5_3_OR_NEWER
        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Legend = null;
            s_NotedLayer = null;
            s_NotedRevision = 0u;
        }
#endif
    }
}
