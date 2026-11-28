using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using OpenSkylines.Core.Net;
using OpenSkylines.Core.Saving;

namespace OpenSkylines.Core.Multiplayer
{
    /// <summary>
    /// A save travelling between players: the bytes a join in progress (and
    /// the start of a game, and a desync's resync) sends, and the checks on
    /// the receiving side (docs/MULTIPLAYER.md, "Join in progress"). Pure:
    /// the game-side provider and loader are
    /// <c>OpenSkylines.Simulation.Multiplayer.MultiplayerSnapshots</c>.
    ///
    /// <para>The bytes are an ordinary <c>.ossave</c> (<see cref="SaveFile"/>),
    /// written with fast compression. What comes from a peer is untrusted: it
    /// is read with a bound on what it unpacks to, must be of the session's
    /// tick, and names no file path of the sender's (the map's folder travels
    /// as a portable name, <see cref="Portable"/>, turned into a local folder
    /// under the receiver's own content folders, <see cref="Local"/>).</para>
    /// </summary>
    public static class SaveSnapshot
    {
        /// <summary>The most a snapshot may unpack to (its sections' bytes); the bytes sent are bounded by <see cref="NetLimits.MaxSnapshotBytes"/>.</summary>
        public const long MaxContentBytes = 1L << 30;

        /// <summary>The longest portable map folder accepted, in characters.</summary>
        public const int MaxPortableLength = 1024;

        public const string MapChunk = "core.map";
        public const string ClockChunk = "core.clock";

        /// <summary>The entity table every save starts with (<c>WorldSaver.EntitiesChunk</c>).</summary>
        public const string EntitiesChunk = "core.entities";

        /// <summary>The save's bytes as sent. Throws <see cref="InvalidOperationException"/> when they are too big to send.</summary>
        public static byte[] ToBytes(SaveFile file)
        {
            if (file == null)
            {
                throw new ArgumentNullException(nameof(file));
            }

            using var stream = new MemoryStream();
            file.Write(stream, CompressionLevel.Fastest);
            if (stream.Length > NetLimits.MaxSnapshotBytes)
            {
                throw new InvalidOperationException($"The game is too big to send ({stream.Length / (1024 * 1024)} MiB; at most {NetLimits.MaxSnapshotBytes / (1024 * 1024)} MiB).");
            }

            return stream.ToArray();
        }

        /// <summary>
        /// Reads a snapshot a peer sent. False with an English reason when it
        /// is damaged, too big, of a newer format, lacks the clock or the
        /// entity table, or its header and clock disagree on the tick. Never
        /// throws. (The session's tick is the session's: it runs on while the
        /// game is paused, when the game's clock does not, so the two differ by
        /// an offset every machine shares.)
        /// </summary>
        public static bool TryRead(byte[] bytes, out SaveFile file, out string problem, long maxContentBytes = MaxContentBytes)
        {
            file = null;
            problem = null;
            if (bytes == null || bytes.Length == 0)
            {
                problem = "The snapshot is empty.";
                return false;
            }

            if (bytes.Length > NetLimits.MaxSnapshotBytes)
            {
                problem = "The snapshot is too big.";
                return false;
            }

            SaveFile read;
            try
            {
                read = SaveFile.Read(new MemoryStream(bytes, writable: false), Math.Min(maxContentBytes, MaxContentBytes));
            }
            catch (Exception e) when (e is InvalidDataException || e is EndOfStreamException || e is IOException || e is FormatException || e is ArgumentException)
            {
                problem = "The snapshot could not be read: " + e.Message;
                return false;
            }

            if (read.FormatVersion < 1 || read.FormatVersion > SaveFile.CurrentFormatVersion)
            {
                problem = $"The snapshot is of save format {read.FormatVersion}; this game reads up to {SaveFile.CurrentFormatVersion}.";
                return false;
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (SaveChunk c in read.Chunks)
            {
                if (c.Id == null || !ids.Add(c.Id))
                {
                    problem = $"The snapshot has the section '{c.Id}' twice.";
                    return false;
                }
            }

            if (!ids.Contains(EntitiesChunk))
            {
                problem = "The snapshot has no entity table.";
                return false;
            }

            if (!TryClockTick(read, out ulong clockTick))
            {
                problem = "The snapshot has no clock.";
                return false;
            }

            if (clockTick != read.Header.Tick)
            {
                problem = $"The snapshot's clock is at tick {clockTick}, its header says tick {read.Header.Tick}.";
                return false;
            }

            file = read;
            return true;
        }

        /// <summary>The movement clock's tick in the save's <c>core.clock</c> section (its first field).</summary>
        public static bool TryClockTick(SaveFile file, out ulong tick)
        {
            tick = 0;
            SaveChunk clock = file?.Find(ClockChunk);
            if (clock == null || clock.Data.Length < sizeof(ulong))
            {
                return false;
            }

            tick = BitConverter.ToUInt64(clock.Data, 0);
            if (!BitConverter.IsLittleEndian)
            {
                tick = ReverseBytes(tick);
            }

            return true;
        }

        static ulong ReverseBytes(ulong v)
        {
            ulong r = 0;
            for (int i = 0; i < 8; i++)
            {
                r = (r << 8) | (v & 0xFF);
                v >>= 8;
            }

            return r;
        }

        // ---------------------------------------------------------------- the map's folder

        /// <summary>
        /// The map folder the save's <c>core.map</c> section names (null for a
        /// map that needs none). False when the save has no map reference or
        /// the section cannot be read.
        /// </summary>
        public static bool TryMapFolder(SaveFile file, out string folder)
        {
            folder = null;
            return TryReadMapReference(file, out _, out folder, out _, out _, out _);
        }

        /// <summary>
        /// Replaces the map folder in the save's <c>core.map</c> section (null:
        /// none, so the loader finds the map by its <c>map.json</c> under the
        /// maps folder or from its description). Everything else in the section
        /// stays byte for byte. False when the save has no map reference.
        /// </summary>
        public static bool SetMapFolder(SaveFile file, string folder)
        {
            if (!TryReadMapReference(file, out string name, out _, out string description, out ulong fingerprint, out int end))
            {
                return false;
            }

            SaveChunk chunk = file.Find(MapChunk);
            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
            {
                w.Write(true);
                w.Write(name);
                w.Write(folder != null);
                if (folder != null) w.Write(folder);
                w.Write(description);
                w.Write(fingerprint);
                w.Write(chunk.Data, end, chunk.Data.Length - end);
            }

            file.Set(new SaveChunk(chunk.Id, chunk.Version, stream.ToArray()));
            return true;
        }

        /// <summary>
        /// Rewrites the map folder of the save as <see cref="Portable"/> makes
        /// it: a name under one of <paramref name="roots"/>, or none when it is
        /// under none of them. For the snapshot a machine sends, and for a
        /// state hash that must not depend on where each machine keeps its maps.
        /// </summary>
        public static void MakeMapFolderPortable(SaveFile file, IReadOnlyList<KeyValuePair<string, string>> roots)
        {
            if (TryMapFolder(file, out string folder) && folder != null)
            {
                SetMapFolder(file, Portable(folder, roots));
            }
        }

        /// <summary>
        /// Turns a received snapshot's portable map folder into a folder on
        /// this machine (<see cref="Local"/>), or none when it names nothing
        /// under <paramref name="roots"/>: a peer never picks a path here.
        /// </summary>
        public static void MakeMapFolderLocal(SaveFile file, IReadOnlyList<KeyValuePair<string, string>> roots)
        {
            if (TryMapFolder(file, out string folder) && folder != null)
            {
                SetMapFolder(file, Local(folder, roots));
            }
        }

        static bool TryReadMapReference(SaveFile file, out string name, out string folder, out string description, out ulong fingerprint, out int end)
        {
            name = null;
            folder = null;
            description = null;
            fingerprint = 0;
            end = 0;
            SaveChunk chunk = file?.Find(MapChunk);
            if (chunk == null)
            {
                return false;
            }

            try
            {
                using var stream = new MemoryStream(chunk.Data, writable: false);
                using var r = new BinaryReader(stream, Encoding.UTF8);
                if (!r.ReadBoolean())
                {
                    return false;
                }

                name = r.ReadString();
                folder = r.ReadBoolean() ? r.ReadString() : null;
                description = r.ReadString();
                fingerprint = r.ReadUInt64();
                end = (int)stream.Position;
                return true;
            }
            catch (Exception e) when (e is EndOfStreamException || e is IOException || e is FormatException)
            {
                name = folder = description = null;
                return false;
            }
        }

        /// <summary>
        /// <paramref name="folder"/> as "root:relative/path" for the first of
        /// <paramref name="roots"/> (name, folder on this machine) it lies in,
        /// the longest root first; null when it lies in none (the folder is then
        /// not sent, and the receiver finds the map by its <c>map.json</c>).
        /// </summary>
        public static string Portable(string folder, IReadOnlyList<KeyValuePair<string, string>> roots)
        {
            if (string.IsNullOrEmpty(folder) || roots == null)
            {
                return null;
            }

            string full;
            try
            {
                full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException || e is System.Security.SecurityException)
            {
                return null;
            }

            string best = null;
            int bestLength = -1;
            foreach (KeyValuePair<string, string> root in roots)
            {
                string rootFull = FullRoot(root.Value);
                if (rootFull == null || !IsRootName(root.Key) || rootFull.Length <= bestLength)
                {
                    continue;
                }

                string prefix = rootFull + Path.DirectorySeparatorChar;
                if (full.Length > prefix.Length && full.StartsWith(prefix, PathComparison))
                {
                    string relative = full.Substring(prefix.Length).Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');
                    string portable = root.Key + ":" + relative;
                    if (portable.Length <= MaxPortableLength && Local(portable, roots) != null)
                    {
                        best = portable;
                        bestLength = rootFull.Length;
                    }
                }
            }

            return best;
        }

        /// <summary>
        /// The folder on this machine a portable name from a peer means: under
        /// the named root, never outside it (no "..", no drive, no absolute
        /// part, no characters a path cannot hold). Null for anything else.
        /// </summary>
        public static string Local(string portable, IReadOnlyList<KeyValuePair<string, string>> roots)
        {
            if (string.IsNullOrEmpty(portable) || portable.Length > MaxPortableLength || roots == null)
            {
                return null;
            }

            int colon = portable.IndexOf(':');
            if (colon <= 0 || colon == portable.Length - 1)
            {
                return null;
            }

            string key = portable.Substring(0, colon);
            string relative = portable.Substring(colon + 1);
            string rootFolder = null;
            foreach (KeyValuePair<string, string> root in roots)
            {
                if (root.Key == key)
                {
                    rootFolder = FullRoot(root.Value);
                    break;
                }
            }

            if (rootFolder == null || !IsRootName(key))
            {
                return null;
            }

            char[] invalid = Path.GetInvalidFileNameChars();
            string[] parts = relative.Split('/');
            foreach (string part in parts)
            {
                if (part.Length == 0 || part == "." || part == ".." || part.IndexOfAny(invalid) >= 0 || part.IndexOf(':') >= 0 ||
                    part.IndexOf('\\') >= 0 || part.Trim().Length != part.Length || part.EndsWith(".", StringComparison.Ordinal))
                {
                    return null;
                }
            }

            try
            {
                string combined = Path.GetFullPath(Path.Combine(rootFolder, Path.Combine(parts)));
                return combined.StartsWith(rootFolder + Path.DirectorySeparatorChar, PathComparison) ? combined : null;
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException || e is System.Security.SecurityException)
            {
                return null;
            }
        }

        static string FullRoot(string root)
        {
            if (string.IsNullOrEmpty(root))
            {
                return null;
            }

            try
            {
                return Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException || e is System.Security.SecurityException)
            {
                return null;
            }
        }

        static bool IsRootName(string key)
        {
            if (string.IsNullOrEmpty(key) || key.Length > 32)
            {
                return false;
            }

            foreach (char c in key)
            {
                if (!(c >= 'a' && c <= 'z') && !(c >= '0' && c <= '9') && c != '-' && c != '_')
                {
                    return false;
                }
            }

            return true;
        }

        static StringComparison PathComparison => Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    }
}
