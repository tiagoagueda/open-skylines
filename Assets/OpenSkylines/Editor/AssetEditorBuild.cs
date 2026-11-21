using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace OpenSkylines.Editor
{
    /// <summary>
    /// The asset editor's scene and its own player build, apart from the
    /// game's (see docs/ASSETS.md):
    /// Unity.exe -batchmode -quit -projectPath . -buildTarget Win64 -executeMethod OpenSkylines.Editor.AssetEditorBuild.BuildWindows64
    /// The player goes to Build/AssetEditorWindows64/OpenSkylinesAssetEditor.exe.
    /// </summary>
    public static class AssetEditorBuild
    {
        public const string ScenePath = "Assets/Scenes/AssetEditor.unity";
        const string OutputPath = "Build/AssetEditorWindows64/OpenSkylinesAssetEditor.exe";
        const string ProductName = "OpenSkylines Asset Editor";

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
        public static void BuildWindows64()
        {
            EnsureScene();
            string oldProduct = PlayerSettings.productName;
            List<Shader> added = IncludeShaders();
            BuildReport report;
            try
            {
                PlayerSettings.productName = ProductName;
                report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = new[] { ScenePath },
                    locationPathName = OutputPath,
                    target = BuildTarget.StandaloneWindows64,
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
            }

            Debug.Log($"OpenSkylines: asset editor build {report.summary.result}, {report.summary.totalErrors} errors, {report.summary.totalSize / (1024 * 1024)} MB at {OutputPath}");
            if (Application.isBatchMode && report.summary.result != BuildResult.Succeeded)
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

        static List<Shader> IncludeShaders()
        {
            var added = new List<Shader>();
            SerializedProperty list = AlwaysIncluded(out SerializedObject graphics);
            var present = new HashSet<Object>(Enumerable.Range(0, list.arraySize).Select(i => list.GetArrayElementAtIndex(i).objectReferenceValue));
            foreach (string path in GltfShaders)
            {
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
                if (shader == null)
                {
                    Debug.LogWarning($"OpenSkylines: {path} not found; glTF materials may be missing in the asset editor build");
                    continue;
                }

                if (present.Contains(shader))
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
