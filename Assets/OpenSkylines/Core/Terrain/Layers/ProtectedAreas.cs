using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>
    /// The map's protected areas (issue #118; <see cref="TerrainMap.ProtectedCells"/>):
    /// one byte per 16 m cell holding <see cref="ProtectedKind"/> bits. Real
    /// maps get it from OpenStreetMap when imported; the scenario editor paints
    /// it (the <c>protected</c> console command); changes save with the map's
    /// other layer changes. Zoning and placement read it through
    /// <see cref="ProtectedAreaRules"/>: zoning is checked everywhere, placing
    /// buildings outside the scenario editor.
    /// </summary>
    public static class ProtectedAreas
    {
        /// <summary>The kinds of protection at a world position.</summary>
        public static ProtectedKind At(TerrainMap map, float2 xz) => (ProtectedKind)map.ProtectedCells.At(xz);

        /// <summary>Why a zone may not be painted at a point (English, marked for translation), or null.</summary>
        public static string ZoneRefusal(TerrainMap map, string zoneGroup, float2 xz)
        {
            ProtectedKind kinds = At(map, xz);
            return kinds == ProtectedKind.None ? null : ProtectedAreaRules.ZoneRefusal(kinds, zoneGroup);
        }

        /// <summary>
        /// Why a building may not be put at a point (English, marked for
        /// translation), or null. The scenario editor may build anywhere: it
        /// sets the scene the rules then apply to.
        /// </summary>
        public static string BuildingRefusal(TerrainMap map, float2 xz, ProtectedBuilding building, bool inScenarioEditor)
        {
            if (inScenarioEditor || map == null) return null;
            ProtectedKind kinds = At(map, xz);
            return kinds == ProtectedKind.None ? null : ProtectedAreaRules.BuildingRefusal(kinds, building);
        }

        /// <summary>
        /// Adds a kind to (or with <paramref name="add"/> false, takes it off)
        /// the cells within a radius: the scenario editor only, since in a
        /// game protection is the law's (politics later). Zoning the new
        /// protection refuses is cleared; standing buildings stay. Returns the
        /// cells changed, or -1 when refused.
        /// </summary>
        public static int Paint(TerrainMap map, float2 centre, float radius, ProtectedKind kind, bool add, bool inScenarioEditor)
        {
            if (!inScenarioEditor || kind == ProtectedKind.None || ((byte)kind & ~(byte)AllKinds) != 0) return -1;
            CategoryLayer layer = map.ProtectedCells;
            int2 lo = math.max((int2)math.floor((centre - radius - map.Definition.Min) / layer.CellSize), 0);
            int2 hi = math.min((int2)math.ceil((centre + radius - map.Definition.Min) / layer.CellSize), new int2(layer.CellsX(0) - 1, layer.CellsZ(0) - 1));

            // Cells grouped by their new value, so each group is one SetCells (deterministic order: by value, then Z, then X).
            var byValue = new SortedDictionary<byte, List<int2>>();
            for (int j = lo.y; j <= hi.y; j++)
            {
                for (int i = lo.x; i <= hi.x; i++)
                {
                    if (math.distance(layer.CellPosition(0, i, j), centre) > radius) continue;
                    byte now = layer.Get(0, i, j);
                    byte next = add ? (byte)(now | (byte)kind) : (byte)(now & ~(byte)kind);
                    if (next == now) continue;
                    if (!byValue.TryGetValue(next, out List<int2> cells)) byValue[next] = cells = new List<int2>();
                    cells.Add(new int2(i, j));
                }
            }

            int changed = 0;
            foreach (KeyValuePair<byte, List<int2>> pair in byValue)
            {
                changed += layer.SetCells(pair.Value, pair.Key);
            }

            if (changed > 0 && add)
            {
                float2 pad = new float2(layer.CellSize);
                OpenSkylines.Core.Zoning.ZoningMap.ClearDisallowed(map, new float4(centre - radius - pad, centre + radius + pad));
            }

            return changed;
        }

        /// <summary>Every kind's bit.</summary>
        public const ProtectedKind AllKinds = ProtectedKind.Heritage | ProtectedKind.Nature | ProtectedKind.FloodPlain;

        /// <summary>How a kind is drawn in the legend.</summary>
        public static Color32 Colour(ProtectedKind kind) => kind switch
        {
            ProtectedKind.Heritage => new Color32(0xC0, 0x7A, 0x2E, 170),
            ProtectedKind.Nature => new Color32(0x2E, 0x8B, 0x3E, 170),
            ProtectedKind.FloodPlain => new Color32(0x3A, 0x7B, 0xD5, 150),
            _ => new Color32(0, 0, 0, 0),
        };

        /// <summary>
        /// How a cell is drawn over the ground: the strictest kind it has
        /// (nature, then heritage, then flood plain), nothing where it has none.
        /// </summary>
        public static Color32 CellColour(byte value)
        {
            var kinds = (ProtectedKind)value;
            if ((kinds & ProtectedKind.Nature) != 0) return Colour(ProtectedKind.Nature);
            if ((kinds & ProtectedKind.Heritage) != 0) return Colour(ProtectedKind.Heritage);
            if ((kinds & ProtectedKind.FloodPlain) != 0) return Colour(ProtectedKind.FloodPlain);
            return new Color32(0, 0, 0, 0);
        }
    }
}
