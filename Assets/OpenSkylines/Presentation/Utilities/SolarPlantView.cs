using System.Collections.Generic;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Utilities
{
    /// <summary>
    /// Draws the drawn solar plants (issue #42): their rows of panels as the
    /// layout put them, tilted towards the equator and standing on the
    /// ground, and the fence round each site. One generated mesh, rebuilt
    /// when the plants change. The service building is drawn with the other
    /// facilities (<see cref="UtilityView"/>).
    /// </summary>
    public sealed class SolarPlantView : MonoBehaviour
    {
        const int Panels = 0, Frames = 1, Fence = 2, Buckets = 3;

        /// <summary>Panels' low edge above the ground, metres.</summary>
        const float Clearance = 0.7f;

        /// <summary>Longest piece of a row drawn at one height, metres: rows follow the ground in steps.</summary>
        const float Piece = 6f;

        const float FenceHeight = 2f;

        readonly List<Vector3> m_Vertices = new List<Vector3>();
        readonly List<Vector3> m_Normals = new List<Vector3>();
        readonly List<int>[] m_Triangles = { new List<int>(), new List<int>(), new List<int>() };
        Mesh m_Mesh;
        Material[] m_Materials;
        (uint version, int plants, long panels) m_Built = (uint.MaxValue, -1, -1);

        void Awake()
        {
            m_Mesh = new Mesh { name = "Solar plants", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            m_Materials = new[]
            {
                CityMaterials.Lit(new Color(0.09f, 0.13f, 0.27f), 0.6f),   // panel glass
                CityMaterials.Lit(new Color(0.62f, 0.63f, 0.65f)),         // frames and backs
                CityMaterials.Lit(new Color(0.42f, 0.44f, 0.42f)),         // fence
            };
        }

        void OnDestroy() => Destroy(m_Mesh);

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return;
            }

            EntityManager em = world.EntityManager;
            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<SolarSite>(), ComponentType.ReadOnly<UtilityFacility>());
            int plants = query.CalculateEntityCount();
            long panels = 0;
            if (plants > 0)
            {
                using NativeArray<SolarSite> sites = query.ToComponentDataArray<SolarSite>(Allocator.Temp);
                foreach (SolarSite s in sites)
                {
                    panels += s.Panels;
                }
            }

            var key = (UtilityEditor.GetNetworks(em).Version, plants, panels);
            if (key != m_Built)
            {
                m_Built = key;
                Rebuild(em, query);
            }

            for (int i = 0; i < Buckets; i++)
            {
                if (m_Mesh.subMeshCount > i && m_Mesh.GetSubMesh(i).indexCount > 0)
                {
                    Graphics.RenderMesh(new RenderParams(m_Materials[i]), m_Mesh, i, Matrix4x4.identity);
                }
            }
        }

        void Rebuild(EntityManager em, EntityQuery query)
        {
            m_Vertices.Clear();
            m_Normals.Clear();
            foreach (List<int> t in m_Triangles)
            {
                t.Clear();
            }

            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    SolarSite site = em.GetComponentData<SolarSite>(e);
                    AddRows(site, em.GetBuffer<SolarPanelRow>(e, true));
                    AddFence(em.GetBuffer<SolarSiteCorner>(e, true));
                }
            }

            m_Mesh.Clear();
            m_Mesh.SetVertices(m_Vertices);
            m_Mesh.SetNormals(m_Normals);
            m_Mesh.subMeshCount = Buckets;
            for (int i = 0; i < Buckets; i++)
            {
                m_Mesh.SetTriangles(m_Triangles[i], i, calculateBounds: false);
            }

            m_Mesh.RecalculateBounds();
        }

        static float Ground(float x, float z) => MapSession.GroundHeight(x, z);

        void AddRows(in SolarSite site, DynamicBuffer<SolarPanelRow> rows)
        {
            // Facing south (azimuth 180) the low edge is on the -z side; facing north on the +z side.
            float towardSun = math.cos(math.radians(site.AzimuthDegrees)) < 0f ? -1f : 1f;
            float tilt = math.radians(site.TiltDegrees);
            float depth = site.CollectorMetres * math.cos(tilt), rise = site.CollectorMetres * math.sin(tilt);
            var up = new Vector3(0f, math.cos(tilt), towardSun * math.sin(tilt));
            foreach (SolarPanelRow row in rows)
            {
                int pieces = math.max(1, (int)math.ceil((row.X1 - row.X0) / Piece));
                float step = (row.X1 - row.X0) / pieces;
                float lowZ = row.Z + towardSun * depth * 0.5f, highZ = row.Z - towardSun * depth * 0.5f;
                for (int p = 0; p < pieces; p++)
                {
                    float x0 = row.X0 + p * step, x1 = x0 + step;
                    float y = Ground((x0 + x1) * 0.5f, row.Z) + Clearance;
                    var a = new Vector3(x0, y, lowZ);
                    var b = new Vector3(x1, y, lowZ);
                    var c = new Vector3(x1, y + rise, highZ);
                    var d = new Vector3(x0, y + rise, highZ);
                    Quad(Panels, a, b, c, d, up);
                    Quad(Frames, a, d, c, b, -up);
                    // The back legs under the high edge, as a thin skirt.
                    var groundBack = new Vector3(0f, -(rise + Clearance), 0f);
                    Quad(Frames, d, c, c + groundBack * 0.9f, d + groundBack * 0.9f, new Vector3(0f, 0f, -towardSun));
                }
            }
        }

        void AddFence(DynamicBuffer<SolarSiteCorner> corners)
        {
            for (int i = 0; i < corners.Length; i++)
            {
                float2 a = corners[i].Xz, b = corners[(i + 1) % corners.Length].Xz;
                float length = math.distance(a, b);
                int pieces = math.max(1, (int)math.ceil(length / 10f));
                float2 dir = length > 0f ? (b - a) / length : new float2(1f, 0f);
                var normal = new Vector3(-dir.y, 0f, dir.x);
                for (int p = 0; p < pieces; p++)
                {
                    float2 p0 = math.lerp(a, b, p / (float)pieces), p1 = math.lerp(a, b, (p + 1) / (float)pieces);
                    var g0 = new Vector3(p0.x, Ground(p0.x, p0.y), p0.y);
                    var g1 = new Vector3(p1.x, Ground(p1.x, p1.y), p1.y);
                    var h = new Vector3(0f, FenceHeight, 0f);
                    Quad(Fence, g0, g1, g1 + h, g0 + h, normal);
                    Quad(Fence, g1, g0, g0 + h, g1 + h, -normal);
                }
            }
        }

        /// <summary>A quad, wound so its front face points along <paramref name="normal"/>.</summary>
        void Quad(int bucket, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 normal)
        {
            Triangle(bucket, p0, p1, p2, normal);
            Triangle(bucket, p0, p2, p3, normal);
        }

        void Triangle(int bucket, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 normal)
        {
            // Unity's front faces wind clockwise seen from the front: cross(p1-p0, p2-p0) points out.
            if (Vector3.Dot(Vector3.Cross(p1 - p0, p2 - p0), normal) < 0f)
            {
                (p1, p2) = (p2, p1);
            }

            int i = m_Vertices.Count;
            m_Vertices.Add(p0);
            m_Vertices.Add(p1);
            m_Vertices.Add(p2);
            m_Normals.Add(normal);
            m_Normals.Add(normal);
            m_Normals.Add(normal);
            List<int> t = m_Triangles[bucket];
            t.Add(i);
            t.Add(i + 1);
            t.Add(i + 2);
        }
    }
}
