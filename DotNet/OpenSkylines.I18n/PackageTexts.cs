using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using OpenSkylines.Core.Achievements;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.I18n
{
    /// <summary>
    /// Texts in the game's own packages that players read: the name and
    /// description of every asset (<c>assets/*/asset.toml</c>) and every
    /// achievement (the files a manifest lists under <c>achievements</c>) in
    /// <c>Assets/StreamingAssets/Packages</c>. They go into the template like
    /// texts from the code, so translators see them; the game shows them
    /// through <c>Translations.T</c>. Community packages translate theirs
    /// with their own <c>languages/</c> files (docs/TRANSLATING.md).
    /// </summary>
    public static class PackageTexts
    {
        public static string PackagesFolder(string root) => Path.Combine(root, "Assets", "StreamingAssets", "Packages");

        public static IEnumerable<FoundText> Find(string root)
        {
            string packages = PackagesFolder(root);
            if (!Directory.Exists(packages))
            {
                yield break;
            }

            foreach (string package in Directory.GetDirectories(packages).OrderBy(d => d, StringComparer.Ordinal))
            {
                foreach (FoundText text in AchievementTexts(root, package))
                {
                    yield return text;
                }

                foreach (FoundText text in TransportTexts(root, package))
                {
                    yield return text;
                }

                foreach (FoundText text in HolidayTexts(root, package))
                {
                    yield return text;
                }

                string assets = Path.Combine(package, AssetDefinition.Folder);
                if (!Directory.Exists(assets))
                {
                    continue;
                }

                string packageId = Path.GetFileName(package);
                foreach (string folder in Directory.GetDirectories(assets).OrderBy(d => d, StringComparer.Ordinal))
                {
                    string path = Path.Combine(folder, AssetDefinition.FileName);
                    if (!File.Exists(path))
                    {
                        continue;
                    }

                    AssetDefinition a;
                    try
                    {
                        a = AssetDefinition.Parse(File.ReadAllText(path));
                    }
                    catch (ModException)
                    {
                        continue; // the package tests report unreadable assets
                    }

                    string rel = Path.GetRelativePath(root, path).Replace('\\', '/');
                    string full = AssetDefinition.FullId(packageId, a.Id);
                    var name = new FoundText { Id = a.Name, File = rel, Line = 1 };
                    name.Comments.Add($"name of the asset {full}.");
                    yield return name;
                    if (!string.IsNullOrWhiteSpace(a.Description))
                    {
                        var description = new FoundText { Id = a.Description, File = rel, Line = 1 };
                        description.Comments.Add($"description of the asset {full}.");
                        yield return description;
                    }
                }
            }
        }

        /// <summary>
        /// The name of each public holiday in a package's rulesets (issue
        /// #760): the <c>name = "..."</c> lines inside a
        /// <c>public_holidays = {</c> list.
        /// </summary>
        public static IEnumerable<FoundText> HolidayTexts(string root, string package)
        {
            string rulesets = Path.Combine(package, "rulesets");
            if (!Directory.Exists(rulesets))
            {
                yield break;
            }

            foreach (string path in Directory.GetFiles(rulesets, "*.lua").OrderBy(f => f, StringComparer.Ordinal))
            {
                string rel = Path.GetRelativePath(root, path).Replace('\\', '/');
                string[] lines = File.ReadAllLines(path);
                int depth = 0;
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (depth == 0 && !Regex.IsMatch(line, @"^\s*public_holidays\s*=\s*\{"))
                    {
                        continue;
                    }

                    foreach (Match m in Regex.Matches(line, "\\bname\\s*=\\s*\"([^\"\\\\]+)\""))
                    {
                        var t = new FoundText { Id = m.Groups[1].Value, File = rel, Line = i + 1 };
                        t.Comments.Add("name of a public holiday.");
                        yield return t;
                    }

                    depth += line.Count(c => c == '{') - line.Count(c => c == '}');
                    if (depth < 0) depth = 0;
                }
            }
        }

        /// <summary>
        /// The name of each transport type in the files a package lists under
        /// <c>transport</c> (issue #79: car parks, depots, stations, ferries,
        /// airports...), at the line of its [table].
        /// </summary>
        public static IEnumerable<FoundText> TransportTexts(string root, string package)
        {
            if (!File.Exists(Path.Combine(package, ModManifest.FileName)))
            {
                yield break;
            }

            var found = new List<FoundText>();
            try
            {
                using ModPackage p = ModPackage.Open(package);
                foreach (string file in OpenSkylines.Core.Transport.TransportContent.Files(p.Manifest, new List<string>()))
                {
                    if (!p.Exists(file)) continue;
                    string text = p.ReadText(file);
                    string[] lines = text.Split('\n');
                    string rel = Path.GetRelativePath(root, Path.Combine(package, file)).Replace('\\', '/');
                    Dictionary<string, object> toml;
                    try
                    {
                        toml = TomlLite.Parse(text);
                    }
                    catch (TomlLite.ParseException)
                    {
                        continue; // the package tests report unreadable files
                    }

                    string catalog = toml.TryGetValue("catalog", out object c) ? c as string : null;
                    foreach (KeyValuePair<string, object> entry in toml)
                    {
                        if (!(entry.Value is Dictionary<string, object> table) || !table.TryGetValue("name", out object n) || !(n is string name) || name.Length == 0)
                        {
                            continue;
                        }

                        int line = Array.FindIndex(lines, l => l.Trim() == "[\"" + entry.Key + "\"]" || l.Trim() == "[" + entry.Key + "]") + 1;
                        var t = new FoundText { Id = name, File = rel, Line = Math.Max(1, line) };
                        t.Comments.Add($"name of the transport type {entry.Key} ({catalog}).");
                        found.Add(t);
                    }
                }
            }
            catch (ModException)
            {
                // the package tests report unreadable manifests
            }

            foreach (FoundText t in found)
            {
                yield return t;
            }
        }

        /// <summary>Name and description of each achievement of a package, at the line of its [table].</summary>
        public static IEnumerable<FoundText> AchievementTexts(string root, string package)
        {
            if (!File.Exists(Path.Combine(package, ModManifest.FileName)))
            {
                yield break;
            }

            var found = new List<FoundText>();
            try
            {
                using ModPackage p = ModPackage.Open(package);
                foreach (string file in p.Manifest.Achievements)
                {
                    string text = p.ReadText(file);
                    string[] lines = text.Split('\n');
                    string rel = Path.GetRelativePath(root, Path.Combine(package, file)).Replace('\\', '/');
                    foreach (Achievement a in Achievement.ParseFile(p.Id, file, text))
                    {
                        int line = Array.FindIndex(lines, l => l.Trim() == "[" + a.Id + "]") + 1;
                        var name = new FoundText { Id = a.Name, File = rel, Line = Math.Max(1, line) };
                        name.Comments.Add($"name of the achievement {a.FullId}.");
                        found.Add(name);
                        if (!string.IsNullOrWhiteSpace(a.Description))
                        {
                            var description = new FoundText { Id = a.Description, File = rel, Line = Math.Max(1, line) };
                            description.Comments.Add($"description of the achievement {a.FullId}.");
                            found.Add(description);
                        }
                    }
                }
            }
            catch (ModException)
            {
                // the package tests report unreadable manifests and achievements
            }

            foreach (FoundText t in found)
            {
                yield return t;
            }
        }
    }
}
