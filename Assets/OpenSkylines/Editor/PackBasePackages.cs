using System.IO;
using OpenSkylines.Core.Modding;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace OpenSkylines.Editor
{
    /// <summary>
    /// The game's own packages live as folders in StreamingAssets/Packages so
    /// they are easy to edit. After every player build, each folder is packed
    /// into a single .osmod file, the same format as a community mod, and the
    /// folder is removed from the build.
    /// </summary>
    public sealed class PackBasePackages : IPostprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPostprocessBuild(BuildReport report)
        {
            string streaming = StreamingAssetsFolder(report);
            string packages = streaming == null ? null : Path.Combine(streaming, "Packages");
            if (packages == null || !Directory.Exists(packages))
            {
                Debug.LogWarning("OpenSkylines: no StreamingAssets/Packages in the build; base packages not packed.");
                return;
            }

            foreach (string folder in Directory.GetDirectories(packages))
            {
                if (!File.Exists(Path.Combine(folder, ModManifest.FileName)))
                {
                    continue;
                }

                ModManifest manifest = ModManifest.Parse(File.ReadAllText(Path.Combine(folder, ModManifest.FileName)));
                string file = Path.Combine(packages, $"{manifest.Id}-{manifest.Version}{ModPaths.Extension}");
                ModPackage.Pack(folder, file);
                Directory.Delete(folder, true);
                Debug.Log($"OpenSkylines: packed {manifest} into {Path.GetFileName(file)}");
            }
        }

        /// <summary>The built player's StreamingAssets folder; null for a target that is not a desktop player.</summary>
        internal static string StreamingAssetsFolder(BuildReport report)
        {
            string output = report.summary.outputPath;
            switch (report.summary.platform)
            {
                case BuildTarget.StandaloneWindows:
                case BuildTarget.StandaloneWindows64:
                case BuildTarget.StandaloneLinux64:
                    return Path.Combine(Path.GetDirectoryName(output), Path.GetFileNameWithoutExtension(output) + "_Data", "StreamingAssets");
                case BuildTarget.StandaloneOSX:
                    return Path.Combine(output, "Contents", "Resources", "Data", "StreamingAssets");
                default:
                    return null;
            }
        }
    }
}
