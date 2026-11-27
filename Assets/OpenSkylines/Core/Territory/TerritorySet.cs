using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Territory
{
    /// <summary>A point of a boundary on the map, in metres: X east, Z north of the map's centre.</summary>
    public readonly struct BoundaryPoint : IEquatable<BoundaryPoint>
    {
        public readonly double X;
        public readonly double Z;

        public BoundaryPoint(double x, double z)
        {
            X = x;
            Z = z;
        }

        public bool Equals(BoundaryPoint other) => X == other.X && Z == other.Z;
        public override bool Equals(object obj) => obj is BoundaryPoint p && Equals(p);
        public override int GetHashCode() => X.GetHashCode() * 397 ^ Z.GetHashCode();
    }

    /// <summary>
    /// One municipality on the map: the governed one (number
    /// <see cref="TerritorySet.Governed"/>) or a neighbour. Its outline is a
    /// set of closed rings read even-odd, so holes (enclaves of another
    /// municipality) are rings too. Maps loaded from disk keep only the
    /// names: where each municipality is lies on the territory layer.
    /// </summary>
    public sealed class Municipality
    {
        /// <summary>Its value on the territory layer (1 for the governed one, 2 to 254 for neighbours).</summary>
        public byte Number;

        /// <summary>Its name as OpenStreetMap gives it (not translated); empty for invented maps.</summary>
        public string Name = string.Empty;

        /// <summary>The OpenStreetMap relation it came from, 0 when invented.</summary>
        public long OsmId;

        /// <summary>The OpenStreetMap admin_level it was read at, 0 when invented.</summary>
        public int AdminLevel;

        public readonly List<BoundaryPoint[]> Rings = new List<BoundaryPoint[]>();

        double m_MinX = double.MaxValue, m_MinZ = double.MaxValue, m_MaxX = double.MinValue, m_MaxZ = double.MinValue;

        public bool HasShape => Rings.Count > 0;

        public double MinX => m_MinX;
        public double MinZ => m_MinZ;
        public double MaxX => m_MaxX;
        public double MaxZ => m_MaxZ;

        /// <summary>Adds a closed ring (the last point may repeat the first, or not).</summary>
        public void AddRing(IReadOnlyList<BoundaryPoint> ring)
        {
            if (ring == null || ring.Count < 3) return;
            var copy = new BoundaryPoint[ring.Count];
            for (int i = 0; i < ring.Count; i++)
            {
                BoundaryPoint p = ring[i];
                copy[i] = p;
                m_MinX = Math.Min(m_MinX, p.X);
                m_MinZ = Math.Min(m_MinZ, p.Z);
                m_MaxX = Math.Max(m_MaxX, p.X);
                m_MaxZ = Math.Max(m_MaxZ, p.Z);
            }

            Rings.Add(copy);
        }

        /// <summary>Whether a point is inside the outline (even-odd over every ring). False without a shape.</summary>
        public bool Contains(double x, double z)
        {
            if (Rings.Count == 0 || x < m_MinX || x > m_MaxX || z < m_MinZ || z > m_MaxZ) return false;
            bool inside = false;
            foreach (BoundaryPoint[] ring in Rings)
            {
                for (int a = 0, b = ring.Length - 1; a < ring.Length; b = a++)
                {
                    BoundaryPoint p0 = ring[a], p1 = ring[b];
                    if ((p0.Z > z) != (p1.Z > z) && x < (p1.X - p0.X) * (z - p0.Z) / (p1.Z - p0.Z) + p0.X)
                    {
                        inside = !inside;
                    }
                }
            }

            return inside;
        }

        /// <summary>The shortest distance from a point to the outline's vertices (for picking the nearest municipality).</summary>
        public double DistanceTo(double x, double z)
        {
            double best = double.MaxValue;
            foreach (BoundaryPoint[] ring in Rings)
            {
                foreach (BoundaryPoint p in ring)
                {
                    double dx = p.X - x, dz = p.Z - z;
                    best = Math.Min(best, dx * dx + dz * dz);
                }
            }

            return Math.Sqrt(best);
        }

        /// <summary>The area inside the outline in square metres (shoelace, even-odd: holes count negative when wound the other way, so it is approximate for odd windings).</summary>
        public double Area()
        {
            double total = 0;
            foreach (BoundaryPoint[] ring in Rings)
            {
                double sum = 0;
                for (int a = 0, b = ring.Length - 1; a < ring.Length; b = a++)
                {
                    sum += (ring[b].X - ring[a].X) * (ring[b].Z + ring[a].Z);
                }

                total += sum * 0.5;
            }

            return Math.Abs(total);
        }
    }

    /// <summary>Where a map's territory came from.</summary>
    public enum TerritoryKind : byte
    {
        /// <summary>The whole map is the governed municipality: maps made before boundaries existed.</summary>
        Whole = 0,

        /// <summary>The boundary invented maps get: a municipality in the middle with four neighbours around it.</summary>
        Default = 1,

        /// <summary>Administrative boundaries read from OpenStreetMap.</summary>
        Imported = 2,
    }

    /// <summary>
    /// The municipalities on a map: the one the players govern and its
    /// neighbours. Which cell belongs to which lies on the map's territory
    /// layer (one byte per 16 m cell: <see cref="Outside"/>,
    /// <see cref="Governed"/> or a neighbour's number); this keeps what the
    /// numbers mean, and while a map is being made, the outlines the layer
    /// is filled from. Players act only inside the governed municipality
    /// (zoning, districts, changes to the land-use plan); the scenario editor
    /// may act anywhere and may redraw the layer.
    /// </summary>
    public sealed class TerritorySet
    {
        /// <summary>Name of the territory layer in a map.</summary>
        public const string LayerName = "territory";

        /// <summary>Territory cells are this many terrain cells wide, like the land-use plan and districts (16 m on the default grid).</summary>
        public const int CellFactor = 2;

        /// <summary>The layer's value for land in no known municipality (open sea, or past the boundaries read).</summary>
        public const byte Outside = 0;

        /// <summary>The layer's value for the governed municipality.</summary>
        public const byte Governed = 1;

        /// <summary>The highest neighbour number (255 is the layer's "not overridden" mark).</summary>
        public const byte LastNeighbour = 254;

        public TerritoryKind Kind;

        /// <summary>The ISO 3166-1 code of the country, when known ("PT").</summary>
        public string Country = string.Empty;

        /// <summary>The OpenStreetMap admin_level the municipalities were read at, 0 when invented.</summary>
        public int AdminLevel;

        /// <summary>Credit for the boundaries' source, null when invented.</summary>
        public string Attribution;

        readonly SortedDictionary<byte, Municipality> m_ByNumber = new SortedDictionary<byte, Municipality>();

        public int Count => m_ByNumber.Count;

        /// <summary>Every municipality, the governed one first, then the neighbours by number.</summary>
        public IEnumerable<Municipality> All => m_ByNumber.Values;

        public Municipality Find(byte number) => m_ByNumber.TryGetValue(number, out Municipality m) ? m : null;

        /// <summary>The governed municipality (null only for an empty set).</summary>
        public Municipality GovernedMunicipality => Find(Governed);

        /// <summary>Whether a layer value is a neighbouring municipality.</summary>
        public static bool IsNeighbour(byte value) => value > Governed && value <= LastNeighbour;

        /// <summary>Adds or replaces a municipality by its number.</summary>
        public void Add(Municipality municipality)
        {
            if (municipality == null) throw new ArgumentNullException(nameof(municipality));
            if (municipality.Number == Outside || municipality.Number > LastNeighbour)
            {
                throw new ArgumentOutOfRangeException(nameof(municipality), "A municipality's number is 1 to 254.");
            }

            m_ByNumber[municipality.Number] = municipality;
        }

        /// <summary>Whether every municipality has an outline, so the layer can be filled from them.</summary>
        public bool HasShapes
        {
            get
            {
                if (Kind == TerritoryKind.Whole || m_ByNumber.Count == 0) return false;
                foreach (Municipality m in m_ByNumber.Values)
                {
                    if (!m.HasShape) return false;
                }

                return true;
            }
        }

        /// <summary>The whole map governed, with no neighbours: what maps made before boundaries get.</summary>
        public static TerritorySet Whole()
        {
            var set = new TerritorySet { Kind = TerritoryKind.Whole };
            set.Add(new Municipality { Number = Governed });
            return set;
        }

        /// <summary>The land left to the neighbours around an invented map's municipality: 15 % of the shorter side, between 250 m and 4 km.</summary>
        public static double DefaultMargin(double width, double length)
        {
            double margin = Math.Min(width, length) * 0.15;
            return Math.Max(Math.Min(margin, 4000.0), Math.Min(250.0, Math.Min(width, length) * 0.25));
        }

        /// <summary>
        /// The territory an invented map gets: the governed municipality is the
        /// map less a margin all round (<see cref="DefaultMargin"/>) with its
        /// corners cut, and four neighbours (north, east, south, west, numbered
        /// 2 to 5) share the rest. The same for the same size, so it needs no storing.
        /// </summary>
        public static TerritorySet Default(double width, double length)
        {
            var set = new TerritorySet { Kind = TerritoryKind.Default };
            double hw = width * 0.5, hl = length * 0.5;
            double m = DefaultMargin(width, length);
            double x = Math.Max(hw - m, hw * 0.25), z = Math.Max(hl - m, hl * 0.25);
            double cut = Math.Min(x, z) * 0.3;
            var governed = new Municipality { Number = Governed };
            governed.AddRing(new[]
            {
                new BoundaryPoint(-x + cut, -z), new BoundaryPoint(x - cut, -z), new BoundaryPoint(x, -z + cut), new BoundaryPoint(x, z - cut),
                new BoundaryPoint(x - cut, z), new BoundaryPoint(-x + cut, z), new BoundaryPoint(-x, z - cut), new BoundaryPoint(-x, -z + cut),
            });
            set.Add(governed);

            // Wedges from the centre past the corners; the governed municipality is drawn over them.
            double r = (width + length) * 2.0;
            var o = new BoundaryPoint(0, 0);
            BoundaryPoint nw = new BoundaryPoint(-r, r), ne = new BoundaryPoint(r, r), se = new BoundaryPoint(r, -r), sw = new BoundaryPoint(-r, -r);
            BoundaryPoint[][] wedges = { new[] { o, nw, ne }, new[] { o, ne, se }, new[] { o, se, sw }, new[] { o, sw, nw } };
            for (int i = 0; i < wedges.Length; i++)
            {
                var neighbour = new Municipality { Number = (byte)(Governed + 1 + i) };
                neighbour.AddRing(wedges[i]);
                set.Add(neighbour);
            }

            return set;
        }

        /// <summary>
        /// The layer value at a point from the outlines: the governed
        /// municipality wins where outlines overlap, then neighbours by number.
        /// The whole map is governed for <see cref="TerritoryKind.Whole"/>.
        /// </summary>
        public byte ValueAt(double x, double z)
        {
            if (Kind == TerritoryKind.Whole) return Governed;
            foreach (Municipality m in m_ByNumber.Values)
            {
                if (m.Contains(x, z)) return m.Number;
            }

            return Outside;
        }

        /// <summary>
        /// Fills a block of cells from the outlines, row by row:
        /// cells[j * columns + i] is the value at (x0 + i * step, z0 + j * step).
        /// </summary>
        public void Fill(byte[] cells, int columns, int rows, double x0, double z0, double step)
        {
            if (Kind == TerritoryKind.Whole)
            {
                for (int k = 0; k < columns * rows; k++) cells[k] = Governed;
                return;
            }

            for (int k = 0; k < columns * rows; k++) cells[k] = Outside;
            double x1 = x0 + (columns - 1) * step, z1 = z0 + (rows - 1) * step;

            // Neighbours from the highest number down, the governed municipality last, so it wins where they overlap.
            var order = new List<Municipality>(m_ByNumber.Values);
            order.Reverse();
            var crossings = new List<double>();
            foreach (Municipality m in order)
            {
                if (!m.HasShape || m.MaxX < x0 || m.MinX > x1 || m.MaxZ < z0 || m.MinZ > z1) continue;
                for (int j = 0; j < rows; j++)
                {
                    double z = z0 + j * step;
                    if (z < m.MinZ || z > m.MaxZ) continue;
                    crossings.Clear();
                    foreach (BoundaryPoint[] ring in m.Rings)
                    {
                        for (int a = 0, b = ring.Length - 1; a < ring.Length; b = a++)
                        {
                            BoundaryPoint p0 = ring[a], p1 = ring[b];
                            if ((p0.Z > z) != (p1.Z > z)) crossings.Add((p1.X - p0.X) * (z - p0.Z) / (p1.Z - p0.Z) + p0.X);
                        }
                    }

                    if (crossings.Count < 2) continue;
                    crossings.Sort();
                    for (int k = 0; k + 1 < crossings.Count; k += 2)
                    {
                        int i0 = Math.Max(0, (int)Math.Ceiling((crossings[k] - x0) / step));
                        int i1 = Math.Min(columns - 1, (int)Math.Floor((crossings[k + 1] - x0) / step));
                        for (int i = i0; i <= i1; i++) cells[j * columns + i] = m.Number;
                    }
                }
            }
        }
    }
}
