using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace OpenSkylines.Core.Modding
{
    /// <summary>
    /// What the scenario editor exports as a package (docs/RULESETS.md,
    /// "Exporting from the scenario editor"): a manifest, the scenario's Lua
    /// file, the edited map (<see cref="MapPath"/>, a map folder with its
    /// <c>map.json</c>) and, when the city is not empty, the starting city as
    /// a save game (<see cref="CityPath"/>). This class writes the text
    /// files; the map and the city are written by the game.
    /// </summary>
    public sealed class ScenarioExport
    {
        /// <summary>The package id ("yourname.river-valley").</summary>
        public string PackageId = string.Empty;
        public string Name = string.Empty;
        public string Description = string.Empty;
        public string Version = "1.0.0";
        public string Author = string.Empty;
        /// <summary>The scenario's id inside the package; the slug of the name when empty.</summary>
        public string ScenarioId = string.Empty;
        /// <summary>Full id of the ruleset the scenario imposes; empty for the default.</summary>
        public string RulesetId = string.Empty;
        /// <summary>
        /// Whether the file sets the start date: with a starting city, the day
        /// it was exported on (the city's clock goes on from there); false
        /// keeps the base scenario's date.
        /// </summary>
        public bool SetsStartDate = true;
        public int StartYear = 2025, StartMonth = 1, StartDay = 1;
        /// <summary>Starting money in cents, or null to keep the base scenario's (or the economy's default).</summary>
        public long? StartMoneyCents;
        /// <summary>True when the package holds a starting city (<see cref="CityPath"/>).</summary>
        public bool HasCity;
        /// <summary>
        /// The Lua source of the scenario the editor opened, or null for a new
        /// one. Its objectives, unlocks and hooks are kept: the exported file
        /// runs it and then sets what the editor made (id, map, city, start).
        /// </summary>
        public string BaseScenarioSource;
        /// <summary>Packages the city was built with, beyond the game's own: id and version range.</summary>
        public List<KeyValuePair<string, string>> Dependencies = new List<KeyValuePair<string, string>>();

        public string Id => string.IsNullOrWhiteSpace(ScenarioId) ? ScenarioPackage.Slug(Name) : ScenarioId.Trim();
        public string MapPath => "maps/" + Id;
        public string CityPath => "cities/" + Id + ".ossave";
        public string ScenarioPath => "scenarios/" + Id + ".lua";

        /// <summary>Every problem with the export settings, in words; empty when it can be written.</summary>
        public List<string> Validate()
        {
            var problems = new List<string>();
            if (!ModManifest.IsValidId(PackageId?.Trim()))
            {
                problems.Add($"'{PackageId}' is not a package id: use lower-case words joined by dots, such as \"yourname.river-valley\".");
            }
            else if (PackageId.Trim().StartsWith(ModManifest.CorePrefix, StringComparison.Ordinal))
            {
                problems.Add("Ids starting with \"core.\" belong to the game's own packages.");
            }

            if (string.IsNullOrWhiteSpace(Name))
            {
                problems.Add("The scenario needs a name.");
            }
            else if (Id.Length == 0)
            {
                problems.Add("The scenario's name needs at least one letter or digit.");
            }

            if (!SemVersion.TryParse(Version?.Trim(), out _))
            {
                problems.Add($"'{Version}' is not a version such as 1.0.0.");
            }

            if (problems.Count == 0)
            {
                try
                {
                    ModManifest.Parse(ManifestToml());
                }
                catch (ModException e)
                {
                    problems.Add(e.Message);
                }
            }

            return problems;
        }

        public string ManifestToml()
        {
            var w = new TomlWriter();
            w.Comment("OpenSkylines package manifest, written by the scenario editor. See docs/MODDING.md.");
            w.Set("id", PackageId.Trim());
            w.Set("name", string.IsNullOrWhiteSpace(Name) ? PackageId.Trim() : Name.Trim());
            w.Set("version", Version.Trim());
            w.Set("game", ModManifestDraft.DefaultGameRange());
            if (!string.IsNullOrWhiteSpace(Author)) w.Set("author", Author.Trim());
            if (!string.IsNullOrWhiteSpace(Description)) w.Set("description", Description.Trim());
            w.Set("api", GameVersion.SupportedApis[GameVersion.SupportedApis.Length - 1]);
            w.Set("kind", new[] { "lua" });
            w.Set(ModCategories.ManifestKey, new[] { ModCategories.Key(ModCategory.Scenarios), ModCategories.Key(ModCategory.Maps) });
            w.Set("scenarios", new[] { ScenarioPath });
            var deps = Dependencies.Where(d => !string.IsNullOrWhiteSpace(d.Key) && d.Key.Trim() != PackageId.Trim())
                .GroupBy(d => d.Key.Trim()).Select(g => g.First()).OrderBy(d => d.Key.Trim(), StringComparer.Ordinal).ToList();
            if (deps.Count > 0)
            {
                w.Table("dependencies");
                foreach (KeyValuePair<string, string> d in deps)
                {
                    w.Set(d.Key.Trim(), string.IsNullOrWhiteSpace(d.Value) ? "*" : d.Value.Trim());
                }
            }

            return w.ToString();
        }

        /// <summary>The scenario's Lua file.</summary>
        public string ScenarioLua()
        {
            var s = new StringBuilder();
            var parts = new List<string>();
            if (SetsStartDate) parts.Add($"year = {StartYear.ToString(Inv)}, month = {StartMonth.ToString(Inv)}, day = {StartDay.ToString(Inv)}");
            if (StartMoneyCents.HasValue) parts.Add($"money = {Money(StartMoneyCents.Value)}");
            string start = parts.Count == 0 ? null : "{ " + string.Join(", ", parts) + " }";
            if (BaseScenarioSource == null)
            {
                s.Append("-- Made in the OpenSkylines scenario editor. Objectives, unlocks and hooks:\n");
                s.Append("-- see docs/RULESETS.md, \"Scenarios\".\n");
                s.Append("return {\n");
                s.Append("  id = ").Append(ScenarioPackage.LuaString(Id)).Append(",\n");
                s.Append("  name = ").Append(ScenarioPackage.LuaString(Name.Trim())).Append(",\n");
                s.Append("  description = ").Append(ScenarioPackage.LuaString(Description?.Trim() ?? string.Empty)).Append(",\n");
                if (!string.IsNullOrWhiteSpace(RulesetId)) s.Append("  ruleset = ").Append(ScenarioPackage.LuaString(RulesetId.Trim())).Append(",\n");
                s.Append("  map = ").Append(ScenarioPackage.LuaString(MapPath)).Append(",\n");
                if (HasCity) s.Append("  city = ").Append(ScenarioPackage.LuaString(CityPath)).Append(",\n");
                if (start != null) s.Append("  start = ").Append(start).Append(",\n");
                s.Append("  unlocks = {},\n");
                s.Append("  objectives = {},\n");
                s.Append("}\n");
                return s.ToString();
            }

            // The scenario it was made from runs unchanged as a function body (a
            // chunk is one), then the editor's part is set on the table it returns.
            s.Append("-- Exported by the OpenSkylines scenario editor. The scenario it was made from\n");
            s.Append("-- runs first, unchanged; the lines after it set the map, the starting city and the start.\n");
            s.Append("local scenario = (function(...)\n");
            s.Append(BaseScenarioSource.TrimEnd());
            s.Append("\nend)(...)\n");
            s.Append("scenario.id = ").Append(ScenarioPackage.LuaString(Id)).Append('\n');
            s.Append("scenario.name = ").Append(ScenarioPackage.LuaString(Name.Trim())).Append('\n');
            if (!string.IsNullOrWhiteSpace(Description)) s.Append("scenario.description = ").Append(ScenarioPackage.LuaString(Description.Trim())).Append('\n');
            if (!string.IsNullOrWhiteSpace(RulesetId)) s.Append("scenario.ruleset = ").Append(ScenarioPackage.LuaString(RulesetId.Trim())).Append('\n');
            s.Append("scenario.map = ").Append(ScenarioPackage.LuaString(MapPath)).Append('\n');
            s.Append("scenario.city = ").Append(HasCity ? ScenarioPackage.LuaString(CityPath) : "nil").Append('\n');
            if (start != null) s.Append("scenario.start = scenario.start or {}\n");
            if (SetsStartDate)
            {
                s.Append("scenario.start.year = ").Append(StartYear.ToString(Inv)).Append('\n');
                s.Append("scenario.start.month = ").Append(StartMonth.ToString(Inv)).Append('\n');
                s.Append("scenario.start.day = ").Append(StartDay.ToString(Inv)).Append('\n');
            }

            if (StartMoneyCents.HasValue) s.Append("scenario.start.money = ").Append(Money(StartMoneyCents.Value)).Append('\n');
            s.Append("return scenario\n");
            return s.ToString();
        }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        static string Money(long cents)
        {
            string sign = cents < 0 ? "-" : string.Empty;
            ulong abs = (ulong)Math.Abs((decimal)cents);
            ulong whole = abs / 100, frac = abs % 100;
            return frac == 0 ? sign + whole.ToString(Inv) : sign + whole.ToString(Inv) + "." + frac.ToString("00", Inv);
        }
    }

    /// <summary>Helpers for scenarios that bring their own map and city.</summary>
    public static class ScenarioPackage
    {
        /// <summary>"River Valley 2" to "river-valley-2": lower-case letters and digits joined by single hyphens, accents dropped.</summary>
        public static string Slug(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            var s = new StringBuilder();
            bool hyphen = false;
            foreach (char c in name.Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
                char l = char.ToLowerInvariant(c);
                if ((l >= 'a' && l <= 'z') || (l >= '0' && l <= '9'))
                {
                    if (hyphen && s.Length > 0) s.Append('-');
                    s.Append(l);
                    hyphen = false;
                }
                else
                {
                    hyphen = true;
                }
            }

            return s.Length > 64 ? s.ToString(0, 64).TrimEnd('-') : s.ToString();
        }

        /// <summary>A Lua string literal for any text.</summary>
        public static string LuaString(string text)
        {
            var s = new StringBuilder("\"");
            foreach (char c in text ?? string.Empty)
            {
                switch (c)
                {
                    case '\\': s.Append("\\\\"); break;
                    case '"': s.Append("\\\""); break;
                    case '\n': s.Append("\\n"); break;
                    case '\r': s.Append("\\r"); break;
                    case '\t': s.Append("\\t"); break;
                    default:
                        if (c < 0x20) s.Append('\\').Append(((int)c).ToString("000", CultureInfo.InvariantCulture));
                        else s.Append(c);
                        break;
                }
            }

            return s.Append('"').ToString();
        }

        /// <summary>
        /// Reads a scenario's <c>map</c> or <c>city</c> value: a path inside the
        /// scenario's own package (<c>"maps/river-valley"</c>), or
        /// <c>"package.id:path"</c> for one in another package (which the
        /// scenario's package should depend on). False, with the reason, when it is not valid.
        /// </summary>
        public static bool TryParseReference(string ownPackageId, string value, out string packageId, out string path, out string error)
        {
            packageId = ownPackageId;
            path = null;
            error = null;
            if (string.IsNullOrWhiteSpace(value))
            {
                error = "is empty";
                return false;
            }

            string p = value.Trim();
            int colon = p.IndexOf(':');
            if (colon >= 0)
            {
                packageId = p.Substring(0, colon).Trim();
                p = p.Substring(colon + 1);
                if (!ModManifest.IsValidId(packageId))
                {
                    error = $"'{packageId}' is not a package id";
                    return false;
                }
            }

            try
            {
                path = ModPaths.Normalise(p.Trim().TrimEnd('/'));
            }
            catch (ModException e)
            {
                error = e.Message;
                return false;
            }

            return true;
        }

        /// <summary>The package path of a map folder's <c>map.json</c>.</summary>
        public static string MapFileOf(string mapPath) => mapPath.TrimEnd('/') + "/map.json";

        /// <summary>
        /// The map folders among a package's files (canonical paths): every
        /// folder with a <c>map.json</c>, sorted; a package whose root is a map
        /// gives "". For the new-game screen's list of packaged maps (issue #574).
        /// </summary>
        public static List<string> MapFoldersIn(IEnumerable<string> files)
        {
            var maps = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string f in files ?? Enumerable.Empty<string>())
            {
                if (f == "map.json") maps.Add(string.Empty);
                else if (f != null && f.EndsWith("/map.json", StringComparison.Ordinal)) maps.Add(f.Substring(0, f.Length - "/map.json".Length));
            }

            return maps.ToList();
        }
    }
}
