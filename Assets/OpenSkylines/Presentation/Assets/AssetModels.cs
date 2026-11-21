using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using GLTFast;
using GLTFast.Logging;
using GLTFast.Materials;
using GLTFast.Schema;
using OpenSkylines.Core.Assets;
using Unity.Mathematics;
using UnityEngine;
using Material = UnityEngine.Material;
using Mesh = UnityEngine.Mesh;

namespace OpenSkylines.Presentation.Assets
{
    /// <summary>A package model ready to draw: its meshes with their materials and placement inside the model, in metres.</summary>
    public sealed class AssetModel
    {
        public readonly struct Part
        {
            public readonly Mesh Mesh;
            public readonly int SubMesh;
            public readonly Material Material;

            /// <summary>Model space to the part, units already converted to metres.</summary>
            public readonly Matrix4x4 Local;

            public Part(Mesh mesh, int subMesh, Material material, Matrix4x4 local)
            {
                Mesh = mesh;
                SubMesh = subMesh;
                Material = material;
                Local = local;
            }
        }

        public CatalogAsset Asset { get; }
        public IReadOnlyList<Part> Parts => m_Parts;
        internal readonly List<Part> m_Parts = new List<Part>();
        internal GltfImport Import;

        public AssetModel(CatalogAsset asset) => Asset = asset;
    }

    /// <summary>
    /// Draws package models (<see cref="AssetCatalog"/>) at true scale, for
    /// anything that shows an asset: grown buildings, placed props and trees,
    /// vehicles, car parks and depots. Ask for a model by its full id
    /// (<c>core.europe-starter/tree-plane</c>) or its key; the first request
    /// loads it from its package in the background (glTFast), and until then
    /// <see cref="Draw(string, Vector3, float)"/> returns false so the caller
    /// can draw a stand-in. Instances queued during a frame are drawn
    /// together, GPU-instanced, by <see cref="AssetModelRenderer"/>.
    /// Presentation only: nothing here touches the simulation.
    /// </summary>
    public static class AssetModels
    {
        enum State
        {
            Loading,
            Ready,
            Failed,
        }

        sealed class Slot
        {
            public State State;
            public AssetModel Model;
            public string Error;
        }

        const int Batch = 1023;

        static readonly Dictionary<uint, Slot> s_Slots = new Dictionary<uint, Slot>();
        static readonly Dictionary<(Mesh, int, Material), List<Matrix4x4>> s_Queue = new Dictionary<(Mesh, int, Material), List<Matrix4x4>>();
        static readonly Matrix4x4[] s_Buffer = new Matrix4x4[Batch];
        static int s_Generation = -1;
        static Transform s_Root;

        /// <summary>Changes whenever a model finishes loading (or fails), so views can rebuild what they drew as stand-ins.</summary>
        public static int Version { get; private set; }

        public static int LoadedCount { get; private set; }
        public static int LoadingCount { get; private set; }

        /// <summary>Models that could not be loaded, with the reason.</summary>
        public static IEnumerable<(string fullId, string error)> Failures()
        {
            foreach (Slot s in s_Slots.Values)
            {
                if (s.State == State.Failed) yield return (s.Model.Asset.FullId, s.Error);
            }
        }

        /// <summary>The model of an asset when it is loaded; starts loading it otherwise.</summary>
        public static bool TryGet(uint key, out AssetModel model)
        {
            model = null;
            CheckGeneration();
            if (!s_Slots.TryGetValue(key, out Slot slot))
            {
                CatalogAsset asset = AssetCatalog.Current.Find(key);
                if (asset == null) return false;
                slot = new Slot { State = State.Loading, Model = new AssetModel(asset) };
                s_Slots[key] = slot;
                LoadingCount++;
                _ = Load(slot, s_Generation);
            }

            if (slot.State != State.Ready) return false;
            model = slot.Model;
            return true;
        }

        public static bool TryGet(string fullId, out AssetModel model)
        {
            model = null;
            CatalogAsset asset = AssetCatalog.Current.Find(fullId);
            return asset != null && TryGet(asset.Key, out model);
        }

        /// <summary>Starts loading a model now, so it is ready when first drawn.</summary>
        public static void Preload(uint key) => TryGet(key, out _);

        /// <summary>
        /// Queues one instance for this frame: the model's origin (the middle of
        /// its footprint, on the ground) at <paramref name="world"/>. False when
        /// the model is unknown or not loaded yet.
        /// </summary>
        public static bool Draw(uint key, in Matrix4x4 world)
        {
            if (!TryGet(key, out AssetModel model)) return false;
            foreach (AssetModel.Part part in model.Parts)
            {
                var k = (part.Mesh, part.SubMesh, part.Material);
                if (!s_Queue.TryGetValue(k, out List<Matrix4x4> list)) s_Queue[k] = list = new List<Matrix4x4>();
                list.Add(world * part.Local);
            }

            AssetModelRenderer.EnsureExists();
            return true;
        }

        /// <summary>Queues an instance standing at <paramref name="position"/>, its front (+Z) turned <paramref name="yawDegrees"/> clockwise from north (+Z).</summary>
        public static bool Draw(uint key, Vector3 position, float yawDegrees) =>
            Draw(key, Matrix4x4.TRS(position, Quaternion.Euler(0f, yawDegrees, 0f), Vector3.one));

        public static bool Draw(string fullId, Vector3 position, float yawDegrees)
        {
            CatalogAsset asset = AssetCatalog.Current.Find(fullId);
            return asset != null && Draw(asset.Key, position, yawDegrees);
        }

        /// <summary>The yaw, in degrees, that turns a model's front (+Z) to face <paramref name="forward"/> on the ground (x, z).</summary>
        public static float YawOf(float2 forward) => math.degrees(math.atan2(forward.x, forward.y));

        /// <summary>Draws everything queued this frame. Called once a frame by <see cref="AssetModelRenderer"/>.</summary>
        internal static void Flush()
        {
            foreach (var pair in s_Queue)
            {
                List<Matrix4x4> matrices = pair.Value;
                if (matrices.Count == 0) continue;
                (Mesh mesh, int subMesh, Material material) = pair.Key;
                if (mesh == null || material == null)
                {
                    matrices.Clear();
                    continue;
                }

                var parameters = new RenderParams(material) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On, receiveShadows = true };
                for (int start = 0; start < matrices.Count; start += Batch)
                {
                    int count = Mathf.Min(Batch, matrices.Count - start);
                    matrices.CopyTo(start, s_Buffer, 0, count);
                    Graphics.RenderMeshInstanced(parameters, mesh, subMesh, s_Buffer, count);
                }

                matrices.Clear();
            }
        }

        /// <summary>A new game brings a new catalog: forget the old models.</summary>
        static void CheckGeneration()
        {
            if (s_Generation == AssetCatalog.Generation) return;
            Clear();
            s_Generation = AssetCatalog.Generation;
        }

        static void Clear()
        {
            foreach (Slot s in s_Slots.Values)
            {
                s.Model.Import?.Dispose();
            }

            s_Slots.Clear();
            s_Queue.Clear();
            LoadedCount = 0;
            LoadingCount = 0;
            Version++;
        }

        static async Task Load(Slot slot, int generation)
        {
            CatalogAsset asset = slot.Model.Asset;
            GltfImport import = null;
            try
            {
                byte[] bytes = asset.Package.ReadBytes(asset.ModelPath);
                import = new GltfImport(materialGenerator: new CityMaterialGenerator(), logger: new ConsoleLogger());
                bool ok = await import.Load(bytes, new Uri("osmod://" + asset.FullId + "/" + asset.Definition.Model));
                if (!ok) throw new Exception("glTF could not be read");
                if (generation != s_Generation) { import.Dispose(); return; }

                var holder = new GameObject("Loading " + asset.FullId);
                holder.transform.SetParent(Root(), false);
                ok = await import.InstantiateMainSceneAsync(holder.transform);
                if (!ok) throw new Exception("glTF has no scene to show");
                if (generation != s_Generation) { UnityEngine.Object.Destroy(holder); import.Dispose(); return; }

                float scale = (float)asset.Scale;
                Matrix4x4 units = Matrix4x4.Scale(new Vector3(scale, scale, scale));
                Matrix4x4 toModel = holder.transform.worldToLocalMatrix;
                foreach (MeshFilter filter in holder.GetComponentsInChildren<MeshFilter>(true))
                {
                    var renderer = filter.GetComponent<MeshRenderer>();
                    Mesh mesh = filter.sharedMesh;
                    if (mesh == null || renderer == null) continue;
                    Material[] materials = renderer.sharedMaterials;
                    Matrix4x4 local = units * toModel * filter.transform.localToWorldMatrix;
                    for (int s = 0; s < mesh.subMeshCount; s++)
                    {
                        Material m = materials.Length == 0 ? null : materials[Mathf.Min(s, materials.Length - 1)];
                        if (m == null) continue;
                        m.enableInstancing = true;
                        slot.Model.m_Parts.Add(new AssetModel.Part(mesh, s, m, local));
                    }
                }

                UnityEngine.Object.Destroy(holder);
                slot.Model.Import = import;
                slot.State = slot.Model.m_Parts.Count > 0 ? State.Ready : State.Failed;
                if (slot.State == State.Failed) slot.Error = "the model has no meshes";
                else LoadedCount++;
            }
            catch (Exception e)
            {
                import?.Dispose();
                slot.State = State.Failed;
                slot.Error = e.Message;
                Debug.LogWarning($"OpenSkylines: model of {asset.FullId} could not be loaded: {e.Message}");
            }
            finally
            {
                if (generation == s_Generation)
                {
                    LoadingCount--;
                    Version++;
                }
            }
        }

        static Transform Root()
        {
            if (s_Root == null)
            {
                var go = new GameObject("Asset models (loading)") { hideFlags = HideFlags.HideAndDontSave };
                go.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(go);
                s_Root = go.transform;
            }

            return s_Root;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Slots.Clear();
            s_Queue.Clear();
            s_Generation = -1;
            s_Root = null;
            LoadedCount = 0;
            LoadingCount = 0;
        }

        /// <summary>
        /// Makes the game's own URP/Lit materials from a model's glTF materials
        /// (base colour, its texture, alpha cut-out), so the game needs none of
        /// glTFast's shader graphs in its build.
        /// </summary>
        sealed class CityMaterialGenerator : IMaterialGenerator
        {
            static Shader s_Lit;

            public Material GetDefaultMaterial(bool pointsSupport = false) => Make(Color.white, null, false, 0.5f, 0f, "Default");

            public Material GenerateMaterial(MaterialBase gltfMaterial, IGltfReadable gltf, bool pointsSupport = false)
            {
                PbrMetallicRoughnessBase pbr = gltfMaterial.PbrMetallicRoughness;
                Color colour = pbr != null ? pbr.BaseColor.gamma : Color.white;
                Texture2D texture = null;
                int index = pbr?.BaseColorTexture?.index ?? -1;
                if (index >= 0)
                {
                    TextureBase t = gltf.GetSourceTexture(index);
                    int image = t != null ? t.GetImageIndex() : -1;
                    if (image >= 0) texture = gltf.GetTexture(image);
                }

                bool cutout = gltfMaterial.GetAlphaMode() == MaterialBase.AlphaMode.Mask;
                float smoothness = pbr != null ? 1f - Mathf.Clamp01(pbr.roughnessFactor) : 0.2f;
                float metallic = pbr != null ? Mathf.Clamp01(pbr.metallicFactor) : 0f;
                return Make(colour, texture, cutout, smoothness, metallic, gltfMaterial.name);
            }

            public void SetLogger(ICodeLogger logger) { }

            static Material Make(Color colour, Texture2D texture, bool cutout, float smoothness, float metallic, string name)
            {
                if (s_Lit == null) s_Lit = Shader.Find("Universal Render Pipeline/Lit");
                var m = new Material(s_Lit) { name = name ?? "Asset", enableInstancing = true };
                m.SetColor("_BaseColor", colour);
                if (texture != null) m.SetTexture("_BaseMap", texture);
                m.SetFloat("_Smoothness", smoothness * 0.6f);
                m.SetFloat("_Metallic", metallic);
                if (cutout)
                {
                    m.SetFloat("_AlphaClip", 1f);
                    m.EnableKeyword("_ALPHATEST_ON");
                }

                return m;
            }
        }
    }

    /// <summary>Draws the model instances queued during the frame, after every view has queued its own.</summary>
    [DefaultExecutionOrder(10000)]
    public sealed class AssetModelRenderer : MonoBehaviour
    {
        static AssetModelRenderer s_Instance;

        internal static void EnsureExists()
        {
            if (s_Instance != null) return;
            var go = new GameObject("Asset model renderer");
            DontDestroyOnLoad(go);
            s_Instance = go.AddComponent<AssetModelRenderer>();
        }

        void LateUpdate() => AssetModels.Flush();

        void OnDestroy()
        {
            if (s_Instance == this) s_Instance = null;
        }
    }
}
