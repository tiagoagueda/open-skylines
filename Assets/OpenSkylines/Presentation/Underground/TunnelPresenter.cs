using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Underground;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace OpenSkylines.Presentation.Underground
{
    /// <summary>
    /// Draws what road tunnels show: a concrete portal (headwall and wing
    /// walls along the approach cutting) with a dark mouth per bore where a
    /// road goes into the ground, and the strip of lights along each bore's
    /// crown, which the underground view reveals when the ground is cut away.
    /// True scale, sized from the tunnel's bores. Presentation only.
    /// </summary>
    public sealed class TunnelPresenter : MonoBehaviour
    {
        /// <summary>Wing walls run this far out along the approach.</summary>
        public const float WingLength = 15f;

        /// <summary>Headwall thickness, and how far it stands above the ground over the mouth.</summary>
        public const float HeadwallThickness = 1.0f;
        public const float Parapet = 1.0f;

        const int ConcreteSubMesh = 0, MouthSubMesh = 1, LightSubMesh = 2;

        readonly List<Vector3> m_Vertices = new List<Vector3>();
        readonly List<Vector3> m_Normals = new List<Vector3>();
        readonly List<int>[] m_Triangles = { new List<int>(), new List<int>(), new List<int>() };

        Mesh m_Mesh;
        MeshFilter m_Filter;
        World m_World;
        EntityQuery m_NetworkQuery;
        EntityQuery m_TunnelQuery;
        uint m_BuiltVersion = uint.MaxValue;
        TerrainMap m_BuiltOn;
        uint m_BuiltTerrain;
        uint m_BuiltPower = uint.MaxValue;

        /// <summary>Portals drawn at the last build.</summary>
        public int PortalCount { get; private set; }

        void Awake()
        {
            var go = new GameObject("Road Tunnels");
            go.transform.SetParent(transform, false);
            m_Filter = go.AddComponent<MeshFilter>();
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = new[]
            {
                CityMaterials.Lit(new Color(0.66f, 0.65f, 0.62f)),
                CityMaterials.Unlit(new Color(0.04f, 0.04f, 0.05f)),
                CityMaterials.Unlit(new Color(1.0f, 0.86f, 0.55f)),
            };
            renderer.shadowCastingMode = ShadowCastingMode.On;
            m_Mesh = new Mesh { name = "Road tunnels", indexFormat = IndexFormat.UInt32 };
            m_Filter.sharedMesh = m_Mesh;
        }

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return;
            }

            EntityManager em = world.EntityManager;
            if (m_World != world)
            {
                m_World = world;
                m_NetworkQuery = em.CreateEntityQuery(typeof(RoadNetwork));
                m_TunnelQuery = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
                m_BuiltVersion = uint.MaxValue;
            }

            TerrainMap map = MapSession.Current;
            uint version = m_NetworkQuery.TryGetSingleton(out RoadNetwork network) ? network.Version : 0u;
            uint terrain = map?.DeltaRevision ?? 0u;
            if (version == m_BuiltVersion && map == m_BuiltOn && terrain == m_BuiltTerrain && TunnelPower.Version == m_BuiltPower)
            {
                return;
            }

            m_BuiltPower = TunnelPower.Version;

            m_BuiltVersion = version;
            m_BuiltOn = map;
            m_BuiltTerrain = terrain;
            Rebuild(em, map);
        }

        void Rebuild(EntityManager em, TerrainMap map)
        {
            m_Vertices.Clear();
            m_Normals.Clear();
            foreach (List<int> t in m_Triangles) t.Clear();
            PortalCount = 0;

            if (map != null)
            {
                using NativeArray<Entity> segments = m_TunnelQuery.ToEntityArray(Allocator.Temp);
                foreach (Entity e in segments)
                {
                    RoadSegment s = em.GetComponentData<RoadSegment>(e);
                    if (s.Vertical.Tunnels())
                    {
                        AddTunnel(em, e, s, map);
                    }
                }
            }

            m_Mesh.Clear();
            m_Mesh.SetVertices(m_Vertices);
            m_Mesh.SetNormals(m_Normals);
            m_Mesh.subMeshCount = m_Triangles.Length;
            for (int i = 0; i < m_Triangles.Length; i++)
            {
                m_Mesh.SetTriangles(m_Triangles[i], i, calculateBounds: false);
            }

            m_Mesh.RecalculateBounds();
        }

        void AddTunnel(EntityManager em, Entity e, in RoadSegment s, TerrainMap map)
        {
            RoadClass roadClass = UndergroundTunnels.ClassOf(em, e);
            CrossSection cross = SegmentCrossSection.Read(em, e);
            RoadTunnel how = em.HasComponent<RoadTunnel>(e)
                ? em.GetComponentData<RoadTunnel>(e)
                : new RoadTunnel { Method = DigMethod.TunnelBoring, Layout = TunnelLayout.Auto };
            float3[] profile = RoadGrading.CurveProfile(s.Curve);
            bool[] tunnel = UndergroundTunnels.InTunnel(map, profile, roadClass);
            bool lit = TunnelPower.IsPowered(e);   // without power, a tunnel is dark
            foreach ((int first, int last) in UndergroundTunnels.Runs(tunnel))
            {
                float length = 0f;
                for (int k = first + 1; k <= last; k++) length += math.distance(profile[k - 1].xz, profile[k].xz);
                TunnelSection bores = UndergroundTunnels.SectionOf(cross, how.Method, how.Layout, length, DigClass.Soil);

                // A run that stops short of the segment's end comes out of the ground there: a portal.
                if (first > 0)
                {
                    AddPortal(profile[first], math.normalizesafe(profile[first + 1] - profile[first]), bores, map);
                }

                if (last < profile.Length - 1)
                {
                    AddPortal(profile[last], math.normalizesafe(profile[last - 1] - profile[last]), bores, map);
                }

                for (int k = first + 1; k <= last && lit; k++)
                {
                    AddLights(profile[k - 1], profile[k], bores);
                }
            }
        }

        /// <summary>A portal at the road point <paramref name="p"/>, the tunnel running on along <paramref name="inward"/>.</summary>
        void AddPortal(float3 p, float3 inward, in TunnelSection bores, TerrainMap map)
        {
            PortalCount++;
            float3 along = math.normalizesafe(new float3(inward.x, 0f, inward.z));
            float3 across = new float3(along.z, 0f, -along.x);
            float half = bores.TotalWidth * 0.5f + 1.5f;
            float ground = map.HeightAt(p.xz);
            float bottom = p.y - 0.5f;
            float top = math.max(ground, p.y + bores.CentreAbove + bores.OuterHeight * 0.5f) + Parapet;

            // Headwall, its outer face at the portal.
            float3 wallCentre = p + along * (HeadwallThickness * 0.5f);
            AddBox(ConcreteSubMesh, wallCentre, along * (HeadwallThickness * 0.5f), across * half, bottom, top);

            // Wing walls along the cutting, stepping down to the ground.
            for (int side = -1; side <= 1; side += 2)
            {
                float3 c = p - along * (WingLength * 0.5f) + across * (side * (half - 0.4f));
                float wingTop = math.lerp(top, math.max(bottom + 1f, map.HeightAt((p - along * WingLength).xz) + 0.5f), 0.5f);
                AddBox(ConcreteSubMesh, c, along * (WingLength * 0.5f), across * 0.4f, bottom, wingTop);
            }

            // A dark mouth per bore, just in front of the headwall.
            int count = math.max(1, bores.Bores);
            for (int b = 0; b < count; b++)
            {
                float offset = bores.Shape == TunnelShape.Box && count > 1
                    ? (b - (count - 1) * 0.5f) * (bores.InnerWidth + TunnelProfiles.BoxGallery + TunnelProfiles.BoxInnerWall)
                    : bores.BoreOffset(b);
                float3 centre = p + across * offset - along * 0.02f;
                float w = bores.InnerWidth * 0.5f;
                float mouthTop = p.y + bores.CentreAbove + bores.InnerHeight * 0.5f;
                AddMouth(centre, across, -along, w, p.y - 0.1f, mouthTop, bores.Shape != TunnelShape.Box);
            }
        }

        /// <summary>The opening's face, a rectangle or (round and horseshoe bores) a rectangle with an arched top.</summary>
        void AddMouth(float3 centre, float3 across, float3 facing, float halfWidth, float bottom, float top, bool arched)
        {
            float spring = arched ? math.max(bottom + 0.5f, top - halfWidth) : top;
            float3 Point(float x, float y) => new float3(centre.x, y, centre.z) + across * x;
            AddQuad(MouthSubMesh, Point(-halfWidth, bottom), Point(halfWidth, bottom), Point(halfWidth, spring), Point(-halfWidth, spring), facing);
            if (!arched)
            {
                return;
            }

            const int Steps = 8;
            float rise = top - spring;
            for (int i = 0; i < Steps; i++)
            {
                float a0 = math.PI * i / Steps, a1 = math.PI * (i + 1) / Steps;
                float3 p0 = Point(math.cos(a0) * halfWidth, spring + math.sin(a0) * rise);
                float3 p1 = Point(math.cos(a1) * halfWidth, spring + math.sin(a1) * rise);
                AddTriangle(MouthSubMesh, Point(0f, spring), p0, p1, facing);
            }
        }

        /// <summary>The strip of lamps under the crown of each bore between two road points.</summary>
        void AddLights(float3 a, float3 b, in TunnelSection bores)
        {
            float2 dir = b.xz - a.xz;
            if (math.lengthsq(dir) < 1e-6f)
            {
                return;
            }

            float3 across = math.normalize(new float3(dir.y, 0f, -dir.x));
            float height = bores.CentreAbove + bores.InnerHeight * 0.5f - 0.4f;
            int count = math.max(1, bores.Bores);
            for (int i = 0; i < count; i++)
            {
                float offset = bores.Shape == TunnelShape.Box && count > 1
                    ? (i - (count - 1) * 0.5f) * (bores.InnerWidth + TunnelProfiles.BoxGallery + TunnelProfiles.BoxInnerWall)
                    : bores.BoreOffset(i);
                float3 o = across * offset + new float3(0f, height, 0f);
                float3 r = across * 0.15f;
                AddQuad(LightSubMesh, a + o - r, a + o + r, b + o + r, b + o - r, new float3(0f, -1f, 0f));
            }
        }

        void AddBox(int subMesh, float3 centre, float3 halfAlong, float3 halfAcross, float bottom, float top)
        {
            float3 c0 = new float3(centre.x, bottom, centre.z), c1 = new float3(centre.x, top, centre.z);
            float3[] corners = { -halfAlong - halfAcross, halfAlong - halfAcross, halfAlong + halfAcross, -halfAlong + halfAcross };
            for (int i = 0; i < 4; i++)
            {
                float3 a = corners[i], b = corners[(i + 1) % 4];
                float3 normal = math.normalizesafe(a + b);
                AddQuad(subMesh, c0 + a, c0 + b, c1 + b, c1 + a, normal);
            }

            AddQuad(subMesh, c1 + corners[0], c1 + corners[1], c1 + corners[2], c1 + corners[3], new float3(0f, 1f, 0f));
        }

        /// <summary>A quad facing <paramref name="normal"/>, whatever order the corners come in.</summary>
        void AddQuad(int subMesh, float3 p0, float3 p1, float3 p2, float3 p3, float3 normal)
        {
            AddTriangle(subMesh, p0, p1, p2, normal);
            AddTriangle(subMesh, p0, p2, p3, normal);
        }

        void AddTriangle(int subMesh, float3 p0, float3 p1, float3 p2, float3 normal)
        {
            if (math.dot(math.cross(p1 - p0, p2 - p0), normal) < 0f)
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
            m_Triangles[subMesh].Add(i);
            m_Triangles[subMesh].Add(i + 1);
            m_Triangles[subMesh].Add(i + 2);
        }
    }
}
