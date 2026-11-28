using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Modding;
using OpenSkylines.Scripting;
using UnityEditor;
using UnityEngine;

namespace OpenSkylines.Editor
{
    /// <summary>
    /// Verified compatibility (#409) from the editor: the package check
    /// (<see cref="ModVerification"/>) followed by the headless simulation tick
    /// (<see cref="PackageSimulationCheck"/>), on a package folder or .osmod.
    /// From the menu, or headless for CI and repository maintainers:
    /// <code>
    /// Unity -batchmode -quit -projectPath . -executeMethod OpenSkylines.Editor.PackageCheckMenu.RunFromCommandLine -ospackage PATH [-osticks N]
    /// </code>
    /// Exit code 0 when both pass, 1 when either fails, 2 for bad arguments.
    /// </summary>
    public static class PackageCheckMenu
    {
        [MenuItem("OpenSkylines/Packages/Check a package folder (with simulation ticks)...")]
        static void CheckFolder()
        {
            string folder = EditorUtility.OpenFolderPanel("Package folder", ModPaths.UserModsFolder, string.Empty);
            if (!string.IsNullOrEmpty(folder)) Report(folder, PackageSimulationCheck.DefaultTicks);
        }

        [MenuItem("OpenSkylines/Packages/Check a package file (with simulation ticks)...")]
        static void CheckFile()
        {
            string file = EditorUtility.OpenFilePanel("Package file", ModPaths.UserModsFolder, "osmod");
            if (!string.IsNullOrEmpty(file)) Report(file, PackageSimulationCheck.DefaultTicks);
        }

        public static void RunFromCommandLine()
        {
            string path = null;
            int ticks = PackageSimulationCheck.DefaultTicks;
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++)
            {
                if (args[i] == "-ospackage") path = args[i + 1];
                if (args[i] == "-osticks" && (!int.TryParse(args[i + 1], out ticks) || ticks < 1))
                {
                    Debug.LogError("OpenSkylines: -osticks takes a whole number of ticks");
                    EditorApplication.Exit(2);
                    return;
                }
            }

            if (path == null)
            {
                Debug.LogError("OpenSkylines: -ospackage PATH is needed (a package folder or .osmod file)");
                EditorApplication.Exit(2);
                return;
            }

            EditorApplication.Exit(Report(path, ticks) ? 0 : 1);
        }

        /// <summary>Runs both checks and logs the result; true when both pass.</summary>
        public static bool Report(string path, int ticks)
        {
            if (EditorApplication.isPlaying)
            {
                Debug.LogError("OpenSkylines: stop play mode first: the check replaces the game's content.");
                return false;
            }

            // The Lua half registers itself on entering play mode, which the editor and batch mode never do.
            ModVerification.Register("Lua content", LuaContentVerification.Check);
            var errors = new List<string>();
            List<ModPackage> installed = ModPackage.OpenFolder(ModPaths.BasePackagesFolder, errors);
            installed.AddRange(ModPackage.OpenFolder(ModPaths.UserModsFolder, errors));
            ModPackage package;
            try
            {
                package = ModPackage.Open(path);
            }
            catch (Exception e) when (e is ModException || e is IOException || e is InvalidDataException)
            {
                Debug.LogError($"OpenSkylines: {path}: {e.Message}");
                return false;
            }

            try
            {
                ModVerificationResult result = ModVerification.Verify(package, installed);
                var log = new List<string>(result.Log);
                List<string> failures = new List<string>(result.Failures);
                failures.AddRange(PackageSimulationCheck.Run(package, installed, ticks, log));
                string text = $"{package.Id} {package.Version} on {GameVersion.Current}: {(failures.Count == 0 ? "passed" : $"{failures.Count} failures")}\n"
                              + string.Join("\n", log) + (failures.Count == 0 ? string.Empty : "\nfailures:\n" + string.Join("\n", failures));
                if (failures.Count == 0) Debug.Log("OpenSkylines: package check: " + text);
                else Debug.LogError("OpenSkylines: package check: " + text);
                return failures.Count == 0;
            }
            finally
            {
                package.Dispose();
                installed.ForEach(p => p.Dispose());
            }
        }
    }
}
