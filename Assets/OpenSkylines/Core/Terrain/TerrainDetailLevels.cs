using System;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>
    /// The terrain renderer's levels finer than the map's cells (issue #128).
    /// The renderer's chunk quadtree numbers pyramid levels from 0 (the map's
    /// cells) up; the detail levels continue below 0: level -1 has half the
    /// cell spacing, -2 a quarter, down to 1 m (on an 8 m map: 4, 2 and 1 m).
    /// A chunk only splits into them where <see cref="TerrainDetail"/> has
    /// tiles finer than the chunk's own spacing, so the rest of the map costs
    /// nothing. Their vertices are layers 0 + 1 bilinear (as
    /// <c>TerrainMap.CoarseHeightAt</c>) plus the detail residuals; chunks at
    /// level 0 and above add the residuals at their own vertices too, so where
    /// a fine chunk meets a coarse one their shared vertices agree and only
    /// the T-junctions in between are left to the skirts.
    /// Pure C#: tested in .NET (<c>TerrainDetailLevelsTests</c>).
    /// </summary>
    public static class TerrainDetailLevels
    {
        /// <summary>Levels below 0 down to 1 m: 3 on an 8 m map, 2 on a 4 m map, 4 on a 16 m map.</summary>
        public static int FineLevelCount(float cellSize)
        {
            int count = 0;
            for (float s = cellSize * 0.5f; s >= TerrainDetail.FinestSpacing - 1e-4f; s *= 0.5f)
            {
                count++;
            }

            return count;
        }

        /// <summary>Metres between samples at a level: cellSize * 2^level, negative levels finer.</summary>
        public static float Spacing(float cellSize, int level) =>
            level >= 0 ? cellSize * (1 << level) : cellSize / (1 << -level);

        /// <summary>
        /// Samples along an axis at a level below 0, given the map's level-0
        /// samples on it: every cell splits into 2^-level, edges included.
        /// </summary>
        public static int FineSamples(int levelZeroSamples, int level) =>
            ((levelZeroSamples - 1) << -level) + 1;

        /// <summary>
        /// Whether a chunk of <paramref name="spacing"/> metres over a world
        /// rectangle should split into finer chunks: the detail layer holds a
        /// tile in it finer than that spacing.
        /// </summary>
        public static bool HasFinerDetail(TerrainDetail detail, float spacing, float minX, float minZ, float maxX, float maxZ)
        {
            if (detail == null || detail.TileCount == 0)
            {
                return false;
            }

            int finest = detail.FinestSpacingIn(minX, minZ, maxX, maxZ);
            return finest > 0 && finest < spacing - 1e-4f;
        }

        /// <summary>
        /// Adds the detail residual to a grid of heights: element (i, j) of
        /// <paramref name="heights"/> (row-major, <paramref name="width"/> a
        /// row) is the point (x0 + i * spacing, z0 + j * spacing), clamped to
        /// the map. Returns the largest |residual| added (0 when none), which
        /// the renderer adds to its skirts and bounds. Reads each tile once
        /// per run of points in it.
        /// </summary>
        public static float AddResiduals(TerrainDetail detail, float x0, float z0, float spacing, int width, int height, float[] heights)
        {
            if (detail == null || detail.TileCount == 0)
            {
                return 0f;
            }

            float maxX = x0 + (width - 1) * spacing, maxZ = z0 + (height - 1) * spacing;
            if (detail.FinestSpacingIn(Math.Min(x0, maxX), Math.Min(z0, maxZ), Math.Max(x0, maxX), Math.Max(z0, maxZ)) == 0)
            {
                return 0f;
            }

            float largest = 0f;
            int lastX = int.MinValue, lastZ = int.MinValue;
            DetailTile tile = null;
            for (int j = 0; j < height; j++)
            {
                float oz = Clamp(z0 + j * spacing - detail.MinZ, 0f, detail.Length);
                int tz = Math.Min((int)Math.Floor(oz / TerrainDetail.TileSize), detail.TilesZ - 1);
                for (int i = 0; i < width; i++)
                {
                    float ox = Clamp(x0 + i * spacing - detail.MinX, 0f, detail.Width);
                    int tx = Math.Min((int)Math.Floor(ox / TerrainDetail.TileSize), detail.TilesX - 1);
                    if (tx != lastX || tz != lastZ)
                    {
                        tile = detail.GetTile(tx, tz);
                        lastX = tx;
                        lastZ = tz;
                    }

                    if (tile == null)
                    {
                        continue;
                    }

                    float r = tile.Sample(ox - tx * TerrainDetail.TileSize, oz - tz * TerrainDetail.TileSize);
                    heights[j * width + i] += r;
                    if (Math.Abs(r) > largest) largest = Math.Abs(r);
                }
            }

            return largest;
        }

        static float Clamp(float v, float lo, float hi) => v < lo ? lo : v > hi ? hi : v;
    }
}
