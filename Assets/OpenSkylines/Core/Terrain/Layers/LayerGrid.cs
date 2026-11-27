using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>
    /// The grid of a map layer: its cell size against the terrain's and its
    /// tile pyramid (256x256 tiles; level L samples every 2^L level-0 cells).
    /// Shared by every kind of layer (category layers, number layers), so
    /// they all agree on cells, tiles and the cell factor kept in the map file.
    ///
    /// The cell factor is a signed power of two: 1, 2, 4... make cells that
    /// many times the terrain's cell; -2, -4, -8... make them that many times
    /// finer (a 2 m layer on an 8 m map is -4), down to <see cref="MinCellSize"/>.
    /// A fine layer's level 0 has many cells, so it is normally sparse: only
    /// tiles that hold something are kept (see <see cref="CategoryLayer.IsSparse"/>).
    /// </summary>
    public readonly struct LayerGrid : IEquatable<LayerGrid>
    {
        public const int Size = HeightTile.Size;

        /// <summary>The finest cell a layer may have, in metres.</summary>
        public const float MinCellSize = 1f;

        public readonly MapDefinition Map;

        /// <summary>Signed power of two: 1, 2, 4... coarser than the terrain; -2, -4... finer.</summary>
        public readonly int CellFactor;

        /// <summary>log2 of the layer cell over the terrain cell: negative for a fine layer.</summary>
        public readonly int CellShift;

        public readonly int LevelCount;

        public LayerGrid(MapDefinition map, int cellFactor)
        {
            if (!IsValidFactor(cellFactor))
            {
                throw new ArgumentException($"The cell factor must be a power of two (1, 2, 4... or -2, -4... for cells finer than the terrain's), not {cellFactor}.", nameof(cellFactor));
            }

            if (map.CellSize * Scale(cellFactor) < MinCellSize - 1e-4f)
            {
                throw new ArgumentException($"A cell factor of {cellFactor} on a {map.CellSize} m map makes cells finer than {MinCellSize} m.", nameof(cellFactor));
            }

            Map = map;
            CellFactor = cellFactor;
            int magnitude = math.abs(cellFactor);
            CellShift = math.tzcnt(magnitude) * (cellFactor < 0 ? -1 : 1);
            LevelCount = 1;
            while (TilesAt(map, cellFactor, LevelCount - 1).x > 1 || TilesAt(map, cellFactor, LevelCount - 1).y > 1)
            {
                LevelCount++;
            }
        }

        /// <summary>True for 1, 2, 4... and -2, -4, -8...</summary>
        public static bool IsValidFactor(int cellFactor)
        {
            if (cellFactor == 0 || cellFactor == -1 || cellFactor == int.MinValue) return false;
            int magnitude = math.abs(cellFactor);
            return (magnitude & (magnitude - 1)) == 0;
        }

        /// <summary>The layer cell over the terrain cell: 4 for factor 4, 0.25 for factor -4.</summary>
        public static float Scale(int cellFactor) => cellFactor > 0 ? cellFactor : 1f / -cellFactor;

        /// <summary>
        /// The cell factor whose cells are closest to <paramref name="cellSize"/>
        /// metres on a map of <paramref name="terrainCellSize"/> m cells (never
        /// finer than <see cref="MinCellSize"/>): 2 m on an 8 m map is -4.
        /// </summary>
        public static int FactorFor(float terrainCellSize, float cellSize)
        {
            cellSize = math.max(cellSize, MinCellSize);
            int shift = (int)math.round(math.log2(cellSize / terrainCellSize));
            while (terrainCellSize * math.pow(2f, shift) < MinCellSize - 1e-4f) shift++;
            return shift >= 0 ? 1 << shift : -(1 << -shift);
        }

        /// <summary>
        /// The cell factor of a cell shift (log2 of the layer cell over the
        /// terrain's, as <see cref="CellShift"/> and the number layers' CellShift
        /// count it): 2 is 4, -2 is -4, 0 is 1.
        /// </summary>
        public static int FactorOfShift(int cellShift) => cellShift >= 0 ? 1 << cellShift : -(1 << -cellShift);

        public float CellSize => Map.CellSize * Scale(CellFactor);

        /// <summary>True when the cells are finer than the terrain's.</summary>
        public bool IsFine => CellFactor < 0;

        public int CellsX(int level) => Count(Cells0(Map.Width, CellSize), level);
        public int CellsZ(int level) => Count(Cells0(Map.Length, CellSize), level);
        public int TilesX(int level) => (CellsX(level) + Size - 1) / Size;
        public int TilesZ(int level) => (CellsZ(level) + Size - 1) / Size;

        static int Cells0(float extent, float cellSize) => (int)math.ceil(extent / cellSize) + 1;

        static int Count(int cells0, int level) => ((cells0 - 1) >> level) + 1 + (((cells0 - 1) & ((1 << level) - 1)) != 0 ? 1 : 0);

        static int2 TilesAt(MapDefinition map, int cellFactor, int level)
        {
            float cellSize = map.CellSize * Scale(cellFactor);
            return new int2(
                (Count(Cells0(map.Width, cellSize), level) + Size - 1) / Size,
                (Count(Cells0(map.Length, cellSize), level) + Size - 1) / Size);
        }

        /// <summary>World X/Z of the centre of level-L cell (i, j); level-0 cells are centred on their sample point.</summary>
        public float2 CellPosition(int level, int i, int j) =>
            Map.Clamp(Map.Min + new float2(i, j) * CellSize * (1 << level));

        /// <summary>The level-L cell whose centre is nearest a world position (clamped to the map).</summary>
        public int2 CellAt(float2 xz, int level) =>
            (int2)math.round((Map.Clamp(xz) - Map.Min) / (CellSize * (1 << level)));

        /// <summary>The tile (at its own level) holding a cell.</summary>
        public static int2 TileOf(int2 cell) => cell >> HeightTile.Shift;

        /// <summary>Index of a cell in its tile's array.</summary>
        public static int IndexInTile(int i, int j) => ((j & HeightTile.Mask) << HeightTile.Shift) + (i & HeightTile.Mask);

        /// <summary>
        /// The level-L tiles that read cells of a level-0 tile. Level-L cell i
        /// reads level-0 cell min(i * 2^L, last), so the last level-0 tile of a
        /// row is also read by the level-L cells past the map's edge.
        /// </summary>
        public void TilesReading(int2 tile0, int level, List<int2> into)
        {
            int2 lo = tile0 >> level;
            int2 hi = lo;
            if (tile0.x == TilesX(0) - 1) hi.x = TilesX(level) - 1;
            if (tile0.y == TilesZ(0) - 1) hi.y = TilesZ(level) - 1;
            for (int z = lo.y; z <= hi.y; z++)
            {
                for (int x = lo.x; x <= hi.x; x++)
                {
                    into.Add(new int2(x, z));
                }
            }
        }

        public bool Equals(LayerGrid other) =>
            CellFactor == other.CellFactor && Map.CellSize == other.Map.CellSize && Map.Width == other.Map.Width && Map.Length == other.Map.Length;

        public override bool Equals(object obj) => obj is LayerGrid other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(CellFactor, Map.CellSize, Map.Width, Map.Length);
    }
}
