using OpenSkylines.Core.Utilities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>
    /// The groundwater map layer: one <see cref="GroundwaterClass"/> per 64 m
    /// cell, on the geology layer's grid (the <see cref="GroundwaterField"/>
    /// uses the same cells). Worked out from the field, never saved (the field
    /// saves itself). Two layers: the natural one, built once per field from
    /// the geology, and the shown one, which copies it and redraws only the
    /// cells play has changed, so it is cheap to rebuild as the water moves.
    /// </summary>
    public static class GroundwaterLayer
    {
        public const string LayerName = "groundwater";
        public const string NaturalLayerName = "groundwater-natural";

        /// <summary>The natural depth to the water table under each cell.</summary>
        public static CategoryLayer NaturalFor(MapDefinition map, GroundwaterField field) =>
            new CategoryLayer(NaturalLayerName, map, GeologyLayer.CellFactor, new NaturalSource(field));

        /// <summary>
        /// The water table as play has left it, over <paramref name="natural"/>;
        /// with <paramref name="works"/>, ground that has sunk enough to damage
        /// buildings and streets is drawn over it (issue #234).
        /// </summary>
        public static CategoryLayer For(MapDefinition map, GroundwaterField field, CategoryLayer natural, GroundwaterWorks works = null) =>
            new CategoryLayer(LayerName, map, GeologyLayer.CellFactor, new LiveSource(field, natural, works));

        /// <summary>Blues from waterlogged (dark) to deep (pale); amber where pumping lowered it, olive and red where sewage polluted it.</summary>
        public static Color32 Colour(GroundwaterClass c) => c switch
        {
            GroundwaterClass.Waterlogged => new Color32(0x1f, 0x4e, 0xa8, 255),
            GroundwaterClass.Shallow => new Color32(0x3a, 0x7c, 0xd0, 255),
            GroundwaterClass.Medium => new Color32(0x6d, 0xa6, 0xe0, 255),
            GroundwaterClass.Deep => new Color32(0xa9, 0xcc, 0xec, 255),
            GroundwaterClass.VeryDeep => new Color32(0xdd, 0xe6, 0xee, 255),
            GroundwaterClass.Lowered => new Color32(0xf2, 0xa6, 0x26, 255),
            GroundwaterClass.Polluted => new Color32(0x8a, 0x86, 0x2c, 255),
            GroundwaterClass.Unfit => new Color32(0xc8, 0x2a, 0x22, 255),
            GroundwaterClass.Sunk => new Color32(0xb0, 0x6a, 0xc8, 255),
            GroundwaterClass.Subsided => new Color32(0x6a, 0x22, 0x8c, 255),
            _ => new Color32(0, 0, 0, 0),
        };

        sealed class NaturalSource : ICategorySource
        {
            readonly GroundwaterField m_Field;

            public NaturalSource(GroundwaterField field) => m_Field = field;

            public void FillTile(CategoryLayer layer, TileKey key, byte[] cells)
            {
                int size = CategoryLayer.Size;
                int i0 = key.X * size, j0 = key.Z * size;
                for (int j = 0; j < size; j++)
                {
                    for (int i = 0; i < size; i++)
                    {
                        float2 p = layer.CellPosition(key.Level, math.min(i0 + i, layer.CellsX(key.Level) - 1), math.min(j0 + j, layer.CellsZ(key.Level) - 1));
                        cells[j * size + i] = (byte)m_Field.NaturalClass(m_Field.CellOf(p.x, p.y));
                    }
                }
            }

            public void Dispose() { }
        }

        sealed class LiveSource : ICategorySource
        {
            readonly GroundwaterField m_Field;
            readonly CategoryLayer m_Natural;
            readonly GroundwaterWorks m_Works;

            public LiveSource(GroundwaterField field, CategoryLayer natural, GroundwaterWorks works)
            {
                m_Field = field;
                m_Natural = natural;
                m_Works = works;
            }

            public void FillTile(CategoryLayer layer, TileKey key, byte[] cells)
            {
                System.Array.Copy(m_Natural.GetTile(key.Level, key.X, key.Z), cells, cells.Length);
                bool settled = m_Works != null && m_Works.SettledCells > 0;
                if (m_Field.ActiveTiles == 0 && !settled)
                {
                    return;
                }

                int size = CategoryLayer.Size;
                int i0 = key.X * size, j0 = key.Z * size;
                for (int j = 0; j < size; j++)
                {
                    for (int i = 0; i < size; i++)
                    {
                        float2 p = layer.CellPosition(key.Level, math.min(i0 + i, layer.CellsX(key.Level) - 1), math.min(j0 + j, layer.CellsZ(key.Level) - 1));
                        int cell = m_Field.CellOf(p.x, p.y);
                        SettlementClass sunk = settled ? m_Works.ClassAt(cell) : SettlementClass.None;
                        if (sunk >= SettlementClass.Slight)
                        {
                            cells[j * size + i] = (byte)(sunk >= SettlementClass.Moderate ? GroundwaterClass.Subsided : GroundwaterClass.Sunk);
                        }
                        else if (m_Field.IsStored(cell))
                        {
                            cells[j * size + i] = (byte)m_Field.LayerClass(cell);
                        }
                    }
                }
            }

            // The natural layer outlives this one (it is shared by every rebuild).
            public void Dispose() { }
        }
    }
}
