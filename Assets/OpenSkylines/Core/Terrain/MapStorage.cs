using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>
    /// How a map is kept on disk. A map is a folder:
    ///
    ///   map.json                  definition and where layer 0 comes from
    ///   layer0/L{level}/{x}_{z}.bin   (file maps only) one tile of 256x256 16-bit
    ///                             heights, deflate-compressed, for every level of the pyramid
    ///
    /// Invented maps store only their generator settings, since layer 0 can be
    /// regenerated exactly. Layer 1 belongs to a save game, not to the map, and
    /// is written with <see cref="WriteLayer1"/>.
    /// </summary>
    public static class MapStorage
    {
        public const string MapFileName = "map.json";
        const int FormatVersion = 1;
        const uint Layer1Magic = 0x314C534F; // "OSL1"

        [Serializable]
        class MapFile
        {
            public int Version = FormatVersion;
            public string Name;
            public MapDefinition Definition;

            /// <summary>"procedural", "flat" or "tiles".</summary>
            public string Source;
            public ProceduralSettings Procedural;
            public float FlatHeight;

            /// <summary>Free text: where the elevation data came from, its licence and attribution.</summary>
            public string Attribution;
        }

        public static string DefaultMapsFolder => Path.Combine(Application.persistentDataPath, "Maps");

        /// <summary>Saves an invented map: just its definition and generator settings.</summary>
        public static void WriteProcedural(string folder, string name, MapDefinition definition, ProceduralSettings settings)
        {
            Directory.CreateDirectory(folder);
            WriteMapFile(folder, new MapFile { Name = name, Definition = definition, Source = "procedural", Procedural = settings });
        }

        /// <summary>
        /// Saves a map whose layer 0 is stored as tiles, writing every tile of every
        /// pyramid level from the given source (an importer, or a generator being baked).
        /// </summary>
        public static void WriteTiles(string folder, string name, MapDefinition definition, IHeightSource source,
            string attribution = null, Action<float> progress = null)
        {
            Directory.CreateDirectory(folder);
            var map = new TerrainMap(definition, source) { MaxCachedTiles = 4 };
            int total = 0, done = 0;
            for (int level = 0; level < map.LevelCount; level++)
            {
                total += map.TilesX(level) * map.TilesZ(level);
            }

            var heights = new float[HeightTile.Size * HeightTile.Size];
            for (int level = 0; level < map.LevelCount; level++)
            {
                string levelFolder = Path.Combine(folder, "layer0", "L" + level);
                Directory.CreateDirectory(levelFolder);
                for (int tz = 0; tz < map.TilesZ(level); tz++)
                {
                    for (int tx = 0; tx < map.TilesX(level); tx++)
                    {
                        source.FillTile(definition, new TileKey(level, tx, tz), heights);
                        WriteTile(Path.Combine(levelFolder, $"{tx}_{tz}.bin"), definition, heights);
                        progress?.Invoke(++done / (float)total);
                    }
                }
            }

            WriteMapFile(folder, new MapFile { Name = name, Definition = definition, Source = "tiles", Attribution = attribution });
        }

        /// <summary>Opens a map folder.</summary>
        public static TerrainMap Load(string folder, out string name)
        {
            MapFile file = JsonUtility.FromJson<MapFile>(File.ReadAllText(Path.Combine(folder, MapFileName)));
            if (file == null || file.Version > FormatVersion)
            {
                throw new InvalidDataException($"{folder} is not a map this version can read.");
            }

            name = file.Name;
            IHeightSource source = file.Source switch
            {
                "procedural" => new ProceduralHeightSource(file.Procedural),
                "flat" => new FlatHeightSource(file.FlatHeight),
                "tiles" => new TileFileHeightSource(folder),
                _ => throw new InvalidDataException($"Unknown layer 0 source '{file.Source}'."),
            };
            return new TerrainMap(file.Definition, source);
        }

        static void WriteMapFile(string folder, MapFile file) =>
            File.WriteAllText(Path.Combine(folder, MapFileName), JsonUtility.ToJson(file, prettyPrint: true));

        internal static void WriteTile(string path, in MapDefinition definition, float[] heights)
        {
            var raw = new byte[heights.Length * 2];
            for (int i = 0; i < heights.Length; i++)
            {
                ushort v = definition.Encode(heights[i]);
                raw[2 * i] = (byte)v;
                raw[2 * i + 1] = (byte)(v >> 8);
            }

            using FileStream stream = File.Create(path);
            using var deflate = new DeflateStream(stream, System.IO.Compression.CompressionLevel.Optimal);
            deflate.Write(raw, 0, raw.Length);
        }

        internal static bool ReadTile(string path, in MapDefinition definition, float[] heights)
        {
            if (!File.Exists(path))
            {
                return false;
            }

            var raw = new byte[heights.Length * 2];
            using (FileStream stream = File.OpenRead(path))
            using (var deflate = new DeflateStream(stream, CompressionMode.Decompress))
            {
                int read = 0;
                while (read < raw.Length)
                {
                    int n = deflate.Read(raw, read, raw.Length - read);
                    if (n == 0)
                    {
                        throw new InvalidDataException($"{path} is truncated.");
                    }

                    read += n;
                }
            }

            for (int i = 0; i < heights.Length; i++)
            {
                heights[i] = definition.Decode((ushort)(raw[2 * i] | (raw[2 * i + 1] << 8)));
            }

            return true;
        }

        // ------------------------------------------------------------------ layer 1

        /// <summary>Writes the terraforming delta (only the edited tiles) into a save game stream.</summary>
        public static void WriteLayer1(TerrainMap map, BinaryWriter writer)
        {
            var tiles = new List<KeyValuePair<int2, float[]>>(map.DeltaTiles);
            tiles.Sort((a, b) => a.Key.y != b.Key.y ? a.Key.y.CompareTo(b.Key.y) : a.Key.x.CompareTo(b.Key.x));

            writer.Write(Layer1Magic);
            writer.Write(FormatVersion);
            writer.Write(tiles.Count);
            foreach (KeyValuePair<int2, float[]> tile in tiles)
            {
                writer.Write(tile.Key.x);
                writer.Write(tile.Key.y);
                foreach (float v in tile.Value)
                {
                    writer.Write(v);
                }
            }
        }

        /// <summary>Replaces the map's terraforming delta with the one in a save game stream.</summary>
        public static void ReadLayer1(TerrainMap map, BinaryReader reader)
        {
            if (reader.ReadUInt32() != Layer1Magic)
            {
                throw new InvalidDataException("Not a terraforming layer.");
            }

            int version = reader.ReadInt32();
            if (version > FormatVersion)
            {
                throw new InvalidDataException($"Terraforming layer version {version} is newer than this game.");
            }

            map.ClearDeltas();
            int count = reader.ReadInt32();
            for (int t = 0; t < count; t++)
            {
                var key = new int2(reader.ReadInt32(), reader.ReadInt32());
                var values = new float[HeightTile.Size * HeightTile.Size];
                for (int i = 0; i < values.Length; i++)
                {
                    values[i] = reader.ReadSingle();
                }

                map.SetDeltaTile(key, values);
            }

            map.CommitDeltas(new float4(map.Definition.Min, map.Definition.Max));
        }
    }

    /// <summary>Layer 0 read from a map folder's tile files.</summary>
    public sealed class TileFileHeightSource : IHeightSource
    {
        readonly string m_Folder;

        public TileFileHeightSource(string folder) => m_Folder = folder;

        public void FillTile(in MapDefinition map, TileKey key, float[] heights)
        {
            string path = Path.Combine(m_Folder, "layer0", "L" + key.Level, $"{key.X}_{key.Z}.bin");
            if (!MapStorage.ReadTile(path, map, heights))
            {
                // A missing tile reads as sea floor rather than failing the whole map.
                Array.Fill(heights, map.SeaLevel - 10f);
            }
        }

        public void Dispose()
        {
        }
    }
}
