using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Modding
{
    /// <summary>
    /// What a menu read from the installed packages (rulesets, scenarios,
    /// package lists), kept until the package folders change (issue #813):
    /// reading them means opening every package and running its Lua, while
    /// asking whether anything changed only looks at file names, sizes and
    /// times. Nothing has to remember to clear it: an install, an update, an
    /// export or an edit by hand all change the <see cref="FolderStamp"/>.
    /// Main thread only.
    /// </summary>
    public sealed class PackageListingCache
    {
        const int MaxDepth = 32;

        readonly Dictionary<string, (string Stamp, object Value)> m_Read = new Dictionary<string, (string, object)>(StringComparer.Ordinal);

        /// <summary>
        /// What was read under <paramref name="key"/> while the folders had
        /// <paramref name="stamp"/>; otherwise reads it again. A read that
        /// throws keeps nothing. Callers must not change what they get.
        /// </summary>
        public T Get<T>(string key, string stamp, Func<T> read)
        {
            if (m_Read.TryGetValue(key, out (string Stamp, object Value) had) && had.Stamp == stamp && had.Value is T kept)
            {
                return kept;
            }

            T value = read();
            m_Read[key] = (stamp, value);
            return value;
        }

        public void Clear() => m_Read.Clear();

        /// <summary>
        /// A short text that changes when any file under
        /// <paramref name="folders"/> is added, removed, renamed, resized or
        /// written. Skips <c>.git</c> folders and Unity's <c>.meta</c> files,
        /// which no package reads. A missing folder counts as empty; one that
        /// cannot be read gives a stamp never given before, so everything is
        /// read again.
        /// </summary>
        public static string FolderStamp(params string[] folders)
        {
            long files = 0;
            ulong sum = 0;
            try
            {
                foreach (string folder in folders)
                {
                    if (Directory.Exists(folder)) Add(new DirectoryInfo(folder), 0, ref files, ref sum);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return Guid.NewGuid().ToString("N");
            }

            return files + ":" + sum.ToString("x16");
        }

        static void Add(DirectoryInfo folder, int depth, ref long files, ref ulong sum)
        {
            foreach (FileSystemInfo entry in folder.EnumerateFileSystemInfos())
            {
                if (entry is DirectoryInfo sub)
                {
                    // The depth limit ends a link that leads back to its own parent.
                    if (sub.Name != ".git" && depth < MaxDepth) Add(sub, depth + 1, ref files, ref sum);
                    continue;
                }

                if (!(entry is FileInfo file) || file.Name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
                files++;
                // FNV-1a of the file's path, size and time; summed, so the listing order does not matter.
                ulong hash = 14695981039346656037UL;
                foreach (char c in file.FullName) hash = unchecked((hash ^ c) * 1099511628211UL);
                hash = unchecked((hash ^ (ulong)file.Length) * 1099511628211UL);
                hash = unchecked((hash ^ (ulong)file.LastWriteTimeUtc.Ticks) * 1099511628211UL);
                sum = unchecked(sum + hash);
            }
        }
    }
}
