using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>
    /// Things at points of the map, found again by distance, and the number
    /// layer cells near them (for map modes that only colour the places they
    /// have something to say about). Answers come in the order the things
    /// were added, so the same city always gives the same map.
    /// </summary>
    public sealed class SpotGrid<T>
    {
        readonly Dictionary<(int, int), List<int>> m_Cells = new Dictionary<(int, int), List<int>>();
        readonly List<(float x, float z, T item)> m_Items = new List<(float, float, T)>();
        readonly float m_Cell;

        public SpotGrid(float cellMetres) => m_Cell = Math.Max(1f, cellMetres);

        public int Count => m_Items.Count;

        public void Add(float x, float z, T item)
        {
            var key = ((int)Math.Floor(x / m_Cell), (int)Math.Floor(z / m_Cell));
            if (!m_Cells.TryGetValue(key, out List<int> list)) m_Cells[key] = list = new List<int>();
            list.Add(m_Items.Count);
            m_Items.Add((x, z, item));
        }

        /// <summary>Calls <paramref name="visit"/> for every thing within <paramref name="radius"/> metres of a point.</summary>
        public void Within(float x, float z, float radius, Action<T> visit)
        {
            int reach = (int)Math.Ceiling(radius / m_Cell);
            int cx = (int)Math.Floor(x / m_Cell), cz = (int)Math.Floor(z / m_Cell);
            float r2 = radius * radius;
            for (int i = cx - reach; i <= cx + reach; i++)
            {
                for (int j = cz - reach; j <= cz + reach; j++)
                {
                    if (!m_Cells.TryGetValue((i, j), out List<int> list)) continue;
                    foreach (int index in list)
                    {
                        (float px, float pz, T item) = m_Items[index];
                        if ((px - x) * (px - x) + (pz - z) * (pz - z) <= r2) visit(item);
                    }
                }
            }
        }

        /// <summary>
        /// Clears a layer and sets every cell within <paramref name="radius"/>
        /// metres of one of these points to <paramref name="valueAt"/> its
        /// position (the cell under a point always, however small the radius).
        /// Returns how many cells were given a value.
        /// </summary>
        public int PaintNear(NumberLayer layer, float radius, Func<float, float, float> valueAt)
        {
            if (layer == null) throw new ArgumentNullException(nameof(layer));
            layer.Clear();
            var cells = new HashSet<(int, int)>();
            var order = new List<(int i, int j)>();
            int reach = (int)Math.Ceiling(radius / layer.CellSize);
            foreach ((float x, float z, T _) in m_Items)
            {
                layer.CellOf(x, z, out int ci, out int cj);
                for (int di = -reach; di <= reach; di++)
                {
                    for (int dj = -reach; dj <= reach; dj++)
                    {
                        int i = ci + di, j = cj + dj;
                        if (i < 0 || j < 0 || i >= layer.CellsX || j >= layer.CellsZ) continue;
                        float dx = layer.CellX(i) - x, dz = layer.CellZ(j) - z;
                        if ((di != 0 || dj != 0) && dx * dx + dz * dz > radius * radius) continue;
                        if (cells.Add((i, j))) order.Add((i, j));
                    }
                }
            }

            int painted = 0;
            foreach ((int i, int j) in order)
            {
                float value = valueAt(layer.CellX(i), layer.CellZ(j));
                if (value == 0f) continue;
                layer.Set(i, j, value);
                painted++;
            }

            layer.Flush();
            return painted;
        }
    }
}
