using System.Collections.Generic;
using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Terrain;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Two map modes over the accessibility layers (issue #117,
    /// <see cref="AccessibilityLayers"/>): "Accessibility", the jobs within
    /// half an hour door to door, by one mode at a time (the legend steps
    /// through walking, cycling, public transport and driving); and
    /// "Walkability", the share of everyday needs within a 15-minute walk.
    /// Both tint the ground through a green ramp with a legend. They only read
    /// the layers, which the simulation keeps up to date.
    /// </summary>
    public static class AccessibilityOverlay
    {
        static AccessMode s_Mode = AccessMode.Transit;
        static MapLegend s_Jobs;
        static MapLegend s_Walkability;
        static float s_JobsHigh = -1f;
        static AccessMode s_LegendMode = (AccessMode)255;
        static readonly NumberRamp s_WalkabilityRamp = NumberRamp.Goodness(1f, 0f);

        /// <summary>Jobs at the top of the ramp: a round number at or above the most anywhere, at least 100.</summary>
        static float HighFor(float most)
        {
            float high = 100f;
            while (high < most)
            {
                high *= high.ToString()[0] == '1' ? 3f : 10f / 3f;
                high = Mathf.Round(high);
            }

            return high;
        }

        static NumberLayer JobsLayer => MapSession.HasMap ? AccessibilityLayers.Jobs(MapSession.Current.NumberLayers, s_Mode) : null;

        static NumberLayer WalkabilityLayer => MapSession.HasMap ? AccessibilityLayers.WalkabilityLayer(MapSession.Current.NumberLayers) : null;

        static bool JobsShown => TerrainRenderer.Overlay == null && TerrainRenderer.NumberOverlay != null
            && TerrainRenderer.NumberOverlay.Name.StartsWith("access-", System.StringComparison.Ordinal);

        static bool WalkabilityShown => TerrainRenderer.Overlay == null && TerrainRenderer.NumberOverlay != null
            && TerrainRenderer.NumberOverlay.Name == AccessibilityLayers.Walkability;

        /// <summary>Lists both map modes with the overlays and hosts their legends over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "accessibility", Name = "Accessibility", Icon = IconKind.Jobs,
                IsShown = () => JobsShown,
                Show = ShowJobs,
            });
            HudRegistry.Register(new HudOverlay
            {
                Id = "walkability", Name = "Walkability", Icon = IconKind.Person,
                IsShown = () => WalkabilityShown,
                Show = ShowWalkability,
            });

            if (s_Jobs == null)
            {
                s_Jobs = new MapLegend(IconKind.Jobs, "Accessibility", () => ShowJobs(false), lens: "accessibility");
                s_Jobs.Root.schedule.Execute(Refresh).Every(500);
                s_Jobs.Root.SetShown(false);
            }

            if (s_Walkability == null)
            {
                s_Walkability = new MapLegend(IconKind.Person, "Walkability", () => ShowWalkability(false), lens: "walkability");
                s_Walkability.SetEntries(NumberLegend.Entries(s_WalkabilityRamp, v => Translations.T("{0} %", Mathf.RoundToInt(v * 100f)),
                    rows: 6, hiddenName: Translations.T("Nothing within a walk")));
                s_Walkability.SetNote(Translations.T("Everyday needs within a 15-minute walk: work, shops, school, health and leisure."));
                s_Walkability.Root.schedule.Execute(Refresh).Every(500);
                s_Walkability.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "accessibility.legend", Root = s_Jobs.Root });
            HudRegistry.Register(new HudPanel { Id = "walkability.legend", Root = s_Walkability.Root });
        }

        static void ShowJobs(bool shown)
        {
            if (shown)
            {
                if (!MapSession.HasMap) return;
                s_JobsHigh = -1f;
                ShowJobsLayer();
            }
            else if (JobsShown)
            {
                TerrainRenderer.HideNumbers();
            }

            Refresh();
        }

        static void ShowWalkability(bool shown)
        {
            if (shown)
            {
                if (!MapSession.HasMap) return;
                TerrainRenderer.ShowNumbers(WalkabilityLayer, s_WalkabilityRamp);
            }
            else if (WalkabilityShown)
            {
                TerrainRenderer.HideNumbers();
            }

            Refresh();
        }

        /// <summary>Shows the chosen mode's layer, its ramp scaled to the most jobs anywhere on it.</summary>
        static void ShowJobsLayer()
        {
            NumberLayer layer = JobsLayer;
            if (layer == null) return;
            layer.Range(out _, out float most);
            float high = HighFor(most);
            bool rescaled = high != s_JobsHigh;
            if (rescaled || TerrainRenderer.NumberOverlay != layer)
            {
                s_JobsHigh = high;
                // The ground takes the new colours as the sweep next changes the layer (every half second).
                TerrainRenderer.ShowNumbers(layer, NumberRamp.Goodness(high, 0f));
                s_LegendMode = (AccessMode)255;
            }
        }

        static void Refresh()
        {
            bool jobs = JobsShown && MapSession.HasMap;
            bool walk = WalkabilityShown && MapSession.HasMap;
            s_Jobs.Root.SetShown(jobs);
            s_Walkability.Root.SetShown(walk);
            if (walk)
            {
                if (TerrainRenderer.NumberOverlay != WalkabilityLayer)
                {
                    TerrainRenderer.ShowNumbers(WalkabilityLayer, s_WalkabilityRamp); // a new map
                }

                s_Walkability.Refresh();
            }

            if (!jobs) return;
            ShowJobsLayer();
            if (s_LegendMode != s_Mode)
            {
                s_LegendMode = s_Mode;
                s_Jobs.SetEntries(Entries());
            }

            s_Jobs.SetNote(Translations.T("Jobs within 30 minutes door to door, {0}.", ModeName(s_Mode)));
            s_Jobs.Refresh();
        }

        static string ModeName(AccessMode mode) => mode switch
        {
            AccessMode.Walk => Translations.T("on foot"),
            AccessMode.Bike => Translations.T("by bike"),
            AccessMode.Car => Translations.T("by car"),
            _ => Translations.T("by public transport"),
        };

        static IEnumerable<MapLegend.Entry> Entries()
        {
            var ramp = NumberRamp.Goodness(s_JobsHigh > 0f ? s_JobsHigh : 100f, 0f);
            foreach (MapLegend.Entry e in NumberLegend.Entries(ramp, v => Translations.T("{0} jobs", Mathf.RoundToInt(v)), rows: 5, hiddenName: Translations.T("Out of reach")))
            {
                yield return e;
            }

            // Which mode the map shows; a click moves on to the next.
            yield return new MapLegend.Entry
            {
                Colour = new Color(0, 0, 0, 0),
                Name = Translations.T("Showing: {0} (click for the next)", ModeName(s_Mode)),
                IsPicked = () => false,
                Pick = () =>
                {
                    s_Mode = (AccessMode)(((int)s_Mode + 1) % AccessibilityLayers.Modes.Length);
                    s_JobsHigh = -1f;
                    Refresh();
                },
            };
        }

#if UNITY_5_3_OR_NEWER
        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Mode = AccessMode.Transit;
            s_Jobs = null;
            s_Walkability = null;
            s_JobsHigh = -1f;
            s_LegendMode = (AccessMode)255;
        }
#endif
    }
}
