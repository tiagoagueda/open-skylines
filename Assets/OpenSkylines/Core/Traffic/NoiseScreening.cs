using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>
    /// A noise wall: a straight panel from (X0, Z0) to (X1, Z1) whose top is
    /// at Top0 and Top1 metres above sea level at its ends (issue #111).
    /// Roads and railways carry them along their edges
    /// (<c>CrossSection.NoiseWalls</c>); curved edges are cut into several.
    /// </summary>
    public struct NoiseWall
    {
        public float X0, Z0, X1, Z1;
        public float Top0, Top1;

        public NoiseWall(float x0, float z0, float top0, float x1, float z1, float top1)
        {
            X0 = x0;
            Z0 = z0;
            Top0 = top0;
            X1 = x1;
            Z1 = z1;
            Top1 = top1;
        }
    }

    /// <summary>
    /// What stands between traffic and the people who hear it (issue #111):
    /// the ground's shape (hills, cuttings, embankments) and noise walls. For
    /// a source on a noise line and a listener it finds the edge that cuts
    /// the line of sight deepest, in the vertical plane through both, and
    /// takes the barrier insertion loss of its path difference (ISO 9613-2):
    /// D = 10 log10(3 + 20 δ / λ), δ the detour over the edge (source to edge
    /// to listener, less the straight line), λ = 0.68 m (500 Hz, where road
    /// noise's A-weighted energy is), at most <see cref="MaxDb"/>; 0 while
    /// the listener can see the source. A 3 m wall beside a street takes
    /// about 10 to 12 dB from a house 30 m behind it.
    ///
    /// The source is <see cref="SourceHeight"/> over the road (or over the
    /// ground for lines without heights), the listener
    /// <see cref="ListenerHeight"/> over the ground (the height of the EU's
    /// strategic noise maps). The ground is read from a height function
    /// through a cache of <see cref="HeightCell"/> m samples, kept until
    /// <see cref="InvalidateTerrain"/>. Bounded: per line, the walls within
    /// <see cref="WallReach"/> of it are picked once and the ground is
    /// skipped outright where nothing in the line's reach rises above the
    /// lowest the sound path can be; per cell, at most
    /// <see cref="MaxGroundSamples"/> ground samples along the path.
    ///
    /// Plain C#, deterministic: a pure function of the walls, the ground and
    /// its arguments (the cache holds the same values whatever order it is filled in).
    /// </summary>
    public sealed class NoiseScreening : INoiseLineAttenuation
    {
        /// <summary>Height of the sound source over the road (tyres and engines together), metres.</summary>
        public const float SourceHeight = 0.5f;

        /// <summary>Height the noise is heard at over the ground (Directive 2002/49/EC maps at 4 m), metres.</summary>
        public const float ListenerHeight = 4f;

        /// <summary>Wavelength the insertion loss is taken at (500 Hz), metres.</summary>
        public const float Wavelength = 0.68f;

        /// <summary>ISO 9613-2's C2 with ground reflections taken into account.</summary>
        public const float C2 = 20f;

        /// <summary>Most a single diffracting edge takes away (ISO 9613-2), dB.</summary>
        public const float MaxDb = 20f;

        /// <summary>Walls farther than this from a line are not looked at for it, metres.</summary>
        public const float WallReach = 50f;

        /// <summary>Spacing of the cached ground samples, metres.</summary>
        public const float HeightCell = 4f;

        /// <summary>Most ground samples taken along one path.</summary>
        public const int MaxGroundSamples = 12;

        /// <summary>Ground samples near the source (embankment shoulders, cutting tops), metres from it.</summary>
        static readonly float[] NearSource = { 2f, 5f, 8f, 12f };

        const int TileShift = 6, TileSize = 1 << TileShift, TileMask = TileSize - 1;
        const float WallCell = 64f;

        sealed class HeightTile
        {
            public readonly float[] Heights = new float[TileSize * TileSize];
            public float Min, Max;
        }

        readonly Func<float, float, float> m_Ground;
        readonly Dictionary<long, HeightTile> m_Tiles = new Dictionary<long, HeightTile>();
        long m_LastKey = long.MinValue;
        HeightTile m_LastTile;

        readonly List<NoiseWall> m_Walls = new List<NoiseWall>();
        readonly Dictionary<long, List<int>> m_WallCells = new Dictionary<long, List<int>>();
        int[] m_WallStamp = Array.Empty<int>();
        int m_Stamp;

        // The line being worked on.
        readonly List<int> m_Candidates = new List<int>();
        NoiseLine m_Line;
        bool m_HasLine, m_GroundMatters;

        /// <param name="ground">Ground height at (x, z), metres; null for flat ground at 0 (walls only).</param>
        public NoiseScreening(Func<float, float, float> ground)
        {
            m_Ground = ground;
        }

        /// <summary>The walls now standing.</summary>
        public IReadOnlyList<NoiseWall> Walls => m_Walls;

        /// <summary>Puts up these walls in place of the ones before, in the given (deterministic) order.</summary>
        public void SetWalls(IEnumerable<NoiseWall> walls)
        {
            m_Walls.Clear();
            m_WallCells.Clear();
            if (walls != null) m_Walls.AddRange(walls);
            for (int w = 0; w < m_Walls.Count; w++)
            {
                NoiseWall wall = m_Walls[w];
                int i0 = Cell(Math.Min(wall.X0, wall.X1)), i1 = Cell(Math.Max(wall.X0, wall.X1));
                int j0 = Cell(Math.Min(wall.Z0, wall.Z1)), j1 = Cell(Math.Max(wall.Z0, wall.Z1));
                for (int j = j0; j <= j1; j++)
                {
                    for (int i = i0; i <= i1; i++)
                    {
                        long key = Key(i, j);
                        if (!m_WallCells.TryGetValue(key, out List<int> list))
                        {
                            list = new List<int>();
                            m_WallCells[key] = list;
                        }

                        list.Add(w);
                    }
                }
            }

            m_WallStamp = new int[m_Walls.Count];
            m_Stamp = 0;
            m_HasLine = false;
        }

        /// <summary>Forgets the cached ground (it changed: terraforming, a load).</summary>
        public void InvalidateTerrain()
        {
            m_Tiles.Clear();
            m_LastKey = long.MinValue;
            m_LastTile = null;
            m_HasLine = false;
        }

        static int Cell(float v) => (int)Math.Floor(v / WallCell);

        static long Key(int i, int j) => ((long)i << 32) ^ (uint)j;

        // ---- The insertion loss ---------------------------------------------

        /// <summary>
        /// Insertion loss of an edge the sound must go over with a detour of
        /// <paramref name="pathDifference"/> metres: 10 log10(3 + C2 δ / λ),
        /// at most <see cref="MaxDb"/>; 0 when nothing is in the way (δ ≤ 0).
        /// </summary>
        public static float BarrierDb(float pathDifference)
        {
            if (!(pathDifference > 0f)) return 0f;
            double db = 10.0 * Math.Log10(3.0 + C2 / Wavelength * pathDifference);
            return (float)Math.Min(MaxDb, db);
        }

        /// <summary>
        /// The detour over an edge <paramref name="along"/> metres from the
        /// source towards a listener <paramref name="distance"/> metres away,
        /// at height <paramref name="edge"/>, source and listener at
        /// <paramref name="sourceY"/> and <paramref name="listenerY"/>: (source
        /// to edge) + (edge to listener) − (source to listener), metres; 0 when
        /// the edge is not above the line of sight.
        /// </summary>
        public static float PathDifference(float sourceY, float listenerY, float distance, float along, float edge)
        {
            if (!(distance > 0f) || along <= 0f || along >= distance) return 0f;
            float sight = sourceY + (listenerY - sourceY) * (along / distance);
            if (!(edge > sight)) return 0f;
            double a = Hypot(along, edge - sourceY);
            double b = Hypot(distance - along, listenerY - edge);
            double c = Hypot(distance, listenerY - sourceY);
            return (float)Math.Max(0.0, a + b - c);
        }

        static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);

        // ---- The ground -----------------------------------------------------

        /// <summary>Ground height at (x, z), bilinear between the cached samples, metres.</summary>
        public float GroundAt(float x, float z)
        {
            if (m_Ground == null) return 0f;
            float gx = x / HeightCell, gz = z / HeightCell;
            int i = (int)Math.Floor(gx), j = (int)Math.Floor(gz);
            float fx = gx - i, fz = gz - j;
            float h00 = Sample(i, j), h10 = Sample(i + 1, j), h01 = Sample(i, j + 1), h11 = Sample(i + 1, j + 1);
            float a = h00 + (h10 - h00) * fx, b = h01 + (h11 - h01) * fx;
            return a + (b - a) * fz;
        }

        /// <summary>The cached ground sample nearest (x, z), metres: cheaper than <see cref="GroundAt"/>, for the samples along a path.</summary>
        float NearestGround(float x, float z) =>
            m_Ground == null ? 0f : Sample((int)Math.Floor(x / HeightCell + 0.5f), (int)Math.Floor(z / HeightCell + 0.5f));

        float Sample(int i, int j)
        {
            HeightTile tile = Tile(i >> TileShift, j >> TileShift);
            return tile.Heights[((j & TileMask) << TileShift) + (i & TileMask)];
        }

        HeightTile Tile(int ti, int tj)
        {
            long key = Key(ti, tj);
            if (key == m_LastKey) return m_LastTile;
            if (!m_Tiles.TryGetValue(key, out HeightTile tile))
            {
                tile = new HeightTile { Min = float.MaxValue, Max = float.MinValue };
                for (int c = 0; c < TileSize * TileSize; c++)
                {
                    int i = (ti << TileShift) + (c & TileMask), j = (tj << TileShift) + (c >> TileShift);
                    float h = m_Ground(i * HeightCell, j * HeightCell);
                    if (float.IsNaN(h)) h = 0f;
                    tile.Heights[c] = h;
                    tile.Min = Math.Min(tile.Min, h);
                    tile.Max = Math.Max(tile.Max, h);
                }

                m_Tiles[key] = tile;
            }

            m_LastKey = key;
            m_LastTile = tile;
            return tile;
        }

        /// <summary>Lowest and highest ground sample in a box, metres.</summary>
        void GroundRange(float minX, float minZ, float maxX, float maxZ, out float low, out float high)
        {
            low = float.MaxValue;
            high = float.MinValue;
            int ti0 = (int)Math.Floor(minX / HeightCell) >> TileShift, ti1 = ((int)Math.Floor(maxX / HeightCell) + 1) >> TileShift;
            int tj0 = (int)Math.Floor(minZ / HeightCell) >> TileShift, tj1 = ((int)Math.Floor(maxZ / HeightCell) + 1) >> TileShift;
            for (int tj = tj0; tj <= tj1; tj++)
            {
                for (int ti = ti0; ti <= ti1; ti++)
                {
                    HeightTile tile = Tile(ti, tj);
                    low = Math.Min(low, tile.Min);
                    high = Math.Max(high, tile.Max);
                }
            }
        }

        // ---- Per line, per cell ---------------------------------------------

        /// <summary>Picks the walls near the line and decides whether the ground can be in the way anywhere in its reach.</summary>
        public void BeginLine(in NoiseLine line, float reach)
        {
            m_Line = line;
            m_HasLine = true;
            float minX = Math.Min(line.X0, line.X1), maxX = Math.Max(line.X0, line.X1);
            float minZ = Math.Min(line.Z0, line.Z1), maxZ = Math.Max(line.Z0, line.Z1);

            m_Candidates.Clear();
            if (m_Walls.Count > 0)
            {
                m_Stamp++;
                float near = Math.Min(reach, WallReach);
                int i0 = Cell(minX - near), i1 = Cell(maxX + near), j0 = Cell(minZ - near), j1 = Cell(maxZ + near);
                for (int j = j0; j <= j1; j++)
                {
                    for (int i = i0; i <= i1; i++)
                    {
                        if (!m_WallCells.TryGetValue(Key(i, j), out List<int> list)) continue;
                        foreach (int w in list)
                        {
                            if (m_WallStamp[w] == m_Stamp) continue;
                            m_WallStamp[w] = m_Stamp;
                            m_Candidates.Add(w);
                        }
                    }
                }

                m_Candidates.Sort();
            }

            m_GroundMatters = false;
            if (m_Ground != null)
            {
                GroundRange(minX - reach, minZ - reach, maxX + reach, maxZ + reach, out float low, out float high);
                // The sound path never goes lower than its lower end; ground no higher than that cannot cut it.
                float source = line.HasHeights ? Math.Min(line.Y0, line.Y1) + SourceHeight : low + SourceHeight;
                float lowest = Math.Min(source, low + ListenerHeight);
                m_GroundMatters = high > lowest;
            }
        }

        /// <summary>Decibels lost between a point of the current line and a listener (see the class).</summary>
        public float Db(float sourceX, float sourceZ, float listenerX, float listenerZ)
        {
            if (!m_HasLine || (m_Candidates.Count == 0 && !m_GroundMatters)) return 0f;
            float dx = listenerX - sourceX, dz = listenerZ - sourceZ;
            float distance = (float)Math.Sqrt(dx * dx + dz * dz);
            if (distance < 1f) return 0f;

            float sourceY = SourceY(sourceX, sourceZ);
            float listenerY = GroundAt(listenerX, listenerZ) + ListenerHeight;
            float best = 0f;

            if (m_GroundMatters)
            {
                // The ground edge that cuts the sight line deepest: picked by the small-angle
                // detour h² (a + b) / 2ab (h its height over the line, a and b the distances
                // to source and listener), then its exact detour taken.
                float ux = dx / distance, uz = dz / distance;
                float rise = (listenerY - sourceY) / distance;
                float deepest = 0f, edgeAlong = 0f, edgeHeight = 0f;
                int steps = Math.Min(MaxGroundSamples - NearSource.Length, (int)Math.Ceiling(distance / (2f * HeightCell)));
                for (int k = 1 - NearSource.Length; k < steps; k++)
                {
                    float along = k <= 0 ? NearSource[k + NearSource.Length - 1] : distance * k / steps;
                    if (along >= distance) continue;
                    float ground = NearestGround(sourceX + ux * along, sourceZ + uz * along);
                    float h = ground - (sourceY + rise * along);
                    if (!(h > 0f)) continue;
                    float depth = h * h * distance / (along * (distance - along));
                    if (depth > deepest)
                    {
                        deepest = depth;
                        edgeAlong = along;
                        edgeHeight = ground;
                    }
                }

                if (deepest > 0f) best = PathDifference(sourceY, listenerY, distance, edgeAlong, edgeHeight);
            }

            foreach (int w in m_Candidates)
            {
                NoiseWall wall = m_Walls[w];
                if (!Crossing(sourceX, sourceZ, dx, dz, wall, out float t, out float s)) continue;
                float top = wall.Top0 + (wall.Top1 - wall.Top0) * s;
                best = Math.Max(best, PathDifference(sourceY, listenerY, distance, t * distance, top));
            }

            return BarrierDb(best);
        }

        /// <summary>The source's height: the line's surface where the point is along it (or the ground), plus <see cref="SourceHeight"/>.</summary>
        float SourceY(float x, float z)
        {
            if (!m_Line.HasHeights) return GroundAt(x, z) + SourceHeight;
            float lx = m_Line.X1 - m_Line.X0, lz = m_Line.Z1 - m_Line.Z0;
            float length2 = lx * lx + lz * lz;
            float t = length2 > 1e-6f ? Math.Max(0f, Math.Min(1f, ((x - m_Line.X0) * lx + (z - m_Line.Z0) * lz) / length2)) : 0f;
            return m_Line.Y0 + (m_Line.Y1 - m_Line.Y0) * t + SourceHeight;
        }

        /// <summary>Where the path from (x, z) along (dx, dz) crosses a wall: t along the path, s along the wall, both 0..1.</summary>
        static bool Crossing(float x, float z, float dx, float dz, in NoiseWall wall, out float t, out float s)
        {
            t = s = 0f;
            float wx = wall.X1 - wall.X0, wz = wall.Z1 - wall.Z0;
            float denominator = dx * wz - dz * wx;
            if (Math.Abs(denominator) < 1e-9f) return false;
            float ox = wall.X0 - x, oz = wall.Z0 - z;
            t = (ox * wz - oz * wx) / denominator;
            s = (ox * dz - oz * dx) / denominator;
            return t > 0f && t < 1f && s >= 0f && s <= 1f;
        }
    }

    /// <summary>Two attenuations one after the other: the losses add up (decibels).</summary>
    public sealed class CombinedNoiseAttenuation : INoiseLineAttenuation
    {
        readonly INoiseAttenuation m_First, m_Second;

        public CombinedNoiseAttenuation(INoiseAttenuation first, INoiseAttenuation second)
        {
            m_First = first;
            m_Second = second;
        }

        /// <summary>The two together; either alone when the other is null.</summary>
        public static INoiseAttenuation Of(INoiseAttenuation first, INoiseAttenuation second) =>
            first == null ? second : second == null ? first : new CombinedNoiseAttenuation(first, second);

        public void BeginLine(in NoiseLine line, float reach)
        {
            (m_First as INoiseLineAttenuation)?.BeginLine(line, reach);
            (m_Second as INoiseLineAttenuation)?.BeginLine(line, reach);
        }

        public float Db(float sourceX, float sourceZ, float listenerX, float listenerZ) =>
            Math.Max(0f, m_First.Db(sourceX, sourceZ, listenerX, listenerZ)) + Math.Max(0f, m_Second.Db(sourceX, sourceZ, listenerX, listenerZ));
    }
}
