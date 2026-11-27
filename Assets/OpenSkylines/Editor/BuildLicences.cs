using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Licences;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace OpenSkylines.Editor
{
    /// <summary>
    /// After every player build (<see cref="PlayerBuild"/> or the Build
    /// Profiles window), copies the game's LICENSE, Assets/ThirdParty/CREDITS.md
    /// and every third-party licence and notice (<see cref="LicenceFiles"/>)
    /// into a Licences folder next to the executable, and into the player's
    /// StreamingAssets/Licences, where the main menu's Credits page reads them.
    /// The files in the repository stay the only source; nothing is generated
    /// under Assets.
    /// </summary>
    public sealed class BuildLicences : IPostprocessBuildWithReport
    {
        public int callbackOrder => 50;

        /// <summary>The Licences folder next to the player at <paramref name="outputPath"/> (the executable, or the .app on macOS).</summary>
        public static string BesideExecutable(string outputPath) =>
            Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outputPath)), LicenceFiles.FolderName);

        public void OnPostprocessBuild(BuildReport report)
        {
            List<LicenceFiles.Entry> files = LicenceFiles.InRepository(Directory.GetCurrentDirectory());
            if (files.Count == 0 || files[0].Name != LicenceFiles.GameLicence)
            {
                // A player must not go out without its licence notices.
                throw new BuildFailedException("OpenSkylines: the game's LICENSE was not found at the repository root.");
            }

            try
            {
                string beside = BesideExecutable(report.summary.outputPath);
                LicenceFiles.CopyTo(files, beside);

                string streaming = PackBasePackages.StreamingAssetsFolder(report);
                if (streaming == null)
                {
                    Debug.LogWarning("OpenSkylines: no StreamingAssets folder for this target; the Credits page will be empty.");
                }
                else
                {
                    LicenceFiles.CopyTo(files, Path.Combine(streaming, LicenceFiles.FolderName));
                }

                Debug.Log($"OpenSkylines: copied {files.Count} licence files to {beside}");
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                throw new BuildFailedException($"OpenSkylines: could not copy the licence files: {e.Message}");
            }
        }
    }
}
