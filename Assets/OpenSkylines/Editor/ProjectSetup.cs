using System.IO;
using OpenSkylines.Core;
using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Presentation.Debugging;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace OpenSkylines.Editor
{
    /// <summary>
    /// One-time project setup that is easier to do from code than to hand-write as
    /// Unity YAML: the URP pipeline asset, player settings and the sandbox scene.
    ///
    /// Runs automatically the first time the project opens (when the URP asset is
    /// missing) and can be re-run from OpenSkylines > Set Up Project. Every step is
    /// idempotent: existing assets and scenes are left alone.
    /// </summary>
    [InitializeOnLoad]
    public static class ProjectSetup
    {
        const string SettingsFolder = "Assets/Settings";
        const string PipelineAssetPath = SettingsFolder + "/OpenSkylines_URP.asset";
        const string RendererAssetPath = SettingsFolder + "/OpenSkylines_URP_Renderer.asset";
        const string GroundMaterialPath = SettingsFolder + "/Ground.mat";
        const string ScenesFolder = "Assets/Scenes";
        const string SandboxScenePath = ScenesFolder + "/Sandbox.unity";

        static ProjectSetup()
        {
            if (Application.isBatchMode)
            {
                return;
            }

            if (!File.Exists(PipelineAssetPath) || !File.Exists(SandboxScenePath))
            {
                // Wait until the editor has finished loading before touching assets.
                EditorApplication.delayCall += () => RunAll(openScene: true);
            }
        }

        /// <summary>
        /// Entry point for batch mode, where the automatic run above is skipped:
        /// Unity.exe -batchmode -quit -projectPath . -executeMethod OpenSkylines.Editor.ProjectSetup.RunBatch
        /// </summary>
        public static void RunBatch() => RunAll(openScene: false);

        [MenuItem("OpenSkylines/Set Up Project")]
        static void RunFromMenu() => RunAll(openScene: true);

        static void RunAll(bool openScene)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                EditorApplication.delayCall += () => RunAll(openScene);
                return;
            }

            ConfigurePlayerSettings();
            ConfigureRenderPipeline();
            CreateSandboxScene(openScene);
            AssetDatabase.SaveAssets();
            Debug.Log("OpenSkylines: project setup done. Commit Assets/Settings, Assets/Scenes, ProjectSettings and all new .meta files.");
        }

        static void ConfigurePlayerSettings()
        {
            PlayerSettings.companyName = "OpenSkylines";
            PlayerSettings.productName = "OpenSkylines";
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.runInBackground = true;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.fullScreenMode = FullScreenMode.FullScreenWindow;

            // "Active Input Handling" has no public API. 1 = Input System only.
            // Unity asks for a restart after this changes.
            var playerSettings = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset");
            if (playerSettings != null && playerSettings.Length > 0)
            {
                var serialized = new SerializedObject(playerSettings[0]);
                SerializedProperty inputHandler = serialized.FindProperty("activeInputHandler");
                if (inputHandler != null && inputHandler.intValue != 1)
                {
                    inputHandler.intValue = 1;
                    serialized.ApplyModifiedProperties();
                    Debug.Log("OpenSkylines: Active Input Handling set to Input System. Restart the editor when Unity asks.");
                }
            }
        }

        static void ConfigureRenderPipeline()
        {
            EnsureFolder(SettingsFolder);

            var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(PipelineAssetPath);
            if (pipeline == null)
            {
                var renderer = ScriptableObject.CreateInstance<UniversalRendererData>();
                // The default post-processing data ships with URP; without it post-processing is off.
                renderer.postProcessData = AssetDatabase.LoadAssetAtPath<PostProcessData>(
                    "Packages/com.unity.render-pipelines.universal/Runtime/Data/PostProcessData.asset");
                AssetDatabase.CreateAsset(renderer, RendererAssetPath);

                pipeline = UniversalRenderPipelineAsset.Create(renderer);
                // A city seen from 4 km away needs a long shadow distance.
                pipeline.shadowDistance = 1500f;
                pipeline.shadowCascadeCount = 4;
                AssetDatabase.CreateAsset(pipeline, PipelineAssetPath);
            }

            GraphicsSettings.defaultRenderPipeline = pipeline;

            int current = QualitySettings.GetQualityLevel();
            for (int level = 0; level < QualitySettings.names.Length; level++)
            {
                QualitySettings.SetQualityLevel(level, applyExpensiveChanges: false);
                QualitySettings.renderPipeline = pipeline;
            }
            QualitySettings.SetQualityLevel(current, applyExpensiveChanges: false);
        }

        static void CreateSandboxScene(bool openScene)
        {
            if (File.Exists(SandboxScenePath))
            {
                if (openScene && EditorSceneManager.GetActiveScene().path != SandboxScenePath)
                {
                    EditorSceneManager.OpenScene(SandboxScenePath);
                }
                return;
            }

            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                return;
            }

            EnsureFolder(ScenesFolder);
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Sun.
            var sun = new GameObject("Sun");
            var light = sun.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.2f;
            light.shadows = LightShadows.Soft;
            sun.transform.rotation = Quaternion.Euler(50f, -30f, 0f);

            // Ground: Unity's plane is 10 m wide, so scale it to the map size.
            var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.name = "Ground";
            float scale = SimConstants.MapSizeMetres / 10f;
            ground.transform.localScale = new Vector3(scale, 1f, scale);
            ground.GetComponent<Renderer>().sharedMaterial = GetOrCreateGroundMaterial();

            // Camera rig.
            var cameraObject = new GameObject("Main Camera");
            cameraObject.tag = "MainCamera";
            var camera = cameraObject.AddComponent<Camera>();
            camera.nearClipPlane = 1f;
            camera.farClipPlane = 12000f;
            camera.fieldOfView = 45f;
            cameraObject.AddComponent<UniversalAdditionalCameraData>();
            cameraObject.AddComponent<AudioListener>();
            cameraObject.AddComponent<RtsCameraController>();

            new GameObject("Debug Overlay").AddComponent<SimDebugOverlay>();

            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.62f, 0.72f, 0.86f);
            RenderSettings.ambientEquatorColor = new Color(0.52f, 0.55f, 0.55f);
            RenderSettings.ambientGroundColor = new Color(0.30f, 0.30f, 0.27f);
            RenderSettings.sun = light;

            EditorSceneManager.SaveScene(scene, SandboxScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(SandboxScenePath, true) };
        }

        static Material GetOrCreateGroundMaterial()
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(GroundMaterialPath);
            if (material != null)
            {
                return material;
            }

            Shader lit = Shader.Find("Universal Render Pipeline/Lit");
            material = new Material(lit != null ? lit : Shader.Find("Standard"));
            material.SetColor("_BaseColor", new Color(0.36f, 0.45f, 0.30f));
            material.SetFloat("_Smoothness", 0.1f);
            AssetDatabase.CreateAsset(material, GroundMaterialPath);
            return material;
        }

        static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path))
            {
                return;
            }

            string parent = Path.GetDirectoryName(path)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(parent))
            {
                EnsureFolder(parent);
            }
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }
    }
}
