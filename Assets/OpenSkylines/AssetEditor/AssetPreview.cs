using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using GLTFast;
using OpenSkylines.Core.Assets;
using OpenSkylines.Presentation.Rendering;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.AssetEditor
{
    /// <summary>
    /// The 3D view of the asset editor: the model at true size on a metre
    /// grid, a person for scale, the measured box, and the underground
    /// footprint with its basement levels. Orbit with the left or right
    /// mouse button, pan with the middle one, zoom with the wheel.
    ///
    /// glTF is right-handed and glTFast mirrors X into Unity's left-handed
    /// space, so model coordinates (x, z) are shown at (-x, z).
    /// </summary>
    public sealed class AssetPreview : MonoBehaviour
    {
        public static readonly Color GridMinor = new Color(0.22f, 0.31f, 0.38f);
        public static readonly Color GridMajor = new Color(0.36f, 0.48f, 0.57f);
        public static readonly Color BoxColour = new Color(0.95f, 0.71f, 0.27f);
        public static readonly Color UndergroundColour = new Color(0.35f, 0.76f, 0.9f);

        /// <summary>Whether the pointer is over the UI, so the camera leaves it alone.</summary>
        public Func<Vector2, bool> PointerOverUi = _ => false;
        /// <summary>Text fields have the focus: keys belong to them.</summary>
        public Func<bool> TextInputActive = () => false;

        public bool ShowUnderground { get => m_ShowUnderground; set { m_ShowUnderground = value; RefreshOverlays(); Frame(); } }
        public bool ShowPerson { get => m_Person != null && m_Person.activeSelf; set { if (m_Person != null) m_Person.SetActive(value); } }
        public bool ShowGrid { get => m_Grid != null && m_Grid.activeSelf; set { if (m_Grid != null) m_Grid.SetActive(value); } }
        public bool IsLoading { get; private set; }
        public string LoadError { get; private set; }

        /// <summary>Corners of the dimension labels in world space: width, depth, height.</summary>
        public Vector3 WidthLabelAt { get; private set; }
        public Vector3 DepthLabelAt { get; private set; }
        public Vector3 HeightLabelAt { get; private set; }

        Camera m_Camera;
        Transform m_ModelRoot;
        GameObject m_Grid;
        GameObject m_Ground;
        GameObject m_Person;
        GameObject m_Box;
        GameObject m_Underground;
        GltfImport m_Import;
        AssetDefinition m_Asset;
        bool m_ShowUnderground;
        int m_LoadVersion;

        // Orbit camera.
        Vector3 m_Target = new Vector3(0, 8, 0);
        float m_Yaw = 35, m_Pitch = 25, m_Distance = 60;

        void Awake()
        {
            m_Camera = Camera.main;
            if (m_Camera == null)
            {
                m_Camera = new GameObject("Main Camera") { tag = "MainCamera" }.AddComponent<Camera>();
            }

            m_Camera.clearFlags = CameraClearFlags.SolidColor;
            m_Camera.backgroundColor = new Color(0.07f, 0.1f, 0.13f);
            m_Camera.nearClipPlane = 0.1f;
            m_Camera.farClipPlane = 20000f;

            if (FindAnyObjectByType<Light>() == null)
            {
                var sun = new GameObject("Sun").AddComponent<Light>();
                sun.type = LightType.Directional;
                sun.intensity = 1.3f;
                sun.shadows = LightShadows.Soft;
                sun.transform.rotation = Quaternion.Euler(50, -30, 0);
            }

            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.45f, 0.5f, 0.55f);

            m_ModelRoot = new GameObject("Model").transform;
            m_ModelRoot.SetParent(transform, false);

            m_Ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            m_Ground.name = "Ground";
            Destroy(m_Ground.GetComponent<Collider>());
            m_Ground.transform.SetParent(transform, false);
            m_Ground.transform.localScale = new Vector3(200, 1, 200); // 2 km square
            m_Ground.transform.localPosition = new Vector3(0, -0.02f, 0);
            m_Ground.GetComponent<MeshRenderer>().sharedMaterial = CityMaterials.Lit(new Color(0.16f, 0.21f, 0.2f));

            m_Grid = Lines("Grid", BuildGrid(), GridMinor);
            m_Person = BuildPerson();
            ApplyCamera();
        }

        void OnDestroy()
        {
            m_Import?.Dispose();
        }

        /// <summary>Loads a model file and frames it. Replaces the previous model.</summary>
        public async Task<bool> LoadModel(string path, AssetDefinition asset)
        {
            int version = ++m_LoadVersion;
            IsLoading = true;
            LoadError = null;
            ClearModel();
            var import = new GltfImport();
            bool ok;
            try
            {
                ok = await import.Load(new Uri(System.IO.Path.GetFullPath(path)).AbsoluteUri);
                if (ok && version == m_LoadVersion)
                {
                    ok = await import.InstantiateMainSceneAsync(m_ModelRoot);
                }
            }
            catch (Exception e)
            {
                ok = false;
                LoadError = e.Message;
            }

            if (version != m_LoadVersion)
            {
                import.Dispose();
                return false;
            }

            IsLoading = false;
            if (!ok)
            {
                import.Dispose();
                LoadError ??= OpenSkylines.Core.Localization.Translations.T("The model could not be loaded for the preview.");
                return false;
            }

            m_Import = import;
            SetAsset(asset);
            Frame();
            return true;
        }

        public void ClearModel()
        {
            for (int i = m_ModelRoot.childCount - 1; i >= 0; i--)
            {
                Destroy(m_ModelRoot.GetChild(i).gameObject);
            }

            m_Import?.Dispose();
            m_Import = null;
        }

        /// <summary>Updates the units, the box and the underground outline after the metadata changed.</summary>
        public void SetAsset(AssetDefinition asset)
        {
            m_Asset = asset;
            // Unit conversion of a model made in the wrong units, never a gameplay scale.
            float s = asset == null ? 1f : (float)AssetDefinition.UnitsToMetres(asset.Units);
            m_ModelRoot.localScale = new Vector3(s, s, s);
            RefreshOverlays();
        }

        void RefreshOverlays()
        {
            if (m_Box != null) Destroy(m_Box);
            if (m_Underground != null) Destroy(m_Underground);
            m_Ground.SetActive(!m_ShowUnderground);
            if (m_Asset == null)
            {
                return;
            }

            // The measured box (declared size) around the model's footprint.
            float w = (float)m_Asset.WidthMetres, d = (float)m_Asset.DepthMetres, h = (float)m_Asset.HeightMetres;
            Bounds model = ModelBounds();
            Vector3 c = model.size == Vector3.zero ? Vector3.zero : new Vector3(model.center.x, 0, model.center.z);
            float y0 = model.size == Vector3.zero ? 0 : Mathf.Max(0, model.min.y);
            var box = new List<Vector3>();
            Vector3[] corners =
            {
                c + new Vector3(-w / 2, y0, -d / 2), c + new Vector3(w / 2, y0, -d / 2),
                c + new Vector3(w / 2, y0, d / 2), c + new Vector3(-w / 2, y0, d / 2),
            };
            for (int i = 0; i < 4; i++)
            {
                Vector3 a = corners[i], b = corners[(i + 1) % 4];
                box.Add(a); box.Add(b);
                box.Add(a + Vector3.up * h); box.Add(b + Vector3.up * h);
                box.Add(a); box.Add(a + Vector3.up * h);
            }

            m_Box = Lines("Measured box", box, BoxColour);
            WidthLabelAt = (corners[0] + corners[1]) * 0.5f;
            DepthLabelAt = (corners[1] + corners[2]) * 0.5f;
            HeightLabelAt = corners[1] + Vector3.up * (h * 0.5f);

            // Underground: the footprint at ground level, at every basement floor and at the bottom.
            if (m_Asset.UndergroundFootprint.Count >= 3)
            {
                var lines = new List<Vector3>();
                float depth = (float)m_Asset.UndergroundDepthMetres;
                var levels = new List<float> { 0f, -depth };
                for (int l = 1; l <= m_Asset.BasementLevels; l++)
                {
                    float y = -(float)(l * AssetDefinition.LevelDepthMetres);
                    if (y > -depth) levels.Add(y);
                }

                int n = m_Asset.UndergroundFootprint.Count;
                for (int i = 0; i < n; i++)
                {
                    Vector3 a = ToUnity(m_Asset.UndergroundFootprint[i]);
                    Vector3 b = ToUnity(m_Asset.UndergroundFootprint[(i + 1) % n]);
                    foreach (float y in levels)
                    {
                        lines.Add(a + Vector3.up * y); lines.Add(b + Vector3.up * y);
                    }

                    lines.Add(a); lines.Add(a + Vector3.down * depth);
                }

                m_Underground = Lines("Underground", lines, UndergroundColour);
                m_Underground.SetActive(true);
            }
        }

        /// <summary>Model coordinates (glTF, metres) to the preview's.</summary>
        public static Vector3 ToUnity((double X, double Z) p) => new Vector3(-(float)p.X, 0, (float)p.Z);

        /// <summary>Bounds of the loaded model's renderers, in metres; empty when nothing is loaded.</summary>
        public Bounds ModelBounds()
        {
            var renderers = m_ModelRoot.GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0)
            {
                return new Bounds(Vector3.zero, Vector3.zero);
            }

            Bounds b = renderers[0].bounds;
            foreach (Renderer r in renderers)
            {
                b.Encapsulate(r.bounds);
            }

            return b;
        }

        /// <summary>Points the camera at the whole model, the person and the underground.</summary>
        public void Frame()
        {
            Bounds b = ModelBounds();
            if (b.size == Vector3.zero)
            {
                b = new Bounds(new Vector3(0, 5, 0), new Vector3(20, 10, 20));
            }

            if (m_ShowUnderground && m_Asset != null)
            {
                // Take in the basements below the model.
                b.Encapsulate(new Vector3(b.center.x, -(float)m_Asset.UndergroundDepthMetres, b.center.z));
            }

            float size = Mathf.Max(b.size.x, b.size.y, b.size.z, 4f);
            // The panels cover the sides and the bottom of the screen: aim a little low so the model sits in the open middle.
            m_Target = b.center - Vector3.up * (size * 0.12f);
            m_Distance = size * 2.1f + 5f;
            // glTF models face +Z: look at the front, from a corner.
            m_Yaw = 215;
            m_Pitch = m_ShowUnderground ? 12 : 22;
            if (m_Person != null)
            {
                m_Person.transform.localPosition = new Vector3(b.max.x + 1.5f, 0, b.center.z);
            }

            ApplyCamera();
        }

        /// <summary>
        /// Renders the model alone (no grid, person, box or underground
        /// outline) from the front corner into a PNG of the given size, for
        /// the package thumbnail (#404). Null while loading or when no model
        /// is shown. The view the author left is put back afterwards.
        /// </summary>
        public byte[] RenderThumbnail(int width, int height)
        {
            Bounds b = ModelBounds();
            if (IsLoading || b.size == Vector3.zero || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            {
                return null; // nothing to show, or no GPU (-nographics): the listing shows a placeholder
            }

            Vector3 target = m_Target;
            float yaw = m_Yaw, pitch = m_Pitch, distance = m_Distance;
            bool grid = ShowGrid, person = ShowPerson, ground = m_Ground.activeSelf;
            bool box = m_Box != null && m_Box.activeSelf, underground = m_Underground != null && m_Underground.activeSelf;
            RenderTexture previousTarget = m_Camera.targetTexture, previousActive = RenderTexture.active;
            RenderTexture rt = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
            Texture2D texture = null;
            try
            {
                ShowGrid = false;
                ShowPerson = false;
                if (m_Box != null) m_Box.SetActive(false);
                if (m_Underground != null) m_Underground.SetActive(false);
                m_Ground.SetActive(true);

                float size = Mathf.Max(b.size.x, b.size.y, b.size.z, 4f);
                m_Target = b.center;
                m_Distance = size * 1.5f + 3f;
                m_Yaw = 215;
                m_Pitch = 24;
                ApplyCamera();

                m_Camera.targetTexture = rt;
                m_Camera.aspect = width / (float)height;
                m_Camera.Render();
                RenderTexture.active = rt;
                texture = new Texture2D(width, height, TextureFormat.RGB24, false);
                texture.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                texture.Apply();
                return texture.EncodeToPNG();
            }
            finally
            {
                RenderTexture.active = previousActive;
                m_Camera.targetTexture = previousTarget;
                m_Camera.ResetAspect();
                RenderTexture.ReleaseTemporary(rt);
                if (texture != null) Destroy(texture);
                ShowGrid = grid;
                ShowPerson = person;
                if (m_Box != null) m_Box.SetActive(box);
                if (m_Underground != null) m_Underground.SetActive(underground);
                m_Ground.SetActive(ground);
                m_Target = target;
                m_Yaw = yaw;
                m_Pitch = pitch;
                m_Distance = distance;
                ApplyCamera();
            }
        }

        void Update()
        {
            Mouse mouse = Mouse.current;
            if (mouse == null)
            {
                return;
            }

            Vector2 position = mouse.position.ReadValue();
            bool overUi = PointerOverUi(position);
            Vector2 delta = mouse.delta.ReadValue();
            bool changed = false;

            if (!overUi && (mouse.leftButton.isPressed || mouse.rightButton.isPressed) && delta != Vector2.zero)
            {
                m_Yaw += delta.x * 0.25f;
                m_Pitch = Mathf.Clamp(m_Pitch - delta.y * 0.25f, m_ShowUnderground ? -60f : 2f, 89f);
                changed = true;
            }

            if (!overUi && mouse.middleButton.isPressed && delta != Vector2.zero)
            {
                float k = m_Distance * 0.0015f;
                m_Target -= m_Camera.transform.right * delta.x * k + m_Camera.transform.up * delta.y * k;
                changed = true;
            }

            float scroll = mouse.scroll.ReadValue().y;
            if (!overUi && Mathf.Abs(scroll) > 0.01f)
            {
                m_Distance = Mathf.Clamp(m_Distance * Mathf.Pow(0.9f, Mathf.Sign(scroll)), 2f, 5000f);
                changed = true;
            }

            Keyboard keys = Keyboard.current;
            if (keys != null && !TextInputActive() && keys.fKey.wasPressedThisFrame)
            {
                Frame();
            }

            if (changed)
            {
                ApplyCamera();
            }
        }

        void ApplyCamera()
        {
            Quaternion rotation = Quaternion.Euler(m_Pitch, m_Yaw, 0);
            m_Camera.transform.SetPositionAndRotation(m_Target - rotation * Vector3.forward * m_Distance, rotation);
        }

        public Vector3 WorldToScreen(Vector3 world, out bool inFront)
        {
            Vector3 s = m_Camera.WorldToScreenPoint(world);
            inFront = s.z > 0;
            return s;
        }

        GameObject Lines(string name, List<Vector3> points, Color colour)
        {
            var mesh = new Mesh { name = name, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.SetVertices(points);
            var indices = new int[points.Count];
            for (int i = 0; i < indices.Length; i++) indices[i] = i;
            mesh.SetIndices(indices, MeshTopology.Lines, 0);
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = CityMaterials.Unlit(colour);
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return go;
        }

        /// <summary>1 m lines out to 50 m, 10 m lines out to 500 m.</summary>
        static List<Vector3> BuildGrid()
        {
            var points = new List<Vector3>();
            void Square(float step, float extent, float y)
            {
                for (float v = -extent; v <= extent + 0.001f; v += step)
                {
                    points.Add(new Vector3(v, y, -extent)); points.Add(new Vector3(v, y, extent));
                    points.Add(new Vector3(-extent, y, v)); points.Add(new Vector3(extent, y, v));
                }
            }

            Square(1f, 50f, 0.005f);
            Square(10f, 500f, 0.01f);
            return points;
        }

        /// <summary>A 1.75 m person, for scale.</summary>
        GameObject BuildPerson()
        {
            var person = new GameObject("Person (1.75 m)");
            person.transform.SetParent(transform, false);
            Material skin = CityMaterials.Lit(new Color(0.93f, 0.55f, 0.35f));
            Material clothes = CityMaterials.Lit(new Color(0.25f, 0.45f, 0.75f));

            GameObject Part(PrimitiveType type, Vector3 position, Vector3 scale, Material material)
            {
                GameObject p = GameObject.CreatePrimitive(type);
                Destroy(p.GetComponent<Collider>());
                p.transform.SetParent(person.transform, false);
                p.transform.localPosition = position;
                p.transform.localScale = scale;
                p.GetComponent<MeshRenderer>().sharedMaterial = material;
                return p;
            }

            // Body 0 to 1.5 m, head 1.5 to 1.75 m.
            Part(PrimitiveType.Capsule, new Vector3(0, 0.75f, 0), new Vector3(0.45f, 0.75f, 0.3f), clothes);
            Part(PrimitiveType.Sphere, new Vector3(0, 1.625f, 0), new Vector3(0.25f, 0.25f, 0.25f), skin);
            return person;
        }
    }
}
