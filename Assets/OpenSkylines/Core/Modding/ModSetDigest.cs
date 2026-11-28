using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace OpenSkylines.Core.Modding
{
    /// <summary>Where a package came from, so a player who lacks it can be told where to get it.</summary>
    public enum ModSourceKind : byte
    {
        /// <summary>Not known (dropped in by hand, or a development folder).</summary>
        Unknown = 0,
        /// <summary>One of the game's own (core.*) packages, shipped with the game.</summary>
        Game = 1,
        /// <summary>Installed from a repository index (docs/MODDING.md, "Repositories").</summary>
        Repository = 2,
        /// <summary>Installed from a git repository (docs/MODDING.md, "Packages from git").</summary>
        Git = 3,
    }

    /// <summary>A package's origin: a repository index address, or a git address and commit. A hint only; never compared.</summary>
    public readonly struct ModSetSource : IEquatable<ModSetSource>
    {
        public static readonly ModSetSource Unknown = default;
        public static readonly ModSetSource Game = new ModSetSource(ModSourceKind.Game, string.Empty, string.Empty);

        public readonly ModSourceKind Kind;
        /// <summary>The repository index or git address; empty for the other kinds.</summary>
        readonly string m_Address;
        /// <summary>The git commit installed; empty when not git or not known.</summary>
        readonly string m_Commit;

        public string Address => m_Address ?? string.Empty;
        public string Commit => m_Commit ?? string.Empty;

        ModSetSource(ModSourceKind kind, string address, string commit)
        {
            Kind = kind;
            m_Address = address ?? string.Empty;
            m_Commit = commit ?? string.Empty;
        }

        /// <summary>A repository index address; <see cref="Unknown"/> when it is not a valid one.</summary>
        public static ModSetSource Repository(string indexUrl) =>
            RepositoryAddress.IsValid(indexUrl, out _) ? new ModSetSource(ModSourceKind.Repository, indexUrl.Trim(), string.Empty) : Unknown;

        /// <summary>A git address and the commit installed (may be empty); <see cref="Unknown"/> when the address or commit is not valid.</summary>
        public static ModSetSource Git(string url, string commit) =>
            GitAddress.IsValidUrl(url, out _) && (string.IsNullOrEmpty(commit) || GitAddress.IsValidCommit(commit))
                ? new ModSetSource(ModSourceKind.Git, url.Trim(), commit ?? string.Empty)
                : Unknown;

        public bool Equals(ModSetSource other) => Kind == other.Kind && Address == other.Address && Commit == other.Commit;
        public override bool Equals(object obj) => obj is ModSetSource s && Equals(s);
        public override int GetHashCode() => ((int)Kind * 397) ^ Address.GetHashCode() ^ Commit.GetHashCode();
    }

    /// <summary>One package of a <see cref="ModSetDigest"/>.</summary>
    public sealed class ModSetEntry
    {
        public string Id { get; }
        public SemVersion Version { get; }
        /// <summary>The manifest's name, for messages; never compared.</summary>
        public string Name { get; }
        /// <summary>SHA-256 over every file of the package (<see cref="ModContentHash"/>), 32 bytes.</summary>
        public byte[] ContentHash { get; }
        /// <summary>The C# assemblies' hash (<see cref="TrustedCode.Hash"/>, <c>sha256:</c> and hex); empty when the package has none.</summary>
        public string CodeHash { get; }
        /// <summary>True when this machine runs the package's C# code (signed by a trusted key and allowed by the player).</summary>
        public bool CodeLoads { get; }
        public ModSetSource Source { get; }

        public bool IsCore => Id.StartsWith(ModManifest.CorePrefix, StringComparison.Ordinal);
        public bool HasCode => CodeHash.Length > 0;
        public string ContentHex => ModSigning.Hex(ContentHash);

        public ModSetEntry(string id, SemVersion version, byte[] contentHash, string codeHash = null, bool codeLoads = false, ModSetSource source = default, string name = null)
        {
            if (!ModManifest.IsValidId(id)) throw new ModException($"'{id}' is not a package id");
            if (contentHash == null || contentHash.Length != ModSetDigest.HashBytes) throw new ModException("a content hash has 32 bytes");
            if (!string.IsNullOrEmpty(codeHash) && !TrustedCode.IsHash(codeHash)) throw new ModException($"'{codeHash}' is not a code hash");
            Id = id;
            Version = version;
            Name = ModSetDigest.Clip(name ?? string.Empty, ModSetDigest.MaxNameBytes);
            ContentHash = (byte[])contentHash.Clone();
            CodeHash = codeHash ?? string.Empty;
            CodeLoads = CodeHash.Length > 0 && codeLoads;
            Source = source;
        }

        public override string ToString() => $"{Id} {Version}";
    }

    /// <summary>
    /// The content a multiplayer game runs (#377): the game version, its
    /// plugin APIs, and every package of the resolved set (the game's own and
    /// the enabled community ones) with its version, a hash of all its files
    /// (<see cref="ModContentHash"/>, so a locally edited folder or a git
    /// package at another commit differs), its C# assemblies' hash and
    /// whether this machine runs that code. Lua plugins are files of their
    /// package, so the content hash covers them.
    /// <para>
    /// Every player sends theirs in the handshake as opaque bytes
    /// (<see cref="ToBytes"/>); <see cref="ModSetMatch.Compare"/> says what
    /// differs. Entries are kept sorted by id, so the same set gives the same
    /// bytes whatever order it was found in. The bytes come from the network:
    /// <see cref="TryRead"/> bounds every length and count and never throws.
    /// </para>
    /// </summary>
    public sealed class ModSetDigest
    {
        /// <summary>Version of the byte format written by <see cref="ToBytes"/>.</summary>
        public const byte FormatVersion = 2;
        public const int HashBytes = 32;
        /// <summary>Largest digest read, in bytes.</summary>
        public const int MaxBytes = 1 << 20;
        public const int MaxEntries = 4096;
        public const int MaxApis = 16;
        public const int MaxApiBytes = 32;
        public const int MaxIdBytes = 128;
        public const int MaxVersionBytes = 64;
        public const int MaxNameBytes = 128;
        public const int MaxAddressBytes = 2048;
        public const int MaxCommitBytes = 64;
        public const int MaxSchemaBytes = 64;

        static readonly byte[] s_Magic = { (byte)'O', (byte)'S', (byte)'M', (byte)'S' };
        static readonly UTF8Encoding s_Utf8 = new UTF8Encoding(false, true);

        const byte FlagHasCode = 1;
        const byte FlagCodeLoads = 2;

        public SemVersion GameVersion { get; }
        /// <summary>Plugin API versions this build runs, sorted.</summary>
        public IReadOnlyList<string> Apis { get; }
        /// <summary>Sorted by id; one per id.</summary>
        public IReadOnlyList<ModSetEntry> Entries { get; }

        /// <summary>
        /// The command layouts this build encodes (<c>CommandCodec.Schema.Fingerprint()</c>, set by the
        /// caller since Core cannot see Commands): the same packages on another build of the game may
        /// still send other commands. Empty when not known; then it is not compared.
        /// </summary>
        public string CommandSchema { get; }

        public ModSetDigest(SemVersion gameVersion, IEnumerable<string> apis, IEnumerable<ModSetEntry> entries, string commandSchema = null)
        {
            GameVersion = gameVersion;
            CommandSchema = commandSchema ?? string.Empty;
            if (!IsSchema(CommandSchema)) throw new ModException("a command schema fingerprint is up to 64 letters and digits");
            Apis = (apis ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal).OrderBy(a => a, StringComparer.Ordinal).ToList();
            List<ModSetEntry> sorted = (entries ?? Array.Empty<ModSetEntry>()).OrderBy(e => e.Id, StringComparer.Ordinal).ToList();
            for (int i = 1; i < sorted.Count; i++)
            {
                if (sorted[i].Id == sorted[i - 1].Id) throw new ModException($"{sorted[i].Id} is in the set twice");
            }

            if (sorted.Count > MaxEntries) throw new ModException($"more than {MaxEntries} packages");
            if (Apis.Count > MaxApis) throw new ModException($"more than {MaxApis} plugin APIs");
            Entries = sorted;
        }

        public ModSetEntry Find(string id) => Entries.FirstOrDefault(e => e.Id == id);

        /// <summary>
        /// The digest of a resolved set (<see cref="ModResolution.LoadOrder"/>).
        /// </summary>
        /// <param name="codeCheck">This machine's C# check of a package (<c>TrustedCode.Check(p, consents, trust)</c>, or the checks <c>TrustedPlugins</c> made); by default the code is hashed and counted as not loaded.</param>
        /// <param name="sourceOf">Where a package came from (<see cref="ModSetSources.Lookup"/>); by default core.* is the game's and the rest unknown.</param>
        /// <param name="cache">Remembers file hashes between calls (<see cref="ModContentHashCache.Shared"/> by default).</param>
        public static ModSetDigest Build(IEnumerable<ModPackage> loadOrder, Func<ModPackage, TrustedCodeCheck> codeCheck = null,
            Func<ModPackage, ModSetSource> sourceOf = null, ModContentHashCache cache = null, SemVersion? gameVersion = null, IEnumerable<string> apis = null,
            string commandSchema = null)
        {
            codeCheck ??= p => TrustedCode.Check(p, null, CodeSignature.None);
            cache ??= ModContentHashCache.Shared;
            var entries = new List<ModSetEntry>();
            foreach (ModPackage p in loadOrder ?? Array.Empty<ModPackage>())
            {
                string codeHash = string.Empty;
                bool loads = false;
                if (TrustedCode.HasCode(p))
                {
                    TrustedCodeCheck check = codeCheck(p);
                    codeHash = check?.CodeHash ?? string.Empty;
                    if (!TrustedCode.IsHash(codeHash))
                    {
                        // Unreadable assemblies: still "has code", told apart by the content hash.
                        codeHash = TrustedCode.Hash(Array.Empty<(string, byte[])>());
                    }

                    loads = check != null && check.CanLoad;
                }

                ModSetSource source = sourceOf?.Invoke(p) ?? (p.Manifest.IsCore ? ModSetSource.Game : ModSetSource.Unknown);
                entries.Add(new ModSetEntry(p.Id, p.Version, ModContentHash.Compute(p, cache), codeHash, loads, source, p.Manifest.Name));
            }

            return new ModSetDigest(gameVersion ?? Modding.GameVersion.Current, apis ?? Modding.GameVersion.SupportedApis, entries, commandSchema);
        }

        // ---- bytes ----

        public byte[] ToBytes()
        {
            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, s_Utf8, true))
            {
                w.Write(s_Magic);
                w.Write(FormatVersion);
                WriteString(w, GameVersion.ToString(), MaxVersionBytes);
                w.Write((byte)Apis.Count);
                foreach (string api in Apis) WriteString(w, api, MaxApiBytes);
                WriteString(w, CommandSchema, MaxSchemaBytes);
                w.Write((ushort)Entries.Count);
                foreach (ModSetEntry e in Entries)
                {
                    WriteString(w, e.Id, MaxIdBytes);
                    WriteString(w, e.Version.ToString(), MaxVersionBytes);
                    WriteString(w, e.Name, MaxNameBytes);
                    w.Write((byte)((e.HasCode ? FlagHasCode : 0) | (e.CodeLoads ? FlagCodeLoads : 0)));
                    w.Write(e.ContentHash);
                    if (e.HasCode) w.Write(FromHex(e.CodeHash.Substring("sha256:".Length)));
                    w.Write((byte)e.Source.Kind);
                    if (e.Source.Kind == ModSourceKind.Repository || e.Source.Kind == ModSourceKind.Git) WriteString(w, e.Source.Address, MaxAddressBytes);
                    if (e.Source.Kind == ModSourceKind.Git) WriteString(w, e.Source.Commit, MaxCommitBytes);
                }
            }

            if (stream.Length > MaxBytes) throw new ModException($"the package list is larger than {MaxBytes} bytes");
            return stream.ToArray();
        }

        /// <summary>Reads <see cref="ToBytes"/>; throws <see cref="ModException"/> on anything malformed.</summary>
        public static ModSetDigest Read(byte[] bytes)
        {
            if (!TryRead(bytes, out ModSetDigest digest, out string error)) throw new ModException(error);
            return digest;
        }

        /// <summary>Reads bytes from another player. Never throws; false with a reason (English, for the log) when malformed.</summary>
        public static bool TryRead(byte[] bytes, out ModSetDigest digest, out string error)
        {
            digest = null;
            error = null;
            try
            {
                digest = Parse(bytes);
                return true;
            }
            catch (ModException e)
            {
                error = "malformed package list: " + e.Message;
                return false;
            }
            catch (Exception e) when (e is ArgumentException || e is FormatException || e is OverflowException || e is DecoderFallbackException)
            {
                error = "malformed package list: " + e.Message;
                return false;
            }
        }

        static ModSetDigest Parse(byte[] bytes)
        {
            if (bytes == null) throw new ModException("no bytes");
            if (bytes.Length > MaxBytes) throw new ModException($"larger than {MaxBytes} bytes");
            var r = new Reader(bytes);
            for (int i = 0; i < s_Magic.Length; i++)
            {
                if (r.Byte() != s_Magic[i]) throw new ModException("not a package list");
            }

            byte format = r.Byte();
            if (format != FormatVersion) throw new ModException($"format {format} is not known (this game reads {FormatVersion})");
            SemVersion game = Version(r.String(MaxVersionBytes));
            int apiCount = r.Byte();
            if (apiCount > MaxApis) throw new ModException("too many plugin APIs");
            var apis = new List<string>(apiCount);
            for (int i = 0; i < apiCount; i++)
            {
                string api = r.String(MaxApiBytes);
                if (api.Length == 0 || api.Any(c => !(char.IsLetterOrDigit(c) || c == '.' || c == '-'))) throw new ModException("bad plugin API name");
                apis.Add(api);
            }

            string schema = r.String(MaxSchemaBytes);
            if (!IsSchema(schema)) throw new ModException("bad command schema");
            int count = r.UShort();
            if (count > MaxEntries) throw new ModException("too many packages");
            var entries = new List<ModSetEntry>(count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                string id = r.String(MaxIdBytes);
                if (!ModManifest.IsValidId(id)) throw new ModException("bad package id");
                if (!seen.Add(id)) throw new ModException($"{id} is listed twice");
                SemVersion version = Version(r.String(MaxVersionBytes));
                string name = r.String(MaxNameBytes);
                if (name.Any(char.IsControl)) throw new ModException("bad package name");
                byte flags = r.Byte();
                if ((flags & ~(FlagHasCode | FlagCodeLoads)) != 0 || (flags & (FlagHasCode | FlagCodeLoads)) == FlagCodeLoads) throw new ModException("bad flags");
                byte[] content = r.Bytes(HashBytes);
                string code = (flags & FlagHasCode) != 0 ? "sha256:" + ModSigning.Hex(r.Bytes(HashBytes)) : string.Empty;
                var kind = (ModSourceKind)r.Byte();
                ModSetSource source;
                switch (kind)
                {
                    case ModSourceKind.Unknown: source = ModSetSource.Unknown; break;
                    case ModSourceKind.Game: source = ModSetSource.Game; break;
                    case ModSourceKind.Repository:
                        source = ModSetSource.Repository(r.String(MaxAddressBytes));
                        break;
                    case ModSourceKind.Git:
                        string url = r.String(MaxAddressBytes);
                        source = ModSetSource.Git(url, r.String(MaxCommitBytes));
                        break;
                    default: throw new ModException("bad source kind");
                }

                // An address that fails the checks is dropped to Unknown (by the factories), never shown.
                entries.Add(new ModSetEntry(id, version, content, code, (flags & FlagCodeLoads) != 0, source, name));
            }

            if (!r.AtEnd) throw new ModException("bytes after the end");
            return new ModSetDigest(game, apis, entries, schema);
        }

        static bool IsSchema(string s) => s.Length <= MaxSchemaBytes && s.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'));

        static SemVersion Version(string text)
        {
            if (!SemVersion.TryParse(text, out SemVersion v)) throw new ModException("bad version");
            return v;
        }

        static void WriteString(BinaryWriter w, string s, int max)
        {
            byte[] b = s_Utf8.GetBytes(s ?? string.Empty);
            if (b.Length > max) throw new ModException($"'{s}' is longer than {max} bytes");
            w.Write((ushort)b.Length);
            w.Write(b);
        }

        /// <summary>Cuts text to at most <paramref name="maxBytes"/> UTF-8 bytes on a character boundary, without control characters.</summary>
        internal static string Clip(string text, int maxBytes)
        {
            var sb = new StringBuilder();
            int bytes = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsControl(c)) continue;
                bool pair = char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]);
                if (char.IsSurrogate(c) && !pair) continue; // half a pair is not valid text
                int n = pair ? 4 : c < 0x80 ? 1 : c < 0x800 ? 2 : 3;
                if (bytes + n > maxBytes) break;
                sb.Append(c);
                if (pair) sb.Append(text[++i]);
                bytes += n;
            }

            return sb.ToString();
        }

        static byte[] FromHex(string hex)
        {
            var b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(hex.Substring(2 * i, 2), 16);
            return b;
        }

        /// <summary>Bounds-checked reading of little-endian values.</summary>
        sealed class Reader
        {
            readonly byte[] m_Bytes;
            int m_At;

            public Reader(byte[] bytes) => m_Bytes = bytes;

            public bool AtEnd => m_At == m_Bytes.Length;

            void Need(int n)
            {
                if (n < 0 || m_Bytes.Length - m_At < n) throw new ModException("cut short");
            }

            public byte Byte()
            {
                Need(1);
                return m_Bytes[m_At++];
            }

            public int UShort()
            {
                Need(2);
                int v = m_Bytes[m_At] | (m_Bytes[m_At + 1] << 8);
                m_At += 2;
                return v;
            }

            public byte[] Bytes(int n)
            {
                Need(n);
                var b = new byte[n];
                Buffer.BlockCopy(m_Bytes, m_At, b, 0, n);
                m_At += n;
                return b;
            }

            public string String(int max)
            {
                int n = UShort();
                if (n > max) throw new ModException("a text is too long");
                Need(n);
                string s = s_Utf8.GetString(m_Bytes, m_At, n);
                m_At += n;
                return s;
            }
        }
    }

    /// <summary>
    /// The hash of a package's files that <see cref="ModSetDigest"/> compares:
    /// SHA-256 over one line per file (every file but <c>signature.toml</c>,
    /// sorted), each its SHA-256 in hex and its path, as in
    /// <see cref="ModSigning.SignedText"/> without the header and signer.
    /// A folder package is hashed as it would be packed (no <c>.meta</c>
    /// files, no <c>.git/</c>), so the same files give the same hash whether
    /// packed or not, and whether signed or not.
    /// </summary>
    public static class ModContentHash
    {
        public static byte[] Compute(ModPackage package, ModContentHashCache cache = null)
        {
            if (package == null) throw new ArgumentNullException(nameof(package));
            cache ??= ModContentHashCache.Shared;
            string location = package.Location ?? string.Empty;
            bool folder = location.Length > 0 && !location.StartsWith("memory:", StringComparison.Ordinal) && Directory.Exists(location);
            bool archive = !folder && location.Length > 0 && !location.StartsWith("memory:", StringComparison.Ordinal) && File.Exists(location);
            if (archive)
            {
                // A .osmod is read into memory when opened: one stat decides whether to hash it again.
                return cache.Get(Path.GetFullPath(location), () => Hash(package, null, null));
            }

            return Hash(package, folder ? Path.GetFullPath(location) : null, folder ? cache : null);
        }

        static byte[] Hash(ModPackage package, string root, ModContentHashCache cache)
        {
            var text = new StringBuilder();
            foreach (string path in package.ListFiles())
            {
                if (path == ModSigning.FileName) continue;
                if (path.IndexOf('\n') >= 0 || path.IndexOf('\r') >= 0)
                {
                    throw new ModException($"{package.Id}: a file name contains a line break");
                }

                byte[] hash = root != null
                    ? cache.Get(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)), () => ModSigning.Sha256(package.ReadBytes(path)))
                    : ModSigning.Sha256(package.ReadBytes(path));
                text.Append(ModSigning.Hex(hash)).Append(' ').Append(path).Append('\n');
            }

            return ModSigning.Sha256(Encoding.UTF8.GetBytes(text.ToString()));
        }
    }

    /// <summary>
    /// Remembers hashes per file on disk by full path, size and last write
    /// time, so a digest at each join costs one file-system stat per file
    /// once the files were hashed. A change that keeps both size and time
    /// (rare; a tool that restores the time) is not noticed until the game
    /// restarts or <see cref="Clear"/>.
    /// </summary>
    public sealed class ModContentHashCache
    {
        public static readonly ModContentHashCache Shared = new ModContentHashCache();

        /// <summary>Most files remembered; the cache starts over beyond it.</summary>
        public const int MaxFiles = 200_000;

        readonly Dictionary<string, (long Length, long Ticks, byte[] Hash)> m_Files =
            new Dictionary<string, (long, long, byte[])>(StringComparer.Ordinal);

        /// <summary>Hashes served from memory, and hashes computed, since creation (for tests and the log).</summary>
        public int Hits { get; private set; }
        public int Misses { get; private set; }

        public void Clear()
        {
            lock (m_Files) m_Files.Clear();
        }

        /// <summary>The remembered hash of <paramref name="fullPath"/>, or <paramref name="compute"/>'s when it changed or is new.</summary>
        internal byte[] Get(string fullPath, Func<byte[]> compute)
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists) return compute();
            long length = info.Length;
            long ticks = info.LastWriteTimeUtc.Ticks;
            lock (m_Files)
            {
                if (m_Files.TryGetValue(fullPath, out var e) && e.Length == length && e.Ticks == ticks)
                {
                    Hits++;
                    return e.Hash;
                }
            }

            byte[] hash = compute();
            lock (m_Files)
            {
                Misses++;
                if (m_Files.Count >= MaxFiles) m_Files.Clear();
                m_Files[fullPath] = (length, ticks, hash);
            }

            return hash;
        }
    }

    /// <summary>Where installed packages came from, from the content folder's own records.</summary>
    public static class ModSetSources
    {
        /// <summary>
        /// A lookup for <see cref="ModSetDigest.Build"/>: core.* is the game's;
        /// a package file the repository client installed names its index; a
        /// folder the git installer cloned names its address and commit.
        /// </summary>
        public static Func<ModPackage, ModSetSource> Lookup(RepositoryRegistry repositories, GitSourceRegistry git)
        {
            return p =>
            {
                if (p.Manifest.IsCore) return ModSetSource.Game;
                string name = Path.GetFileName((p.Location ?? string.Empty).TrimEnd('/', '\\'));
                if (name.Length == 0) return ModSetSource.Unknown;
                RepositoryInstall install = repositories?.FindFile(name);
                if (install != null && install.Id == p.Id) return ModSetSource.Repository(install.Repository);
                GitSource source = git?.Find(name);
                if (source != null) return ModSetSource.Git(source.Url, source.Commit);
                return ModSetSource.Unknown;
            };
        }
    }
}
