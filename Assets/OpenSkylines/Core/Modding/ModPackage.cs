using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenSkylines.Core.Modding
{
    /// <summary>The game's own version, checked against each package's <c>game</c> range.</summary>
    public static class GameVersion
    {
        public static readonly SemVersion Current = new SemVersion(0, 1, 0);

        /// <summary>Plugin API versions this build can run.</summary>
        public static readonly string[] SupportedApis = { "1" };
    }

    /// <summary>Paths inside packages, and where packages live on disk.</summary>
    public static class ModPaths
    {
        /// <summary>File extension of a packed package.</summary>
        public const string Extension = ".osmod";

        /// <summary>
        /// Folder of the game's own packages, shipped with the build
        /// (StreamingAssets/Packages). Folders in the editor; packed into
        /// .osmod files by the player build.
        /// </summary>
        public static string BasePackagesFolder => Path.Combine(UnityEngine.Application.streamingAssetsPath, "Packages");

        /// <summary>Folder where players drop community packages.</summary>
        public static string UserModsFolder => Path.Combine(UnityEngine.Application.persistentDataPath, "Mods");

        /// <summary>
        /// Turns a path inside a package into its canonical form (forward
        /// slashes, no leading slash) and rejects anything that could reach
        /// outside the package.
        /// </summary>
        public static string Normalise(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ModException("empty path inside a package");
            }

            string p = path.Replace('\\', '/').Trim();
            while (p.StartsWith("./", StringComparison.Ordinal))
            {
                p = p.Substring(2);
            }

            if (p.StartsWith("/", StringComparison.Ordinal) || p.Contains(":") || p.Split('/').Any(s => s == ".." || s.Length == 0))
            {
                throw new ModException($"'{path}' is not a valid path inside a package");
            }

            return p;
        }
    }

    /// <summary>
    /// One package: its manifest and read-only access to its files. Opened from
    /// a packed <c>.osmod</c> zip or, for development and the base game in the
    /// editor, from a folder with a <c>manifest.toml</c> at its root.
    /// </summary>
    public sealed class ModPackage : IDisposable
    {
        public ModManifest Manifest { get; }
        /// <summary>Where it was opened from, for messages.</summary>
        public string Location { get; }

        public string Id => Manifest.Id;
        public SemVersion Version => Manifest.Version;

        /// <summary>
        /// Most bytes a package may hold once unpacked (like <see cref="GitPackageCheck.MaxBytes"/>),
        /// and most files: a small archive cannot inflate into gigabytes (#508).
        /// </summary>
        public const long MaxUnpackedBytes = 1L << 30;
        public const int MaxFiles = 65_536;

        /// <summary>A folder, until a signature check reads it into memory (<see cref="LoadIntoMemory"/>).</summary>
        IFileSource m_Files;
        readonly object m_Gate = new object();

        ModPackage(ModManifest manifest, string location, IFileSource files)
        {
            Manifest = manifest;
            Location = location;
            m_Files = files;
        }

        public override string ToString() => $"{Id} {Version}";

        /// <summary>Opens a .osmod file or a package folder.</summary>
        public static ModPackage Open(string path) => Open(path, MaxUnpackedBytes, MaxFiles);

        /// <summary><see cref="Open(string)"/> with other limits, for tests.</summary>
        internal static ModPackage Open(string path, long maxBytes, int maxFiles)
        {
            // Anything the file system throws (a locked or unreadable file, a
            // broken archive) is this package's problem only (#508).
            try
            {
                return OpenUnchecked(path, maxBytes, maxFiles);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException)
            {
                throw new ModException($"{Path.GetFileName(path)} could not be read: {e.Message}", e);
            }
        }

        static ModPackage OpenUnchecked(string path, long maxBytes, int maxFiles)
        {
            IFileSource files;
            if (Directory.Exists(path))
            {
                files = new FolderSource(path);
            }
            else if (File.Exists(path))
            {
                try
                {
                    files = new ZipSource(path, maxBytes, maxFiles);
                }
                catch (InvalidDataException e)
                {
                    throw new ModException($"{Path.GetFileName(path)} is not a valid package archive", e);
                }
            }
            else
            {
                throw new ModException($"no package at {path}");
            }

            try
            {
                if (!files.Exists(ModManifest.FileName))
                {
                    throw new ModException($"{Path.GetFileName(path)} has no {ModManifest.FileName} at its root");
                }

                ModManifest manifest;
                try
                {
                    manifest = ModManifest.Parse(Encoding.UTF8.GetString(StripBom(files.ReadBytes(ModManifest.FileName))));
                }
                catch (ModException e)
                {
                    throw new ModException($"{Path.GetFileName(path)}: {e.Message}", e);
                }

                return new ModPackage(manifest, path, files);
            }
            catch
            {
                files.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Reads a folder package's files into memory, once, so what a
        /// signature check hashes is exactly what the game then reads, even
        /// if the folder changes afterwards (a git update, #517). Packed and
        /// in-memory packages already are; for them it does nothing. The
        /// folder is then no longer on disk for <see cref="FolderOnDisk"/>.
        /// </summary>
        internal void LoadIntoMemory()
        {
            lock (m_Gate)
            {
                if (!(m_Files is FolderSource folder)) return;
                var memory = new MemorySource();
                long total = 0;
                try
                {
                    foreach (string p in folder.List())
                    {
                        if (memory.Files.Count >= MaxFiles) throw new ModException($"{Id} has more than {MaxFiles} files");
                        total += folder.Length(p);
                        if (total > MaxUnpackedBytes) throw new ModException($"{Id} is larger than {MaxUnpackedBytes / (1024 * 1024)} MB");
                        memory.Files[p] = folder.ReadBytes(p);
                    }
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    throw new ModException($"{Id} could not be read: {e.Message}", e);
                }

                m_Files = memory;
            }
        }

        /// <summary>Builds a package from a manifest and in-memory files, for tests and generated content.</summary>
        public static ModPackage FromMemory(string manifestToml, IDictionary<string, string> files = null)
        {
            var source = new MemorySource();
            source.Files[ModManifest.FileName] = Encoding.UTF8.GetBytes(manifestToml);
            if (files != null)
            {
                foreach (KeyValuePair<string, string> f in files)
                {
                    source.Files[ModPaths.Normalise(f.Key)] = Encoding.UTF8.GetBytes(f.Value);
                }
            }

            ModManifest manifest = ModManifest.Parse(manifestToml);
            return new ModPackage(manifest, $"memory:{manifest.Id}", source);
        }

        /// <summary>Like <see cref="FromMemory(string, IDictionary{string, string})"/>, with binary files (pictures).</summary>
        public static ModPackage FromMemoryBinary(string manifestToml, IDictionary<string, byte[]> files)
        {
            var source = new MemorySource();
            source.Files[ModManifest.FileName] = Encoding.UTF8.GetBytes(manifestToml);
            foreach (KeyValuePair<string, byte[]> f in files ?? new Dictionary<string, byte[]>())
            {
                source.Files[ModPaths.Normalise(f.Key)] = f.Value;
            }

            ModManifest manifest = ModManifest.Parse(manifestToml);
            return new ModPackage(manifest, $"memory:{manifest.Id}", source);
        }

        /// <summary>
        /// Opens every package in a folder: *.osmod files and sub-folders with a
        /// manifest. Unreadable packages are skipped and reported in
        /// <paramref name="errors"/>.
        /// </summary>
        public static List<ModPackage> OpenFolder(string folder, List<string> errors = null)
        {
            var packages = new List<ModPackage>();
            if (!Directory.Exists(folder))
            {
                return packages;
            }

            List<string> candidates;
            try
            {
                candidates = Directory.GetFiles(folder, "*" + ModPaths.Extension)
                    .Concat(Directory.GetDirectories(folder).Where(d => File.Exists(Path.Combine(d, ModManifest.FileName))))
                    .OrderBy(p => p, StringComparer.Ordinal)
                    .ToList();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                errors?.Add($"{folder} could not be read: {e.Message}");
                return packages;
            }

            foreach (string path in candidates)
            {
                try
                {
                    packages.Add(Open(path));
                }
                catch (ModException e)
                {
                    errors?.Add(e.Message);
                }
            }

            return packages;
        }

        public bool Exists(string path) => m_Files.Exists(ModPaths.Normalise(path));

        public byte[] ReadBytes(string path)
        {
            string p = ModPaths.Normalise(path);
            if (!m_Files.Exists(p))
            {
                throw new ModException($"{Id} has no file '{p}'");
            }

            return m_Files.ReadBytes(p);
        }

        public string ReadText(string path) => Encoding.UTF8.GetString(StripBom(ReadBytes(path)));

        /// <summary>Every file in the package, sorted, with canonical paths.</summary>
        public IReadOnlyList<string> ListFiles() => m_Files.List().OrderBy(p => p, StringComparer.Ordinal).ToList();

        /// <summary>
        /// The folder on disk that holds the files under <paramref name="path"/>
        /// when the package is a plain folder; null for packed packages (use
        /// <see cref="ExtractFolder"/>) or when there is no such folder.
        /// </summary>
        public string FolderOnDisk(string path)
        {
            if (!(m_Files is FolderSource folder))
            {
                return null;
            }

            string full = Path.Combine(folder.Root, ModPaths.Normalise(path.TrimEnd('/')).Replace('/', Path.DirectorySeparatorChar));
            return Directory.Exists(full) ? full : null;
        }

        /// <summary>
        /// Writes every file under <paramref name="path"/> (a folder inside the
        /// package) to <paramref name="destination"/>, keeping the layout below
        /// it. Returns how many files were written.
        /// </summary>
        public int ExtractFolder(string path, string destination)
        {
            string prefix = ModPaths.Normalise(path.TrimEnd('/')) + "/";
            int count = 0;
            foreach (string file in ListFiles().Where(f => f.StartsWith(prefix, StringComparison.Ordinal)))
            {
                string target = Path.Combine(destination, file.Substring(prefix.Length).Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.WriteAllBytes(target, ReadBytes(file));
                count++;
            }

            return count;
        }

        public void Dispose() => m_Files.Dispose();

        static byte[] StripBom(byte[] bytes) =>
            bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? bytes.Skip(3).ToArray() : bytes;

        /// <summary>
        /// Packs a package folder into a .osmod file. Entries are written in
        /// sorted order with a fixed timestamp, so the same folder always gives
        /// the same bytes. Like opening the folder, it leaves out <c>.meta</c>
        /// files and a <c>.git/</c> folder, so the packed package has exactly
        /// the files the folder package has (and the same signature and content hash).
        /// </summary>
        public static void Pack(string folder, string outputFile)
        {
            if (!File.Exists(Path.Combine(folder, ModManifest.FileName)))
            {
                throw new ModException($"{folder} has no {ModManifest.FileName}");
            }

            // Validates the manifest before writing anything.
            ModManifest.Parse(File.ReadAllText(Path.Combine(folder, ModManifest.FileName)));

            string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var entries = Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                .Where(f => !f.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
                .Select(f => (full: f, name: Path.GetFullPath(f).Substring(root.Length).Replace('\\', '/')))
                .Where(e => !e.name.StartsWith(".git/", StringComparison.Ordinal)) // like the folder listing: a git clone's own history is not content
                .OrderBy(e => e.name, StringComparer.Ordinal)
                .ToList();

            string dir = Path.GetDirectoryName(Path.GetFullPath(outputFile));
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            using FileStream stream = File.Create(outputFile);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
            var timestamp = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
            foreach ((string full, string name) in entries)
            {
                ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                entry.LastWriteTime = timestamp;
                using Stream output = entry.Open();
                byte[] bytes = File.ReadAllBytes(full);
                output.Write(bytes, 0, bytes.Length);
            }
        }

        interface IFileSource : IDisposable
        {
            bool Exists(string path);
            byte[] ReadBytes(string path);
            IEnumerable<string> List();
        }

        sealed class FolderSource : IFileSource
        {
            readonly string m_Root;

            /// <summary>The paths <see cref="List"/> gave last; read again when a path is not in it.</summary>
            HashSet<string> m_Listed;

            public FolderSource(string root)
            {
                m_Root = Path.GetFullPath(root);
            }

            public string Root => m_Root;

            string Full(string path) => Path.Combine(m_Root, path.Replace('/', Path.DirectorySeparatorChar));

            /// <summary>
            /// Only files the listing has, the ones a signature covers: never a
            /// <c>.meta</c> file or anything under <c>.git/</c>, whatever the
            /// spelling (case, a Windows short name such as <c>PLUGIN~1.MET</c>,
            /// trailing dots), #517.
            /// </summary>
            bool IsListed(string path)
            {
                HashSet<string> listed = m_Listed;
                if (listed != null && listed.Contains(path)) return true;
                // Windows and macOS usually ignore case: a differently cased name of a listed file is the same file.
                StringComparer comparer = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal;
                listed = new HashSet<string>(List(), comparer);
                m_Listed = listed;
                return listed.Contains(path);
            }

            public bool Exists(string path) => IsListed(path) && File.Exists(Full(path));

            public byte[] ReadBytes(string path)
            {
                if (!IsListed(path)) throw new ModException($"'{path}' is not one of the package's files");
                return File.ReadAllBytes(Full(path));
            }

            public long Length(string path) => new FileInfo(Full(path)).Length;

            public IEnumerable<string> List()
            {
                string root = m_Root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                return Directory.GetFiles(m_Root, "*", SearchOption.AllDirectories)
                    .Where(f => !f.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
                    .Select(f => Path.GetFullPath(f).Substring(root.Length).Replace('\\', '/'))
                    .Where(p => !p.StartsWith(".git/", StringComparison.Ordinal)); // a package installed from git (#405)
            }

            public void Dispose()
            {
            }
        }

        /// <summary>
        /// Reads the whole archive into memory once, so the file is not held
        /// open. The bytes actually inflated are counted, not the sizes the
        /// archive declares, against <paramref name="maxBytes"/> in all, and
        /// at most <paramref name="maxFiles"/> entries are read (#508).
        /// </summary>
        sealed class ZipSource : IFileSource
        {
            readonly Dictionary<string, byte[]> m_Files = new Dictionary<string, byte[]>(StringComparer.Ordinal);

            public ZipSource(string file, long maxBytes, int maxFiles)
            {
                string shown = Path.GetFileName(file);
                using FileStream stream = File.OpenRead(file);
                using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                if (zip.Entries.Count > maxFiles)
                {
                    throw new ModException($"{shown} has {zip.Entries.Count} entries; at most {maxFiles} are allowed");
                }

                long total = 0;
                byte[] buffer = new byte[81920];
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
                    {
                        continue; // folder entry
                    }

                    string name;
                    try
                    {
                        name = ModPaths.Normalise(entry.FullName);
                    }
                    catch (ModException)
                    {
                        throw new ModException($"{shown} contains an unsafe path '{entry.FullName}'");
                    }

                    if (entry.Length < 0 || entry.Length > maxBytes - total)
                    {
                        throw new ModException($"{shown} unpacks to more than {maxBytes / (1024 * 1024)} MB");
                    }

                    using Stream s = entry.Open();
                    // The declared size only sizes the first buffer (and never more than 16 MB of it): it may lie.
                    using var memory = new MemoryStream((int)Math.Min(entry.Length, 16L << 20));
                    int read;
                    while ((read = s.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        total += read;
                        if (total > maxBytes)
                        {
                            throw new ModException($"{shown} unpacks to more than {maxBytes / (1024 * 1024)} MB");
                        }

                        memory.Write(buffer, 0, read);
                    }

                    m_Files[name] = memory.ToArray();
                }
            }

            public bool Exists(string path) => m_Files.ContainsKey(path);
            public byte[] ReadBytes(string path) => m_Files[path];
            public IEnumerable<string> List() => m_Files.Keys;

            public void Dispose()
            {
            }
        }

        sealed class MemorySource : IFileSource
        {
            public readonly Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            public bool Exists(string path) => Files.ContainsKey(path);
            public byte[] ReadBytes(string path) => Files[path];
            public IEnumerable<string> List() => Files.Keys;

            public void Dispose()
            {
            }
        }
    }
}
