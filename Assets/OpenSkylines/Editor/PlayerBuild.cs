using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace OpenSkylines.Editor
{
    /// <summary>
    /// Command-line player builds, for local checks without the Build Profiles window:
    /// Unity.exe -batchmode -quit -projectPath . -executeMethod OpenSkylines.Editor.PlayerBuild.BuildWindows64
    /// The player goes to Build/StandaloneWindows64/OpenSkylines.exe (ignored by git).
    /// </summary>
    public static class PlayerBuild
    {
        public static void BuildWindows64() =>
            Build(BuildTarget.StandaloneWindows64, "Build/StandaloneWindows64/OpenSkylines.exe");

        static void Build(BuildTarget target, string path)
        {
            var options = new BuildPlayerOptions
            {
                scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray(),
                locationPathName = path,
                target = target,
                options = BuildOptions.None,
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            Debug.Log($"OpenSkylines: build {report.summary.result}, {report.summary.totalErrors} errors, {report.summary.totalSize / (1024 * 1024)} MB at {path}");
            if (Application.isBatchMode && report.summary.result != BuildResult.Succeeded)
            {
                EditorApplication.Exit(1);
            }
        }
    }
}
