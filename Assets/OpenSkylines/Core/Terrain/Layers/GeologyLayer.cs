using OpenSkylines.Core.Geology;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>
    /// The map's geology layer: one <see cref="GeologyUnit"/> per 64 m cell
    /// (on the default 8 m grid). Real maps carry it as tiles from the import;
    /// other maps generate it from their seed and terrain. The scenario editor
    /// repaints it like the land-use plan, and the changes save the same way.
    /// </summary>
    public static class GeologyLayer
    {
        public const string LayerName = "geology";

        /// <summary>Geology cells are this many terrain cells wide (64 m on the default 8 m grid).</summary>
        public const int CellFactor = 8;

        public static Color32 Colour(GeologyUnit unit)
        {
            int rgb = GeologyUnits.Get(unit).Rgb;
            return new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
        }

        public static Color32 Colour(ResourceKind kind)
        {
            if (kind == ResourceKind.None) return new Color32(0, 0, 0, 0);
            int rgb = GeologyUnits.Rgb(kind);
            return new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
        }

        /// <summary>Name of the derived resources layer (never saved: it follows from the geology).</summary>
        public const string ResourcesLayerName = "resources";

        /// <summary>
        /// A layer of the most valuable deposit under each 64 m cell, for the
        /// resources map mode. Derived from the geology when built; not saved.
        /// </summary>
        public static CategoryLayer ResourcesFor(TerrainMap map) =>
            new CategoryLayer(ResourcesLayerName, map.Definition, CellFactor, new ResourceSource(ModelFor(map)));

        public static Color32 Colour(GroundMaterial material)
        {
            int rgb = GroundMaterials.Props(material).Rgb;
            return new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
        }

        /// <summary>
        /// The seed geology is generated from: the terrain seed on invented
        /// maps, otherwise one derived from the map's place and size, so the
        /// same real map always gets the same invented details.
        /// </summary>
        public static uint SeedFor(TerrainMap map)
        {
            if (map.Source is ProceduralHeightSource procedural)
            {
                return procedural.Settings.Seed ^ 0x6E01061Fu;
            }

            MapDefinition d = map.Definition;
            if (d.IsGeographic)
            {
                return GeoNoise.Hash((uint)math.round(d.CentreLatitude * 1e5), (int)math.round(d.CentreLongitude * 1e5), (int)d.Width);
            }

            return GeoNoise.Hash((uint)d.Width, (int)d.Length, 0x6E0);
        }

        /// <summary>The geology of a map, read from its layers and terrain.</summary>
        public static GeologyModel ModelFor(TerrainMap map)
        {
            CategoryLayer layer = map.Geology;
            GeologyGenerator generator = map.GeologyGenerator;
            CategoryLayer strata = map.Layer(GeologyOverrides.StrataLayerName);
            CategoryLayer water = map.Layer(GeologyOverrides.WaterTableLayerName);
            return new GeologyModel(SeedFor(map), map.Definition.SeaLevel,
                (x, z) =>
                {
                    // Cells with no data (an import that missed them) fall back to invented geology.
                    byte v = layer.At(new float2(x, z));
                    return GeologyUnits.IsKnown(v) ? (GeologyUnit)v : generator.UnitAt(x, z);
                },
                (x, z) => map.BaseHeightAt(new float2(x, z)),
                (x, z) => map.HeightAt(new float2(x, z)))
            {
                // The scenario editor's per-cell strata depths and water table (issue #132).
                StrataScaleAt = (x, z) => GeologyOverrides.StrataScale(strata.At(new float2(x, z))),
                WaterTableDepthAt = (x, z) => GeologyOverrides.WaterTableDepth(water.At(new float2(x, z))),
            };
        }

        /// <summary>A map's layer of the scenario editor's overrides for an edit (strata depths or water table); null for the unit.</summary>
        public static CategoryLayer OverridesFor(TerrainMap map, GeologyEdit edit)
        {
            string name = GeologyOverrides.LayerName(edit);
            return name == null ? null : map.Layer(name);
        }

        /// <summary>Overlay colour of an override code: clear where natural, else from thin/shallow (light) to thick/deep (dark).</summary>
        public static Color32 Colour(GeologyEdit edit, byte code)
        {
            if (code == GeologyOverrides.Natural || code > GeologyOverrides.MaxCode) return new Color32(0, 0, 0, 0);
            float t = edit == GeologyEdit.Strata
                ? math.saturate(math.log2(GeologyOverrides.StrataScale(code) / 0.25f) / math.log2(40f))
                : math.saturate(math.sqrt(GeologyOverrides.WaterTableDepth(code) / GeologyOverrides.MaxWaterTableDepth));
            Color a = edit == GeologyEdit.Strata ? new Color(0.98f, 0.90f, 0.70f) : new Color(0.70f, 0.90f, 1f);
            Color b = edit == GeologyEdit.Strata ? new Color(0.45f, 0.25f, 0.10f) : new Color(0.05f, 0.15f, 0.45f);
            return Color.Lerp(a, b, t);
        }
    }

    /// <summary>Generates a map's geology layer from its seed and layer 0 (see <see cref="GeologyGenerator"/>).</summary>
    public sealed class GeneratedGeologySource : ICategorySource
    {
        readonly GeologyGenerator m_Generator;

        public GeneratedGeologySource(GeologyGenerator generator) => m_Generator = generator;

        public void FillTile(CategoryLayer layer, TileKey key, byte[] cells)
        {
            int size = CategoryLayer.Size;
            int i0 = key.X * size, j0 = key.Z * size;
            for (int j = 0; j < size; j++)
            {
                for (int i = 0; i < size; i++)
                {
                    float2 p = layer.CellPosition(key.Level, math.min(i0 + i, layer.CellsX(key.Level) - 1), math.min(j0 + j, layer.CellsZ(key.Level) - 1));
                    cells[j * size + i] = (byte)m_Generator.UnitAt(p.x, p.y);
                }
            }
        }

        public void Dispose() { }
    }

    /// <summary>
    /// Cells from a primary source (a real map's imported hints), with the
    /// cells it leaves at 0 (unknown) filled from a fallback (the generator).
    /// </summary>
    public sealed class FallbackCategorySource : ICategorySource
    {
        readonly ICategorySource m_Primary;
        readonly ICategorySource m_Fallback;
        byte[] m_Scratch;

        public FallbackCategorySource(ICategorySource primary, ICategorySource fallback)
        {
            m_Primary = primary;
            m_Fallback = fallback;
        }

        public void FillTile(CategoryLayer layer, TileKey key, byte[] cells)
        {
            m_Primary.FillTile(layer, key, cells);
            if (System.Array.IndexOf(cells, (byte)0) < 0)
            {
                return;
            }

            m_Scratch ??= new byte[cells.Length];
            m_Fallback.FillTile(layer, key, m_Scratch);
            for (int i = 0; i < cells.Length; i++)
            {
                if (cells[i] == 0) cells[i] = m_Scratch[i];
            }
        }

        public void Dispose()
        {
            m_Primary.Dispose();
            m_Fallback.Dispose();
        }
    }

    /// <summary>Fills a layer with <see cref="GeologyModel.PrimaryResource"/> per cell.</summary>
    public sealed class ResourceSource : ICategorySource
    {
        readonly GeologyModel m_Model;

        public ResourceSource(GeologyModel model) => m_Model = model;

        public void FillTile(CategoryLayer layer, TileKey key, byte[] cells)
        {
            int size = CategoryLayer.Size;
            int i0 = key.X * size, j0 = key.Z * size;
            for (int j = 0; j < size; j++)
            {
                for (int i = 0; i < size; i++)
                {
                    float2 p = layer.CellPosition(key.Level, math.min(i0 + i, layer.CellsX(key.Level) - 1), math.min(j0 + j, layer.CellsZ(key.Level) - 1));
                    cells[j * size + i] = (byte)m_Model.PrimaryResource(p.x, p.y);
                }
            }
        }

        public void Dispose() { }
    }
}
