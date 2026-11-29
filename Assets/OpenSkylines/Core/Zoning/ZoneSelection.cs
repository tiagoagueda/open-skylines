using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>How an area is chosen to zone, or to clear of zoning (issue #687). Part of the command wire format.</summary>
    public enum ZoneShape : byte
    {
        /// <summary>The round brush (<c>PaintZoneCommand</c>).</summary>
        Brush = 0,

        /// <summary>A rectangle dragged along the map's axes.</summary>
        Rectangle = 1,

        /// <summary>Along one stretch of road, to a chosen depth.</summary>
        Strip = 2,

        /// <summary>A whole block closed in by roads and water.</summary>
        Fill = 3,
    }

    /// <summary>The cells of the zoning layer: cell (i, j) stands at the corner plus (i, j) cell sizes.</summary>
    public readonly struct ZoneGrid
    {
        public readonly float MinX, MinZ, CellSize;
        public readonly int Width, Height;

        public ZoneGrid(float minX, float minZ, float cellSize, int width, int height)
        {
            MinX = minX;
            MinZ = minZ;
            CellSize = cellSize;
            Width = width;
            Height = height;
        }

        public float X(int i) => MinX + i * CellSize;
        public float Z(int j) => MinZ + j * CellSize;
        public bool Inside(int i, int j) => i >= 0 && j >= 0 && i < Width && j < Height;
        public int Index(int i, int j) => j * Width + i;

        /// <summary>The cell nearest a point, kept on the grid.</summary>
        public (int X, int Z) CellAt(float x, float z) =>
            (Clamp((int)Math.Round((x - MinX) / CellSize), Width - 1), Clamp((int)Math.Round((z - MinZ) / CellSize), Height - 1));

        static int Clamp(int v, int max) => v < 0 ? 0 : v > max ? max : v;
    }

    /// <summary>What a flood fill found.</summary>
    public enum ZoneFillResult
    {
        /// <summary>A closed block: its cells are in the list.</summary>
        Filled,

        /// <summary>The point is on a road or on water.</summary>
        NotInABlock,

        /// <summary>The land runs to the map's edge or is too large: no closed block.</summary>
        NotEnclosed,
    }

    /// <summary>
    /// Which zoning cells a rectangle, a strip along a road or a block fill
    /// takes (issue #687). Pure geometry over a grid, so it is tested in .NET;
    /// whether each cell may then be zoned stays with the land-use plan and
    /// the city's boundary. Lists are in a fixed order, the same on every machine.
    /// </summary>
    public static class ZoneSelection
    {
        /// <summary>The shallowest and deepest strip, metres, the tool's first and its step.</summary>
        public const float MinDepth = 16f, MaxDepth = 80f, DefaultDepth = 40f, DepthStep = 8f;

        /// <summary>The largest block a fill takes, cells (0.64 km² on 8 m cells).</summary>
        public const int MaxFillCells = 10_000;

        /// <summary>The cells inside a rectangle given by its corners' bounds.</summary>
        public static List<(int X, int Z)> Rectangle(in ZoneGrid grid, float minX, float minZ, float maxX, float maxZ)
        {
            var cells = new List<(int X, int Z)>();
            int i0 = Math.Max(0, (int)Math.Ceiling((minX - grid.MinX) / grid.CellSize));
            int i1 = Math.Min(grid.Width - 1, (int)Math.Floor((maxX - grid.MinX) / grid.CellSize));
            int j0 = Math.Max(0, (int)Math.Ceiling((minZ - grid.MinZ) / grid.CellSize));
            int j1 = Math.Min(grid.Height - 1, (int)Math.Floor((maxZ - grid.MinZ) / grid.CellSize));
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    cells.Add((i, j));
                }
            }

            return cells;
        }

        /// <summary>
        /// Which side of a road's centre line a point is on: +1 right and -1
        /// left, looking along the line, or 0 (both sides) on the road itself.
        /// <paramref name="distance"/> is how far the point is from the line.
        /// </summary>
        public static int SideAt(IReadOnlyList<(float X, float Z)> line, float x, float z, float halfWidth, out float distance)
        {
            distance = Nearest(line, x, z, out float across, out _);
            return distance <= halfWidth ? 0 : across >= 0f ? 1 : -1;
        }

        /// <summary>
        /// The cells of a strip along a road: on one side of its centre line
        /// (<paramref name="side"/> +1 right, -1 left, 0 both), out to
        /// <paramref name="depth"/> metres beyond the road's edge, between the
        /// line's ends. Cells under the road itself are taken too, as the brush
        /// takes them, and half a cell more at the back, so a plot as deep as
        /// the strip lies wholly in it.
        /// </summary>
        public static List<(int X, int Z)> Strip(in ZoneGrid grid, IReadOnlyList<(float X, float Z)> line, float halfWidth, float depth, int side)
        {
            var cells = new List<(int X, int Z)>();
            if (line == null || line.Count < 2) return cells;
            float reach = halfWidth + depth + grid.CellSize * 0.5f;
            Bounds(grid, line, reach, out int i0, out int j0, out int i1, out int j1);
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    float distance = Nearest(line, grid.X(i), grid.Z(j), out float across, out float beyond);
                    if (distance > reach || beyond > grid.CellSize * 0.5f) continue;
                    // The row of cells on the centre line goes with either side.
                    if (side != 0 && across * side < 0f && distance > grid.CellSize * 0.5f) continue;
                    cells.Add((i, j));
                }
            }

            return cells;
        }

        /// <summary>
        /// Marks the cells a road covers: those within its half width of the
        /// centre line, and never less than half a cell, so a road at any angle
        /// leaves no gap a fill could slip through.
        /// </summary>
        public static void Cover(in ZoneGrid grid, IReadOnlyList<(float X, float Z)> line, float halfWidth, HashSet<int> covered)
        {
            if (line == null || line.Count < 2) return;
            float radius = Math.Max(halfWidth, grid.CellSize * 0.5f + 0.1f);
            for (int k = 0; k + 1 < line.Count; k++)
            {
                (float ax, float az) = line[k];
                (float bx, float bz) = line[k + 1];
                int i0 = Math.Max(0, (int)Math.Floor((Math.Min(ax, bx) - radius - grid.MinX) / grid.CellSize));
                int i1 = Math.Min(grid.Width - 1, (int)Math.Ceiling((Math.Max(ax, bx) + radius - grid.MinX) / grid.CellSize));
                int j0 = Math.Max(0, (int)Math.Floor((Math.Min(az, bz) - radius - grid.MinZ) / grid.CellSize));
                int j1 = Math.Min(grid.Height - 1, (int)Math.Ceiling((Math.Max(az, bz) + radius - grid.MinZ) / grid.CellSize));
                for (int j = j0; j <= j1; j++)
                {
                    for (int i = i0; i <= i1; i++)
                    {
                        if (ToPiece(grid.X(i), grid.Z(j), ax, az, bx, bz, out _, out _) <= radius) covered.Add(grid.Index(i, j));
                    }
                }
            }
        }

        /// <summary>
        /// The block around a cell: every cell reached from it edge to edge
        /// without crossing a road or water, then the road cells touching it
        /// (as the brush zones the road's edge, so plots along it lie wholly in
        /// the zone). Land that reaches the map's edge, or more than
        /// <paramref name="maxCells"/> of it, is no closed block.
        /// </summary>
        public static ZoneFillResult Fill(in ZoneGrid grid, int startX, int startZ, Func<int, int, bool> isRoad, Func<int, int, bool> isWater,
            List<(int X, int Z)> cells, int maxCells = MaxFillCells)
        {
            cells.Clear();
            if (!grid.Inside(startX, startZ) || isRoad(startX, startZ) || isWater(startX, startZ)) return ZoneFillResult.NotInABlock;

            var seen = new HashSet<int> { grid.Index(startX, startZ) };
            var open = new Queue<(int X, int Z)>();
            var rim = new List<(int X, int Z)>();
            open.Enqueue((startX, startZ));
            while (open.Count > 0)
            {
                (int x, int z) = open.Dequeue();
                cells.Add((x, z));
                if (x == 0 || z == 0 || x == grid.Width - 1 || z == grid.Height - 1 || cells.Count > maxCells)
                {
                    cells.Clear();
                    return ZoneFillResult.NotEnclosed;
                }

                for (int dz = -1; dz <= 1; dz++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if ((dx == 0 && dz == 0) || !grid.Inside(x + dx, z + dz)) continue;
                        int index = grid.Index(x + dx, z + dz);
                        if (seen.Contains(index)) continue;
                        if (isRoad(x + dx, z + dz))
                        {
                            seen.Add(index);
                            rim.Add((x + dx, z + dz));
                        }
                        else if ((dx == 0 || dz == 0) && !isWater(x + dx, z + dz))
                        {
                            seen.Add(index);
                            open.Enqueue((x + dx, z + dz));
                        }
                    }
                }
            }

            cells.AddRange(rim);
            return ZoneFillResult.Filled;
        }

        static void Bounds(in ZoneGrid grid, IReadOnlyList<(float X, float Z)> line, float reach, out int i0, out int j0, out int i1, out int j1)
        {
            float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
            foreach ((float x, float z) in line)
            {
                minX = Math.Min(minX, x);
                minZ = Math.Min(minZ, z);
                maxX = Math.Max(maxX, x);
                maxZ = Math.Max(maxZ, z);
            }

            i0 = Math.Max(0, (int)Math.Floor((minX - reach - grid.MinX) / grid.CellSize));
            j0 = Math.Max(0, (int)Math.Floor((minZ - reach - grid.MinZ) / grid.CellSize));
            i1 = Math.Min(grid.Width - 1, (int)Math.Ceiling((maxX + reach - grid.MinX) / grid.CellSize));
            j1 = Math.Min(grid.Height - 1, (int)Math.Ceiling((maxZ + reach - grid.MinZ) / grid.CellSize));
        }

        /// <summary>
        /// Distance to a line of pieces; <paramref name="across"/> is positive on
        /// its right, <paramref name="beyond"/> how far past either end of the
        /// whole line the point lies, along it (0 beside it).
        /// </summary>
        static float Nearest(IReadOnlyList<(float X, float Z)> line, float x, float z, out float across, out float beyond)
        {
            float best = float.MaxValue;
            across = 0f;
            beyond = 0f;
            for (int k = 0; k + 1 < line.Count; k++)
            {
                (float ax, float az) = line[k];
                (float bx, float bz) = line[k + 1];
                float d = ToPiece(x, z, ax, az, bx, bz, out float t, out float side);
                if (d >= best) continue;
                best = d;
                across = side;
                float length = (float)Math.Sqrt((bx - ax) * (bx - ax) + (bz - az) * (bz - az));
                beyond = k == 0 && t < 0f ? -t * length : k + 2 == line.Count && t > 1f ? (t - 1f) * length : 0f;
            }

            return best;
        }

        /// <summary>Distance from a point to a straight piece; <paramref name="t"/> is where it falls along it (outside 0 to 1 past an end).</summary>
        static float ToPiece(float x, float z, float ax, float az, float bx, float bz, out float t, out float across)
        {
            float dx = bx - ax, dz = bz - az;
            float squared = dx * dx + dz * dz;
            t = squared < 1e-6f ? 0f : ((x - ax) * dx + (z - az) * dz) / squared;
            float c = t < 0f ? 0f : t > 1f ? 1f : t;
            float px = x - (ax + dx * c), pz = z - (az + dz * c);
            // The right of the direction (dx, dz) is (dz, -dx), as Rect2.Right.
            across = px * dz - pz * dx;
            return (float)Math.Sqrt(px * px + pz * pz);
        }
    }
}
