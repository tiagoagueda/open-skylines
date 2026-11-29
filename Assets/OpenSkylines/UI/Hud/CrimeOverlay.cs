using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Simulation.People;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The crime map mode (issue #287): the saved <c>crime</c> number layer
    /// (<see cref="Crime"/>) tinting the ground from pale yellow where there is
    /// a little to deep purple where it is worst, with a legend of the index
    /// and a note of last month's recorded crimes. Only reads the layer, which
    /// <c>CrimeSystem</c> steps monthly; before the first month there is none.
    /// </summary>
    public static class CrimeOverlay
    {
        static readonly NumberRamp s_Ramp = Crime.Ramp();

        static MapLegend s_Legend;
        static NumberLayer s_NotedLayer;
        static uint s_NotedRevision;
        static bool s_On;

        static NumberLayer Layer => MapSession.HasMap ? Crime.Existing(MapSession.Current.NumberLayers) : null;

        /// <summary>Switched on, and no other overlay has taken the ground since.</summary>
        static bool Shown =>
            s_On && TerrainRenderer.Overlay == null &&
            (TerrainRenderer.NumberOverlay == null || TerrainRenderer.NumberOverlay.Name == Crime.LayerName);

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "crime", Name = "Crime", Icon = IconKind.Warning,
                IsShown = () => Shown,
                Show = Show,
            });

            if (s_Legend == null)
            {
                s_Legend = new MapLegend(IconKind.Warning, "Crime", () => Show(false), lens: "crime");
                s_Legend.SetEntries(NumberLegend.Entries(s_Ramp, v => Translations.T("{0} ({1} of 100)", Translations.T(LevelLabel(v)), Mathf.RoundToInt(v)), 4,Translations.T("Little or none")));
                s_Legend.Root.schedule.Execute(Refresh).Every(250);
                s_Legend.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "crime.legend", Root = s_Legend.Root });
        }

        /// <summary>English name of the level an index falls in, for <c>Translations.T</c>.</summary>
        static string LevelLabel(float index) => Crime.LevelOf(index) switch
        {
            CrimeLevel.VeryHigh => Translations.Mark("Very high"),
            CrimeLevel.High => Translations.Mark("High"),
            CrimeLevel.Moderate => Translations.Mark("Moderate"),
            _ => Translations.Mark("Low"),
        };

        static void Show(bool shown)
        {
            if (shown)
            {
                if (!MapSession.HasMap) return;
                s_On = true;
                TerrainRenderer.Overlay = null;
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

        static void Draw()
        {
            NumberLayer layer = Layer;
            if (layer != null) TerrainRenderer.ShowNumbers(layer, s_Ramp);
            else TerrainRenderer.HideNumbers();
        }

        /// <summary>Follows the layer when it appears or is replaced, and keeps the note in step.</summary>
        static void Refresh()
        {
            bool shown = Shown && MapSession.HasMap;
            s_Legend.Root.SetShown(shown);
            if (!shown) return;

            NumberLayer layer = Layer;
            if (layer != null && layer != TerrainRenderer.NumberOverlay) Draw();

            if (layer == s_NotedLayer && layer != null && layer.Revision == s_NotedRevision)
            {
                s_Legend.Refresh();
                return;
            }

            s_NotedLayer = layer;
            s_NotedRevision = layer?.Revision ?? 0u;
            if (layer == null || layer.IsEmpty)
            {
                s_Legend.SetNote(Translations.T("No crime recorded yet: the map fills in month by month."));
            }
            else
            {
                CrimeSession.Report r = CrimeSession.LastMonth;
                s_Legend.SetNote(Translations.T("Crimes recorded last month: {0}. Mean index at home: {1}. Police stations bring it down.",
                    r.Incidents, Mathf.RoundToInt(r.MeanAtHomes)));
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
            s_On = false;
        }
#endif
    }
}
