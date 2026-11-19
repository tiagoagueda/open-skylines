using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace OpenSkylines.Core.Saving
{
    /// <summary>
    /// What the load page shows without reading the whole file, plus what a
    /// save needs before its world can be built: the packages and ruleset.
    /// </summary>
    public sealed class SaveHeader
    {
        /// <summary>Game version that wrote the file.</summary>
        public string GameVersion = string.Empty;

        /// <summary>When it was written, UTC ticks.</summary>
        public long SavedUtcTicks;

        /// <summary>The name the player gave the save.</summary>
        public string Title = string.Empty;

        /// <summary>The map's name.</summary>
        public string MapName = string.Empty;

        /// <summary>Movement clock and calendar at the moment of saving.</summary>
        public ulong Tick;
        public long CalendarMs;
        public uint WorldSeed;

        /// <summary>Exact packages in load order (<c>ModSetRecord.Serialise</c>: one "id version" line each).</summary>
        public string ModSet = string.Empty;

        /// <summary>Full id of the ruleset in force, and whether a scenario imposed it.</summary>
        public string RulesetId = string.Empty;
        public bool RulesetImposed;

        /// <summary>True for autosaves, which the game rotates and may overwrite.</summary>
        public bool IsAutosave;

        public DateTime SavedUtc => new DateTime(SavedUtcTicks, DateTimeKind.Utc);

        internal void Write(BinaryWriter w)
        {
            w.Write(GameVersion ?? string.Empty);
            w.Write(SavedUtcTicks);
            w.Write(Title ?? string.Empty);
            w.Write(MapName ?? string.Empty);
            w.Write(Tick);
            w.Write(CalendarMs);
            w.Write(WorldSeed);
            w.Write(ModSet ?? string.Empty);
            w.Write(RulesetId ?? string.Empty);
            w.Write(RulesetImposed);
            w.Write(IsAutosave);
        }

        internal static SaveHeader Read(BinaryReader r) => new SaveHeader
        {
            GameVersion = r.ReadString(),
            SavedUtcTicks = r.ReadInt64(),
            Title = r.ReadString(),
            MapName = r.ReadString(),
            Tick = r.ReadUInt64(),
            CalendarMs = r.ReadInt64(),
            WorldSeed = r.ReadUInt32(),
            ModSet = r.ReadString(),
            RulesetId = r.ReadString(),
            RulesetImposed = r.ReadBoolean(),
            IsAutosave = r.ReadBoolean(),
        };
    }

    /// <summary>One section's bytes, with the layout version they were written in.</summary>
    public sealed class SaveChunk
    {
        public string Id;
        public int Version;
        public byte[] Data;

        public SaveChunk(string id, int version, byte[] data)
        {
            Id = id;
            Version = version;
            Data = data ?? Array.Empty<byte>();
        }
    }

    /// <summary>
    /// A saved game, in memory. On disk (<c>.ossave</c>):
    ///
    /// <code>
    /// uint32  magic "OSSV"
    /// int32   format version
    /// int32   header length, then the header (SaveHeader, uncompressed so the load page reads it fast)
    /// deflate:
    ///   int32   chunk count
    ///   chunks  string id, int32 version, int32 length, bytes
    ///   uint64  FNV-1a hash of the chunks, to catch damaged files
    /// </code>
    ///
    /// All numbers little-endian, strings as .NET BinaryWriter writes them
    /// (7-bit length prefix, UTF-8).
    /// </summary>
    public sealed class SaveFile
    {
        public const uint Magic = 0x5653534F; // "OSSV"

        /// <summary>
        /// Version of the container (this layout and the meaning of the core
        /// chunks). Bump it with a <see cref="SaveMigrations.RegisterFile"/> step.
        /// </summary>
        public const int CurrentFormatVersion = 1;

        public const string Extension = ".ossave";

        public int FormatVersion = CurrentFormatVersion;
        public SaveHeader Header = new SaveHeader();
        public List<SaveChunk> Chunks = new List<SaveChunk>();

        public SaveChunk Find(string id) => Chunks.FirstOrDefault(c => c.Id == id);

        /// <summary>Adds a chunk, or replaces the one with the same id.</summary>
        public void Set(SaveChunk chunk)
        {
            int i = Chunks.FindIndex(c => c.Id == chunk.Id);
            if (i >= 0) Chunks[i] = chunk;
            else Chunks.Add(chunk);
        }

        public bool Remove(string id) => Chunks.RemoveAll(c => c.Id == id) > 0;

        /// <summary>Hash of every chunk (id, version and bytes), in file order. Equal hashes mean equal state.</summary>
        public ulong ContentHash()
        {
            ulong h = Fnv.Offset;
            foreach (SaveChunk c in Chunks)
            {
                h = Fnv.Add(h, Encoding.UTF8.GetBytes(c.Id));
                h = Fnv.Add(h, BitConverter.GetBytes(c.Version));
                h = Fnv.Add(h, BitConverter.GetBytes(c.Data.Length));
                h = Fnv.Add(h, c.Data);
            }

            return h;
        }

        public void Write(Stream stream)
        {
            using var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            w.Write(Magic);
            w.Write(FormatVersion);

            using (var header = new MemoryStream())
            {
                using (var hw = new BinaryWriter(header, Encoding.UTF8, leaveOpen: true))
                {
                    Header.Write(hw);
                }

                w.Write((int)header.Length);
                w.Write(header.GetBuffer(), 0, (int)header.Length);
            }

            w.Flush();
            using (var deflate = new DeflateStream(stream, CompressionLevel.Optimal, leaveOpen: true))
            using (var bw = new BinaryWriter(deflate, Encoding.UTF8, leaveOpen: true))
            {
                bw.Write(Chunks.Count);
                foreach (SaveChunk c in Chunks)
                {
                    bw.Write(c.Id);
                    bw.Write(c.Version);
                    bw.Write(c.Data.Length);
                    bw.Write(c.Data);
                }

                bw.Write(ContentHash());
            }
        }

        public static SaveFile Read(Stream stream)
        {
            using var r = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            var file = new SaveFile
            {
                FormatVersion = ReadPreamble(r),
            };
            file.Header = ReadHeaderBlock(r);

            try
            {
                using var deflate = new DeflateStream(stream, CompressionMode.Decompress, leaveOpen: true);
                using var br = new BinaryReader(deflate, Encoding.UTF8, leaveOpen: true);
                int count = br.ReadInt32();
                if (count < 0 || count > 100_000)
                {
                    throw new InvalidDataException("The save is damaged (bad section count).");
                }

                for (int i = 0; i < count; i++)
                {
                    string id = br.ReadString();
                    int version = br.ReadInt32();
                    int length = br.ReadInt32();
                    byte[] data = br.ReadBytes(length);
                    if (data.Length != length)
                    {
                        throw new InvalidDataException("The save is damaged (it ends too early).");
                    }

                    file.Chunks.Add(new SaveChunk(id, version, data));
                }

                if (br.ReadUInt64() != file.ContentHash())
                {
                    throw new InvalidDataException("The save is damaged (its check sum does not match).");
                }
            }
            catch (EndOfStreamException)
            {
                throw new InvalidDataException("The save is damaged (it ends too early).");
            }

            return file;
        }

        /// <summary>Reads only the header, for listing saves.</summary>
        public static SaveHeader ReadHeader(string path, out int formatVersion)
        {
            using FileStream stream = File.OpenRead(path);
            using var r = new BinaryReader(stream, Encoding.UTF8);
            formatVersion = ReadPreamble(r);
            return ReadHeaderBlock(r);
        }

        public static SaveFile ReadFile(string path)
        {
            using FileStream stream = File.OpenRead(path);
            return Read(stream);
        }

        /// <summary>Writes to a temporary file first, so a crash never leaves half a save.</summary>
        public void WriteFile(string path)
        {
            string folder = Path.GetDirectoryName(Path.GetFullPath(path));
            Directory.CreateDirectory(folder);
            string temp = path + ".tmp";
            using (FileStream stream = File.Create(temp))
            {
                Write(stream);
            }

            if (File.Exists(path))
            {
                File.Delete(path);
            }

            File.Move(temp, path);
        }

        static int ReadPreamble(BinaryReader r)
        {
            if (r.BaseStream.Length - r.BaseStream.Position < 8 || r.ReadUInt32() != Magic)
            {
                throw new InvalidDataException("Not an OpenSkylines save.");
            }

            return r.ReadInt32();
        }

        static SaveHeader ReadHeaderBlock(BinaryReader r)
        {
            int length = r.ReadInt32();
            if (length < 0 || length > 1 << 20)
            {
                throw new InvalidDataException("The save is damaged (bad header).");
            }

            byte[] bytes = r.ReadBytes(length);
            using var header = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8);
            return SaveHeader.Read(header);
        }
    }

    /// <summary>64-bit FNV-1a, for check sums and state hashes. Not cryptographic.</summary>
    public static class Fnv
    {
        public const ulong Offset = 14695981039346656037UL;
        const ulong Prime = 1099511628211UL;

        public static ulong Add(ulong hash, byte[] bytes)
        {
            foreach (byte b in bytes)
            {
                hash = (hash ^ b) * Prime;
            }

            return hash;
        }

        public static ulong Hash(byte[] bytes) => Add(Offset, bytes);
    }
}
