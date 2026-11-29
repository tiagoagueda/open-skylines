using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Terrain;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The opinion map mode: households' opinions blended into a smooth map
    /// tinting the ground (<see cref="OpinionMap"/>), red where people are
    /// against the mayor, blue where they approve, with a legend. The legend
    /// also switches the map from approval of the mayor to how happy people
    /// are with one topic. Rebuilt once a game day while shown; it only
    /// reads politics.
    /// </summary>
    public static class OpinionOverlay
    {
        public const string LayerName = "opinion";

        static CategoryLayer s_Layer;
        static OpinionMap s_Map;
        static TerrainMap s_BuiltFor;
        static long s_BuiltDay = long.MinValue;
        static int s_BuiltMeasure = int.MinValue;
        static float s_BuiltAt = float.MinValue;
        static int s_Measure = OpinionMap.Approval;
        static MapLegend s_Legend;
        static int s_LegendMeasure = int.MinValue;

        static bool Shown => TerrainRenderer.Overlay != null && TerrainRenderer.Overlay == s_Layer;

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "opinion", Name = "Opinion", Icon = IconKind.Opinion,
                IsShown = () => Shown,
                Show = Show,
            });

            if (s_Legend == null)
            {
                s_Legend = new MapLegend(IconKind.Opinion, "Opinion", () => Show(false), lens: "opinion");
                s_Legend.Root.schedule.Execute(Refresh).Every(250);
                s_Legend.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "opinion.legend", Root = s_Legend.Root });
        }

        static void Show(bool shown)
        {
            if (shown)
            {
                if (!MapSession.HasMap) return;
                Rebuild();
                TerrainRenderer.Overlay = s_Layer;
                TerrainRenderer.OverlayColours = Colour;
            }
            else if (Shown)
            {
                TerrainRenderer.Overlay = null;
            }

            Refresh();
        }

        /// <summary>Keeps the map a day fresh, and the legend in step, while the map mode is up.</summary>
        static void Refresh()
        {
            bool shown = Shown && MapSession.HasMap;
            s_Legend.Root.SetShown(shown);
            if (!shown) return;

            PoliticsWorld world = PoliticsSession.Current;
            long day = world?.Day ?? long.MinValue;
            // A new day redraws at most every two seconds, so fast speeds do not redraw the ground constantly.
            bool stale = s_BuiltDay != day && Time.realtimeSinceStartup - s_BuiltAt > 2f;
            if (s_BuiltFor != MapSession.Current || s_BuiltMeasure != s_Measure || stale)
            {
                Rebuild();
                TerrainRenderer.Overlay = s_Layer;
            }

            if (s_LegendMeasure != s_Measure)
            {
                s_LegendMeasure = s_Measure;
                s_Legend.SetEntries(Entries());
            }

            s_Legend.SetNote(Note(world));
            s_Legend.Refresh();
        }

        /// <summary>Blends today's opinions into a new layer (a new layer makes the ground redraw its tint).</summary>
        static void Rebuild()
        {
            PoliticsWorld world = PoliticsSession.Current;
            s_Map = OpinionMap.Build(world?.Electorate, s_Measure);
            s_BuiltFor = MapSession.Current;
            s_BuiltDay = world?.Day ?? long.MinValue;
            s_BuiltMeasure = s_Measure;
            s_BuiltAt = Time.realtimeSinceStartup;

            // About 16 m cells, read smoothly from the blend, so the tint has no visible steps.
            MapDefinition definition = s_BuiltFor.Definition;
            int factor = 1;
            while (definition.CellSize * factor * 2 <= 16f) factor *= 2;
            s_Layer?.Dispose();
            s_Layer = new CategoryLayer(LayerName, definition, factor, new Source(s_Map));
        }

        static Color32 Colour(byte cell)
        {
            double? value = OpinionMap.Decode(cell);
            if (value == null) return new Color32(0, 0, 0, 0);
            int rgb = OpinionMap.Colour(value.Value);
            return new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
        }

        static Color Swatch(double value)
        {
            int rgb = OpinionMap.Colour(value);
            return new Color((rgb >> 16 & 0xFF) / 255f, (rgb >> 8 & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);
        }

        static IEnumerable<MapLegend.Entry> Entries()
        {
            bool approval = s_Measure == OpinionMap.Approval;
            yield return new MapLegend.Entry { Colour = Swatch(1), Name = approval ? Translations.T("Strongly approve") : Translations.T("Very happy") };
            yield return new MapLegend.Entry { Colour = Swatch(0.5), Name = approval ? Translations.T("Approve") : Translations.T("Happy") };
            yield return new MapLegend.Entry { Colour = Swatch(0), Name = approval ? Translations.T("Undecided") : Translations.T("Indifferent") };
            yield return new MapLegend.Entry { Colour = Swatch(-0.5), Name = approval ? Translations.T("Disapprove") : Translations.T("Unhappy") };
            yield return new MapLegend.Entry { Colour = Swatch(-1), Name = approval ? Translations.T("Strongly disapprove") : Translations.T("Very unhappy") };
            yield return new MapLegend.Entry { Colour = new Color(0, 0, 0, 0), Name = Translations.T("Nobody lives here") };

            // What the map shows; a click moves on to the next topic, then back to the mayor.
            string shows = approval ? Translations.T("Approval of the mayor") : Translations.T(Topics.Name((Topic)s_Measure));
            yield return new MapLegend.Entry
            {
                Colour = new Color(0, 0, 0, 0),
                Name = Translations.T("Showing: {0} (click for the next)", shows),
                IsPicked = () => false,
                Pick = () => s_Measure = s_Measure + 1 >= Topics.Count ? OpinionMap.Approval : s_Measure + 1,
            };
        }

        static string Note(PoliticsWorld world)
        {
            if (world == null) return Translations.T("Opinions form once the game's first day begins.");
            if (s_Map == null || s_Map.Households == 0) return Translations.T("No households yet.");
            if (s_Measure == OpinionMap.Approval)
            {
                return Translations.T("{0} % of electors approve of the mayor.", (world.ApprovalBp + 50) / 100);
            }

            return Translations.T("Satisfaction in town: {0} %.", (world.Electorate.TopicSatisfaction[s_Measure] + 50) / 100);
        }

        /// <summary>The layer's cells, read from the blend at each cell's place.</summary>
        sealed class Source : ICategorySource
        {
            readonly OpinionMap m_Map;

            public Source(OpinionMap map) => m_Map = map;

            public void FillTile(CategoryLayer layer, TileKey key, byte[] cells)
            {
                int size = CategoryLayer.Size;
                int i0 = key.X * size, j0 = key.Z * size;
                int cellsX = layer.CellsX(key.Level), cellsZ = layer.CellsZ(key.Level);
                for (int j = 0; j < size; j++)
                {
                    for (int i = 0; i < size; i++)
                    {
                        Unity.Mathematics.float2 p = layer.CellPosition(key.Level, System.Math.Min(i0 + i, cellsX - 1), System.Math.Min(j0 + j, cellsZ - 1));
                        cells[j * size + i] = m_Map.TrySample(p.x, p.y, out double value) ? OpinionMap.Encode(value) : (byte)0;
                    }
                }
            }

            public void Dispose() { }
        }

#if UNITY_5_3_OR_NEWER
        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Layer = null;
            s_Map = null;
            s_BuiltFor = null;
            s_BuiltDay = long.MinValue;
            s_BuiltMeasure = int.MinValue;
            s_BuiltAt = float.MinValue;
            s_Measure = OpinionMap.Approval;
            s_Legend = null;
            s_LegendMeasure = int.MinValue;
        }
#endif
    }
}
