using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>
    /// One tile of the detail layer: <see cref="TerrainDetail.TileSize"/>
    /// metres square, holding residual heights every <see cref="Spacing"/>
    /// metres (4, 2 or 1), row-major (index = z * SamplesPerSide + x). Edge
    /// samples are shared with the neighbouring tile and always equal there.
    /// </summary>
    public sealed class DetailTile
    {
        /// <summary>Tile coordinate: the tile's corner is the map's minimum corner plus (X, Z) * TileSize.</summary>
        public readonly int X;
        public readonly int Z;

        /// <summary>Metres between samples: 4, 2 or 1. Only ever gets finer.</summary>
        public int Spacing { get; private set; }

        /// <summary>Residuals in metres, added to layers 0 and 1 interpolated.</summary>
        public float[] Residuals { get; private set; }

        internal DetailTile(int x, int z, int spacing)
        {
            X = x;
            Z = z;
            Spacing = spacing;
            int n = SamplesFor(spacing);
            Residuals = new float[n * n];
        }

        internal DetailTile(int x, int z, int spacing, float[] residuals)
        {
            X = x;
            Z = z;
            Spacing = spacing;
            Residuals = residuals;
        }

        /// <summary>Samples along each side: TileSize / Spacing + 1.</summary>
        public int SamplesPerSide => SamplesFor(Spacing);

        internal static int SamplesFor(int spacing) => TerrainDetail.TileSize / spacing + 1;

        /// <summary>Residual at local sample (x, z).</summary>
        public float this[int x, int z] => Residuals[z * SamplesPerSide + x];

        /// <summary>Residual at a point given in metres from the tile's corner (0 to TileSize), bilinear.</summary>
        public float Sample(float u, float v)
        {
            int n = SamplesPerSide;
            float gx = Clamp(u / Spacing, 0f, n - 1);
            float gz = Clamp(v / Spacing, 0f, n - 1);
            int i = Math.Min((int)Math.Floor(gx), n - 2);
            int j = Math.Min((int)Math.Floor(gz), n - 2);
            float fx = gx - i, fz = gz - j;
            int row = j * n + i;
            float a = Residuals[row] + (Residuals[row + 1] - Residuals[row]) * fx;
            float b = Residuals[row + n] + (Residuals[row + n + 1] - Residuals[row + n]) * fx;
            return a + (b - a) * fz;
        }

        /// <summary>Lowest and highest residual, for bounds (the renderer's culling).</summary>
        public void Range(out float min, out float max)
        {
            min = float.MaxValue;
            max = float.MinValue;
            foreach (float r in Residuals)
            {
                if (r < min) min = r;
                if (r > max) max = r;
            }
        }

        /// <summary>True when every residual is zero: the tile adds nothing and is dropped.</summary>
        public bool IsFlat => Array.TrueForAll(Residuals, r => r == 0f);

        /// <summary>
        /// Resamples the tile to a finer spacing. The finer grid holds every
        /// old sample, and the new ones are interpolated between them, so the
        /// surface does not move.
        /// </summary>
        internal void Refine(int spacing)
        {
            if (spacing >= Spacing)
            {
                return;
            }

            int n = SamplesFor(spacing);
            var finer = new float[n * n];
            for (int z = 0; z < n; z++)
            {
                for (int x = 0; x < n; x++)
                {
                    finer[z * n + x] = Sample(x * spacing, z * spacing);
                }
            }

            Spacing = spacing;
            Residuals = finer;
        }

        internal void Set(int x, int z, float value) => Residuals[z * SamplesPerSide + x] = value;

        static float Clamp(float v, float lo, float hi) => v < lo ? lo : v > hi ? hi : v;
    }

    /// <summary>
    /// The detail layer of the ground (issue #127; "Adaptive terrain
    /// resolution" in docs/ROADMAP.md): sparse tiles of
    /// <see cref="TileSize"/> metres that split the map's cells into 4, 2 or
    /// 1 m only where something is built. Each tile holds <em>residuals</em>,
    /// heights added to layers 0 and 1 interpolated, so a new tile (all
    /// zeros) starts exactly as the coarse surface and nothing jumps, and a
    /// later coarse edit (the terraform brush) still shows through it.
    ///
    /// A tile is a quadtree leaf with one spacing; writing at a finer spacing
    /// refines it (interpolating, so the surface stays put). A sample on a
    /// tile's edge is written into every tile that holds it, refining them
    /// all, so neighbouring tiles always agree along their shared edge and
    /// the surface has no steps between tiles.
    ///
    /// Only player actions write it (through <c>Terraformer</c>), and
    /// it is saved with the game (core.map, version 2), so it is
    /// deterministic. Pure C#: no Unity types, so it is tested in .NET.
    /// </summary>
    public sealed class TerrainDetail
    {
        /// <summary>Side of a detail tile in metres. A multiple of every map spacing (4, 8, 16 m).</summary>
        public const int TileSize = 64;

        /// <summary>The detail spacings, coarsest first, in metres.</summary>
        public static readonly int[] Spacings = { 4, 2, 1 };

        public const int CoarsestSpacing = 4;
        public const int FinestSpacing = 1;

        const uint Magic = 0x444C534F; // "OSLD"
        const int FormatVersion = 1;

        readonly Dictionary<long, DetailTile> m_Tiles = new Dictionary<long, DetailTile>();

        /// <summary>The map's minimum corner and extent, in metres.</summary>
        public readonly float MinX, MinZ, Width, Length;

        /// <summary>The map's grid spacing; detail must be finer.</summary>
        public readonly float CellSize;

        public readonly int TilesX, TilesZ;

        public TerrainDetail(float minX, float minZ, float width, float length, float cellSize)
        {
            MinX = minX;
            MinZ = minZ;
            Width = width;
            Length = length;
            CellSize = cellSize;
            TilesX = Math.Max(1, (int)Math.Ceiling(width / TileSize));
            TilesZ = Math.Max(1, (int)Math.Ceiling(length / TileSize));
        }

        public int TileCount => m_Tiles.Count;

        /// <summary>Counts changes, so views can tell they are stale.</summary>
        public uint Revision { get; private set; }

        /// <summary>The tiles in a fixed order (by Z, then X).</summary>
        public List<DetailTile> SortedTiles()
        {
            var tiles = new List<DetailTile>(m_Tiles.Values);
            tiles.Sort((a, b) => a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.X.CompareTo(b.X));
            return tiles;
        }

        public IEnumerable<DetailTile> Tiles => m_Tiles.Values;

        /// <summary>The tile at a tile coordinate; null where there is no detail.</summary>
        public DetailTile GetTile(int tx, int tz) => m_Tiles.TryGetValue(Key(tx, tz), out DetailTile tile) ? tile : null;

        // ------------------------------------------------------------------ spacing

        /// <summary>Whether detail can be written at this spacing on this map: 4, 2 or 1 m, finer than the map's cells.</summary>
        public bool Allows(int spacing) => (spacing == 4 || spacing == 2 || spacing == 1) && spacing < CellSize;

        /// <summary>
        /// The coarsest allowed spacing no coarser than <paramref name="wanted"/>
        /// metres (at least 1 m): what a tool asks for when it needs about that much detail.
        /// </summary>
        public int SpacingFor(float wanted)
        {
            foreach (int s in Spacings)
            {
                if (s <= wanted && Allows(s)) return s;
            }

            return FinestSpacing;
        }

        /// <summary>Samples across a terraform brush's radius that it works at (issue #130).</summary>
        public const float BrushSamplesPerRadius = 8f;

        /// <summary>
        /// The detail spacing a terraform brush of this radius works at (issue
        /// #130): about <see cref="BrushSamplesPerRadius"/> samples across its
        /// radius, so a small brush shapes the ground finer than the map's
        /// cells; 0 when the map's own cells are fine enough (a large brush,
        /// which paints layer 1).
        /// </summary>
        public int SpacingForBrush(float radius)
        {
            float wanted = radius / BrushSamplesPerRadius;
            if (!(wanted < CellSize)) return 0;
            int spacing = SpacingFor(wanted);
            return Allows(spacing) ? spacing : 0;
        }

        // ------------------------------------------------------------------ reading

        /// <summary>
        /// Residual at a world position (bilinear in its tile); 0 where there
        /// is no detail. Positions outside the map read the nearest edge.
        /// </summary>
        public float ResidualAt(float x, float z)
        {
            if (m_Tiles.Count == 0)
            {
                return 0f;
            }

            float ox = Clamp(x - MinX, 0f, Width), oz = Clamp(z - MinZ, 0f, Length);
            int tx = Math.Min((int)Math.Floor(ox / TileSize), TilesX - 1);
            int tz = Math.Min((int)Math.Floor(oz / TileSize), TilesZ - 1);
            return m_Tiles.TryGetValue(Key(tx, tz), out DetailTile tile)
                ? tile.Sample(ox - tx * TileSize, oz - tz * TileSize)
                : 0f;
        }

        /// <summary>The detail spacing at a world position, 0 where there is none (the map's own cells).</summary>
        public int SpacingAt(float x, float z)
        {
            float ox = Clamp(x - MinX, 0f, Width), oz = Clamp(z - MinZ, 0f, Length);
            DetailTile tile = GetTile(Math.Min((int)Math.Floor(ox / TileSize), TilesX - 1), Math.Min((int)Math.Floor(oz / TileSize), TilesZ - 1));
            return tile?.Spacing ?? 0;
        }

        /// <summary>
        /// The finest detail spacing in a world rectangle, 0 when it has no
        /// detail: what the renderer asks to know whether to go below the map's cells.
        /// </summary>
        public int FinestSpacingIn(float minX, float minZ, float maxX, float maxZ)
        {
            if (m_Tiles.Count == 0)
            {
                return 0;
            }

            int tx0 = TileX(minX), tx1 = TileX(maxX), tz0 = TileZ(minZ), tz1 = TileZ(maxZ);
            int finest = 0;
            if ((long)(tx1 - tx0 + 1) * (tz1 - tz0 + 1) > m_Tiles.Count)
            {
                foreach (DetailTile tile in m_Tiles.Values)
                {
                    if (tile.X >= tx0 && tile.X <= tx1 && tile.Z >= tz0 && tile.Z <= tz1 && (finest == 0 || tile.Spacing < finest)) finest = tile.Spacing;
                }

                return finest;
            }

            for (int tz = tz0; tz <= tz1; tz++)
            {
                for (int tx = tx0; tx <= tx1; tx++)
                {
                    DetailTile tile = GetTile(tx, tz);
                    if (tile != null && (finest == 0 || tile.Spacing < finest)) finest = tile.Spacing;
                }
            }

            return finest;
        }

        int TileX(float x) => Math.Min((int)Math.Floor(Clamp(x - MinX, 0f, Width) / TileSize), TilesX - 1);
        int TileZ(float z) => Math.Min((int)Math.Floor(Clamp(z - MinZ, 0f, Length) / TileSize), TilesZ - 1);

        // ------------------------------------------------------------------ samples

        /// <summary>
        /// Samples at a spacing are numbered from the map's minimum corner:
        /// sample (sx, sz) is at MinX + sx * spacing, MinZ + sz * spacing.
        /// </summary>
        public void SamplePosition(int spacing, int sx, int sz, out float x, out float z)
        {
            x = MinX + sx * spacing;
            z = MinZ + sz * spacing;
        }

        /// <summary>Number of samples along X and Z at a spacing (both map edges included).</summary>
        public int SamplesX(int spacing) => (int)Math.Round(Width / spacing) + 1;
        public int SamplesZ(int spacing) => (int)Math.Round(Length / spacing) + 1;

        /// <summary>
        /// The samples at a spacing inside a world rectangle, clipped to the
        /// map; false when none are.
        /// </summary>
        public bool SampleRange(int spacing, float minX, float minZ, float maxX, float maxZ,
            out int sx0, out int sz0, out int sx1, out int sz1)
        {
            sx0 = Math.Max(0, (int)Math.Ceiling((minX - MinX) / spacing));
            sz0 = Math.Max(0, (int)Math.Ceiling((minZ - MinZ) / spacing));
            sx1 = Math.Min(SamplesX(spacing) - 1, (int)Math.Floor((maxX - MinX) / spacing));
            sz1 = Math.Min(SamplesZ(spacing) - 1, (int)Math.Floor((maxZ - MinZ) / spacing));
            return sx0 <= sx1 && sz0 <= sz1;
        }

        /// <summary>Residual at sample (sx, sz) of a spacing: exact where the tile is that fine, interpolated where it is coarser.</summary>
        public float Residual(int spacing, int sx, int sz)
        {
            SamplePosition(spacing, sx, sz, out float x, out float z);
            return ResidualAt(x, z);
        }

        // ------------------------------------------------------------------ writing

        /// <summary>
        /// Sets the residual at sample (sx, sz) of a spacing, in every tile
        /// that holds it (up to four, on edges and corners), making or
        /// refining those tiles as needed. Samples off the map are ignored.
        /// Only <c>Terraformer</c> and loading call this; follow with
        /// <c>TerrainMap.CommitDeltas</c>.
        /// </summary>
        internal void SetResidual(int spacing, int sx, int sz, float value)
        {
            if (spacing != 4 && spacing != 2 && spacing != 1)
            {
                throw new ArgumentOutOfRangeException(nameof(spacing), spacing, "Detail spacing is 4, 2 or 1 m.");
            }

            if (sx < 0 || sz < 0 || sx >= SamplesX(spacing) || sz >= SamplesZ(spacing))
            {
                return;
            }

            int perTile = TileSize / spacing;
            int tx = sx / perTile, tz = sz / perTile;
            bool onX = sx % perTile == 0 && tx > 0, onZ = sz % perTile == 0 && tz > 0;
            for (int dz = onZ ? -1 : 0; dz <= 0; dz++)
            {
                for (int dx = onX ? -1 : 0; dx <= 0; dx++)
                {
                    int x = tx + dx, z = tz + dz;
                    if (x >= TilesX || z >= TilesZ) continue;
                    long key = Key(x, z);
                    if (!m_Tiles.TryGetValue(key, out DetailTile tile))
                    {
                        if (value == 0f) continue; // no tile reads as zero already
                        tile = new DetailTile(x, z, spacing);
                        m_Tiles.Add(key, tile);
                    }
                    else
                    {
                        tile.Refine(spacing);
                    }

                    int step = spacing / tile.Spacing;
                    tile.Set((sx - x * perTile) * step, (sz - z * perTile) * step, value);
                }
            }
        }

        /// <summary>Refines the tile at a tile coordinate to a spacing, making it (flat) if it is missing.</summary>
        internal DetailTile Refine(int tx, int tz, int spacing)
        {
            if (spacing != 4 && spacing != 2 && spacing != 1) throw new ArgumentOutOfRangeException(nameof(spacing));
            long key = Key(tx, tz);
            if (!m_Tiles.TryGetValue(key, out DetailTile tile))
            {
                tile = new DetailTile(tx, tz, spacing);
                m_Tiles.Add(key, tile);
            }

            tile.Refine(spacing);
            return tile;
        }

        /// <summary>Drops tiles that went back to all zeros and counts a change.</summary>
        internal void Commit()
        {
            var flat = new List<long>();
            foreach (KeyValuePair<long, DetailTile> pair in m_Tiles)
            {
                if (pair.Value.IsFlat) flat.Add(pair.Key);
            }

            foreach (long key in flat) m_Tiles.Remove(key);
            Revision++;
        }

        internal void Clear()
        {
            if (m_Tiles.Count == 0) return;
            m_Tiles.Clear();
            Revision++;
        }

        // ------------------------------------------------------------------ saving

        /// <summary>Writes every tile (by Z, then X): its coordinate, spacing and residuals.</summary>
        public void Write(BinaryWriter writer)
        {
            List<DetailTile> tiles = SortedTiles();
            writer.Write(Magic);
            writer.Write(FormatVersion);
            writer.Write(tiles.Count);
            foreach (DetailTile tile in tiles)
            {
                writer.Write(tile.X);
                writer.Write(tile.Z);
                writer.Write((byte)tile.Spacing);
                foreach (float r in tile.Residuals) writer.Write(r);
            }
        }

        /// <summary>Replaces every tile with those written by <see cref="Write"/>.</summary>
        public void Read(BinaryReader reader)
        {
            if (reader.ReadUInt32() != Magic)
            {
                throw new InvalidDataException("Not a terrain detail layer.");
            }

            int version = reader.ReadInt32();
            if (version > FormatVersion)
            {
                throw new InvalidDataException($"Terrain detail layer version {version} is newer than this game.");
            }

            // The coarsest tile (4 m) is the smallest: a count the bytes cannot hold even so is refused (#444).
            int count = Saving.BoundedRead.Count(reader, 9 + 4 * DetailTile.SamplesFor(4) * DetailTile.SamplesFor(4), what: "the terrain detail tiles");
            m_Tiles.Clear();
            for (int t = 0; t < count; t++)
            {
                int x = reader.ReadInt32(), z = reader.ReadInt32();
                int spacing = reader.ReadByte();
                if (spacing != 4 && spacing != 2 && spacing != 1)
                {
                    throw new InvalidDataException($"Terrain detail tile {x},{z} has spacing {spacing} m.");
                }

                int n = DetailTile.SamplesFor(spacing);
                var residuals = new float[n * n];
                for (int i = 0; i < residuals.Length; i++) residuals[i] = reader.ReadSingle();
                if (x < 0 || z < 0 || x >= TilesX || z >= TilesZ) continue; // off this map
                m_Tiles[Key(x, z)] = new DetailTile(x, z, spacing, residuals);
            }

            Revision++;
        }

        static long Key(int tx, int tz) => ((long)tz << 32) | (uint)tx;

        static float Clamp(float v, float lo, float hi) => v < lo ? lo : v > hi ? hi : v;
    }
}
