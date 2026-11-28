using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Modding
{
    /// <summary>
    /// An editable manifest, for tools that write packages (the asset
    /// editor). <see cref="ToToml"/> writes <c>manifest.toml</c>;
    /// <see cref="Validate"/> reads that text back with
    /// <see cref="ModManifest.Parse"/>, so a tool can never write a manifest
    /// the game would refuse.
    /// </summary>
    public sealed class ModManifestDraft
    {
        public string Id = string.Empty;
        public string Name = string.Empty;
        public string Version = "1.0.0";
        /// <summary>Compatible game versions, a range such as "&gt;=0.1, &lt;0.3".</summary>
        public string Game = "*";
        public string Author = string.Empty;
        public string Description = string.Empty;
        public string Api = string.Empty;
        /// <summary>The listing picture, a path inside the package; empty for none. See <see cref="ModThumbnail"/>.</summary>
        public string Thumbnail = string.Empty;
        public ModKind Kind = ModKind.Assets;
        public List<string> Rulesets = new List<string>();
        public List<string> Governance = new List<string>();
        public List<string> Policies = new List<string>();
        /// <summary>Declared categories, the main one first; empty to let the game infer them.</summary>
        public List<ModCategory> Categories = new List<ModCategory>();
        /// <summary>Package id and version range, in the order written.</summary>
        public List<KeyValuePair<string, string>> Dependencies = new List<KeyValuePair<string, string>>();
        public List<KeyValuePair<string, string>> Conflicts = new List<KeyValuePair<string, string>>();

        /// <summary>The game range a new package gets: this game version and every later one before the next breaking release.</summary>
        public static string DefaultGameRange()
        {
            SemVersion v = GameVersion.Current;
            return v.Major == 0 ? $">={v.Major}.{v.Minor}, <{v.Major}.{v.Minor + 1}" : $">={v.Major}.{v.Minor}, <{v.Major + 1}.0";
        }

        public static ModManifestDraft From(ModManifest m) => new ModManifestDraft
        {
            Id = m.Id,
            Name = m.Name,
            Version = m.Version.ToString(),
            Game = m.Game.Text,
            Author = m.Author,
            Description = m.Description,
            Api = m.Api,
            Thumbnail = m.Thumbnail,
            Kind = m.Kind,
            Rulesets = m.Rulesets.ToList(),
            Governance = m.Governance.ToList(),
            Policies = m.Policies.ToList(),
            Categories = m.Categories.ToList(),
            Dependencies = m.Dependencies.Select(d => new KeyValuePair<string, string>(d.Key, d.Value.Text)).OrderBy(d => d.Key, StringComparer.Ordinal).ToList(),
            Conflicts = m.Conflicts.Select(d => new KeyValuePair<string, string>(d.Key, d.Value.Text)).OrderBy(d => d.Key, StringComparer.Ordinal).ToList(),
        };

        /// <summary>The kinds as the manifest spells them.</summary>
        public IEnumerable<string> KindNames()
        {
            if ((Kind & ModKind.Assets) != 0) yield return "assets";
            if ((Kind & ModKind.Lua) != 0) yield return "lua";
            if ((Kind & ModKind.CSharp) != 0) yield return "csharp";
        }

        /// <summary>The file name of the packed package.</summary>
        public string PackageFileName => $"{Id}-{Version}{ModPaths.Extension}";

        public string ToToml()
        {
            var w = new TomlWriter();
            w.Comment("OpenSkylines package manifest. See docs/MODDING.md.");
            w.Set("id", Id.Trim());
            w.Set("name", string.IsNullOrWhiteSpace(Name) ? Id.Trim() : Name.Trim());
            w.Set("version", Version.Trim());
            w.Set("game", string.IsNullOrWhiteSpace(Game) ? "*" : Game.Trim());
            if (!string.IsNullOrWhiteSpace(Author)) w.Set("author", Author.Trim());
            if (!string.IsNullOrWhiteSpace(Description)) w.Set("description", Description.Trim());
            if (!string.IsNullOrWhiteSpace(Api)) w.Set("api", Api.Trim());
            if (!string.IsNullOrWhiteSpace(Thumbnail)) w.Set(ModThumbnail.ManifestKey, Thumbnail.Trim());
            w.Set("kind", KindNames());
            if (Categories.Count > 0) w.Set(ModCategories.ManifestKey, Categories.Distinct().Select(ModCategories.Key));
            if (Rulesets.Count > 0) w.Set("rulesets", Rulesets);
            if (Governance.Count > 0) w.Set("governance", Governance);
            if (Policies.Count > 0) w.Set("policies", Policies);

            WriteTable(w, "dependencies", Dependencies);
            WriteTable(w, "conflicts", Conflicts);
            return w.ToString();
        }

        static void WriteTable(TomlWriter w, string name, List<KeyValuePair<string, string>> entries)
        {
            var used = entries.Where(e => !string.IsNullOrWhiteSpace(e.Key)).ToList();
            if (used.Count == 0)
            {
                return;
            }

            w.Table(name);
            foreach (KeyValuePair<string, string> e in used)
            {
                w.Set(e.Key.Trim(), string.IsNullOrWhiteSpace(e.Value) ? "*" : e.Value.Trim());
            }
        }

        /// <summary>
        /// Every problem with this manifest, in words; empty when the game
        /// will read it. Also checks what <see cref="ModManifest.Parse"/>
        /// cannot see: a package that conflicts with something it depends on,
        /// or that lists the same package twice.
        /// </summary>
        public List<string> Validate()
        {
            var problems = new List<string>();
            if (Kind == ModKind.None)
            {
                problems.Add(Translations.T("The package must contain something: assets, Lua or C#."));
            }

            foreach (string dup in Dependencies.Concat(Conflicts).GroupBy(e => e.Key.Trim()).Where(g => g.Count() > 1).Select(g => g.Key))
            {
                problems.Add(Translations.T("'{0}' is listed twice in dependencies or conflicts.", dup));
            }

            if (Conflicts.Any(c => c.Key.Trim() == Id.Trim()))
            {
                problems.Add(Translations.T("A package cannot conflict with itself."));
            }

            if (Id.Trim().StartsWith(ModManifest.CorePrefix, StringComparison.Ordinal))
            {
                problems.Add(Translations.T("Ids starting with \"core.\" belong to the game's own packages; use your own name, such as \"yourname.my-buildings\"."));
            }

            try
            {
                ModManifest.Parse(ToToml());
            }
            catch (ModException e)
            {
                problems.Add(e.Message);
            }

            return problems;
        }
    }
}
