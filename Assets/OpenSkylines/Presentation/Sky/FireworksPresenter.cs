using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Cameras;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace OpenSkylines.Presentation.Sky
{
    /// <summary>
    /// Fireworks over the city after dark (issue #782, docs/SKY.md
    /// "Fireworks"): for a landmark the player opens, and for whatever else asks
    /// with <see cref="Celebrate"/> (the achievements' celebration). A show asked
    /// for by day waits for the next night. With reduced motion it is a ring of
    /// still lights. The rules are <see cref="FireworkNights"/> and
    /// <see cref="FireworkShow"/>. Presentation only: never saved, and nothing
    /// in the simulation listens.
    /// </summary>
    public sealed class FireworksPresenter : MonoBehaviour
    {
        static readonly Color[] s_Colours =
        {
            new Color(1f, 0.85f, 0.55f), new Color(1f, 0.3f, 0.22f), new Color(0.35f, 1f, 0.45f),
            new Color(0.35f, 0.6f, 1f), new Color(0.9f, 0.4f, 1f),
        };

        static FireworksPresenter s_Instance;

        readonly FireworkNights m_Nights = new FireworkNights();
        readonly List<FireworkGlow> m_Glows = new List<FireworkGlow>();
        readonly List<Matrix4x4>[] m_Matrices = new List<Matrix4x4>[FireworkShow.Colours];
        readonly Material[] m_Materials = new Material[FireworkShow.Colours];
        Mesh m_Quad;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            InstallInActiveScene();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => InstallInActiveScene();

        static void InstallInActiveScene()
        {
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<FireworksPresenter>() != null)
            {
                return;
            }

            new GameObject("Fireworks").AddComponent<FireworksPresenter>();
        }

        /// <summary>
        /// Celebrates with fireworks at a place in the city, or, with none,
        /// where the player is looking when the show begins. Does nothing
        /// outside a game's scene.
        /// </summary>
        public static void Celebrate(float3? place)
        {
            if (s_Instance == null) return;
            if (place.HasValue) s_Instance.m_Nights.AddAt(place.Value.x, place.Value.y, place.Value.z);
            else s_Instance.m_Nights.AddAnywhere();
        }

        void Awake()
        {
            s_Instance = this;
            m_Quad = new Mesh { name = "Firework glow" };
            m_Quad.SetVertices(new List<Vector3> { new Vector3(-1, -1, 0), new Vector3(1, -1, 0), new Vector3(1, 1, 0), new Vector3(-1, 1, 0) });
            m_Quad.SetUVs(0, new List<Vector2> { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) });
            m_Quad.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
            m_Quad.bounds = new Bounds(Vector3.zero, Vector3.one * 4f);
            Shader glow = Resources.Load<Shader>("Shaders/LampGlow");
            for (int i = 0; i < FireworkShow.Colours; i++)
            {
                m_Matrices[i] = new List<Matrix4x4>();
                m_Materials[i] = new Material(glow) { name = "Firework " + i, enableInstancing = true };
                m_Materials[i].SetColor("_Color", s_Colours[i]);
                m_Materials[i].SetFloat("_Intensity", 3f);
                m_Materials[i].SetFloat("_Billboard", 1f);
                m_Materials[i].SetFloat("_Falloff", 1.5f);
            }
        }

        void OnEnable() => ApplyCommandsSystem.Applied += OnApplied;

        void OnDisable() => ApplyCommandsSystem.Applied -= OnApplied;

        void OnDestroy()
        {
            if (s_Instance == this) s_Instance = null;
            Destroy(m_Quad);
            foreach (Material m in m_Materials) Destroy(m);
        }

        /// <summary>A landmark placed by a player opens. Called from inside a simulation tick: only noted.</summary>
        void OnApplied(ISimCommand command, int issuer, bool applied)
        {
            if (!applied || !(command is PlaceAssetsCommand place) || place.Placed <= 0 || !MapSession.HasMap) return;
            CatalogAsset asset = AssetCatalog.Current?.Find(place.AssetId);
            if (asset == null || asset.Definition.Type != BuildingType.Landmark) return;
            float2 at = place.Positions[0];
            if (StoodThereAlready(asset.Definition, at)) return;
            m_Nights.AddAt(at.x, MapSession.GroundHeight(at.x, at.y), at.y);
        }

        /// <summary>A real landmark put where it stands in reality, as a new game on a real map does: it was always there.</summary>
        static bool StoodThereAlready(AssetDefinition d, float2 at)
        {
            MapDefinition map = MapSession.Current.Definition;
            return d.Location != null && map.IsGeographic &&
                   d.Location.TryToMap(map.CentreLatitude, map.CentreLongitude, map.Width, map.Length, AssetCatalog.LocatedMargin, out double x, out double z) &&
                   math.distancesq(at, new float2((float)x, (float)z)) < 1f;
        }

        void LateUpdate()
        {
            if (!MapSession.HasMap) return;
            if (m_Nights.Pass(Time.unscaledDeltaTime, SkyPresenter.Sky.Daylight) && !m_Nights.Current.HasPlace)
            {
                Camera looking = Camera.main;
                if (looking != null)
                {
                    Vector3 from = looking.transform.position;
                    if (!MapSession.Current.Raycast(from, looking.transform.forward, 20000f, out float3 focus))
                    {
                        focus = new float3(from.x, MapSession.GroundHeight(from.x, from.z), from.z);
                    }

                    m_Nights.Place(focus.x, focus.y, focus.z);
                }
            }

            if (!m_Nights.Showing || !m_Nights.Current.HasPlace) return;
            FireworkNights.Show show = m_Nights.Current;
            m_Glows.Clear();
            if (MotionComfort.Reduced) FireworkShow.Lights(m_Nights.Elapsed, show.Seed, m_Glows);
            else FireworkShow.Rockets(m_Nights.Elapsed, show.Seed, m_Glows);
            Draw(show);
        }

        void Draw(in FireworkNights.Show show)
        {
            Camera camera = Camera.main;
            if (camera == null) return;
            var centre = new Vector3(show.X, show.Y, show.Z);
            // Seen from high up or far off, each point glows wider, so the show still reads.
            float wider = Mathf.Clamp(Vector3.Distance(camera.transform.position, centre) / 600f, 1f, 4f);
            foreach (List<Matrix4x4> list in m_Matrices) list.Clear();
            foreach (FireworkGlow g in m_Glows)
            {
                m_Matrices[g.Colour].Add(Matrix4x4.TRS(centre + new Vector3(g.X, g.Y, g.Z), Quaternion.identity, Vector3.one * (g.Size * wider)));
            }

            for (int i = 0; i < m_Matrices.Length; i++)
            {
                List<Matrix4x4> list = m_Matrices[i];
                if (list.Count == 0) continue;
                var rp = new RenderParams(m_Materials[i])
                {
                    shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off,
                    worldBounds = Rendering.InstanceBounds.Of(m_Quad, list, 0, list.Count),
                };
                GraphicsGuard.RenderMeshInstanced(rp, m_Quad, 0, list, list.Count, 0);
            }
        }
    }
}
