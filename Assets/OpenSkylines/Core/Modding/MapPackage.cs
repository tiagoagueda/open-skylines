using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenSkylines.Core.Modding
{
    /// <summary>
    /// A map package alone (issue #574; docs/RULESETS.md "Exporting from the
    /// scenario editor"): the scenario editor's map, exported with no
    /// scenario. It holds a manifest and one map folder (<see cref="MapPath"/>,
    /// with its <c>map.json</c>); the map is written by the game. Installed,
    /// its map is listed with the player's own on the new-game screen.
    /// </summary>
    public sealed class MapExport
    {
        public string PackageId = string.Empty;
        public string Name = string.Empty;
        public string Description = string.Empty;
        public string Version = "1.0.0";
        public string Author = string.Empty;

        /// <summary>The map's folder name inside the package; the slug of the name when empty.</summary>
        public string MapId = string.Empty;

        public string Id => string.IsNullOrWhiteSpace(MapId) ? ScenarioPackage.Slug(Name) : MapId.Trim();
        public string MapPath => "maps/" + Id;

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
                problems.Add("The map needs a name.");
            }
            else if (Id.Length == 0 || ScenarioPackage.Slug(Id) != Id)
            {
                problems.Add("The map's name needs at least one letter or digit.");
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

        /// <summary>The manifest: id, name, version, the Maps category and nothing to run.</summary>
        public string ManifestToml()
        {
            var w = new TomlWriter();
            w.Comment("OpenSkylines package manifest, written by the scenario editor (a map alone). See docs/MODDING.md.");
            w.Set("id", PackageId.Trim());
            w.Set("name", string.IsNullOrWhiteSpace(Name) ? PackageId.Trim() : Name.Trim());
            w.Set("version", Version.Trim());
            w.Set("game", ModManifestDraft.DefaultGameRange());
            if (!string.IsNullOrWhiteSpace(Author)) w.Set("author", Author.Trim());
            if (!string.IsNullOrWhiteSpace(Description)) w.Set("description", Description.Trim());
            w.Set(ModCategories.ManifestKey, new[] { ModCategories.Key(ModCategory.Maps) });
            return w.ToString();
        }

        /// <summary>
        /// What is wrong with a written map package, read back: its manifest
        /// must be this export's and must not run anything, and its files must
        /// hold exactly the map folder. Empty when it is ready to install.
        /// </summary>
        public List<string> CheckWritten(ModManifest manifest, IEnumerable<string> files)
        {
            var problems = new List<string>();
            if (manifest == null || manifest.Id != PackageId.Trim())
            {
                problems.Add($"The manifest is not {PackageId.Trim()}'s.");
                return problems;
            }

            if ((manifest.Kind & (ModKind.Lua | ModKind.CSharp)) != 0 || manifest.Scenarios.Count > 0)
            {
                problems.Add("A map package runs no scripts and holds no scenario.");
            }

            List<string> maps = ScenarioPackage.MapFoldersIn(files);
            if (!maps.Contains(MapPath))
            {
                problems.Add($"The package has no {ScenarioPackage.MapFileOf(MapPath)}.");
            }
            else if (maps.Count > 1)
            {
                problems.Add("The package holds more than one map.");
            }

            return problems;
        }
    }
}
