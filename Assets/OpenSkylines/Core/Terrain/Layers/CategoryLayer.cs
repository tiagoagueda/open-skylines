using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>Where a category layer's original cells come from.</summary>
    public interface ICategorySource : IDisposable
    {
        /// <summary>
        /// Fills one tile of cells. Level L cell (i, j) of tile (tx, tz) is the
        /// level-0 cell ((tx * 256 + i) * 2^L, (tz * 256 + j) * 2^L), clamped to the layer.
        /// </summary>
        void FillTile(CategoryLayer layer, TileKey key, byte[] cells);
    }

    /// <summary>
    /// A source that knows where it holds something: every cell outside the
    /// tiles it lists is <see cref="Background"/>. A layer with such a source
    /// is sparse (<see cref="CategoryLayer.IsSparse"/>): it never fills the
    /// other tiles, and the map file keeps only the listed ones. Fine layers
    /// (cells smaller than the terrain's) are meant to be sparse.
    /// </summary>
    public interface ISparseCategorySource : ICategorySource
    {
        /// <summary>The value of every cell outside <see cref="ContentTiles"/>.</summary>
        byte Background { get; }

        /// <summary>
        /// The tiles of a level that may hold anything other than the
        /// background, or null when the source cannot tell (then the layer is
        /// treated as dense).
        /// </summary>
        IEnumerable<int2> ContentTiles(CategoryLayer layer, int level);
    }

    /// <summary>A layer that is the same everywhere (usually 0, "nothing").</summary>
    public sealed class UniformCategorySource : ISparseCategorySource
    {
        readonly byte m_Value;
        public UniformCategorySource(byte value = 0) => m_Value = value;
        public byte Background => m_Value;
        public IEnumerable<int2> ContentTiles(CategoryLayer layer, int level) => Array.Empty<int2>();
        public void FillTile(CategoryLayer layer, TileKey key, byte[] cells) => Array.Fill(cells, m_Value);
        public void Dispose() { }
    }

    /// <summary>
    /// A per-map raster of small categories (one byte per cell): the land-use
    /// plan, later subsurface geology classes and the like. Same tile pyramid
    /// as the terrain, at a cell size that is a signed power of two of the
    /// terrain's (<see cref="LayerGrid"/>: coarser, or finer down to 1 m). The
    /// original cells come from a source (the map); changes made in a scenario
    /// or a game are kept apart as sparse override tiles, so they can be saved
    /// on their own and the original restored. With a sparse source
    /// (<see cref="ISparseCategorySource"/>) the layer holds tiles only where
    /// there is something, which is what lets a fine layer cover a whole map.
    /// </summary>
    public sealed class CategoryLayer : IDisposable
    {
        public const int Size = HeightTile.Size;
        const int MaxCachedTiles = 256;

        public readonly string Name;
        public readonly MapDefinition Map;

        /// <summary>The layer's cells and tile pyramid.</summary>
        public readonly LayerGrid Grid;

        /// <summary>
        /// Layer cell size against the terrain cell size, a signed power of two:
        /// 1, 2, 4... times coarser, or -2, -4... times finer (see <see cref="LayerGrid"/>).
        /// </summary>
        public int CellFactor => Grid.CellFactor;

        readonly ICategorySource m_Source;
        readonly ISparseCategorySource m_Sparse;
        HashSet<int2>[] m_SourceContent;
        readonly Dictionary<TileKey, LinkedListNode<(TileKey key, byte[] cells)>> m_Cache = new Dictionary<TileKey, LinkedListNode<(TileKey, byte[])>>();
        readonly LinkedList<(TileKey key, byte[] cells)> m_Lru = new LinkedList<(TileKey, byte[])>();

        // Overrides at level 0. 255 in an override tile means "not overridden".
        public const byte NotOverridden = 255;
        readonly Dictionary<int2, byte[]> m_Overrides = new Dictionary<int2, byte[]>();

        /// <summary>Raised after cells change, with the area in world X/Z (min.xy, max.xy).</summary>
        public event Action<float4> Changed;

        public uint Revision { get; private set; }

        public CategoryLayer(string name, MapDefinition map, int cellFactor, ICategorySource source)
        {
            Name = name;
            Map = map;
            Grid = new LayerGrid(map, cellFactor);
            m_Source = source ?? new UniformCategorySource();
            m_Sparse = m_Source as ISparseCategorySource;
            if (m_Sparse != null && m_Sparse.ContentTiles(this, 0) == null)
            {
                m_Sparse = null;
            }
        }

        public int LevelCount => Grid.LevelCount;
        public float CellSize => Grid.CellSize;

        public int CellsX(int level) => Grid.CellsX(level);
        public int CellsZ(int level) => Grid.CellsZ(level);
        public int TilesX(int level) => Grid.TilesX(level);
        public int TilesZ(int level) => Grid.TilesZ(level);

        /// <summary>World X/Z of the centre of level-L cell (i, j); level-0 cells are centred on their sample point.</summary>
        public float2 CellPosition(int level, int i, int j) => Grid.CellPosition(level, i, j);

        /// <summary>
        /// True when the source says where it holds something: cells elsewhere
        /// are <see cref="Background"/> and are never filled or written out.
        /// </summary>
        public bool IsSparse => m_Sparse != null;

        /// <summary>What a sparse layer holds where its source has nothing (0 for a dense one).</summary>
        public byte Background => m_Sparse?.Background ?? 0;

        /// <summary>
        /// The tiles of a level that may hold anything other than
        /// <see cref="Background"/> (the source's content tiles and those the
        /// overrides reach), by Z then X: every tile for a dense layer.
        /// </summary>
        public List<int2> TilesWithContent(int level)
        {
            var tiles = new List<int2>();
            if (m_Sparse == null)
            {
                for (int tz = 0; tz < TilesZ(level); tz++)
                {
                    for (int tx = 0; tx < TilesX(level); tx++)
                    {
                        tiles.Add(new int2(tx, tz));
                    }
                }

                return tiles;
            }

            var set = new HashSet<int2>(SourceContent(level));
            var reading = new List<int2>();
            foreach (int2 key in m_Overrides.Keys)
            {
                reading.Clear();
                Grid.TilesReading(key, level, reading);
                foreach (int2 t in reading) set.Add(t);
            }

            tiles.AddRange(set);
            tiles.Sort((a, b) => a.y != b.y ? a.y.CompareTo(b.y) : a.x.CompareTo(b.x));
            return tiles;
        }

        HashSet<int2> SourceContent(int level)
        {
            m_SourceContent ??= new HashSet<int2>[LevelCount];
            if (m_SourceContent[level] == null)
            {
                var set = new HashSet<int2>();
                IEnumerable<int2> tiles = m_Sparse.ContentTiles(this, level);
                if (tiles != null)
                {
                    foreach (int2 t in tiles) set.Add(t);
                }

                m_SourceContent[level] = set;
            }

            return m_SourceContent[level];
        }

        public byte[] GetTile(int level, int tx, int tz)
        {
            var key = new TileKey(level, tx, tz);
            if (m_Cache.TryGetValue(key, out var node))
            {
                m_Lru.Remove(node);
                m_Lru.AddLast(node);
                return node.Value.cells;
            }

            var cells = new byte[Size * Size];
            m_Source.FillTile(this, key, cells);
            m_Cache[key] = m_Lru.AddLast((key, cells));
            while (m_Cache.Count > MaxCachedTiles)
            {
                m_Cache.Remove(m_Lru.First.Value.key);
                m_Lru.RemoveFirst();
            }

            return cells;
        }

        /// <summary>The original value of a cell, before scenario or game changes.</summary>
        public byte Original(int level, int i, int j)
        {
            i = math.clamp(i, 0, CellsX(level) - 1);
            j = math.clamp(j, 0, CellsZ(level) - 1);
            if (m_Sparse != null && !SourceContent(level).Contains(new int2(i >> HeightTile.Shift, j >> HeightTile.Shift)))
            {
                return m_Sparse.Background;
            }

            return GetTile(level, i >> HeightTile.Shift, j >> HeightTile.Shift)[((j & HeightTile.Mask) << HeightTile.Shift) + (i & HeightTile.Mask)];
        }

        /// <summary>The current value of a cell.</summary>
        public byte Get(int level, int i, int j)
        {
            if (m_Overrides.Count > 0)
            {
                int i0 = math.clamp(i << level, 0, CellsX(0) - 1);
                int j0 = math.clamp(j << level, 0, CellsZ(0) - 1);
                if (m_Overrides.TryGetValue(new int2(i0 >> HeightTile.Shift, j0 >> HeightTile.Shift), out byte[] tile))
                {
                    byte v = tile[((j0 & HeightTile.Mask) << HeightTile.Shift) + (i0 & HeightTile.Mask)];
                    if (v != NotOverridden)
                    {
                        return v;
                    }
                }
            }

            return Original(level, i, j);
        }

        /// <summary>The current value at a world position, read from a coarser level (for drawing far away).</summary>
        public byte At(float2 xz, int level)
        {
            level = math.clamp(level, 0, LevelCount - 1);
            int2 cell = Grid.CellAt(xz, level);
            return Get(level, cell.x, cell.y);
        }

        /// <summary>The current value at a world position.</summary>
        public byte At(float2 xz)
        {
            int2 cell = Grid.CellAt(xz, 0);
            return Get(0, cell.x, cell.y);
        }

        /// <summary>
        /// Changes the cells within a radius of a point. Who may do this (the
        /// scenario editor, or a political decision in a game) is decided by the caller.
        /// Returns the number of cells changed.
        /// </summary>
        public int Paint(float2 centre, float radius, byte value) => Paint(centre, radius, value, null);

        /// <summary>
        /// Changes the cells within a radius of a point for which allowed(cell
        /// centre) is true (every cell when allowed is null). Returns the number
        /// of cells changed.
        /// </summary>
        public int Paint(float2 centre, float radius, byte value, Func<float2, bool> allowed)
        {
            int2 lo = math.max((int2)math.floor((centre - radius - Map.Min) / CellSize), 0);
            int2 hi = math.min((int2)math.ceil((centre + radius - Map.Min) / CellSize), new int2(CellsX(0) - 1, CellsZ(0) - 1));
            int changed = 0;
            for (int j = lo.y; j <= hi.y; j++)
            {
                for (int i = lo.x; i <= hi.x; i++)
                {
                    float2 position = CellPosition(0, i, j);
                    if (math.distance(position, centre) > radius || Get(0, i, j) == value || (allowed != null && !allowed(position)))
                    {
                        continue;
                    }

                    SetOverride(i, j, value == Original(0, i, j) ? NotOverridden : value);
                    changed++;
                }
            }

            if (changed > 0)
            {
                Revision++;
                Changed?.Invoke(new float4(Map.Min + (float2)lo * CellSize, Map.Min + (float2)hi * CellSize));
            }

            return changed;
        }

        /// <summary>Sets a list of level-0 cells to one value. Returns the number changed.</summary>
        public int SetCells(IReadOnlyList<int2> cells, byte value)
        {
            int changed = 0;
            int2 lo = new int2(int.MaxValue), hi = new int2(int.MinValue);
            foreach (int2 c in cells)
            {
                if (c.x < 0 || c.y < 0 || c.x >= CellsX(0) || c.y >= CellsZ(0) || Get(0, c.x, c.y) == value)
                {
                    continue;
                }

                SetOverride(c.x, c.y, value == Original(0, c.x, c.y) ? NotOverridden : value);
                lo = math.min(lo, c);
                hi = math.max(hi, c);
                changed++;
            }

            if (changed > 0)
            {
                Revision++;
                Changed?.Invoke(new float4(Map.Min + (float2)lo * CellSize, Map.Min + (float2)hi * CellSize));
            }

            return changed;
        }

        void SetOverride(int i, int j, byte value)
        {
            var key = new int2(i >> HeightTile.Shift, j >> HeightTile.Shift);
            if (!m_Overrides.TryGetValue(key, out byte[] tile))
            {
                if (value == NotOverridden)
                {
                    return;
                }

                tile = new byte[Size * Size];
                Array.Fill(tile, NotOverridden);
                m_Overrides[key] = tile;
            }

            tile[((j & HeightTile.Mask) << HeightTile.Shift) + (i & HeightTile.Mask)] = value;
        }

        /// <summary>The override tiles, for saving with a scenario or game.</summary>
        public IEnumerable<KeyValuePair<int2, byte[]>> Overrides => m_Overrides;
        public int OverrideTileCount => m_Overrides.Count;

        public void SetOverrideTile(int2 key, byte[] cells)
        {
            m_Overrides[key] = cells;
            Revision++;
            Changed?.Invoke(new float4(Map.Min, Map.Max));
        }

        /// <summary>
        /// Marks the whole layer changed without changing a cell, for when what
        /// its values mean on screen changed (a district's colour), so views redraw.
        /// </summary>
        public void Touch()
        {
            Revision++;
            Changed?.Invoke(new float4(Map.Min, Map.Max));
        }

        public void Dispose()
        {
            m_Source.Dispose();
            m_Cache.Clear();
            m_Lru.Clear();
        }
    }
}
