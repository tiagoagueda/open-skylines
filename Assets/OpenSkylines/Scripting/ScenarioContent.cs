using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// The map and starting city a scenario brings in its package
    /// (<see cref="Scenario.MapPath"/>, <see cref="Scenario.CityPath"/>;
    /// docs/RULESETS.md "A scenario's map and city"). Read from the packages
    /// of the running game (<see cref="GameContent.Loaded"/>), so call it after
    /// <see cref="GameContent.StartGame"/> or <see cref="GameContent.StartScenario"/>.
    /// </summary>
    public static class ScenarioContent
    {
        /// <summary>Where packed packages' maps are unpacked, one folder per package version.</summary>
        public static string CacheFolder => Path.Combine(UnityEngine.Application.persistentDataPath, "Cache", "PackageMaps");

        /// <summary>
        /// Finds the scenario <paramref name="scenarioFullId"/> among the loaded
        /// packages and, when it names a map, the folder on disk that holds it
        /// (the package's own folder, or a copy unpacked from a <c>.osmod</c>)
        /// and the bytes of its starting city (null when it has none).
        /// Returns false with reasons when the scenario or its content cannot be
        /// read; true with a null folder when the scenario has no map.
        /// </summary>
        public static bool Find(string scenarioFullId, List<string> errors, out string mapFolder, out byte[] city)
        {
            mapFolder = null;
            city = null;
            IReadOnlyList<ModPackage> packages = GameContent.Loaded?.LoadOrder;
            if (packages == null)
            {
                errors.Add("No packages are loaded.");
                return false;
            }

            Scenario scenario = Scenarios.Current?.FullId == scenarioFullId ? Scenarios.Current : null;
            bool owned = scenario == null;
            if (owned)
            {
                SimClock clock = SimClock.Create(SimClockSystem.DefaultWorldSeed, GameCalendar.DefaultStartMs);
                List<Scenario> all = Scenario.LoadAll(packages, clock, errors);
                scenario = all.FirstOrDefault(s => s.FullId == scenarioFullId);
                all.Where(s => s != scenario).ToList().ForEach(s => s.Dispose());
                if (scenario == null)
                {
                    errors.Add($"scenario '{scenarioFullId}' is not loaded");
                    return false;
                }
            }

            try
            {
                if (scenario.MapPath == null)
                {
                    return true;
                }

                ModPackage mapPackage = packages.First(p => p.Id == scenario.MapPackageId); // checked when the scenario loaded
                mapFolder = MapFolder(mapPackage, scenario.MapPath);
                if (scenario.CityPath != null)
                {
                    city = packages.First(p => p.Id == scenario.PackageId).ReadBytes(scenario.CityPath);
                }

                return true;
            }
            catch (System.Exception e) when (e is ModException || e is IOException || e is System.UnauthorizedAccessException)
            {
                errors.Add(e.Message);
                return false;
            }
            finally
            {
                if (owned) scenario.Dispose();
            }
        }

        /// <summary>
        /// The Lua source of the scenario <paramref name="scenarioFullId"/> in
        /// the loaded packages, or null when none has it (or it does not load).
        /// </summary>
        public static string SourceOf(string scenarioFullId)
        {
            IReadOnlyList<ModPackage> packages = GameContent.Loaded?.LoadOrder;
            if (packages == null || string.IsNullOrEmpty(scenarioFullId)) return null;
            SimClock clock = SimClock.Create(SimClockSystem.DefaultWorldSeed, GameCalendar.DefaultStartMs);
            foreach (ModPackage package in packages.Where(p => scenarioFullId.StartsWith(p.Id + "/", System.StringComparison.Ordinal)))
            {
                foreach (string path in package.Manifest.Scenarios)
                {
                    try
                    {
                        string source = package.ReadText(path);
                        using Scenario s = Scenario.FromSource(package.Id, source, path, clock);
                        if (s.FullId == scenarioFullId) return source;
                    }
                    catch (System.Exception e) when (e is ScriptException || e is ModException)
                    {
                        // Not this one.
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// A map folder of a package on disk: the folder itself for a package
        /// that is a folder, else unpacked once into <see cref="CacheFolder"/>
        /// (saves made on it refer to that copy; it is unpacked again whenever
        /// the scenario starts).
        /// </summary>
        public static string MapFolder(ModPackage package, string mapPath)
        {
            string folder = package.FolderOnDisk(mapPath);
            if (folder != null)
            {
                return folder;
            }

            string target = Path.Combine(CacheFolder, $"{package.Id}-{package.Version}", mapPath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(Path.Combine(target, MapStorage.MapFileName)))
            {
                if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
                // Into a temporary folder first, so a half-written copy is never taken for the map.
                string partial = target + ".partial";
                if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
                package.ExtractFolder(mapPath, partial);
                Directory.Move(partial, target);
            }

            return target;
        }
    }
}
