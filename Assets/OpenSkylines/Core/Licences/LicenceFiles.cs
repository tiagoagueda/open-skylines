using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Licences
{
    /// <summary>
    /// The licence texts a player build carries: the game's own licence
    /// (LICENSE at the repository root), Assets/ThirdParty/CREDITS.md and every
    /// licence or notice file under Assets/ThirdParty, each kept in its
    /// project's folder ("ABStreet/NOTICE.txt"). Those files stay the only
    /// source: after a build they are copied into the player's
    /// StreamingAssets/Licences (for the Credits page) and into a Licences
    /// folder next to the executable. In the editor the Credits page reads
    /// them where they are.
    /// </summary>
    public static class LicenceFiles
    {
        /// <summary>Name of the folder in StreamingAssets and next to the executable.</summary>
        public const string FolderName = "Licences";

        /// <summary>The game's licence, at the repository root and at the top of the Licences folder.</summary>
        public const string GameLicence = "LICENSE";

        /// <summary>The list of third-party art, sounds, code and data, at the top of the Licences folder.</summary>
        public const string Credits = "CREDITS.md";

        /// <summary>Third-party files, relative to the repository root.</summary>
        public static readonly string ThirdPartyFolder = Path.Combine("Assets", "ThirdParty");

        /// <summary>One licence file: where it is, and its name in the Licences folder ('/' between folders).</summary>
        public readonly struct Entry
        {
            public readonly string Path;
            public readonly string Name;

            public Entry(string path, string name)
            {
                Path = path;
                Name = name;
            }

            public bool IsThirdParty => Name != GameLicence && Name != Credits;
        }

        /// <summary>A licence or notice by its file name: LICENSE, LICENCE, NOTICE or COPYING, any case and extension.</summary>
        public static bool IsNotice(string fileName)
        {
            if (fileName.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string upper = fileName.ToUpperInvariant();
            return upper.StartsWith("LICENSE") || upper.StartsWith("LICENCE") || upper.StartsWith("NOTICE") || upper.StartsWith("COPYING");
        }

        /// <summary>The licence files of the repository at <paramref name="repositoryRoot"/>, in reading order.</summary>
        public static List<Entry> InRepository(string repositoryRoot)
        {
            var entries = new List<Entry>();
            string licence = Path.Combine(repositoryRoot, GameLicence);
            if (File.Exists(licence))
            {
                entries.Add(new Entry(licence, GameLicence));
            }

            string thirdParty = Path.Combine(repositoryRoot, ThirdPartyFolder);
            string credits = Path.Combine(thirdParty, Credits);
            if (File.Exists(credits))
            {
                entries.Add(new Entry(credits, Credits));
            }

            if (Directory.Exists(thirdParty))
            {
                foreach (string folder in Directory.GetDirectories(thirdParty))
                {
                    foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                    {
                        if (IsNotice(Path.GetFileName(file)))
                        {
                            entries.Add(new Entry(file, RelativeName(thirdParty, file)));
                        }
                    }
                }
            }

            Sort(entries);
            return entries;
        }

        /// <summary>The licence files in a Licences folder made by <see cref="CopyTo"/>, in reading order.</summary>
        public static List<Entry> InFolder(string folder)
        {
            var entries = new List<Entry>();
            if (Directory.Exists(folder))
            {
                foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                {
                    entries.Add(new Entry(file, RelativeName(folder, file)));
                }
            }

            Sort(entries);
            return entries;
        }

        /// <summary>Copies <paramref name="entries"/> into <paramref name="folder"/>, emptied first, keeping their names.</summary>
        public static void CopyTo(IEnumerable<Entry> entries, string folder)
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }

            foreach (Entry entry in entries)
            {
                string target = Path.Combine(folder, entry.Name.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(entry.Path, target, true);
            }
        }

        /// <summary>
        /// A text split into paragraphs at blank lines, for showing a long
        /// licence as several labels instead of one very large one.
        /// </summary>
        public static List<string> Paragraphs(string text)
        {
            var paragraphs = new List<string>();
            var current = new List<string>();
            foreach (string raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string line = raw.TrimEnd();
                if (line.Length == 0)
                {
                    if (current.Count > 0)
                    {
                        paragraphs.Add(string.Join("\n", current));
                        current.Clear();
                    }
                    continue;
                }
                current.Add(line);
            }

            if (current.Count > 0)
            {
                paragraphs.Add(string.Join("\n", current));
            }
            return paragraphs;
        }

        static string RelativeName(string folder, string file) =>
            file.Substring(folder.Length).TrimStart('\\', '/').Replace('\\', '/');

        /// <summary>The game's licence, then the credits, then the third-party notices by name.</summary>
        static void Sort(List<Entry> entries)
        {
            int Rank(Entry e) => e.Name == GameLicence ? 0 : e.Name == Credits ? 1 : 2;
            entries.Sort((a, b) =>
            {
                int byRank = Rank(a).CompareTo(Rank(b));
                return byRank != 0 ? byRank : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
        }
    }
}
