using System.Collections.Generic;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Utilities
{
    /// <summary>
    /// Draws rooftop solar (issue #36): on each generated building with homes
    /// that have panels, a dark field of panels as big as their panels, on the
    /// slope of a pitched roof that faces the equator (the roof drawn with its
    /// ridge along the street) or tilted on frames over a flat roof. One
    /// generated mesh, rebuilt when the panels change. Buildings from a
    /// package's models are left alone: their roofs are their own.
    /// </summary>
    public sealed class RooftopSolarView : MonoBehaviour
    {
        const int Panels = 0, Frames = 1, Buckets = 2;

        /// <summary>A panel's face, square metres.</summary>
        const float PanelArea = (float)(SolarFarm.PanelLength * SolarFarm.PanelWidth);

        /// <summary>Panels stand off the roof by this much, metres.</summary>
        const float StandOff = 0.12f;

        readonly List<Vector3> m_Vertices = new List<Vector3>();
        readonly List<Vector3> m_Normals = new List<Vector3>();
        readonly List<int>[] m_Triangles = { new List<int>(), new List<int>() };
        Mesh m_Mesh;
        Material[] m_Materials;
        (int buildings, long homes, int order) m_Built = (-1, -1, -1);

        void Awake()
        {
            m_Mesh = new Mesh { name = "Rooftop solar", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            m_Materials = new[]
            {
                CityMaterials.Lit(new Color(0.08f, 0.11f, 0.23f), 0.6f),   // panel glass
                CityMaterials.Lit(new Color(0.62f, 0.63f, 0.65f)),         // frames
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
            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<RooftopPanels>(), ComponentType.ReadOnly<Building>());
            int buildings = query.CalculateEntityCount();
            long homes = 0;
            if (buildings > 0)
            {
                using NativeArray<RooftopPanels> panels = query.ToComponentDataArray<RooftopPanels>(Allocator.Temp);
                foreach (RooftopPanels p in panels)
                {
                    homes += p.Homes;
                }
            }

            var key = (buildings, homes, query.GetCombinedComponentOrderVersion(false));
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

            // Panels face the equator: south (-z) in the north, north (+z) in the south.
            float towardSun = SkySession.Latitude >= 0.0 ? -1f : 1f;
            using (NativeArray<RooftopPanels> panels = query.ToComponentDataArray<RooftopPanels>(Allocator.Temp))
            using (NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp))
            {
                for (int i = 0; i < panels.Length; i++)
                {
                    if (panels[i].Homes <= 0 || buildings[i].AssetKey != 0)
                    {
                        continue;
                    }

                    float area = panels[i].Homes * panels[i].PanelsPerHome * PanelArea;
                    if (buildings[i].Roof == RoofKind.Gable) AddPitched(buildings[i], area, towardSun);
                    else AddFlat(buildings[i], area, towardSun);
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

        /// <summary>On the sunnier slope of a roof with its ridge along the street, centred, up to most of the slope.</summary>
        void AddPitched(in Building b, float area, float towardSun)
        {
            Rect2 f = b.Footprint;
            // The slope whose outward side (front or back) faces more towards the sun.
            float side = f.Forward.y * towardSun >= 0f ? 1f : -1f;
            float eaves = b.GroundLevel + b.WallHeight, rise = b.RoofHeight;
            float slope = math.sqrt(f.HalfSize.y * f.HalfSize.y + rise * rise);
            float width = math.min(f.HalfSize.x * 2f * 0.9f, math.max(2f, area / math.max(0.5f, slope * 0.8f)));
            float depth = math.min(slope * 0.8f, area / width);
            // Fractions down the slope, from the ridge (0) to the eaves (1).
            float t0 = 0.5f - depth / slope * 0.5f, t1 = 0.5f + depth / slope * 0.5f;
            float2 down = f.Forward * side;
            var normal = math.normalize(new float3(down.x * rise, f.HalfSize.y, down.y * rise));
            Vector3 P(float x, float t)
            {
                float2 p = f.Centre + f.Right * x + down * (t * f.HalfSize.y);
                float3 q = new float3(p.x, eaves + rise * (1f - t), p.y) + normal * StandOff;
                return q;
            }

            Quad(Panels, P(-width * 0.5f, t0), P(width * 0.5f, t0), P(width * 0.5f, t1), P(-width * 0.5f, t1), normal);
        }

        /// <summary>Over a flat roof: a block of panels tilted towards the sun on low frames, within the parapet.</summary>
        void AddFlat(in Building b, float area, float towardSun)
        {
            Rect2 f = b.Footprint;
            float top = b.GroundLevel + b.WallHeight + b.RoofHeight + 0.05f;
            // The block's size on the roof, in the footprint's shape, no bigger than most of it.
            float scale = math.sqrt(math.max(0f, area) / math.max(1f, f.HalfSize.x * f.HalfSize.y * 4f));
            float2 half = f.HalfSize * math.min(0.8f, scale);
            float tilt = math.radians((float)SolarFarm.OptimalTiltDegrees(SkySession.Latitude));
            float rise = math.min(1.2f, half.y * 2f * math.sin(tilt) * 0.3f);
            Vector3 P(float2 local, float y)
            {
                float2 p = f.Point(local);
                return new Vector3(p.x, y, p.y);
            }

            // Low edge on the sun's side of the footprint (in world z), high edge away from it.
            float low = f.Forward.y * towardSun >= 0f ? 1f : -1f;
            Vector3 a = P(new float2(-half.x, low * half.y), top), b2 = P(new float2(half.x, low * half.y), top);
            Vector3 c = P(new float2(half.x, -low * half.y), top + rise), d = P(new float2(-half.x, -low * half.y), top + rise);
            Vector3 up = Vector3.Cross(b2 - a, d - a).normalized;
            if (up.y < 0f) up = -up;
            Quad(Panels, a, b2, c, d, up);
            // The frames under the high edge, as a skirt.
            Vector3 drop = new Vector3(0f, -rise, 0f);
            Vector3 back = (d - a);
            back.y = 0f;
            Quad(Frames, d, c, c + drop, d + drop, back.normalized);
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
