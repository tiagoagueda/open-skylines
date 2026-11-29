using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Simulation.Utilities;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The flood depth map mode (issue #123): how deep flood water stands on
    /// the ground, from the <c>flood-depth</c> raster (<see cref="FloodDepthSession"/>),
    /// pale blue at ankle depth through the depths that stop cars (30 cm) and
    /// buses, to deep navy where it is over a ground floor and over a person's
    /// head, with a legend and the river flood now. It only reads the raster,
    /// which the utility solve works out.
    /// </summary>
    public static class FloodDepthOverlay
    {
        static readonly NumberRamp s_Ramp = NumberRamp.Of(
            0.02f,
            (0.02f, 0xCFE8F7),
            (0.3f, 0x7FB8E3),
            (1f, 0x3A7CC2),
            (2f, 0x1E4F99),
            (4f, 0x0E2763));

        static MapLegend s_Legend;
        static NumberLayer s_Shown;

        static bool Shown => s_Shown != null && TerrainRenderer.NumberOverlay == s_Shown && TerrainRenderer.Overlay == null;

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "flood-depth", Name = "Flood depth", Icon = IconKind.Rain,
                IsShown = () => Shown,
                Show = Show,
            });

            if (s_Legend == null)
            {
                s_Legend = new MapLegend(IconKind.Rain, "Flood depth", () => Show(false), lens: "flood-depth");
                s_Legend.SetEntries(Entries());
                s_Legend.Root.schedule.Execute(Refresh).Every(500);
                s_Legend.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "flood-depth.legend", Root = s_Legend.Root });
        }

        static void Show(bool shown)
        {
            if (shown)
            {
                NumberLayer layer = FloodDepthSession.Update();
                if (layer == null) return;
                s_Shown = layer;
                TerrainRenderer.ShowNumbers(s_Shown, s_Ramp);
            }
            else if (Shown)
            {
                TerrainRenderer.HideNumbers(s_Shown);
                s_Shown = null;
            }

            Refresh();
        }

        /// <summary>Follows a load (another layer object) while shown, and keeps the note current.</summary>
        static void Refresh()
        {
            bool shown = Shown && MapSession.HasMap;
            s_Legend.Root.SetShown(shown);
            if (!shown) return;

            NumberLayer layer = FloodDepthSession.Update();
            if (layer != null && layer != s_Shown)
            {
                s_Shown = layer;
                TerrainRenderer.ShowNumbers(layer, s_Ramp);
            }

            RiverFloods floods = RiverFloodSession.Current;
            string note;
            if (floods != null && floods.Flooding > 0)
            {
                note = Translations.T("{0} stretches of river over their banks, the water up to {1} above them.",
                    Core.Setup.DisplayUnits.Count(floods.Flooding), Core.Setup.DisplayUnits.Height(floods.PeakRiseM));
            }
            else if (RiverFloodSession.Warning)
            {
                note = Translations.T("Flood warning: a river is expected to burst its banks.");
            }
            else
            {
                note = layer == null || layer.IsEmpty ? Translations.T("No flood water on the ground now.") : Translations.T("Water standing on the ground now.");
            }

            s_Legend.SetNote(note);
            s_Legend.Refresh();
        }

        static Color Swatch(float metres) => NumberLegend.ColourOf(s_Ramp.Rgb(metres));

        static IEnumerable<MapLegend.Entry> Entries()
        {
            yield return new MapLegend.Entry { Colour = Swatch(4f), Name = Translations.T("Over {0}: deadly, up to the first floor", Core.Setup.DisplayUnits.Height(2)) };
            yield return new MapLegend.Entry { Colour = Swatch(1f), Name = Translations.T("About {0}: ground floors ruined", Core.Setup.DisplayUnits.Height(1)) };
            yield return new MapLegend.Entry { Colour = Swatch(0.3f), Name = Translations.T("{0}: closed to cars", Core.Setup.DisplayUnits.Depth(300)) };
            yield return new MapLegend.Entry { Colour = Swatch(0.05f), Name = Translations.T("A few centimetres") };
            yield return new MapLegend.Entry { Colour = new Color(0, 0, 0, 0), Name = Translations.T("Dry") };
        }

#if UNITY_5_3_OR_NEWER
        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Legend = null;
            s_Shown = null;
        }
#endif
    }
}
