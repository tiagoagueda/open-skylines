using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace OpenSkylines.Presentation.Sky
{
    /// <summary>
    /// Street lamps along every road: a pole at the pavement edge every
    /// <see cref="Spacing"/> metres, staggered from side to side, with an arm
    /// over the carriageway, at real size (8 m high, as EN 13201 residential
    /// streets). At dusk the lamps glow and throw a pool of warm light on
    /// whatever lies under them (a light volume reading the scene depth, so
    /// the light follows the road over slopes, kerbs and junctions with no
    /// seams between segments). Each lamp is the street light column of
    /// core.europe-starter (<see cref="ColumnModel"/>), drawn instanced from
    /// the model's meshes with no GameObject per lamp; a plain pole, arm and
    /// head of boxes stands in while the model loads or when the pack is
    /// missing. Reads the road graph, never writes it.
    /// </summary>
    public sealed class StreetLampPresenter : MonoBehaviour
    {
        /// <summary>Distance between lamps on the same side of the road, metres.</summary>
        public const float Spacing = 32f;

        /// <summary>Height of the lamp head above the ground, metres.</summary>
        public const float HeadHeight = 8f;

        /// <summary>How far from the road's centre line the poles stand, metres (the pavement edge).</summary>
        public const float PoleOffset = RoadSpec.HalfWidth - 0.6f;

        /// <summary>How far the arm reaches over the road from the pole, metres: the middle of the column model's LED head.</summary>
        public const float ArmReach = 1.5f;

        /// <summary>
        /// The lamp model: an 8 m column on its origin with its arm and head
        /// reaching along +Z (its front), turned to face the road. Along Z, so
        /// the game's mirroring of glTF X does not change it.
        /// </summary>
        public const string ColumnModel = "core.europe-starter/street-lamp-column";

        const float PoolRadius = 12f;

        /// <summary>The pool's light volume reaches this far below the road and up to the lamp head.</summary>
        const float PoolBelow = 3f;
        const float HeadGlowRadius = 1.4f;

        Mesh m_Pole, m_Quad, m_Box;
        Camera m_DepthCamera;
        Material m_PoleMaterial, m_PoolMaterial, m_HeadMaterial;
        readonly List<Matrix4x4> m_Poles = new List<Matrix4x4>();
        readonly List<Matrix4x4> m_Pools = new List<Matrix4x4>();
        readonly List<Matrix4x4> m_Heads = new List<Matrix4x4>();

        /// <summary>Each lamp's column model placement, and from it each of the model's parts' matrices (rebuilt with the lamps or the model).</summary>
        readonly List<Matrix4x4> m_Columns = new List<Matrix4x4>();
        readonly List<List<Matrix4x4>> m_ColumnParts = new List<List<Matrix4x4>>();
        AssetModel m_Column;
        uint m_ColumnKey;
        int m_ColumnCatalog = -1;
        bool m_ColumnPartsDirty = true;

        World m_World;
        EntityQuery m_NetworkQuery, m_SegmentQuery;
        uint m_BuiltVersion;
        TerrainMap m_BuiltOn;
        uint m_BuiltRevision;

        void Awake()
        {
            m_Pole = BuildPoleMesh();
            m_Quad = BuildQuad();
            m_Box = BuildBox();
            m_PoleMaterial = CityMaterials.Lit(new Color(0.24f, 0.25f, 0.27f), 0.3f);
            Shader glow = Resources.Load<Shader>("Shaders/LampGlow");
            m_PoolMaterial = new Material(Resources.Load<Shader>("Shaders/LampPool")) { name = "Lamp pool", enableInstancing = true };
            m_PoolMaterial.SetColor("_Color", new Color(1f, 0.78f, 0.52f));
            m_PoolMaterial.SetFloat("_Intensity", 0.22f);
            m_PoolMaterial.SetFloat("_Falloff", 1.6f);
            m_HeadMaterial = new Material(glow) { name = "Lamp head", enableInstancing = true };
            m_HeadMaterial.SetColor("_Color", new Color(1f, 0.86f, 0.66f));
            m_HeadMaterial.SetFloat("_Intensity", 1.6f);
            m_HeadMaterial.SetFloat("_Billboard", 1f);
            m_HeadMaterial.SetFloat("_Falloff", 2.5f);
        }

        void OnDestroy()
        {
            Destroy(m_Pole);
            Destroy(m_Quad);
            Destroy(m_Box);
            UseDepth(false);
            Destroy(m_PoolMaterial);
            Destroy(m_HeadMaterial);
        }

        void LateUpdate()
        {
            Rebuild();
            bool lit = SkyPresenter.StreetLights > 0.01f && m_Poles.Count > 0;
            UseDepth(lit);
            if (m_Poles.Count == 0)
            {
                return;
            }

            AssetModel column = Column();
            if (column != m_Column)
            {
                m_Column = column;
                m_ColumnPartsDirty = true;
            }

            if (m_Column != null)
            {
                if (m_ColumnPartsDirty) BuildColumnParts();
                for (int i = 0; i < m_Column.Parts.Count; i++)
                {
                    AssetModel.Part part = m_Column.Parts[i];
                    if (part.Mesh != null && part.Material != null) Draw(part.Mesh, part.SubMesh, part.Material, m_ColumnParts[i], ShadowCastingMode.On);
                }
            }
            else
            {
                Draw(m_Pole, 0, m_PoleMaterial, m_Poles, ShadowCastingMode.On);
            }

            if (lit)
            {
                Draw(m_Box, 0, m_PoolMaterial, m_Pools, ShadowCastingMode.Off);
                Draw(m_Quad, 0, m_HeadMaterial, m_Heads, ShadowCastingMode.Off);
            }
        }

        /// <summary>
        /// The pools read the camera's depth texture, which costs a little, so
        /// the main camera asks for it only while the lamps are lit.
        /// </summary>
        void UseDepth(bool on)
        {
            Camera camera = on ? Camera.main : m_DepthCamera;
            if (camera == null || (on && m_DepthCamera == camera))
            {
                return;
            }

            if (on && m_DepthCamera != null)
            {
                UseDepth(false);    // the main camera changed
            }

            // The renderer copies the depth after opaques (OpenSkylines_URP_Renderer), so the pools, drawn with the transparents, can read it.
            camera.GetUniversalAdditionalCameraData().requiresDepthOption = on ? CameraOverrideOption.On : CameraOverrideOption.UsePipelineSettings;

            m_DepthCamera = on ? camera : null;
        }

        /// <summary>The lamp column model once loaded (starts loading it), null before then or without the pack.</summary>
        AssetModel Column()
        {
            if (AssetCatalog.Current == null) return null;
            if (m_ColumnCatalog != AssetCatalog.Generation)
            {
                m_ColumnCatalog = AssetCatalog.Generation;
                m_ColumnKey = AssetCatalog.Current.Find(ColumnModel)?.Key ?? 0;
            }

            return m_ColumnKey != 0 && AssetModels.TryGet(m_ColumnKey, out AssetModel model) ? model : null;
        }

        /// <summary>Every lamp's matrix for each part of the column model.</summary>
        void BuildColumnParts()
        {
            m_ColumnPartsDirty = false;
            m_ColumnParts.Clear();
            foreach (AssetModel.Part part in m_Column.Parts)
            {
                var list = new List<Matrix4x4>(m_Columns.Count);
                foreach (Matrix4x4 world in m_Columns) list.Add(world * part.Local);
                m_ColumnParts.Add(list);
            }
        }

        static void Draw(Mesh mesh, int subMesh, Material material, List<Matrix4x4> matrices, ShadowCastingMode shadows)
        {
            var rp = new RenderParams(material) { shadowCastingMode = shadows, receiveShadows = shadows == ShadowCastingMode.On };
            const int batch = 1023;
            for (int start = 0; start < matrices.Count; start += batch)
            {
                int count = Mathf.Min(batch, matrices.Count - start);
                rp.worldBounds = Rendering.InstanceBounds.Of(mesh, matrices, start, count);
                GraphicsGuard.RenderMeshInstanced(rp, mesh, subMesh, matrices, count, start);
            }
        }

        void Rebuild()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return;
            }

            if (m_World != world)
            {
                m_World = world;
                m_NetworkQuery = world.EntityManager.CreateEntityQuery(typeof(RoadNetwork));
                m_SegmentQuery = world.EntityManager.CreateEntityQuery(typeof(RoadSegment));
                m_BuiltVersion = 0;
                m_Poles.Clear();
                m_Columns.Clear();
                m_Pools.Clear();
                m_Heads.Clear();
                m_ColumnPartsDirty = true;
            }

            TerrainMap map = MapSession.Current;
            if (!m_NetworkQuery.TryGetSingleton(out RoadNetwork network))
            {
                return;
            }

            uint revision = map?.DeltaRevision ?? 0;
            if (network.Version == m_BuiltVersion && map == m_BuiltOn && revision == m_BuiltRevision)
            {
                return;
            }

            m_BuiltVersion = network.Version;
            m_BuiltOn = map;
            m_BuiltRevision = revision;
            m_Poles.Clear();
            m_Columns.Clear();
            m_Pools.Clear();
            m_Heads.Clear();
            m_ColumnPartsDirty = true;

            using NativeArray<RoadSegment> segments = m_SegmentQuery.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            using NativeArray<Entity> segmentEntities = m_SegmentQuery.ToEntityArray(Allocator.Temp);
            for (int si = 0; si < segments.Length; si++)
            {
                RoadSegment segment = segments[si];
                // Railways and tram track of their own are not lit like streets.
                // A landmark's decks (#591) are lit by the lamps its model draws.
                if ((SegmentCrossSection.Read(m_World.EntityManager, segmentEntities[si])?.Network is TrackNetwork segmentNetwork && segmentNetwork != TrackNetwork.Road)
                    || Simulation.Roads.RoadNetworkEditor.IsLandmarkDeck(m_World.EntityManager, segmentEntities[si]))
                {
                    continue;
                }

                Bezier3 curve = segment.TrimmedCurve;
                float length = curve.Length();
                if (length < Spacing * 0.5f)
                {
                    continue;
                }

                // Staggered: a lamp every half spacing, alternating sides.
                int count = Mathf.Max(1, Mathf.FloorToInt(length / (Spacing * 0.5f)));
                float step = length / count;
                for (int i = 0; i < count; i++)
                {
                    float t = (i + 0.5f) * step / length;
                    float side = i % 2 == 0 ? 1f : -1f;
                    float3 centre = curve.Position(t);
                    float3 direction = curve.Direction(t);
                    float3 right = Bezier3.RightOf(direction) * side;
                    float3 pole = centre + right * PoleOffset;
                    float ground = MapSession.GroundHeight(pole.x, pole.z);
                    Vector3 basePosition = new Vector3(pole.x, ground, pole.z);
                    // The stand-in pole's arm is its local -X; point it back over the road.
                    Quaternion rotation = Quaternion.LookRotation(new Vector3(direction.x, 0f, direction.z), Vector3.up)
                                          * Quaternion.Euler(0f, side < 0f ? 180f : 0f, 0f);
                    m_Poles.Add(Matrix4x4.TRS(basePosition, rotation, Vector3.one));
                    // The column model's arm is its +Z: towards the road.
                    m_Columns.Add(Matrix4x4.TRS(basePosition, Quaternion.LookRotation(new Vector3(-right.x, 0f, -right.z), Vector3.up), Vector3.one));

                    float3 head = pole - right * ArmReach;
                    float roadHeight = MapSession.GroundHeight(head.x, head.z);
                    m_Heads.Add(Matrix4x4.TRS(new Vector3(head.x, ground + HeadHeight - 0.2f, head.z), Quaternion.identity, Vector3.one * HeadGlowRadius));
                    // A box from below the road up to the lamp head, the pool's radius across.
                    float top = ground + HeadHeight, bottom = roadHeight - PoolBelow;
                    m_Pools.Add(Matrix4x4.TRS(new Vector3(head.x, (top + bottom) * 0.5f, head.z), Quaternion.identity,
                        new Vector3(PoolRadius, (top - bottom) * 0.5f, PoolRadius)));
                }
            }
        }

        /// <summary>A unit quad from -1 to 1 in X and Y, UVs 0 to 1.</summary>
        static Mesh BuildQuad()
        {
            var mesh = new Mesh { name = "Glow quad" };
            mesh.SetVertices(new List<Vector3> { new Vector3(-1, -1, 0), new Vector3(1, -1, 0), new Vector3(1, 1, 0), new Vector3(-1, 1, 0) });
            mesh.SetUVs(0, new List<Vector2> { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) });
            mesh.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
            mesh.RecalculateBounds();
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 4f);
            return mesh;
        }

        /// <summary>A cube from -1 to 1, for the pools' light volumes.</summary>
        static Mesh BuildBox()
        {
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var triangles = new List<int>();
            AddBox(vertices, normals, triangles, Vector3.zero, Vector3.one * 2f);
            var mesh = new Mesh { name = "Light volume" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>
        /// The stand-in while the column model loads: a pole from the ground to
        /// the head height, with an arm along local -X reaching over the road
        /// and a flat lamp housing at its end.
        /// </summary>
        static Mesh BuildPoleMesh()
        {
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var triangles = new List<int>();
            AddBox(vertices, normals, triangles, new Vector3(0f, HeadHeight * 0.5f, 0f), new Vector3(0.16f, HeadHeight, 0.16f));
            AddBox(vertices, normals, triangles, new Vector3(-ArmReach * 0.5f, HeadHeight - 0.05f, 0f), new Vector3(ArmReach, 0.08f, 0.08f));
            AddBox(vertices, normals, triangles, new Vector3(-ArmReach, HeadHeight - 0.12f, 0f), new Vector3(0.6f, 0.12f, 0.3f));
            var mesh = new Mesh { name = "Street lamp" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        static void AddBox(List<Vector3> v, List<Vector3> n, List<int> t, Vector3 centre, Vector3 size)
        {
            Vector3 h = size * 0.5f;
            Vector3[] faces = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
            foreach (Vector3 normal in faces)
            {
                Vector3 a = normal.x != 0f ? Vector3.up : Vector3.right;
                Vector3 b = Vector3.Cross(normal, a);
                int start = v.Count;
                for (int i = 0; i < 4; i++)
                {
                    float sa = i == 0 || i == 3 ? -1f : 1f;
                    float sb = i < 2 ? -1f : 1f;
                    Vector3 p = normal + a * sa + b * sb;
                    v.Add(centre + Vector3.Scale(p, h));
                    n.Add(normal);
                }

                t.AddRange(new[] { start, start + 2, start + 1, start, start + 3, start + 2 });
            }
        }
    }
}
