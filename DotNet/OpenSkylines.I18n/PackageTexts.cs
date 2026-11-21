using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.I18n
{
    /// <summary>
    /// Texts in the game's own packages that players read: the name and
    /// description of every asset (<c>assets/*/asset.toml</c>) in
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
    }
}
