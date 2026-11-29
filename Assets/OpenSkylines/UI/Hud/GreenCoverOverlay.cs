using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Simulation.Assets;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The tree cover map mode (issue #115): the share of the ground under
    /// trees, or (picked in the legend) the share that is green, tinting the
    /// ground from pale to deep green, with a legend. It shows the layers
    /// <see cref="GreenCoverSession"/> keeps; it only reads them.
    /// </summary>
    public static class GreenCoverOverlay
    {
        static readonly NumberRamp s_Ramp = NumberRamp.Goodness(1f, 0.02f);
        static MapLegend s_Legend;
        static bool s_GreenSpace;
        static bool s_Wanted;
        static int s_LegendFor = -1;

        static NumberLayer Layer()
        {
            if (!MapSession.HasMap) return null;
            NumberLayerSet set = MapSession.Current.NumberLayers;
            return s_GreenSpace ? GreenCover.GreenSpace(set) : GreenCover.TreeCover(set);
        }

        static bool Shown =>
            s_Wanted && MapSession.HasMap && TerrainRenderer.Overlay == null
            && TerrainRenderer.NumberOverlay != null && TerrainRenderer.NumberOverlay == Layer();

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "trees", Name = "Tree cover and green space", Icon = IconKind.Trees,
                IsShown = () => Shown,
                Show = Show,
            });

            if (s_Legend == null)
            {
                s_Legend = new MapLegend(IconKind.Trees, "Tree cover and green space", () => Show(false), lens: "trees");
                s_Legend.Root.schedule.Execute(Refresh).Every(250);
                s_Legend.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "trees.legend", Root = s_Legend.Root });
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

        /// <summary>Brings the layers up to date (outside a tick too: the scenario editor paints the plan while paused).</summary>
        static void Rebuild()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world != null && world.IsCreated) GreenCoverSession.Update(world.EntityManager);
        }

        static void Refresh()
        {
            // Another map, or the layer replaced: follow it while the mode is wanted.
            if (s_Wanted && MapSession.HasMap && TerrainRenderer.Overlay == null && TerrainRenderer.NumberOverlay != Layer()
                && (TerrainRenderer.NumberOverlay == null || TerrainRenderer.NumberOverlay.Name == GreenCover.TreeCoverLayer || TerrainRenderer.NumberOverlay.Name == GreenCover.GreenSpaceLayer))
            {
                TerrainRenderer.ShowNumbers(Layer(), s_Ramp);
            }

            bool shown = Shown;
            if (!shown) s_Wanted = s_Wanted && TerrainRenderer.Overlay == null && TerrainRenderer.NumberOverlay == null;
            s_Legend.Root.SetShown(shown);
            if (!shown) return;

            Rebuild();
            int legendFor = s_GreenSpace ? 1 : 0;
            if (s_LegendFor != legendFor)
            {
                s_LegendFor = legendFor;
                s_Legend.SetEntries(Entries());
            }

            NumberLayer layer = Layer();
            s_Legend.SetNote(layer.IsEmpty
                ? Translations.T("No trees, parks or woods here yet.")
                : s_GreenSpace
                    ? Translations.T("Share of the ground that is green: grass, gardens, fields, woods.")
                    : Translations.T("Share of the ground under tree canopy."));
            s_Legend.Refresh();
        }

        static IEnumerable<MapLegend.Entry> Entries()
        {
            foreach (MapLegend.Entry e in NumberLegend.Entries(s_Ramp, v => Translations.T("{0} %", Mathf.RoundToInt(v * 100f)), 5, Translations.T("None")))
            {
                yield return e;
            }

            string shows = s_GreenSpace ? Translations.T("Green space") : Translations.T("Tree cover");
            yield return new MapLegend.Entry
            {
                Colour = new Color(0, 0, 0, 0),
                Name = Translations.T("Showing: {0} (click to switch)", shows),
                IsPicked = () => false,
                Pick = () =>
                {
                    s_GreenSpace = !s_GreenSpace;
                    Rebuild();
                    TerrainRenderer.ShowNumbers(Layer(), s_Ramp);
                },
            };
        }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Legend = null;
            s_GreenSpace = false;
            s_Wanted = false;
            s_LegendFor = -1;
        }
    }
}
