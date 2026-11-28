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

        /// <summary>The longest section id a save may hold, in UTF-8 bytes.</summary>
        public const int MaxChunkIdBytes = 256;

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

        public void Write(Stream stream) => Write(stream, CompressionLevel.Optimal);

        /// <summary>
        /// Writes the save with the given compression: files use the default
        /// (optimal); a multiplayer snapshot, written while every player waits,
        /// uses <see cref="CompressionLevel.Fastest"/>.
        /// </summary>
        public void Write(Stream stream, CompressionLevel level)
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
            using (var deflate = new DeflateStream(stream, level, leaveOpen: true))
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

        public static SaveFile Read(Stream stream) => Read(stream, long.MaxValue);

        /// <summary>
        /// Reads a save whose compressed part may unpack to at most
        /// <paramref name="maxContentBytes"/>: for saves from elsewhere (a
        /// multiplayer snapshot, docs/MULTIPLAYER.md "Join in progress"), so a
        /// damaged or hostile one is refused before anything big is allocated.
        /// Throws <see cref="InvalidDataException"/> past the limit.
        /// </summary>
        public static SaveFile Read(Stream stream, long maxContentBytes)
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
                var limited = new LimitedReadStream(deflate, maxContentBytes);
                using var br = new BinaryReader(limited, Encoding.UTF8, leaveOpen: true);
                int count = br.ReadInt32();
                if (count < 0 || count > 100_000)
                {
                    throw new InvalidDataException("The save is damaged (bad section count).");
                }

                for (int i = 0; i < count; i++)
                {
                    string id = BoundedRead.String(br, MaxChunkIdBytes);
                    int version = br.ReadInt32();
                    int length = br.ReadInt32();
                    if (length < 0 || length > limited.Remaining)
                    {
                        throw new InvalidDataException(length < 0 ? "The save is damaged (bad section length)." : "The save is bigger than allowed.");
                    }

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

        /// <summary>
        /// Writes to a temporary file first, flushed to disk, then swaps it in
        /// for the old save in one step (<see cref="File.Replace(string, string, string)"/>),
        /// so a crash or power loss at any moment leaves either the old save or
        /// the new one, never no save and never half a save (#548).
        /// </summary>
        public void WriteFile(string path)
        {
            string folder = Path.GetDirectoryName(Path.GetFullPath(path));
            Directory.CreateDirectory(folder);
            string temp = path + ".tmp";
            using (FileStream stream = File.Create(temp))
            {
                Write(stream);
                stream.Flush(true);
            }

            ReplaceAtomically(temp, path);
        }

        /// <summary>
        /// Puts <paramref name="temp"/> in place of <paramref name="path"/>:
        /// an atomic replace when the target exists, a plain move when it does
        /// not. Only if the file system cannot replace (some network and FAT
        /// drives) does it fall back to delete then move.
        /// </summary>
        internal static void ReplaceAtomically(string temp, string path)
        {
            if (!File.Exists(path))
            {
                File.Move(temp, path);
                return;
            }

            try
            {
                File.Replace(temp, path, null);
            }
            catch (Exception e) when (e is PlatformNotSupportedException || e is IOException)
            {
                if (!File.Exists(temp))
                {
                    throw;
                }

                File.Delete(path);
                File.Move(temp, path);
            }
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
            using var header = new BoundedBinaryReader(new MemoryStream(bytes));
            return SaveHeader.Read(header);
        }

        /// <summary>Reads at most a number of bytes from another stream, then refuses (a save that unpacks too big).</summary>
        sealed class LimitedReadStream : Stream
        {
            readonly Stream m_Inner;
            long m_Remaining;

            public LimitedReadStream(Stream inner, long limit)
            {
                m_Inner = inner;
                m_Remaining = limit < 0 ? 0 : limit;
            }

            public long Remaining => m_Remaining;

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (count <= 0)
                {
                    return 0;
                }

                if (m_Remaining <= 0)
                {
                    throw new InvalidDataException("The save is bigger than allowed.");
                }

                int n = m_Inner.Read(buffer, offset, (int)Math.Min(count, m_Remaining));
                m_Remaining -= n;
                return n;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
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
