using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace OpenSkylines.Editor
{
    /// <summary>
    /// Command-line player builds, for local checks and CI without the Build Profiles window:
    /// <code>
    /// Unity -batchmode -quit -projectPath . -buildTarget Win64 -executeMethod OpenSkylines.Editor.PlayerBuild.BuildWindows64
    /// Unity -batchmode -quit -projectPath . -buildTarget Linux64 -executeMethod OpenSkylines.Editor.PlayerBuild.BuildLinux64
    /// Unity -batchmode -quit -projectPath . -buildTarget OSXUniversal -executeMethod OpenSkylines.Editor.PlayerBuild.BuildMacOS
    /// </code>
    /// Players go to Build/&lt;target&gt;/ (ignored by git). <see cref="BuildFromCommandLine"/>
    /// builds the active target, optionally to <c>-buildOutput &lt;path&gt;</c>;
    /// Tools/ci/build.sh and build.ps1 wrap it.
    /// </summary>
    public static class PlayerBuild
    {
        public const string ProductFileName = "OpenSkylines";

        public static void BuildWindows64() => Build(BuildTarget.StandaloneWindows64, DefaultPath(BuildTarget.StandaloneWindows64));

        public static void BuildLinux64() => Build(BuildTarget.StandaloneLinux64, DefaultPath(BuildTarget.StandaloneLinux64));

        public static void BuildMacOS() => Build(BuildTarget.StandaloneOSX, DefaultPath(BuildTarget.StandaloneOSX));

        /// <summary>
        /// Builds whatever target the editor was started with (<c>-buildTarget</c>),
        /// to <c>-buildOutput &lt;path&gt;</c> if given, else to Build/&lt;target&gt;/.
        /// </summary>
        public static void BuildFromCommandLine()
        {
            BuildTarget target = EditorUserBuildSettings.activeBuildTarget;
            string path = ArgumentValue("-buildOutput") ?? DefaultPath(target);
            Build(target, path);
        }

        /// <summary>Default output path of the player executable for a desktop target.</summary>
        public static string DefaultPath(BuildTarget target)
        {
            switch (target)
            {
                case BuildTarget.StandaloneWindows64: return $"Build/StandaloneWindows64/{ProductFileName}.exe";
                case BuildTarget.StandaloneLinux64: return $"Build/StandaloneLinux64/{ProductFileName}.x86_64";
                case BuildTarget.StandaloneOSX: return $"Build/StandaloneOSX/{ProductFileName}.app";
                default: throw new ArgumentException($"OpenSkylines builds desktop players only, not {target}.");
            }
        }

        static string ArgumentValue(string name)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == name)
                {
                    return args[i + 1];
                }
            }
            return null;
        }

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
            Debug.Log($"OpenSkylines: {target} build {report.summary.result}, {report.summary.totalErrors} errors, {report.summary.totalSize / (1024 * 1024)} MB at {path}");
            if (Application.isBatchMode && report.summary.result != BuildResult.Succeeded)
            {
                EditorApplication.Exit(1);
            }
        }
    }
}
