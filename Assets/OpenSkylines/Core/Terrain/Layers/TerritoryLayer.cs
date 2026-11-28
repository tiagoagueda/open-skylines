using OpenSkylines.Core.Territory;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>
    /// The map's territory layer (<see cref="TerrainMap.TerritoryCells"/>):
    /// one byte per 16 m cell, <see cref="TerritorySet.Governed"/> for the
    /// municipality the players govern, a neighbour's number for theirs, and
    /// <see cref="TerritorySet.Outside"/> past every boundary known. Real maps
    /// keep it as tiles made from OpenStreetMap's boundaries when imported;
    /// invented maps work it out from <see cref="TerritorySet.Default"/>;
    /// maps made before boundaries existed are governed everywhere. The
    /// scenario editor may redraw it; the changes save with the other layer changes.
    /// </summary>
    public static class TerritoryLayer
    {
        /// <summary>The territory layer value at a world position.</summary>
        public static byte At(TerrainMap map, float2 xz) => map.TerritoryCells.At(xz);

        /// <summary>
        /// Whether a world position is governed land: in the governed
        /// municipality, or in a neighbour a player or AI mayor governs
        /// (<see cref="NeighbourSet.Govern"/>, issue #305).
        /// </summary>
        public static bool IsGoverned(TerrainMap map, float2 xz) => NeighbourSession.IsGoverned(map, map.TerritoryCells.At(xz));

        /// <summary>
        /// Whether players may plan at a position: zone it, put it in a
        /// district, change its land-use plan. Only in the governed
        /// municipality, except in the scenario editor.
        /// </summary>
        public static bool MayPlan(TerrainMap map, float2 xz, bool inScenarioEditor) => inScenarioEditor || IsGoverned(map, xz);

        /// <summary>
        /// Redraws the territory within a radius: the scenario editor only.
        /// Returns the cells changed, or -1 when refused.
        /// </summary>
        public static int Paint(TerrainMap map, float2 centre, float radius, byte value, bool inScenarioEditor)
        {
            if (!inScenarioEditor || value > TerritorySet.LastNeighbour) return -1;
            return map.TerritoryCells.Paint(centre, radius, value);
        }

        /// <summary>The name to show for a layer value: the municipality's own, or null when it has none (invented maps).</summary>
        public static string NameOf(TerrainMap map, byte value)
        {
            Municipality m = value == TerritorySet.Outside ? null : map.Territory.Find(value);
            return m != null && !string.IsNullOrEmpty(m.Name) ? m.Name : null;
        }

        static readonly Color32[] s_Neighbours =
        {
            new Color32(0xC8, 0x7A, 0x4A, 170), new Color32(0x6F, 0x7F, 0xB8, 170), new Color32(0xB0, 0x6F, 0xA8, 170),
            new Color32(0x9A, 0x9A, 0x5A, 170), new Color32(0x5F, 0x9E, 0xA0, 170), new Color32(0xA8, 0x7F, 0x6F, 170),
        };

        /// <summary>How a territory value is drawn over the ground: the governed municipality lightly, each neighbour in a stronger colour of its own, nothing outside.</summary>
        public static Color32 Colour(byte value)
        {
            if (value == TerritorySet.Governed) return new Color32(0x4C, 0xAF, 0x50, 70);
            if (!TerritorySet.IsNeighbour(value)) return new Color32(0, 0, 0, 0);
            return s_Neighbours[(value - 2) % s_Neighbours.Length];
        }
    }

    /// <summary>Territory cells worked out from the municipalities' outlines (invented maps, and real ones while they are imported).</summary>
    public sealed class TerritorySource : ICategorySource
    {
        readonly TerritorySet m_Set;

        public TerritorySource(TerritorySet set) => m_Set = set;

        public void FillTile(CategoryLayer layer, TileKey key, byte[] cells)
        {
            int size = CategoryLayer.Size;
            double spacing = layer.CellSize * (double)(1 << key.Level);
            float2 origin = layer.Map.Min;
            m_Set.Fill(cells, size, size, origin.x + key.X * size * spacing, origin.y + key.Z * size * spacing, spacing);
        }

        public void Dispose()
        {
        }
    }
}
