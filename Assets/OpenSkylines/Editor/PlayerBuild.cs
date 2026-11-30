using System;
using System.IO;
using System.Linq;
using OpenSkylines.Core.Licences;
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
    /// Tools/ci/unity.sh and unity.ps1 wrap it (and <see cref="AssetEditorBuild"/>'s). Every build gets a Licences
    /// folder next to the executable (<see cref="BuildLicences"/>); a batch
    /// build without it exits with an error.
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

        /// <summary>The value after <paramref name="name"/> on Unity's command line, or null.</summary>
        internal static string ArgumentValue(string name)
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

        /// <summary>The game's icon (Branding/Icon/png/icon-1024.png), embedded in every build's executable.</summary>
        public const string AppIconPath = "Assets/OpenSkylines/Branding/AppIcon.png";

        /// <summary>
        /// Makes the app icon the player's default icon, so the executable, the
        /// window and the taskbar show it on every platform. Also in the
        /// project settings; set here as well so a build from the command line
        /// or CI never goes out with Unity's icon.
        /// </summary>
        public static void ApplyAppIcon()
        {
            if (AssetImporter.GetAtPath(AppIconPath) is TextureImporter importer &&
                (importer.textureType != TextureImporterType.Default || !importer.alphaIsTransparency ||
                 importer.textureCompression != TextureImporterCompression.Uncompressed || importer.mipmapEnabled))
            {
                importer.textureType = TextureImporterType.Default;
                importer.alphaIsTransparency = true;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.mipmapEnabled = false;
                importer.maxTextureSize = 1024;
                importer.SaveAndReimport();
            }

            var icon = AssetDatabase.LoadAssetAtPath<Texture2D>(AppIconPath);
            if (icon == null)
            {
                Debug.LogError($"OpenSkylines: no app icon at {AppIconPath}");
                return;
            }

            PlayerSettings.SetIcons(UnityEditor.Build.NamedBuildTarget.Unknown, new[] { icon }, UnityEditor.IconKind.Any);
        }

        /// <summary>
        /// Unity's "Made with Unity" screen off: the game shows its own
        /// (<c>UI/Menu/SplashScreen.cs</c>, issue #830). Also in the project
        /// settings; set here as well, as with the icon.
        /// </summary>
        public static void ApplySplash()
        {
            PlayerSettings.SplashScreen.show = false;
            PlayerSettings.SplashScreen.showUnityLogo = false;
        }

        static void Build(BuildTarget target, string path)
        {
            ApplyAppIcon();
            ApplySplash();
            var options = new BuildPlayerOptions
            {
                scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray(),
                locationPathName = path,
                target = target,
                options = BuildOptions.None,
            };

            // Not one left from an earlier build: the check below must see this build's copy.
            string licenceFolder = BuildLicences.BesideExecutable(path);
            if (Directory.Exists(licenceFolder))
            {
                Directory.Delete(licenceFolder, true);
            }

            BuildReport report = BuildPipeline.BuildPlayer(options);
            Debug.Log($"OpenSkylines: {target} build {report.summary.result}, {report.summary.totalErrors} errors, {report.summary.totalSize / (1024 * 1024)} MB at {path}");

            // BuildLicences copies LICENSE, CREDITS.md and the third-party
            // notices next to the executable; a build without them must not ship.
            bool licences = File.Exists(Path.Combine(licenceFolder, LicenceFiles.GameLicence));
            if (report.summary.result == BuildResult.Succeeded && !licences)
            {
                Debug.LogError($"OpenSkylines: the build has no {LicenceFiles.FolderName} folder next to the executable.");
            }

            if (Application.isBatchMode && (report.summary.result != BuildResult.Succeeded || !licences))
            {
                EditorApplication.Exit(1);
            }
        }
    }
}
