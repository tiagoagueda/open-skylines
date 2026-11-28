using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Licences;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace OpenSkylines.Editor
{
    /// <summary>
    /// The asset editor's scene and its own player builds for Windows, Linux
    /// and macOS, apart from the game's (see docs/ASSETS.md, "Builds"):
    /// <code>
    /// Unity -batchmode -quit -projectPath . -buildTarget Win64 -executeMethod OpenSkylines.Editor.AssetEditorBuild.BuildWindows64
    /// Unity -batchmode -quit -projectPath . -buildTarget Linux64 -executeMethod OpenSkylines.Editor.AssetEditorBuild.BuildLinux64
    /// Unity -batchmode -quit -projectPath . -buildTarget OSXUniversal -executeMethod OpenSkylines.Editor.AssetEditorBuild.BuildMacOS
    /// </code>
    /// Players go to <see cref="AssetEditorPlatform.BuildOutput"/>
    /// (Build/AssetEditorWindows64, Build/AssetEditorLinux64, Build/AssetEditorOSX).
    /// <see cref="BuildFromCommandLine"/> builds the active target, optionally
    /// to <c>-buildOutput &lt;path&gt;</c>; <c>Tools/ci/unity.sh asset-editor</c>
    /// and unity.ps1 wrap it.
    /// </summary>
    public static class AssetEditorBuild
    {
        public const string ScenePath = "Assets/Scenes/AssetEditor.unity";
        /// <summary>
        /// The build's product name. It also keeps the editor's settings and,
        /// on macOS, its bundle identifier apart from the game's: the project
        /// does not override the identifier, so Unity derives it from company
        /// and product, so the editor's .app is not taken for the game's.
        /// </summary>
        public const string ProductName = "OpenSkylines Asset Editor";

        /// <summary>glTFast's URP materials, found by name at runtime, so they must be in the build.</summary>
        static readonly string[] GltfShaders =
        {
            "Packages/com.unity.cloud.gltfast/Runtime/Shader/glTF-pbrMetallicRoughness.shadergraph",
            "Packages/com.unity.cloud.gltfast/Runtime/Shader/glTF-pbrSpecularGlossiness.shadergraph",
            "Packages/com.unity.cloud.gltfast/Runtime/Shader/glTF-unlit.shadergraph",
        };

        [MenuItem("OpenSkylines/Asset Editor/Open Scene")]
        static void OpenScene()
        {
            EnsureScene();
            if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                EditorSceneManager.OpenScene(ScenePath);
            }
        }

        [MenuItem("OpenSkylines/Asset Editor/Build Windows Player")]
        public static void BuildWindows64() => Build(BuildTarget.StandaloneWindows64, DefaultPath(BuildTarget.StandaloneWindows64));

        [MenuItem("OpenSkylines/Asset Editor/Build Linux Player")]
        public static void BuildLinux64() => Build(BuildTarget.StandaloneLinux64, DefaultPath(BuildTarget.StandaloneLinux64));

        [MenuItem("OpenSkylines/Asset Editor/Build macOS Player")]
        public static void BuildMacOS() => Build(BuildTarget.StandaloneOSX, DefaultPath(BuildTarget.StandaloneOSX));

        /// <summary>
        /// Builds the asset editor for the target the editor was started with
        /// (<c>-buildTarget</c>), to <c>-buildOutput &lt;path&gt;</c> if given,
        /// else to <see cref="DefaultPath"/>.
        /// </summary>
        public static void BuildFromCommandLine()
        {
            BuildTarget target = EditorUserBuildSettings.activeBuildTarget;
            Build(target, PlayerBuild.ArgumentValue("-buildOutput") ?? DefaultPath(target));
        }

        /// <summary>The desktop system of a build target; throws for any other target.</summary>
        public static DesktopPlatform PlatformOf(BuildTarget target)
        {
            switch (target)
            {
                case BuildTarget.StandaloneWindows64: return DesktopPlatform.Windows;
                case BuildTarget.StandaloneLinux64: return DesktopPlatform.Linux;
                case BuildTarget.StandaloneOSX: return DesktopPlatform.MacOS;
                default: throw new System.ArgumentException($"The asset editor builds for Windows, Linux and macOS only, not {target}.");
            }
        }

        /// <summary>Default output of the asset editor's player for a desktop target (the .app on macOS).</summary>
        public static string DefaultPath(BuildTarget target) => AssetEditorPlatform.BuildOutput(PlatformOf(target));

        /// <summary>The game's product name (ProjectSetup sets it), for a project a killed build left with the editor's.</summary>
        const string GameProductName = "OpenSkylines";

        /// <summary>
        /// What a build changed in the project, written before it changes it and
        /// deleted once it is undone. Its presence at the start of a build means
        /// an earlier one was killed before its <c>finally</c> ran. In Library,
        /// which CI keeps and git ignores.
        /// </summary>
        public const string PendingRestorePath = "Library/OpenSkylines/AssetEditorBuildRestore.json";

        [System.Serializable]
        class PendingRestore
        {
            public string productName;
            public string[] shaders;
        }

        static void Build(BuildTarget target, string path)
        {
            PlatformOf(target);
            RestoreProjectSettings();
            EnsureScene();
            string oldProduct = PlayerSettings.productName;
            List<string> toAdd = MissingShaders();
            Directory.CreateDirectory(Path.GetDirectoryName(PendingRestorePath));
            File.WriteAllText(PendingRestorePath, JsonUtility.ToJson(new PendingRestore { productName = oldProduct, shaders = toAdd.ToArray() }));
            List<Shader> added = IncludeShaders(toAdd);

            // Not one left from an earlier build: the check below must see this build's copy.
            string licenceFolder = BuildLicences.BesideExecutable(path);
            if (Directory.Exists(licenceFolder))
            {
                Directory.Delete(licenceFolder, true);
            }

            BuildReport report;
            try
            {
                PlayerSettings.productName = ProductName;
                report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = new[] { ScenePath },
                    locationPathName = path,
                    target = target,
                    options = BuildOptions.None,
                    // A tool, not a city: no ECS world or simulation systems.
                    extraScriptingDefines = new[] { "UNITY_DISABLE_AUTOMATIC_SYSTEM_BOOTSTRAP" },
                });
            }
            finally
            {
                PlayerSettings.productName = oldProduct;
                RemoveShaders(added);
                AssetDatabase.SaveAssets();
                File.Delete(PendingRestorePath);
            }

            Debug.Log($"OpenSkylines: asset editor {target} build {report.summary.result}, {report.summary.totalErrors} errors, {report.summary.totalSize / (1024 * 1024)} MB at {path}");

            // BuildLicences copies the licence notices next to every player; this one must carry them too.
            bool licences = File.Exists(Path.Combine(licenceFolder, LicenceFiles.GameLicence));
            if (report.summary.result == BuildResult.Succeeded && !licences)
            {
                Debug.LogError($"OpenSkylines: the asset editor build has no {LicenceFiles.FolderName} folder next to the executable.");
            }

            if (Application.isBatchMode && (report.summary.result != BuildResult.Succeeded || !licences))
            {
                EditorApplication.Exit(1);
            }
        }

        /// <summary>Makes the scene if it is missing: a camera and a sun. The editor installs itself when it loads.</summary>
        public static void EnsureScene()
        {
            if (File.Exists(ScenePath))
            {
                return;
            }

            Scene previous = SceneManager.GetActiveScene();
            string previousPath = previous.path;
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var camera = new GameObject("Main Camera") { tag = "MainCamera" };
            camera.AddComponent<Camera>();
            camera.AddComponent<AudioListener>();
            camera.transform.position = new Vector3(0, 20, -50);
            var sun = new GameObject("Sun").AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.shadows = LightShadows.Soft;
            sun.intensity = 1.3f;
            sun.transform.rotation = Quaternion.Euler(50, -30, 0);
            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath) ?? "Assets/Scenes");
            EditorSceneManager.SaveScene(scene, ScenePath);
            if (!string.IsNullOrEmpty(previousPath) && !Application.isBatchMode)
            {
                EditorSceneManager.OpenScene(previousPath);
            }
        }

        /// <summary>Batch entry point that only makes the scene.</summary>
        public static void EnsureSceneBatch() => EnsureScene();

        static SerializedProperty AlwaysIncluded(out SerializedObject graphics)
        {
            graphics = new SerializedObject(AssetDatabase.LoadAssetAtPath<GraphicsSettings>("ProjectSettings/GraphicsSettings.asset"));
            return graphics.FindProperty("m_AlwaysIncludedShaders");
        }

        /// <summary>
        /// Undoes what a killed build left in the project: the editor's product
        /// name and the glTF shaders it adds to Always Included Shaders. Every
        /// build calls it first; without a <see cref="PendingRestorePath"/> note
        /// (a build killed before this existed) it still puts the game's name back.
        /// </summary>
        public static void RestoreProjectSettings()
        {
            PendingRestore pending = null;
            if (File.Exists(PendingRestorePath))
            {
                try
                {
                    pending = JsonUtility.FromJson<PendingRestore>(File.ReadAllText(PendingRestorePath));
                }
                catch (System.ArgumentException)
                {
                    // Cut short while writing: fall back to the checks below.
                }
            }

            bool changed = false;
            string product = pending != null && !string.IsNullOrEmpty(pending.productName) && pending.productName != ProductName
                ? pending.productName
                : GameProductName;
            if (PlayerSettings.productName == ProductName)
            {
                Debug.LogWarning($"OpenSkylines: an earlier asset editor build was cut short; the product name goes back from '{PlayerSettings.productName}' to '{product}'.");
                PlayerSettings.productName = product;
                changed = true;
            }

            if (pending?.shaders != null && pending.shaders.Length > 0)
            {
                var shaders = pending.shaders.Select(p => AssetDatabase.LoadAssetAtPath<Shader>(p)).Where(s => s != null).ToList();
                if (shaders.Count > 0)
                {
                    Debug.LogWarning("OpenSkylines: an earlier asset editor build was cut short; its glTF shaders leave Always Included Shaders again.");
                    RemoveShaders(shaders);
                    changed = true;
                }
            }

            if (changed)
            {
                AssetDatabase.SaveAssets();
            }

            if (File.Exists(PendingRestorePath))
            {
                File.Delete(PendingRestorePath);
            }
        }

        /// <summary>The glTF shaders not yet in Always Included Shaders: the ones a build adds.</summary>
        static List<string> MissingShaders()
        {
            SerializedProperty list = AlwaysIncluded(out SerializedObject graphics);
            var present = new HashSet<Object>(Enumerable.Range(0, list.arraySize).Select(i => list.GetArrayElementAtIndex(i).objectReferenceValue));
            var missing = new List<string>();
            foreach (string path in GltfShaders)
            {
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
                if (shader == null)
                {
                    Debug.LogWarning($"OpenSkylines: {path} not found; glTF materials may be missing in the asset editor build");
                }
                else if (!present.Contains(shader))
                {
                    missing.Add(path);
                }
            }

            return missing;
        }

        static List<Shader> IncludeShaders(List<string> paths)
        {
            var added = new List<Shader>();
            SerializedProperty list = AlwaysIncluded(out SerializedObject graphics);
            foreach (string path in paths)
            {
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
                if (shader == null)
                {
                    continue;
                }

                list.InsertArrayElementAtIndex(list.arraySize);
                list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = shader;
                added.Add(shader);
            }

            graphics.ApplyModifiedPropertiesWithoutUndo();
            return added;
        }

        static void RemoveShaders(List<Shader> added)
        {
            if (added.Count == 0)
            {
                return;
            }

            SerializedProperty list = AlwaysIncluded(out SerializedObject graphics);
            for (int i = list.arraySize - 1; i >= 0; i--)
            {
                if (added.Contains(list.GetArrayElementAtIndex(i).objectReferenceValue as Shader))
                {
                    list.DeleteArrayElementAtIndex(i);
                }
            }

            graphics.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
