using System;
using Unity.Mathematics;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>Address of a tile in the height pyramid.</summary>
    public readonly struct TileKey : IEquatable<TileKey>
    {
        /// <summary>Pyramid level: samples are 2^Level cells apart.</summary>
        public readonly int Level;
        public readonly int X;
        public readonly int Z;

        public TileKey(int level, int x, int z)
        {
            Level = level;
            X = x;
            Z = z;
        }

        public bool Equals(TileKey other) => Level == other.Level && X == other.X && Z == other.Z;
        public override bool Equals(object obj) => obj is TileKey other && Equals(other);
        public override int GetHashCode() => (int)math.hash(new int3(Level, X, Z));
        public override string ToString() => $"L{Level} {X},{Z}";
    }

    /// <summary>
    /// A square block of height samples, <see cref="Size"/> by Size, row-major
    /// (index = z * Size + x). Tiles of level L sample every 2^L cells, so one
    /// tile at a high level covers a large area coarsely: that is what lets a
    /// 200 km map be drawn without loading it all.
    /// </summary>
    public sealed class HeightTile
    {
        public const int Size = 256;
        public const int Shift = 8;
        public const int Mask = Size - 1;

        public readonly TileKey Key;
        public readonly float[] Heights;
        public float MinHeight { get; private set; }
        public float MaxHeight { get; private set; }

        /// <summary>True when every sample is NaN (a water tile with no water).</summary>
        public bool IsEmpty { get; private set; }

        public HeightTile(TileKey key, float[] heights)
        {
            if (heights == null || heights.Length != Size * Size)
            {
                throw new ArgumentException($"A tile holds {Size * Size} heights.", nameof(heights));
            }

            Key = key;
            Heights = heights;
            RecalculateRange();
        }

        public float this[int x, int z] => Heights[(z << Shift) + x];

        public void RecalculateRange()
        {
            float min = float.MaxValue, max = float.MinValue;
            foreach (float h in Heights)
            {
                if (float.IsNaN(h))
                {
                    continue; // dry samples in a water tile
                }

                min = math.min(min, h);
                max = math.max(max, h);
            }

            MinHeight = min;
            MaxHeight = max;
            IsEmpty = min > max;
        }
    }
}
