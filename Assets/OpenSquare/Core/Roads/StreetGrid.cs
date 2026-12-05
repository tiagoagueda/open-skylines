using System;
using System.Collections.Generic;

namespace OpenSquare.Core.Roads
{
    /// <summary>
    /// A rectangular grid of streets on the map (x, z): <see cref="Columns"/>
    /// blocks along its first side, <see cref="Rows"/> across, each
    /// <see cref="BlockSize"/> along and <see cref="BlockDepth"/> across (square
    /// unless oblong), turned by <see cref="Angle"/>. The grid
    /// tool draws it with three clicks (<see cref="FromCorners"/>) and
    /// <c>BuildRoadGridCommand</c> builds its <see cref="Streets"/> (issue #686).
    /// Pure, so it is tested in .NET.
    /// </summary>
    public readonly struct StreetGrid
    {
        /// <summary>The most blocks a side.</summary>
        public const int MaxBlocks = 32;

        public const float MinBlockSize = 10f;
        public const float MaxBlockSize = 1000f;

        /// <summary>The block sizes the grid tool offers, metres.</summary>
        public static readonly float[] BlockSizes = { 40f, 60f, 80f, 100f, 120f, 150f, 200f, 300f };

        public readonly float CentreX, CentreZ;

        /// <summary>Radians from the map's +x towards +z of the first side.</summary>
        public readonly float Angle;

        public readonly int Columns, Rows;

        /// <summary>A block's length along the first side, metres.</summary>
        public readonly float BlockSize;

        /// <summary>A block's depth across the first side, metres: equal to <see cref="BlockSize"/> unless the blocks are oblong (issue #686, #828).</summary>
        public readonly float BlockDepth;

        public StreetGrid(float centreX, float centreZ, float angle, int columns, int rows, float blockSize)
            : this(centreX, centreZ, angle, columns, rows, blockSize, blockSize)
        {
        }

        public StreetGrid(float centreX, float centreZ, float angle, int columns, int rows, float blockSize, float blockDepth)
        {
            CentreX = centreX;
            CentreZ = centreZ;
            Angle = angle;
            Columns = columns;
            Rows = rows;
            BlockSize = blockSize;
            BlockDepth = blockDepth;
        }

        public float Width => Columns * BlockSize;
        public float Depth => Rows * BlockDepth;

        /// <summary>One street, end to end; <see cref="Edge"/> for the four round the rectangle.</summary>
        public readonly struct Street
        {
            public readonly float X0, Z0, X1, Z1;
            public readonly bool Edge;

            public Street(float x0, float z0, float x1, float z1, bool edge)
            {
                X0 = x0;
                Z0 = z0;
                X1 = x1;
                Z1 = z1;
                Edge = edge;
            }
        }

        /// <summary>The whole blocks nearest a drawn length, from 1 to <see cref="MaxBlocks"/>.</summary>
        public static int BlocksFor(float length, float blockSize) =>
            Math.Max(1, Math.Min(MaxBlocks, (int)Math.Round(length / blockSize, MidpointRounding.AwayFromZero)));

        /// <summary>
        /// The grid of a rectangle drawn with three points: a corner, a second
        /// point along the first side, and any point as far to either side as
        /// the rectangle reaches. It starts at the corner and takes whole
        /// blocks, the nearest number to what was drawn. False when the first
        /// side is too short to have a direction.
        /// </summary>
        public static bool FromCorners(float ax, float az, float bx, float bz, float cx, float cz, float blockSize, out StreetGrid grid) =>
            FromCorners(ax, az, bx, bz, cx, cz, blockSize, blockSize, out grid);

        /// <summary>
        /// <see cref="FromCorners(float, float, float, float, float, float, float, out StreetGrid)"/> with
        /// oblong blocks: <paramref name="blockSize"/> along the first side, <paramref name="blockDepth"/> across it.
        /// </summary>
        public static bool FromCorners(float ax, float az, float bx, float bz, float cx, float cz, float blockSize, float blockDepth, out StreetGrid grid)
        {
            grid = default;
            float dx = bx - ax, dz = bz - az;
            float length = (float)Math.Sqrt(dx * dx + dz * dz);
            if (!(length >= 1f) || !(blockSize >= MinBlockSize) || !(blockDepth >= MinBlockSize))
            {
                return false;
            }

            float ux = dx / length, uz = dz / length;
            // Across: a quarter turn from the first side, towards the third point.
            float depth = (cx - ax) * -uz + (cz - az) * ux;
            float side = depth < 0f ? -1f : 1f;
            int columns = BlocksFor(length, blockSize);
            int rows = BlocksFor(Math.Abs(depth), blockDepth);
            float halfW = columns * blockSize * 0.5f, halfD = rows * blockDepth * 0.5f * side;
            grid = new StreetGrid(ax + ux * halfW - uz * halfD, az + uz * halfW + ux * halfD,
                (float)Math.Atan2(uz, ux), columns, rows, blockSize, blockDepth);
            return true;
        }

        /// <summary>Its streets, in the order they are built: those along the first side, then those across.</summary>
        public List<Street> Streets()
        {
            var streets = new List<Street>(Columns + Rows + 2);
            float ux = (float)Math.Cos(Angle), uz = (float)Math.Sin(Angle);
            float vx = -uz, vz = ux;
            float halfW = Width * 0.5f, halfD = Depth * 0.5f;
            for (int j = 0; j <= Rows; j++)
            {
                float v = -halfD + j * BlockDepth;
                float x = CentreX + vx * v, z = CentreZ + vz * v;
                streets.Add(new Street(x - ux * halfW, z - uz * halfW, x + ux * halfW, z + uz * halfW, j == 0 || j == Rows));
            }

            for (int i = 0; i <= Columns; i++)
            {
                float u = -halfW + i * BlockSize;
                float x = CentreX + ux * u, z = CentreZ + uz * u;
                streets.Add(new Street(x - vx * halfD, z - vz * halfD, x + vx * halfD, z + vz * halfD, i == 0 || i == Columns));
            }

            return streets;
        }

        /// <summary>The next offered block size up or down from <paramref name="size"/>, staying within the list.</summary>
        public static float StepBlockSize(float size, bool larger)
        {
            if (larger)
            {
                foreach (float s in BlockSizes)
                {
                    if (s > size + 0.5f) return s;
                }

                return BlockSizes[BlockSizes.Length - 1];
            }

            for (int i = BlockSizes.Length - 1; i >= 0; i--)
            {
                if (BlockSizes[i] < size - 0.5f) return BlockSizes[i];
            }

            return BlockSizes[0];
        }
    }
}
