using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Transit
{
    /// <summary>How a service area is changed (issue #423, <c>SetServiceAreaCommand</c>). Part of the command format: append only.</summary>
    public enum ServiceAreaEdit : byte
    {
        /// <summary>The whole municipality: the area is taken away, the service runs wherever the rules allow it.</summary>
        WholeMunicipality,

        /// <summary>Adds the cells inside a drawn polygon.</summary>
        AddPolygon,

        /// <summary>Adds the cells within a brush's circle.</summary>
        Paint,

        /// <summary>Takes away the cells within a brush's circle.</summary>
        Erase,
    }

    /// <summary>
    /// Where an on-demand service runs (issue #423; docs/TRANSIT.md "On-demand
    /// mobility"): a robotaxi operator's service area, drawn by the player as
    /// polygons and with a brush, kept as cells of <see cref="CellMetres"/>.
    /// A ride must start and end in it. A service with no area runs in the
    /// whole municipality; an area with no cells runs nowhere. Pure,
    /// deterministic (whole cells, sorted when written) and saved with the
    /// fleets (<see cref="OnDemandMobility.Write"/>).
    /// </summary>
    public sealed class ServiceArea
    {
        /// <summary>The side of a cell, metres.</summary>
        public const float CellMetres = 100f;

        /// <summary>Most cells an area holds (10 000 km²), and a save may.</summary>
        public const int MaxCells = 1 << 20;

        readonly HashSet<long> m_Cells = new HashSet<long>();

        /// <summary>Cells in the area.</summary>
        public int Count => m_Cells.Count;

        /// <summary>Changes whenever a cell comes or goes (for the map's outline).</summary>
        public uint Version { get; private set; }

        /// <summary>Square kilometres the area covers.</summary>
        public double SquareKm => m_Cells.Count * (double)CellMetres * CellMetres / 1_000_000.0;

        public static int CellOf(float metres) => (int)Math.Floor(metres / CellMetres);

        static long Key(int cx, int cz) => ((long)cx << 32) | (uint)cz;

        static (int cx, int cz) Unkey(long key) => ((int)(key >> 32), (int)(uint)key);

        public bool Contains(float x, float z) => !float.IsNaN(x) && !float.IsNaN(z) && m_Cells.Contains(Key(CellOf(x), CellOf(z)));

        public bool ContainsCell(int cx, int cz) => m_Cells.Contains(Key(cx, cz));

        bool Set(int cx, int cz, bool add)
        {
            long k = Key(cx, cz);
            if (add)
            {
                if (m_Cells.Count >= MaxCells || !m_Cells.Add(k)) return false;
            }
            else if (!m_Cells.Remove(k))
            {
                return false;
            }

            Version++;
            return true;
        }

        /// <summary>
        /// Adds (or with <paramref name="add"/> false takes away) every cell whose middle is
        /// inside the polygon (even-odd rule; at least three corners); the cells changed.
        /// </summary>
        public int Polygon(IReadOnlyList<(float x, float z)> corners, bool add = true)
        {
            if (corners == null || corners.Count < 3) return 0;
            float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
            foreach ((float _, float z) in corners)
            {
                minZ = Math.Min(minZ, z);
                maxZ = Math.Max(maxZ, z);
            }

            int changed = 0;
            var crossings = new List<float>();
            for (int cz = CellOf(minZ); cz <= CellOf(maxZ); cz++)
            {
                // Scan along the row through the cells' middles.
                float z = (cz + 0.5f) * CellMetres;
                crossings.Clear();
                for (int i = 0; i < corners.Count; i++)
                {
                    (float ax, float az) = corners[i];
                    (float bx, float bz) = corners[(i + 1) % corners.Count];
                    if ((az <= z) == (bz <= z)) continue;
                    crossings.Add(ax + (z - az) / (bz - az) * (bx - ax));
                }

                crossings.Sort();
                for (int k = 0; k + 1 < crossings.Count; k += 2)
                {
                    // Cells whose middle lies between the two crossings.
                    int from = (int)Math.Ceiling(crossings[k] / CellMetres - 0.5f), to = (int)Math.Floor(crossings[k + 1] / CellMetres - 0.5f);
                    for (int cx = from; cx <= to; cx++)
                    {
                        if (Set(cx, cz, add)) changed++;
                    }
                }
            }

            return changed;
        }

        /// <summary>Adds (or takes away) every cell whose middle is within <paramref name="radius"/> of (x, z); the cells changed.</summary>
        public int Brush(float x, float z, float radius, bool add)
        {
            if (!(radius > 0f)) return 0;
            int changed = 0;
            float r2 = radius * radius;
            for (int cz = CellOf(z - radius); cz <= CellOf(z + radius); cz++)
            {
                for (int cx = CellOf(x - radius); cx <= CellOf(x + radius); cx++)
                {
                    float dx = (cx + 0.5f) * CellMetres - x, dz = (cz + 0.5f) * CellMetres - z;
                    if (dx * dx + dz * dz <= r2 && Set(cx, cz, add)) changed++;
                }
            }

            return changed;
        }

        /// <summary>The cells, sorted (row by row as their keys go).</summary>
        public List<(int cx, int cz)> Cells()
        {
            var keys = new List<long>(m_Cells);
            keys.Sort();
            var cells = new List<(int, int)>(keys.Count);
            foreach (long k in keys) cells.Add(Unkey(k));
            return cells;
        }

        /// <summary>
        /// The area's edge for the map: the sides of its cells that border a cell outside,
        /// joined into straight runs, as segments (x0, z0, x1, z1), metres.
        /// </summary>
        public List<(float x0, float z0, float x1, float z1)> Outline()
        {
            // Unit edges by the line they lie on: (along X?, the line, which side of it the cell is, where along it).
            var unit = new List<(bool across, int line, bool side, int at)>();
            foreach ((int cx, int cz) in Cells())
            {
                if (!ContainsCell(cx, cz - 1)) unit.Add((true, cz, false, cx));
                if (!ContainsCell(cx, cz + 1)) unit.Add((true, cz + 1, true, cx));
                if (!ContainsCell(cx - 1, cz)) unit.Add((false, cx, false, cz));
                if (!ContainsCell(cx + 1, cz)) unit.Add((false, cx + 1, true, cz));
            }

            unit.Sort();
            var edges = new List<(float, float, float, float)>();
            for (int i = 0; i < unit.Count;)
            {
                (bool across, int line, bool side, int at) = unit[i];
                int end = at + 1;
                int j = i + 1;
                while (j < unit.Count && unit[j].across == across && unit[j].line == line && unit[j].side == side && unit[j].at == end)
                {
                    end++;
                    j++;
                }

                float l = line * CellMetres, a = at * CellMetres, b = end * CellMetres;
                edges.Add(across ? (a, l, b, l) : (l, a, l, b));
                i = j;
            }

            return edges;
        }

        public void Write(BinaryWriter w)
        {
            List<(int cx, int cz)> cells = Cells();
            w.Write(cells.Count);
            foreach ((int cx, int cz) in cells)
            {
                w.Write(cx);
                w.Write(cz);
            }
        }

        public static ServiceArea Read(BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > MaxCells) throw new InvalidDataException($"Service area: {n} cells is not a count a save holds.");
            var a = new ServiceArea();
            for (int i = 0; i < n; i++)
            {
                int cx = r.ReadInt32(), cz = r.ReadInt32();
                a.m_Cells.Add(Key(cx, cz));
            }

            a.Version = 1;
            return a;
        }
    }
}
