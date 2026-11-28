using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Rules;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Scripting;
using OpenSkylines.Simulation;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The scenario editor's export (issue #73; docs/RULESETS.md "Exporting
    /// from the scenario editor"): writes what was made in the editor as a
    /// package in the content folder, ready to play, and packed as a
    /// <c>.osmod</c> in the exports folder for sharing. The package holds
    /// the edited map (terraforming folded into its ground, painted layers
    /// kept; <see cref="MapStorage.WriteEdited"/>), the city as its starting
    /// state (a save pointed at that map, <see cref="MapChunk.Rebase"/>), and
    /// a scenario file naming both (<c>map</c>, <c>city</c>), with the
    /// objectives and unlocks of the scenario being edited.
    /// </summary>
    public static class ScenarioExporter
    {
        /// <summary>Where packed copies go: not the content folder, which already holds the unpacked package.</summary>
        public static string ExportsFolder => Path.Combine(Application.persistentDataPath, "Exports");

        /// <summary>The export settings to start from: the scenario being edited, or the map's name.</summary>
        public static ScenarioExport Defaults()
        {
            ScenarioDraft draft = ScenarioDraft.Current;
            GameSetup setup = GameSetup.Current;
            string name = !string.IsNullOrWhiteSpace(draft?.Name) ? draft.Name
                : Scenarios.Current?.Name ?? MapSession.Name ?? Translations.T("My scenario");
            string slug = ScenarioPackage.Slug(name);
            var export = new ScenarioExport
            {
                Name = name,
                Description = draft?.Description ?? Scenarios.Current?.Description ?? string.Empty,
                ScenarioId = !string.IsNullOrWhiteSpace(draft?.Id) ? draft.Id : slug,
                PackageId = "my." + (slug.Length > 0 ? slug : "scenario"),
                RulesetId = Rules.Current?.FullId ?? setup?.RulesetId ?? string.Empty,
            };

            // Editing a scenario from a community package (one exported before, say): its next version.
            string scenarioId = setup?.ScenarioId;
            ModPackage own = string.IsNullOrEmpty(scenarioId) ? null
                : GameContent.Loaded?.LoadOrder.FirstOrDefault(p => !p.Manifest.IsCore && scenarioId.StartsWith(p.Id + "/", StringComparison.Ordinal));
            if (own != null)
            {
                export.PackageId = own.Id;
                export.Version = new SemVersion(own.Version.Major, own.Version.Minor, own.Version.Patch + 1).ToString();
                export.ScenarioId = scenarioId.Substring(own.Id.Length + 1);
            }

            return export;
        }

        /// <summary>
        /// Exports the running city. With <paramref name="includeCity"/> the
        /// city is the scenario's starting state; without, the scenario starts
        /// on the edited map with nothing built. <paramref name="replace"/>
        /// lets it overwrite the same id and version in the content folder
        /// (never the one the open map comes from).
        /// Returns the package folder, or null with the reasons.
        /// </summary>
        public static string Export(ScenarioExport export, bool includeCity, bool replace, List<string> errors)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated || !MapSession.HasMap)
            {
                errors.Add(Translations.T("There is no city to export."));
                return null;
            }

            List<string> problems = export.Validate();
            if (problems.Count > 0)
            {
                errors.AddRange(problems);
                return null;
            }

            string target = TargetFolder(export);
            if (Directory.Exists(target) && !replace)
            {
                errors.Add(Translations.T("Version {0} of {1} is already in the content folder.", export.Version.Trim(), export.PackageId.Trim()));
                return null;
            }

            if (MapSession.Folder != null && IsInside(MapSession.Folder, target))
            {
                // The open map reads its tiles from there: replacing it would pull the ground from under the city.
                errors.Add(Translations.T("The open map belongs to version {0} of this package. Export as a new version to keep both.", export.Version.Trim()));
                return null;
            }

            string staging = Path.Combine(ExportsFolder, "." + export.PackageId.Trim() + ".partial");
            try
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
                Directory.CreateDirectory(staging);
                EntityManager em = world.EntityManager;
                using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
                SimClock clock = query.TryGetSingleton(out SimClock c) ? c : SimClock.Create(0, GameSetup.Current.StartCalendarMs);

                // The map, with layer 1 and the painted layers in it.
                string mapFolder = Path.Combine(staging, export.MapPath.Replace('/', Path.DirectorySeparatorChar));
                string mapName = string.IsNullOrWhiteSpace(export.Name) ? MapSession.Name : export.Name.Trim();
                string description = MapStorage.WriteEdited(mapFolder, MapSession.Current, mapName, MapSession.Folder);

                // The city, pointed at that map: its terraforming is now the map's ground.
                export.HasCity = includeCity;
                if (includeCity)
                {
                    var warnings = new List<string>();
                    SaveFile city = SaveGames.Capture(em, export.Name.Trim(), false, warnings);
                    SaveChunk map = city.Find(MapChunk.Id) ?? throw new InvalidDataException("The city's save has no map.");
                    city.Set(new SaveChunk(map.Id, map.Version, MapChunk.Rebase(map.Data, mapName, null, description)));
                    city.Header.MapName = mapName;
                    string cityFile = Path.Combine(staging, export.CityPath.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(cityFile));
                    city.WriteFile(cityFile);
                    foreach (string w in warnings) Debug.LogWarning("OpenSkylines: export: " + w);
                }

                // The scenario: the one being edited (the editor's draft, else the installed file it was opened from), with the map, city and start.
                ScenarioDraft draft = ScenarioDraft.Current;
                export.BaseScenarioSource = draft != null ? ScenarioLuaWriter.Write(draft) : ScenarioContent.SourceOf(GameSetup.Current?.ScenarioId);
                CalendarDate today = clock.Date;
                CalendarDate start = GameCalendar.ToDate(GameSetup.Current?.StartCalendarMs ?? clock.CalendarMs);
                CalendarDate date = includeCity ? today : start;
                export.SetsStartDate = includeCity || export.BaseScenarioSource == null;
                export.StartYear = date.Year;
                export.StartMonth = date.Month;
                export.StartDay = date.Day;
                if (export.BaseScenarioSource == null && GameSetup.Current != null && GameSetup.Current.StartMoneyCents >= 0)
                {
                    export.StartMoneyCents = GameSetup.Current.StartMoneyCents;
                }

                export.Dependencies = GameContent.Loaded?.LoadOrder.Where(p => !p.Manifest.IsCore && p.Id != export.PackageId.Trim())
                    .Select(p => new KeyValuePair<string, string>(p.Id, ">=" + p.Version)).ToList() ?? new List<KeyValuePair<string, string>>();
                string scenarioFile = Path.Combine(staging, export.ScenarioPath.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(scenarioFile));
                File.WriteAllText(scenarioFile, export.ScenarioLua());
                File.WriteAllText(Path.Combine(staging, ModManifest.FileName), export.ManifestToml());

                // Read it back as the game will, before it goes where the game finds it.
                if (!Check(staging, export, errors))
                {
                    return null;
                }

                if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
                Directory.CreateDirectory(ModPaths.UserModsFolder);
                Directory.Move(staging, target);
                ModPackage.Pack(target, Path.Combine(ExportsFolder, $"{export.PackageId.Trim()}-{export.Version.Trim()}{ModPaths.Extension}"));
                return target;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                errors.Add(Translations.T("Could not export: {0}", e.Message));
                return null;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
                }
                catch (IOException)
                {
                    // Left for the next export to clear.
                }
            }
        }

        /// <summary>The map export's settings to start from: the map's name, as the scenario export's are.</summary>
        public static MapExport MapDefaults()
        {
            ScenarioExport scenario = Defaults();
            string name = MapSession.Name ?? scenario.Name;
            string slug = ScenarioPackage.Slug(name);
            return new MapExport
            {
                Name = name,
                MapId = slug,
                PackageId = "my." + (slug.Length > 0 ? slug : "map") + ".map",
            };
        }

        /// <summary>
        /// Exports the open map alone (issue #574): a package with the map as
        /// it is now (<see cref="MapStorage.WriteEdited"/>: terraforming folded
        /// into its ground, painted layers kept) and a manifest, no scenario and
        /// no city. Read back and checked before it goes to the content folder,
        /// then packed into the exports folder. Returns the package folder, or
        /// null with the reasons.
        /// </summary>
        public static string ExportMap(MapExport export, bool replace, List<string> errors)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated || !MapSession.HasMap)
            {
                errors.Add(Translations.T("There is no map to export."));
                return null;
            }

            List<string> problems = export.Validate();
            if (problems.Count > 0)
            {
                errors.AddRange(problems);
                return null;
            }

            string target = Path.Combine(ModPaths.UserModsFolder, $"{export.PackageId.Trim()}-{export.Version.Trim()}");
            if (Directory.Exists(target) && !replace)
            {
                errors.Add(Translations.T("Version {0} of {1} is already in the content folder.", export.Version.Trim(), export.PackageId.Trim()));
                return null;
            }

            if (MapSession.Folder != null && IsInside(MapSession.Folder, target))
            {
                errors.Add(Translations.T("The open map belongs to version {0} of this package. Export as a new version to keep both.", export.Version.Trim()));
                return null;
            }

            string staging = Path.Combine(ExportsFolder, "." + export.PackageId.Trim() + ".partial");
            try
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
                Directory.CreateDirectory(staging);
                string mapFolder = Path.Combine(staging, export.MapPath.Replace('/', Path.DirectorySeparatorChar));
                MapStorage.WriteEdited(mapFolder, MapSession.Current, export.Name.Trim(), MapSession.Folder);
                File.WriteAllText(Path.Combine(staging, ModManifest.FileName), export.ManifestToml());

                // Read back as the game will: the manifest, the files, the map's header.
                using (ModPackage package = ModPackage.Open(staging))
                {
                    List<string> check = export.CheckWritten(package.Manifest, package.ListFiles());
                    if (check.Count == 0 && MapCreation.ReadListing(mapFolder, out string problem) == null)
                    {
                        check.Add(problem ?? ScenarioPackage.MapFileOf(export.MapPath));
                    }

                    if (check.Count > 0)
                    {
                        errors.Add(Translations.T("The exported map does not load: {0}", string.Join(" ", check)));
                        return null;
                    }
                }

                if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
                Directory.CreateDirectory(ModPaths.UserModsFolder);
                Directory.Move(staging, target);
                ModPackage.Pack(target, Path.Combine(ExportsFolder, $"{export.PackageId.Trim()}-{export.Version.Trim()}{ModPaths.Extension}"));
                return target;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                errors.Add(Translations.T("Could not export: {0}", e.Message));
                return null;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
                }
                catch (IOException)
                {
                    // Left for the next export to clear.
                }
            }
        }

        /// <summary>
        /// Where an export goes in the content folder: one folder per package
        /// version (<c>Mods/&lt;id&gt;-&lt;version&gt;</c>), so a new version can be
        /// exported while a game runs on the map of the one before; the newest
        /// version is the one games load.
        /// </summary>
        public static string TargetFolder(ScenarioExport export) =>
            Path.Combine(ModPaths.UserModsFolder, $"{export.PackageId?.Trim()}-{export.Version?.Trim()}");

        static bool IsInside(string path, string folder)
        {
            string p = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string f = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return p.StartsWith(f, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Opens the written package and loads its scenario with the running game's packages, as starting it would.</summary>
        static bool Check(string folder, ScenarioExport export, List<string> errors)
        {
            using ModPackage package = ModPackage.Open(folder);
            var packages = new List<ModPackage>();
            if (GameContent.Loaded != null) packages.AddRange(GameContent.Loaded.LoadOrder.Where(p => p.Id != package.Id));
            packages.Add(package);
            SimClock clock = SimClock.Create(SimClockSystem.DefaultWorldSeed, GameCalendar.DefaultStartMs);
            var problems = new List<string>();
            List<Scenario> loaded = Scenario.LoadAll(packages, clock, problems);
            bool found = loaded.Any(s => s.PackageId == package.Id && s.Id == export.Id && s.MapPath == export.MapPath);
            loaded.ForEach(s => s.Dispose());
            problems.RemoveAll(p => !p.StartsWith(package.Id, StringComparison.Ordinal)); // other packages' problems are not this export's
            if (found && problems.Count == 0) return true;
            errors.Add(Translations.T("The exported scenario does not load: {0}", problems.Count > 0 ? string.Join(" ", problems) : export.ScenarioPath));
            return false;
        }
    }
}
