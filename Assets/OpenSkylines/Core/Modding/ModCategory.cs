using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Modding
{
    /// <summary>
    /// What a package is for, as players browse it: one tab each on the
    /// Content page. Declared with <c>category</c> in <c>manifest.toml</c>
    /// (see <see cref="ModManifest.Categories"/>) or, when a package does not
    /// say, inferred from what it contains (<see cref="ModCategories.Infer"/>).
    /// Declaration order is the order of the tabs.
    /// </summary>
    public enum ModCategory
    {
        /// <summary>Maps to start a game on (a <c>map.json</c> inside).</summary>
        Maps,
        /// <summary>Buildings of every kind: homes, workplaces, services, utility works, landmarks.</summary>
        Buildings,
        /// <summary>Cars, buses, trains, ships, aircraft.</summary>
        Vehicles,
        /// <summary>Roads, rail, ports and airports: stations, depots, track and quay pieces, overhead lines.</summary>
        Transport,
        /// <summary>Street furniture, trees, signs, people and other small things.</summary>
        Props,
        /// <summary>Sounds and music (an <c>audio.toml</c> inside).</summary>
        Sounds,
        /// <summary>Rulesets, government hierarchies, goods and fiscal profiles.</summary>
        Rules,
        /// <summary>Scenarios with goals.</summary>
        Scenarios,
        /// <summary>Scripts that change how the game plays: Lua plugins, C# assemblies.</summary>
        Plugins,
        /// <summary>Anything else, or too mixed to say.</summary>
        Other,
    }

    /// <summary>Reading, naming and inferring <see cref="ModCategory"/>.</summary>
    public static class ModCategories
    {
        /// <summary>Every category, in tab order.</summary>
        public static readonly IReadOnlyList<ModCategory> All = (ModCategory[])Enum.GetValues(typeof(ModCategory));

        /// <summary>The manifest key.</summary>
        public const string ManifestKey = "category";

        /// <summary>
        /// A category found in assets only when it holds at least this share
        /// of the package's assets; the largest share always counts.
        /// </summary>
        public const double MinorShare = 0.25;

        static readonly string[] s_Keys = { "maps", "buildings", "vehicles", "transport", "props", "sounds", "rules", "scenarios", "plugins", "other" };

        static readonly string[] s_Names =
        {
            Translations.Mark("Maps"),
            Translations.Mark("Buildings"),
            Translations.Mark("Vehicles"),
            Translations.Mark("Transport"),
            Translations.Mark("Props"),
            Translations.Mark("Sounds"),
            Translations.Mark("Rules"),
            Translations.Mark("Scenarios"),
            Translations.Mark("Plugins"),
            Translations.Mark("Other"),
        };

        /// <summary>How the manifest spells it ("buildings").</summary>
        public static string Key(ModCategory category) => s_Keys[(int)category];

        /// <summary>Its English name, for <see cref="Translations.T(string)"/>.</summary>
        public static string EnglishName(ModCategory category) => s_Names[(int)category];

        public static bool TryParse(string key, out ModCategory category)
        {
            int i = Array.IndexOf(s_Keys, key?.Trim().ToLowerInvariant());
            category = i < 0 ? ModCategory.Other : (ModCategory)i;
            return i >= 0;
        }

        /// <summary>Reads one manifest value, or explains what is allowed.</summary>
        public static ModCategory Parse(string packageId, string key)
        {
            if (!TryParse(key, out ModCategory category))
            {
                throw new ModException($"{packageId}: unknown category '{key}' (expected {string.Join(", ", s_Keys)})");
            }

            return category;
        }

        /// <summary>
        /// The package's categories, the main one first: the ones its
        /// manifest declares or, when it declares none, the ones
        /// <see cref="Infer"/> finds. Never empty.
        /// </summary>
        public static IReadOnlyList<ModCategory> Of(ModPackage package)
        {
            if (package.Manifest.Categories.Count > 0)
            {
                return package.Manifest.Categories;
            }

            return Infer(package.Manifest, package.ListFiles(), path =>
            {
                try
                {
                    return package.ReadText(path);
                }
                catch (ModException)
                {
                    return null;
                }
            });
        }

        /// <summary>
        /// Works out categories from what a package contains: a
        /// <c>map.json</c> makes it a map; scenarios, then rulesets,
        /// government, goods or fiscal files make it Scenarios and Rules;
        /// road and rail presets (<c>roads</c>) make it Transport;
        /// C# or Lua with nothing else to say make it a plugin; its assets
        /// count by type (vehicles, props, transport, everything else
        /// buildings), the largest share first and any other with at least
        /// <see cref="MinorShare"/> of them; an <c>audio.toml</c> adds Sounds.
        /// Nothing recognised gives <see cref="ModCategory.Other"/>.
        /// </summary>
        /// <param name="files">Every file in the package, canonical paths.</param>
        /// <param name="readText">Reads a file of the package; null when it cannot.</param>
        public static List<ModCategory> Infer(ModManifest manifest, IEnumerable<string> files, Func<string, string> readText)
        {
            var found = new List<ModCategory>();
            void Add(ModCategory c)
            {
                if (!found.Contains(c)) found.Add(c);
            }

            List<string> all = files.ToList();
            if (all.Any(f => f == "map.json" || f.EndsWith("/map.json", StringComparison.Ordinal)))
            {
                Add(ModCategory.Maps);
            }

            IReadOnlyDictionary<string, object> raw = manifest.Raw ?? new Dictionary<string, object>();
            if (manifest.Scenarios.Count > 0)
            {
                Add(ModCategory.Scenarios);
            }

            if (manifest.Rulesets.Count > 0 || manifest.Governance.Count > 0 || raw.ContainsKey("economy") || raw.ContainsKey("fiscal"))
            {
                Add(ModCategory.Rules);
            }

            // Road and railway presets are transport content.
            if (manifest.Roads.Count > 0)
            {
                Add(ModCategory.Transport);
            }

            bool scriptsSaidSomething = found.Contains(ModCategory.Scenarios) || found.Contains(ModCategory.Rules);
            if ((manifest.Kind & ModKind.CSharp) != 0 || raw.ContainsKey("plugins")
                || ((manifest.Kind & ModKind.Lua) != 0 && !scriptsSaidSomething && !found.Contains(ModCategory.Maps)))
            {
                Add(ModCategory.Plugins);
            }

            var counts = new Dictionary<ModCategory, int>();
            int total = 0;
            foreach (string path in all.Where(IsAssetFile))
            {
                string text = readText?.Invoke(path);
                if (text == null) continue;
                ModCategory c = FromAssetType(AssetType(text));
                counts[c] = counts.TryGetValue(c, out int n) ? n + 1 : 1;
                total++;
            }

            bool first = true;
            foreach (KeyValuePair<ModCategory, int> c in counts.OrderByDescending(c => c.Value).ThenBy(c => c.Key))
            {
                if (first || c.Value >= MinorShare * total)
                {
                    Add(c.Key);
                }

                first = false;
            }

            if (all.Contains("audio.toml"))
            {
                Add(ModCategory.Sounds);
            }

            if (found.Count == 0)
            {
                Add(ModCategory.Other);
            }

            return found;
        }

        /// <summary>The category an asset's <c>type</c> (asset.toml) falls under.</summary>
        public static ModCategory FromAssetType(string type)
        {
            switch (type)
            {
                case "vehicle": return ModCategory.Vehicles;
                case "prop": return ModCategory.Props;
                case "transport": return ModCategory.Transport;
                case null: return ModCategory.Other;
                default: return ModCategory.Buildings;
            }
        }

        /// <summary>
        /// Counts packages per category, each package under every category it
        /// has, in tab order; categories with no package are left out.
        /// </summary>
        public static List<(ModCategory Category, int Count)> Count<T>(IEnumerable<T> items, Func<T, IReadOnlyList<ModCategory>> categoriesOf)
        {
            var counts = new int[All.Count];
            foreach (T item in items)
            {
                foreach (ModCategory c in categoriesOf(item).Distinct())
                {
                    counts[(int)c]++;
                }
            }

            return All.Where(c => counts[(int)c] > 0).Select(c => (c, counts[(int)c])).ToList();
        }

        static bool IsAssetFile(string path)
        {
            // assets/<id>/asset.toml
            string[] parts = path.Split('/');
            return parts.Length == 3 && parts[0] == "assets" && parts[2] == "asset.toml";
        }

        /// <summary>The <c>type</c> of an asset.toml, or null when it has none or cannot be read.</summary>
        static string AssetType(string toml)
        {
            try
            {
                return TomlLite.Parse(toml).TryGetValue("type", out object t) ? (t as string)?.Trim().ToLowerInvariant() : null;
            }
            catch (TomlLite.ParseException)
            {
                return null;
            }
        }
    }
}
