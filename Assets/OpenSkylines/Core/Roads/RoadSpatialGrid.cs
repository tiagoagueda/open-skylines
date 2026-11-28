using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Roads
{
    /// <summary>
    /// A grid of boxes on the map's ground plane (x and z), each under a key:
    /// the road editor's spatial index for nodes (a point's box) and segments
    /// (their curves' bounds), so a lookup asks only the boxes near it instead
    /// of every road (issue #566; docs/PERFORMANCE.md). It only narrows the
    /// search: a query gives every key whose box meets the query box (edges
    /// included), and the caller tests each as a full scan would. Keys come
    /// back in ascending order, so with ties broken to the lower key
    /// (<see cref="Nearer"/>) the answer is the scan's. Boxes too large for
    /// the grid are kept apart and tested at every query; a box that is not
    /// finite meets every query (the caller's own test then decides).
    /// </summary>
    public sealed class RoadSpatialGrid
    {
        /// <summary>Side of a cell, metres: about a city block, a few streets each.</summary>
        public const float DefaultCell = 64f;

        /// <summary>A box spanning more cells than this is kept with the large ones.</summary>
        public const int MaxCellsPerBox = 256;

        readonly struct Box
        {
            public readonly float MinX, MinZ, MaxX, MaxZ;
            public readonly bool Large;

            /// <summary>Not a finite box (or turned inside out): it meets every query, so nothing the scan finds is left out.</summary>
            public readonly bool Bad;

            public Box(float minX, float minZ, float maxX, float maxZ, bool large, bool bad)
            {
                MinX = minX;
                MinZ = minZ;
                MaxX = maxX;
                MaxZ = maxZ;
                Large = large;
                Bad = bad;
            }
        }

        readonly float m_Cell;
        readonly Dictionary<long, List<int>> m_Cells = new Dictionary<long, List<int>>();
        readonly Dictionary<int, Box> m_Boxes = new Dictionary<int, Box>();
        readonly HashSet<int> m_Large = new HashSet<int>();
        readonly HashSet<int> m_Seen = new HashSet<int>();

        public RoadSpatialGrid(float cell = DefaultCell) => m_Cell = cell > 0f && !float.IsInfinity(cell) ? cell : DefaultCell;

        /// <summary>Boxes held.</summary>
        public int Count => m_Boxes.Count;

        public bool Contains(int key) => m_Boxes.ContainsKey(key);

        public void Clear()
        {
            m_Cells.Clear();
            m_Boxes.Clear();
            m_Large.Clear();
        }

        /// <summary>Adds a point (a node).</summary>
        public void Add(int key, float x, float z) => Add(key, x, z, x, z);

        /// <summary>Adds a box, or moves the key's box there.</summary>
        public void Add(int key, float minX, float minZ, float maxX, float maxZ)
        {
            Remove(key);
            bool finite = Finite(minX) && Finite(minZ) && Finite(maxX) && Finite(maxZ) && minX <= maxX && minZ <= maxZ;
            bool large = !finite || Span(minX, maxX) * Span(minZ, maxZ) > MaxCellsPerBox;
            m_Boxes[key] = new Box(minX, minZ, maxX, maxZ, large, !finite);
            if (large)
            {
                m_Large.Add(key);
                return;
            }

            int x0 = CellOf(minX), x1 = CellOf(maxX), z0 = CellOf(minZ), z1 = CellOf(maxZ);
            for (int x = x0; x <= x1; x++)
            {
                for (int z = z0; z <= z1; z++)
                {
                    long cell = Key(x, z);
                    if (!m_Cells.TryGetValue(cell, out List<int> list)) m_Cells[cell] = list = new List<int>();
                    list.Add(key);
                }
            }
        }

        /// <summary>Removes the key's box; false when it had none.</summary>
        public bool Remove(int key)
        {
            if (!m_Boxes.TryGetValue(key, out Box box)) return false;
            m_Boxes.Remove(key);
            if (box.Large)
            {
                m_Large.Remove(key);
                return true;
            }

            int x0 = CellOf(box.MinX), x1 = CellOf(box.MaxX), z0 = CellOf(box.MinZ), z1 = CellOf(box.MaxZ);
            for (int x = x0; x <= x1; x++)
            {
                for (int z = z0; z <= z1; z++)
                {
                    long cell = Key(x, z);
                    if (!m_Cells.TryGetValue(cell, out List<int> list)) continue;
                    list.Remove(key);
                    if (list.Count == 0) m_Cells.Remove(cell);
                }
            }

            return true;
        }

        /// <summary>
        /// Every key whose box meets the query box, edges included, in
        /// ascending order (and every large box's), into <paramref name="into"/>
        /// (cleared first). A query box that is not finite gives every key.
        /// </summary>
        public void Query(float minX, float minZ, float maxX, float maxZ, List<int> into)
        {
            into.Clear();
            m_Seen.Clear();
            bool finite = Finite(minX) && Finite(minZ) && Finite(maxX) && Finite(maxZ);
            long cells = finite ? Span(minX, maxX) * Span(minZ, maxZ) : long.MaxValue;
            if (cells > m_Cells.Count)
            {
                // A query wider than the grid: every box is as quick to test.
                foreach (KeyValuePair<int, Box> pair in m_Boxes)
                {
                    if (!finite || Meets(pair.Value, minX, minZ, maxX, maxZ)) into.Add(pair.Key);
                }
            }
            else
            {
                int x0 = CellOf(minX), x1 = CellOf(maxX), z0 = CellOf(minZ), z1 = CellOf(maxZ);
                for (int x = x0; x <= x1; x++)
                {
                    for (int z = z0; z <= z1; z++)
                    {
                        if (!m_Cells.TryGetValue(Key(x, z), out List<int> list)) continue;
                        foreach (int key in list)
                        {
                            if (m_Seen.Add(key) && Meets(m_Boxes[key], minX, minZ, maxX, maxZ)) into.Add(key);
                        }
                    }
                }

                foreach (int key in m_Large)
                {
                    if (Meets(m_Boxes[key], minX, minZ, maxX, maxZ)) into.Add(key);
                }
            }

            into.Sort();
        }

        /// <summary>
        /// Whether a candidate at squared distance <paramref name="distance"/> beats the best so far:
        /// nearer, or as near with the lower key. The road editor's nearest-node and nearest-segment
        /// searches use it with and without the grid, so both give the same answer.
        /// </summary>
        public static bool Nearer(float distance, int key, float bestDistance, int bestKey, bool hasBest) =>
            !hasBest || distance < bestDistance || (distance == bestDistance && key < bestKey);

        static bool Meets(in Box b, float minX, float minZ, float maxX, float maxZ) =>
            b.Bad || (b.MinX <= maxX && minX <= b.MaxX && b.MinZ <= maxZ && minZ <= b.MaxZ);

        static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        int CellOf(float v)
        {
            double c = Math.Floor(v / (double)m_Cell);
            return c < int.MinValue / 2 ? int.MinValue / 2 : c > int.MaxValue / 2 ? int.MaxValue / 2 : (int)c;
        }

        long Span(float min, float max) => Finite(min) && Finite(max) ? Math.Max(1L, (long)CellOf(max) - CellOf(min) + 1) : long.MaxValue / 4;

        static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;
    }
}
