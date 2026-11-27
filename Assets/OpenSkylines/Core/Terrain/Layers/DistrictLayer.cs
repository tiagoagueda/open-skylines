using System.Collections.Generic;
using OpenSkylines.Core.Districts;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>
    /// The map's district layer (<see cref="TerrainMap.DistrictCells"/>): one
    /// byte per 16 m cell, the number of the district the place is in, 0 for
    /// none. The names and colours are the map's <see cref="DistrictSet"/>.
    /// Painting goes through the district commands; this does the work and
    /// the reading: where each district is, and what stands and lives in it.
    /// </summary>
    public static class DistrictLayer
    {
        /// <summary>Where a district is on the map: how many cells, their bounds, and a cell of its own near its middle for its name.</summary>
        public struct Shape
        {
            public int Cells;
            public float2 Min;
            public float2 Max;

            /// <summary>The district's cell nearest its centre of mass (inside the district even when it is not convex).</summary>
            public float2 LabelAt;
        }

        /// <summary>
        /// Paints district <paramref name="id"/> (or <see cref="DistrictSet.None"/>
        /// to take land out of every district) within a radius. Districts lie
        /// inside the governed municipality, so a district is painted only on
        /// its cells (<see cref="TerritoryLayer"/>); land comes out of districts
        /// anywhere. Returns the cells changed, or -1 when no district has that number.
        /// </summary>
        public static int Paint(TerrainMap map, float2 centre, float radius, byte id)
        {
            if (id == DistrictSet.None)
            {
                return map.DistrictCells.Paint(centre, radius, id);
            }

            if (!map.Districts.Contains(id))
            {
                return -1;
            }

            return map.DistrictCells.Paint(centre, radius, id, p => TerritoryLayer.IsGoverned(map, p));
        }

        /// <summary>Takes every cell of a district out of it. Returns the cells changed.</summary>
        public static int Clear(CategoryLayer layer, byte id)
        {
            var cells = new List<int2>();
            foreach (KeyValuePair<int2, byte[]> tile in layer.Overrides)
            {
                byte[] values = tile.Value;
                for (int k = 0; k < values.Length; k++)
                {
                    if (values[k] == id)
                    {
                        cells.Add(CellOf(tile.Key, k));
                    }
                }
            }

            return cells.Count == 0 ? 0 : layer.SetCells(cells, DistrictSet.None);
        }

        /// <summary>The district at a world position (0 for none).</summary>
        public static byte At(TerrainMap map, float2 xz) => map.DistrictCells.At(xz);

        /// <summary>Where every district with at least one cell is, by number.</summary>
        public static Dictionary<byte, Shape> Shapes(CategoryLayer layer)
        {
            var sums = new Dictionary<byte, (int cells, double x, double z, float2 min, float2 max)>();
            foreach (KeyValuePair<int2, byte[]> tile in layer.Overrides)
            {
                byte[] values = tile.Value;
                for (int k = 0; k < values.Length; k++)
                {
                    byte v = values[k];
                    if (v == DistrictSet.None || v == CategoryLayer.NotOverridden) continue;
                    int2 c = CellOf(tile.Key, k);
                    float2 p = layer.CellPosition(0, c.x, c.y);
                    if (sums.TryGetValue(v, out var s))
                    {
                        sums[v] = (s.cells + 1, s.x + p.x, s.z + p.y, math.min(s.min, p), math.max(s.max, p));
                    }
                    else
                    {
                        sums[v] = (1, (double)p.x, (double)p.y, p, p);
                    }
                }
            }

            var shapes = new Dictionary<byte, Shape>();
            var best = new Dictionary<byte, float>();
            foreach (var e in sums)
            {
                shapes[e.Key] = new Shape { Cells = e.Value.cells, Min = e.Value.min, Max = e.Value.max };
                best[e.Key] = float.MaxValue;
            }

            // The cell nearest each centre of mass, so a name never sits outside its district.
            foreach (KeyValuePair<int2, byte[]> tile in layer.Overrides)
            {
                byte[] values = tile.Value;
                for (int k = 0; k < values.Length; k++)
                {
                    byte v = values[k];
                    if (!sums.TryGetValue(v, out var s)) continue;
                    int2 c = CellOf(tile.Key, k);
                    float2 p = layer.CellPosition(0, c.x, c.y);
                    float d = math.distancesq(p, new float2((float)(s.x / s.cells), (float)(s.z / s.cells)));
                    if (d < best[v])
                    {
                        best[v] = d;
                        Shape shape = shapes[v];
                        shape.LabelAt = p;
                        shapes[v] = shape;
                    }
                }
            }

            return shapes;
        }

        /// <summary>
        /// Counts, by district, the households and their members (at their
        /// homes), the buildings with their homes and jobs (at their
        /// footprints' centres, demolition sites left out) and the cells of
        /// each district. Main thread; a pass over every household and building.
        /// </summary>
        public static DistrictTally Count(EntityManager em, TerrainMap map)
        {
            var tally = new DistrictTally();
            CategoryLayer layer = map.DistrictCells;
            foreach (KeyValuePair<byte, Shape> s in Shapes(layer))
            {
                tally.AddCells(s.Key, s.Value.Cells);
            }

            using (EntityQuery households = em.CreateEntityQuery(ComponentType.ReadOnly<Household>(), ComponentType.ReadOnly<Person>()))
            using (NativeArray<Entity> entities = households.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    Household h = em.GetComponentData<Household>(e);
                    if (h.IsHomeless) continue;
                    tally.AddHousehold(layer.At(h.HomePosition.xz), em.GetBuffer<Person>(e, true).Length);
                }
            }

            using (EntityQuery buildings = em.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>() },
                None = new[] { ComponentType.ReadOnly<UnderDemolition>() },
            }))
            using (NativeArray<Entity> entities = buildings.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    Building b = em.GetComponentData<Building>(e);
                    tally.AddBuilding(layer.At(b.Footprint.Centre), b.Homes, b.Jobs, em.HasComponent<UnderConstruction>(e));
                }
            }

            return tally;
        }

        /// <summary>How a district layer value is drawn over the ground: its district's colour, nothing for none or a number no district has.</summary>
        public static Color32 Colour(DistrictSet districts, byte value)
        {
            District d = value == DistrictSet.None ? null : districts.Find(value);
            if (d == null) return new Color32(0, 0, 0, 0);
            return new Color32((byte)(d.Colour >> 16), (byte)(d.Colour >> 8), (byte)d.Colour, 255);
        }

        static int2 CellOf(int2 tile, int index) =>
            new int2((tile.x << HeightTile.Shift) + (index & HeightTile.Mask), (tile.y << HeightTile.Shift) + (index >> HeightTile.Shift));
    }
}
