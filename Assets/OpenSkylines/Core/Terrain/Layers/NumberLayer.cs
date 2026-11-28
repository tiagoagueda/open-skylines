using System;
using System.IO;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>Whether a number layer is part of the game's state or worked out from it.</summary>
    public enum NumberLayerKind : byte
    {
        /// <summary>Worked out from other state (noise from the traffic, land value from what is near); rebuilt by its owner, never saved.</summary>
        Derived = 0,

        /// <summary>State of its own that builds up over time (ground contamination); saved in <c>core.number-layers</c>.</summary>
        Saved = 1,
    }

    /// <summary>How a value written to a cell combines with what is there.</summary>
    public enum NumberCombine : byte
    {
        /// <summary>Adds to the cell (pollution emitted, heat given off).</summary>
        Add = 0,

        /// <summary>Keeps the larger (the best coverage of a service).</summary>
        Max = 1,

        /// <summary>Keeps the smaller.</summary>
        Min = 2,

        /// <summary>Replaces the cell.</summary>
        Replace = 3,
    }

    /// <summary>How a disc written with <see cref="NumberLayer.Splat"/> fades from its centre to its edge.</summary>
    public enum NumberFalloff : byte
    {
        /// <summary>The full value out to the edge.</summary>
        Flat = 0,

        /// <summary>Straight down from the full value at the centre to nothing at the edge.</summary>
        Linear = 1,

        /// <summary>A smooth bell: full at the centre, flat at the edge (smoothstep).</summary>
        Smooth = 2,
    }

    /// <summary>An area in world X/Z, metres.</summary>
    public readonly struct LayerArea
    {
        public readonly float MinX, MinZ, MaxX, MaxZ;

        public LayerArea(float minX, float minZ, float maxX, float maxZ)
        {
            MinX = minX;
            MinZ = minZ;
            MaxX = maxX;
            MaxZ = maxZ;
        }

        public override string ToString() => $"({MinX}, {MinZ}) - ({MaxX}, {MaxZ})";
    }

    /// <summary>
    /// A per-map raster of numbers (one float per cell) that reads as a smooth
    /// field: noise, pollution, land value, heat. The companion of the byte
    /// <see cref="CategoryLayer"/>, for quantities rather than classes; see
    /// docs/design/LAYERS.md for the whole API and how to pick a layer's kind,
    /// cell size and range.
    ///
    /// - <b>Cells.</b> Cell (i, j) is centred on world (OriginX + i * CellSize,
    ///   OriginZ + j * CellSize), like the terrain's samples. The cell size is
    ///   the terrain's times 2^<see cref="CellShift"/>, the shift signed, so a
    ///   layer can be finer than the terrain (down to 1 m) or coarser.
    /// - <b>Sparse.</b> Cells are kept in 64x64 tiles, and a tile exists only
    ///   where some cell differs from <see cref="Baseline"/>; the rest of the
    ///   map costs nothing. Operations that bring a tile back to the baseline
    ///   (<see cref="Decay"/>, <see cref="Clear"/>) free it.
    /// - <b>Blended.</b> <see cref="Sample"/> interpolates bilinearly between
    ///   the four nearest cells, so the field has no steps; <see cref="AddPoint"/>
    ///   spreads an amount over those same four cells, so what is added is
    ///   exactly what a reader finds.
    /// - <b>Deterministic.</b> Every operation visits cells in a fixed order
    ///   (tiles by Z then X, cells by Z then X), uses only the arguments and the
    ///   cells, and keeps no random or time state; the same calls give the same
    ///   bits, and <see cref="Write"/> the same bytes.
    ///
    /// Plain C# (no Unity), main thread only. Cell writes bump
    /// <see cref="Revision"/> at once; <see cref="Changed"/> is raised by the
    /// area operations, and by <see cref="Flush"/> after single-cell writes.
    /// </summary>
    public sealed class NumberLayer
    {
        public const int TileShift = 6;
        public const int TileSize = 1 << TileShift;
        public const int TileMask = TileSize - 1;
        public const int TileCells = TileSize * TileSize;

        /// <summary>The finest and coarsest cell shifts allowed (1/16 to 64 times the terrain's cell).</summary>
        public const int MinCellShift = -4, MaxCellShift = 6;

        /// <summary>No layer has cells finer than this, in metres.</summary>
        public const float MinCellSize = 1f;

        /// <summary>The layout <see cref="Write"/> writes; <see cref="Read"/> reads it and every older one.</summary>
        public const int FormatVersion = 1;

        public readonly string Name;
        public readonly NumberLayerKind Kind;

        /// <summary>The cell size as a signed power of two of the terrain's: 0 the same, -2 a quarter, 2 four times.</summary>
        public readonly int CellShift;

        public readonly float CellSize;
        public readonly float OriginX, OriginZ, Width, Length;
        public readonly int CellsX, CellsZ, TilesX, TilesZ;

        /// <summary>The value of every cell nothing has written to (0 for most fields; a city's ambient level for others).</summary>
        public readonly float Baseline;

        /// <summary>Every value written is clamped to [Min, Max] (pollution, for one, never goes below 0).</summary>
        public readonly float Min, Max;

        /// <summary>A cell this close to <see cref="Baseline"/> counts as back at it, so its tile can be freed.</summary>
        public readonly float Negligible;

        readonly float[][] m_Tiles;
        int m_TileCount;

        bool m_Dirty;
        float m_DirtyMinX, m_DirtyMinZ, m_DirtyMaxX, m_DirtyMaxZ;

        /// <summary>Raised after cells change, with the area they are in.</summary>
        public event Action<LayerArea> Changed;

        /// <summary>Bumped by every change; views compare it with the one they drew.</summary>
        public uint Revision { get; private set; }

        /// <summary>
        /// A layer over a map's area: <paramref name="originX"/>, <paramref name="originZ"/>
        /// is the map's minimum corner and <paramref name="width"/> by <paramref name="length"/>
        /// its size, <paramref name="mapCellSize"/> the terrain's cell. Usually made
        /// through <see cref="NumberLayerSet.GetOrCreate"/>, which fills those in.
        /// </summary>
        public NumberLayer(
            string name, NumberLayerKind kind, float originX, float originZ, float width, float length, float mapCellSize, int cellShift,
            float baseline = 0f, float min = float.NegativeInfinity, float max = float.PositiveInfinity, float negligible = 1e-4f)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("A number layer needs a name.", nameof(name));
            if (cellShift < MinCellShift || cellShift > MaxCellShift) throw new ArgumentOutOfRangeException(nameof(cellShift));
            if (!(width > 0f) || !(length > 0f) || !(mapCellSize > 0f)) throw new ArgumentException("The map must have a size and a cell size.");
            if (!(min <= baseline) || !(baseline <= max)) throw new ArgumentException("The baseline must lie between the minimum and the maximum.");
            if (!(negligible >= 0f)) throw new ArgumentOutOfRangeException(nameof(negligible));

            float cellSize = cellShift >= 0 ? mapCellSize * (1 << cellShift) : mapCellSize / (1 << -cellShift);
            if (cellSize < MinCellSize * 0.999f) throw new ArgumentOutOfRangeException(nameof(cellShift), "Number layer cells are at least 1 m.");

            Name = name;
            Kind = kind;
            CellShift = cellShift;
            CellSize = cellSize;
            OriginX = originX;
            OriginZ = originZ;
            Width = width;
            Length = length;
            Baseline = baseline;
            Min = min;
            Max = max;
            Negligible = negligible;
            // The same cells as a category layer's LayerGrid with factor LayerGrid.FactorOfShift(cellShift).
            CellsX = (int)Math.Ceiling(width / cellSize) + 1;
            CellsZ = (int)Math.Ceiling(length / cellSize) + 1;
            TilesX = (CellsX + TileMask) >> TileShift;
            TilesZ = (CellsZ + TileMask) >> TileShift;
            m_Tiles = new float[TilesX * TilesZ][];
        }

        /// <summary>The cell shift whose cells come closest to <paramref name="metres"/> on a map with <paramref name="mapCellSize"/> cells (never under 1 m).</summary>
        public static int CellShiftFor(float mapCellSize, float metres)
        {
            int best = 0;
            double bestError = double.MaxValue;
            for (int shift = MinCellShift; shift <= MaxCellShift; shift++)
            {
                double size = mapCellSize * Math.Pow(2, shift);
                if (size < MinCellSize * 0.999) continue;
                double error = Math.Abs(Math.Log(size / Math.Max(metres, 1e-3)));
                if (error < bestError - 1e-9)
                {
                    best = shift;
                    bestError = error;
                }
            }

            return best;
        }

        /// <summary>How many 64x64 tiles hold something other than the baseline.</summary>
        public int TileCount => m_TileCount;

        /// <summary>Whether every cell is at the baseline.</summary>
        public bool IsEmpty => m_TileCount == 0;

        /// <summary>Whether <see cref="Write"/> would write no tile: every cell at the baseline, tiles brought back to it included.</summary>
        public bool WritesNoTiles
        {
            get
            {
                if (m_TileCount == 0) return true;
                for (int t = 0; t < m_Tiles.Length; t++)
                {
                    if (m_Tiles[t] != null && !IsBlank(m_Tiles[t])) return false;
                }

                return true;
            }
        }

        /// <summary>
        /// Whether tile (<paramref name="ti"/>, <paramref name="tj"/>) holds cells
        /// (cells i, j with i &gt;&gt; <see cref="TileShift"/> == ti): a system that
        /// moves values itself (pollution carried down a river) visits only those.
        /// </summary>
        public bool HasTile(int ti, int tj) =>
            ti >= 0 && tj >= 0 && ti < TilesX && tj < TilesZ && m_Tiles[tj * TilesX + ti] != null;

        /// <summary>World X of the centre of column <paramref name="i"/> (the last one sits on the map's edge).</summary>
        public float CellX(int i) => Math.Min(OriginX + i * CellSize, OriginX + Width);

        /// <summary>World Z of the centre of row <paramref name="j"/>.</summary>
        public float CellZ(int j) => Math.Min(OriginZ + j * CellSize, OriginZ + Length);

        /// <summary>The cell whose centre is nearest a world position (clamped to the map).</summary>
        public void CellOf(float x, float z, out int i, out int j)
        {
            i = Clamp((int)Math.Floor((x - OriginX) / CellSize + 0.5f), 0, CellsX - 1);
            j = Clamp((int)Math.Floor((z - OriginZ) / CellSize + 0.5f), 0, CellsZ - 1);
        }

        // ---- Reading -------------------------------------------------------

        /// <summary>A cell's value; cells past the edge read as the nearest edge cell.</summary>
        public float Get(int i, int j)
        {
            i = Clamp(i, 0, CellsX - 1);
            j = Clamp(j, 0, CellsZ - 1);
            float[] tile = m_Tiles[(j >> TileShift) * TilesX + (i >> TileShift)];
            return tile == null ? Baseline : tile[((j & TileMask) << TileShift) + (i & TileMask)];
        }

        /// <summary>The value at a world position, blended bilinearly from the four nearest cells.</summary>
        public float Sample(float x, float z)
        {
            float fx = Clamp01Range((x - OriginX) / CellSize, CellsX - 1);
            float fz = Clamp01Range((z - OriginZ) / CellSize, CellsZ - 1);
            int i = Math.Min((int)fx, CellsX - 2 < 0 ? 0 : CellsX - 2);
            int j = Math.Min((int)fz, CellsZ - 2 < 0 ? 0 : CellsZ - 2);
            float tx = fx - i, tz = fz - j;
            float a = Get(i, j), b = Get(i + 1, j), c = Get(i, j + 1), d = Get(i + 1, j + 1);
            float bottom = a + (b - a) * tx;
            float top = c + (d - c) * tx;
            return bottom + (top - bottom) * tz;
        }

        /// <summary>The value of the cell nearest a world position, unblended.</summary>
        public float Nearest(float x, float z)
        {
            CellOf(x, z, out int i, out int j);
            return Get(i, j);
        }

        /// <summary>
        /// The mean of the cells whose centres lie in an area (a plot, a
        /// district's box), summed in double in a fixed order; an area smaller
        /// than a cell reads the blend at its centre.
        /// </summary>
        public float Mean(LayerArea area)
        {
            int i0 = Math.Max(0, (int)Math.Ceiling((area.MinX - OriginX) / CellSize));
            int j0 = Math.Max(0, (int)Math.Ceiling((area.MinZ - OriginZ) / CellSize));
            int i1 = Math.Min(CellsX - 1, (int)Math.Floor((area.MaxX - OriginX) / CellSize));
            int j1 = Math.Min(CellsZ - 1, (int)Math.Floor((area.MaxZ - OriginZ) / CellSize));
            if (i1 < i0 || j1 < j0)
            {
                return Sample((area.MinX + area.MaxX) * 0.5f, (area.MinZ + area.MaxZ) * 0.5f);
            }

            double sum = 0;
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    sum += Get(i, j);
                }
            }

            return (float)(sum / ((long)(i1 - i0 + 1) * (j1 - j0 + 1)));
        }

        /// <summary>The highest and lowest value of any cell (the baseline when the layer is empty); for scaling a legend.</summary>
        public void Range(out float low, out float high)
        {
            low = high = Baseline;
            for (int t = 0; t < m_Tiles.Length; t++)
            {
                float[] tile = m_Tiles[t];
                if (tile == null) continue;
                int cellsI = Math.Min(TileSize, CellsX - (t % TilesX) * TileSize);
                int cellsJ = Math.Min(TileSize, CellsZ - (t / TilesX) * TileSize);
                for (int j = 0; j < cellsJ; j++)
                {
                    for (int i = 0; i < cellsI; i++)
                    {
                        float v = tile[(j << TileShift) + i];
                        if (v < low) low = v;
                        if (v > high) high = v;
                    }
                }
            }
        }

        // ---- Writing cells -------------------------------------------------

        /// <summary>Sets a cell (ignored past the edge; clamped to [Min, Max]). Call <see cref="Flush"/> after a run of these.</summary>
        public void Set(int i, int j, float value)
        {
            if ((uint)i >= (uint)CellsX || (uint)j >= (uint)CellsZ) return;
            value = Limit(value);
            int t = (j >> TileShift) * TilesX + (i >> TileShift);
            float[] tile = m_Tiles[t];
            int c = ((j & TileMask) << TileShift) + (i & TileMask);
            if (tile == null)
            {
                if (value == Baseline) return;
                tile = NewTile();
                m_Tiles[t] = tile;
                m_TileCount++;
            }
            else if (tile[c] == value)
            {
                return;
            }

            tile[c] = value;
            Revision++;
            MarkDirty(CellX(i), CellZ(j), CellX(i), CellZ(j));
        }

        /// <summary>Combines a value into a cell. Call <see cref="Flush"/> after a run of these.</summary>
        public void Combine(int i, int j, float value, NumberCombine combine)
        {
            if ((uint)i >= (uint)CellsX || (uint)j >= (uint)CellsZ) return;
            float old = Get(i, j);
            Set(i, j, Apply(old, value, combine));
        }

        /// <summary>Adds to a cell. Call <see cref="Flush"/> after a run of these.</summary>
        public void Add(int i, int j, float amount) => Combine(i, j, amount, NumberCombine.Add);

        /// <summary>
        /// Adds an amount at a world position, shared between the four nearest
        /// cells by bilinear weights, so <see cref="Sample"/> there reads it back
        /// in full and the layer's total grows by exactly the amount (clamping
        /// aside). The way to drop a point source (a chimney, a junction) in.
        /// </summary>
        public void AddPoint(float x, float z, float amount)
        {
            float fx = Clamp01Range((x - OriginX) / CellSize, CellsX - 1);
            float fz = Clamp01Range((z - OriginZ) / CellSize, CellsZ - 1);
            int i = (int)fx, j = (int)fz;
            float tx = fx - i, tz = fz - j;
            Add(i, j, amount * (1 - tx) * (1 - tz));
            if (tx > 0) Add(i + 1, j, amount * tx * (1 - tz));
            if (tz > 0) Add(i, j + 1, amount * (1 - tx) * tz);
            if (tx > 0 && tz > 0) Add(i + 1, j + 1, amount * tx * tz);
            Flush();
        }

        /// <summary>
        /// Writes a value over a disc: each cell whose centre is within
        /// <paramref name="radius"/> gets value x falloff(distance), combined
        /// with what it holds. A disc smaller than half a cell writes the
        /// nearest cell (adds go through <see cref="AddPoint"/>), so a small
        /// source is never lost between cells. Returns the cells written.
        /// </summary>
        public int Splat(float x, float z, float radius, float value, NumberFalloff falloff = NumberFalloff.Linear, NumberCombine combine = NumberCombine.Add)
        {
            if (!(radius >= CellSize * 0.5f))
            {
                if (combine == NumberCombine.Add)
                {
                    AddPoint(x, z, value);
                }
                else
                {
                    CellOf(x, z, out int ci, out int cj);
                    Combine(ci, cj, value, combine);
                    Flush();
                }

                return 1;
            }

            int i0 = Math.Max(0, (int)Math.Ceiling((x - radius - OriginX) / CellSize));
            int j0 = Math.Max(0, (int)Math.Ceiling((z - radius - OriginZ) / CellSize));
            int i1 = Math.Min(CellsX - 1, (int)Math.Floor((x + radius - OriginX) / CellSize));
            int j1 = Math.Min(CellsZ - 1, (int)Math.Floor((z + radius - OriginZ) / CellSize));
            int written = 0;
            for (int j = j0; j <= j1; j++)
            {
                float dz = CellZ(j) - z;
                for (int i = i0; i <= i1; i++)
                {
                    float dx = CellX(i) - x;
                    float d = (float)Math.Sqrt(dx * dx + dz * dz);
                    if (d > radius) continue;
                    Combine(i, j, value * Weight(d / radius, falloff), combine);
                    written++;
                }
            }

            Flush();
            return written;
        }

        /// <summary>
        /// Sets every cell from a function of its centre's world position (a
        /// derived layer's rebuild). Tiles that come out all at the baseline
        /// stay free; returning the baseline quickly where nothing is keeps it cheap.
        /// </summary>
        public void Fill(Func<float, float, float> valueAt)
        {
            if (valueAt == null) throw new ArgumentNullException(nameof(valueAt));
            for (int t = 0; t < m_Tiles.Length; t++)
            {
                int ti = t % TilesX, tj = t / TilesX;
                int cellsI = Math.Min(TileSize, CellsX - ti * TileSize);
                int cellsJ = Math.Min(TileSize, CellsZ - tj * TileSize);
                float[] tile = null;
                for (int j = 0; j < cellsJ; j++)
                {
                    float z = CellZ(tj * TileSize + j);
                    for (int i = 0; i < cellsI; i++)
                    {
                        float v = Limit(valueAt(CellX(ti * TileSize + i), z));
                        if (v == Baseline && tile == null) continue;
                        tile ??= NewTile();
                        tile[(j << TileShift) + i] = v;
                    }
                }

                PutTile(t, tile);
            }

            ChangedEverywhere();
        }

        /// <summary>
        /// Moves every cell towards the baseline: v = baseline + (v - baseline) x keep,
        /// keep in [0, 1] (0.9 keeps nine tenths a step). Cells that end within
        /// <see cref="Negligible"/> of the baseline go back to it, and tiles left
        /// all at the baseline are freed. For pollution that fades, value that cools.
        /// </summary>
        public void Decay(float keep)
        {
            if (!(keep >= 0f) || keep > 1f) throw new ArgumentOutOfRangeException(nameof(keep));
            if (m_TileCount == 0 || keep == 1f) return;
            for (int t = 0; t < m_Tiles.Length; t++)
            {
                float[] tile = m_Tiles[t];
                if (tile == null) continue;
                bool any = false;
                for (int c = 0; c < TileCells; c++)
                {
                    float v = Baseline + (tile[c] - Baseline) * keep;
                    if (Math.Abs(v - Baseline) <= Negligible) v = Baseline;
                    else any = true;
                    tile[c] = Limit(v);
                }

                if (!any)
                {
                    m_Tiles[t] = null;
                    m_TileCount--;
                }
            }

            ChangedEverywhere();
        }

        /// <summary>
        /// Spreads values to neighbouring cells: each cell moves
        /// <paramref name="rate"/> x (sum of its four neighbours - 4 x itself),
        /// rate in [0, 0.25]. Edges let nothing out, so the total is kept
        /// (clamping aside). Repeat it for wider spread (smog drifting, heat
        /// evening out). Touches only tiles holding something and their neighbours.
        /// </summary>
        public void Diffuse(float rate)
        {
            if (!(rate >= 0f) || rate > 0.25f) throw new ArgumentOutOfRangeException(nameof(rate));
            if (m_TileCount == 0 || rate == 0f) return;

            var next = new float[m_Tiles.Length][];
            for (int t = 0; t < m_Tiles.Length; t++)
            {
                int ti = t % TilesX, tj = t / TilesX;
                if (!HasTileNear(ti, tj)) continue;
                int cellsI = Math.Min(TileSize, CellsX - ti * TileSize);
                int cellsJ = Math.Min(TileSize, CellsZ - tj * TileSize);
                float[] tile = null;
                for (int j = 0; j < cellsJ; j++)
                {
                    int cj = tj * TileSize + j;
                    for (int i = 0; i < cellsI; i++)
                    {
                        int ci = ti * TileSize + i;
                        float v = Get(ci, cj);
                        float sum = 0f;
                        // Edges reflect: a missing neighbour counts as the cell itself, so nothing flows out.
                        sum += ci > 0 ? Get(ci - 1, cj) : v;
                        sum += ci < CellsX - 1 ? Get(ci + 1, cj) : v;
                        sum += cj > 0 ? Get(ci, cj - 1) : v;
                        sum += cj < CellsZ - 1 ? Get(ci, cj + 1) : v;
                        float n = v + rate * (sum - 4f * v);
                        if (Math.Abs(n - Baseline) <= Negligible) n = Baseline;
                        n = Limit(n);
                        if (n == Baseline && tile == null) continue;
                        tile ??= NewTile();
                        tile[(j << TileShift) + i] = n;
                    }
                }

                next[t] = tile;
            }

            for (int t = 0; t < m_Tiles.Length; t++)
            {
                PutTile(t, next[t]);
            }

            ChangedEverywhere();
        }

        /// <summary>
        /// Carries the field along by (<paramref name="dx"/>, <paramref name="dz"/>)
        /// metres, at most one cell each way (repeat for longer moves): every
        /// cell takes the bilinear blend of the cells its contents came from,
        /// upwind. What reaches the downwind edge leaves the map, and the
        /// baseline comes in at the upwind edge; inside, the total is kept
        /// (clamping aside). For smog drifting with the wind (issue #112).
        /// Touches only tiles holding something and those around them.
        /// </summary>
        public void Advect(float dx, float dz)
        {
            if (float.IsNaN(dx) || float.IsNaN(dz) || Math.Abs(dx) > CellSize * 1.0001f || Math.Abs(dz) > CellSize * 1.0001f)
            {
                throw new ArgumentOutOfRangeException(nameof(dx), "A number layer moves at most one cell a step.");
            }

            if (m_TileCount == 0 || (dx == 0f && dz == 0f)) return;

            float ax = Math.Min(1f, Math.Abs(dx) / CellSize), az = Math.Min(1f, Math.Abs(dz) / CellSize);
            int si = dx > 0f ? -1 : 1, sj = dz > 0f ? -1 : 1; // where the contents come from
            float w00 = (1f - ax) * (1f - az), w10 = ax * (1f - az), w01 = (1f - ax) * az, w11 = ax * az;

            var next = new float[m_Tiles.Length][];
            for (int t = 0; t < m_Tiles.Length; t++)
            {
                int ti = t % TilesX, tj = t / TilesX;
                if (!HasTileAround(ti, tj)) continue;
                int cellsI = Math.Min(TileSize, CellsX - ti * TileSize);
                int cellsJ = Math.Min(TileSize, CellsZ - tj * TileSize);
                float[] tile = null;
                for (int j = 0; j < cellsJ; j++)
                {
                    int cj = tj * TileSize + j;
                    for (int i = 0; i < cellsI; i++)
                    {
                        int ci = ti * TileSize + i;
                        float n = w00 * Get(ci, cj) + w10 * GetOrBaseline(ci + si, cj) + w01 * GetOrBaseline(ci, cj + sj) + w11 * GetOrBaseline(ci + si, cj + sj);
                        if (Math.Abs(n - Baseline) <= Negligible) n = Baseline;
                        n = Limit(n);
                        if (n == Baseline && tile == null) continue;
                        tile ??= NewTile();
                        tile[(j << TileShift) + i] = n;
                    }
                }

                next[t] = tile;
            }

            for (int t = 0; t < m_Tiles.Length; t++)
            {
                PutTile(t, next[t]);
            }

            ChangedEverywhere();
        }

        /// <summary>Puts every cell back to the baseline and frees every tile.</summary>
        public void Clear()
        {
            if (m_TileCount == 0) return;
            Array.Clear(m_Tiles, 0, m_Tiles.Length);
            m_TileCount = 0;
            ChangedEverywhere();
        }

        /// <summary>Takes another layer's values, resampled onto these cells (a layer whose cell size changed between versions).</summary>
        public void CopyFrom(NumberLayer other)
        {
            if (other == null) throw new ArgumentNullException(nameof(other));
            if (other.IsEmpty && other.Baseline == Baseline)
            {
                Clear();
                return;
            }

            Fill((x, z) => other.Sample(x, z));
        }

        /// <summary>Raises <see cref="Changed"/> for the cells written one by one since the last flush.</summary>
        public void Flush()
        {
            if (!m_Dirty) return;
            m_Dirty = false;
            Changed?.Invoke(new LayerArea(m_DirtyMinX, m_DirtyMinZ, m_DirtyMaxX, m_DirtyMaxZ));
        }

        /// <summary>Marks the whole layer changed without changing a cell (what its values mean on screen changed), so views redraw.</summary>
        public void Touch() => ChangedEverywhere();

        // ---- Saving --------------------------------------------------------

        /// <summary>
        /// Writes the layer: its settings, then each tile holding something,
        /// by Z then X, as raw floats. The same cells always write the same bytes.
        /// </summary>
        public void Write(BinaryWriter writer)
        {
            writer.Write(FormatVersion);
            writer.Write(Name);
            writer.Write((byte)Kind);
            writer.Write(CellShift);
            writer.Write(CellsX);
            writer.Write(CellsZ);
            writer.Write(Baseline);
            writer.Write(Min);
            writer.Write(Max);
            writer.Write(Negligible);

            // A tile single-cell writes brought back to the baseline is left out, so equal cells write equal bytes.
            int count = 0;
            for (int t = 0; t < m_Tiles.Length; t++)
            {
                if (m_Tiles[t] != null && !IsBlank(m_Tiles[t])) count++;
            }

            writer.Write(count);
            for (int t = 0; t < m_Tiles.Length; t++)
            {
                float[] tile = m_Tiles[t];
                if (tile == null || IsBlank(tile)) continue;
                writer.Write(t);
                for (int c = 0; c < TileCells; c++)
                {
                    writer.Write(tile[c]);
                }
            }
        }

        /// <summary>What <see cref="Write"/> put before the cells, read by <see cref="Read"/>.</summary>
        public readonly struct Header
        {
            public readonly int Version;
            public readonly string Name;
            public readonly NumberLayerKind Kind;
            public readonly int CellShift, CellsX, CellsZ;
            public readonly float Baseline, Min, Max, Negligible;

            public Header(int version, string name, NumberLayerKind kind, int cellShift, int cellsX, int cellsZ, float baseline, float min, float max, float negligible)
            {
                Version = version;
                Name = name;
                Kind = kind;
                CellShift = cellShift;
                CellsX = cellsX;
                CellsZ = cellsZ;
                Baseline = baseline;
                Min = min;
                Max = max;
                Negligible = negligible;
            }
        }

        /// <summary>Reads the settings <see cref="Write"/> wrote; follow with <see cref="ReadCells"/> on a layer made from them.</summary>
        public static Header ReadHeader(BinaryReader reader)
        {
            int version = reader.ReadInt32();
            if (version < 1 || version > FormatVersion)
            {
                throw new InvalidDataException($"Number layer format {version} is newer than this game reads ({FormatVersion}).");
            }

            return new Header(
                version, reader.ReadString(), (NumberLayerKind)reader.ReadByte(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(),
                reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        }

        /// <summary>Reads the tiles <see cref="Write"/> wrote after the header into this layer (made from the same header), replacing its cells.</summary>
        public void ReadCells(BinaryReader reader, Header header)
        {
            if (header.CellsX != CellsX || header.CellsZ != CellsZ)
            {
                throw new InvalidDataException($"The number layer '{Name}' was saved with {header.CellsX}x{header.CellsZ} cells, but this map has {CellsX}x{CellsZ}.");
            }

            Array.Clear(m_Tiles, 0, m_Tiles.Length);
            m_TileCount = 0;
            int count = reader.ReadInt32();
            for (int n = 0; n < count; n++)
            {
                int t = reader.ReadInt32();
                if ((uint)t >= (uint)m_Tiles.Length) throw new InvalidDataException($"The number layer '{Name}' has a tile off the map.");
                var tile = new float[TileCells];
                for (int c = 0; c < TileCells; c++)
                {
                    tile[c] = reader.ReadSingle();
                }

                if (m_Tiles[t] == null) m_TileCount++;
                m_Tiles[t] = tile;
            }

            ChangedEverywhere();
        }

        /// <summary>Reads a whole layer <see cref="Write"/> wrote, on a map of the given size.</summary>
        public static NumberLayer Read(BinaryReader reader, float originX, float originZ, float width, float length, float mapCellSize)
        {
            Header h = ReadHeader(reader);
            var layer = new NumberLayer(h.Name, h.Kind, originX, originZ, width, length, mapCellSize, h.CellShift, h.Baseline, h.Min, h.Max, h.Negligible);
            layer.ReadCells(reader, h);
            return layer;
        }

        // ---- Helpers -------------------------------------------------------

        /// <summary>The falloff's weight at a distance, as a share of the radius (0 at the centre, 1 at the edge).</summary>
        public static float Weight(float t, NumberFalloff falloff)
        {
            if (t <= 0f) return 1f;
            if (t >= 1f) return falloff == NumberFalloff.Flat ? 1f : 0f;
            switch (falloff)
            {
                case NumberFalloff.Flat: return 1f;
                case NumberFalloff.Linear: return 1f - t;
                default:
                    float s = 1f - t;
                    return s * s * (3f - 2f * s);
            }
        }

        static float Apply(float old, float value, NumberCombine combine) => combine switch
        {
            NumberCombine.Add => old + value,
            NumberCombine.Max => Math.Max(old, value),
            NumberCombine.Min => Math.Min(old, value),
            _ => value,
        };

        float Limit(float v)
        {
            if (float.IsNaN(v)) return Baseline;
            return v < Min ? Min : v > Max ? Max : v;
        }

        float[] NewTile()
        {
            var tile = new float[TileCells];
            if (Baseline != 0f)
            {
                for (int c = 0; c < TileCells; c++) tile[c] = Baseline;
            }

            return tile;
        }

        bool IsBlank(float[] tile)
        {
            for (int c = 0; c < TileCells; c++)
            {
                if (tile[c] != Baseline) return false;
            }

            return true;
        }

        /// <summary>Frees tiles that single-cell writes brought back to the baseline.</summary>
        public void Compact()
        {
            for (int t = 0; t < m_Tiles.Length; t++)
            {
                if (m_Tiles[t] != null && IsBlank(m_Tiles[t])) PutTile(t, null);
            }
        }

        void PutTile(int t, float[] tile)
        {
            if (m_Tiles[t] != null) m_TileCount--;
            m_Tiles[t] = tile;
            if (tile != null) m_TileCount++;
        }

        bool HasTileNear(int ti, int tj)
        {
            for (int dj = -1; dj <= 1; dj++)
            {
                for (int di = -1; di <= 1; di++)
                {
                    if (di != 0 && dj != 0) continue;
                    int i = ti + di, j = tj + dj;
                    if (i < 0 || j < 0 || i >= TilesX || j >= TilesZ) continue;
                    if (m_Tiles[j * TilesX + i] != null) return true;
                }
            }

            return false;
        }

        /// <summary>Whether this tile or any of the eight around it holds something.</summary>
        bool HasTileAround(int ti, int tj)
        {
            for (int j = Math.Max(0, tj - 1); j <= Math.Min(TilesZ - 1, tj + 1); j++)
            {
                for (int i = Math.Max(0, ti - 1); i <= Math.Min(TilesX - 1, ti + 1); i++)
                {
                    if (m_Tiles[j * TilesX + i] != null) return true;
                }
            }

            return false;
        }

        /// <summary>A cell's value; past the edge, the baseline (what blows in from beyond the map).</summary>
        float GetOrBaseline(int i, int j) => i < 0 || j < 0 || i >= CellsX || j >= CellsZ ? Baseline : Get(i, j);

        void MarkDirty(float minX, float minZ, float maxX, float maxZ)
        {
            if (!m_Dirty)
            {
                m_Dirty = true;
                m_DirtyMinX = minX;
                m_DirtyMinZ = minZ;
                m_DirtyMaxX = maxX;
                m_DirtyMaxZ = maxZ;
                return;
            }

            m_DirtyMinX = Math.Min(m_DirtyMinX, minX);
            m_DirtyMinZ = Math.Min(m_DirtyMinZ, minZ);
            m_DirtyMaxX = Math.Max(m_DirtyMaxX, maxX);
            m_DirtyMaxZ = Math.Max(m_DirtyMaxZ, maxZ);
        }

        void ChangedEverywhere()
        {
            Revision++;
            m_Dirty = false;
            Changed?.Invoke(new LayerArea(OriginX, OriginZ, OriginX + Width, OriginZ + Length));
        }

        static int Clamp(int v, int lo, int hi) => v < lo ? lo : v > hi ? hi : v;

        static float Clamp01Range(float v, int hi)
        {
            if (!(v > 0f)) return 0f;
            return v > hi ? hi : v;
        }
    }
}
