using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Utilities;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Traffic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Roads
{
    /// <summary>
    /// The noise walls along roads and railways that have them (issue #111,
    /// <c>CrossSection.NoiseWalls</c>): grey-green absorbent panels on steel
    /// posts about every <see cref="PostSpacing"/> metres, the same panels
    /// the noise is screened by (<see cref="NoiseSystem.AddWalls"/>). Display
    /// only; rebuilt when the roads or the ground change.
    /// </summary>
    public sealed class NoiseWallPresenter : MonoBehaviour
    {
        /// <summary>Distance between posts, metres; panel and post thickness, metres; how far the wall goes down into the ground.</summary>
        public const float PostSpacing = 4f, PanelThickness = 0.15f, PostThickness = 0.22f, Footing = 0.4f;

        const int Panel = 0, Post = 1, Buckets = 2;

        readonly UtilityMeshBuilder m_Builder = new UtilityMeshBuilder(Buckets);
        readonly List<NoiseWall> m_Walls = new List<NoiseWall>();
        Mesh m_Mesh;
        Material m_PanelMaterial;
        Material m_PostMaterial;
        uint m_BuiltVersion = uint.MaxValue;
        uint m_BuiltTerrain = uint.MaxValue;

        void Awake()
        {
            m_Mesh = new Mesh { name = "Noise walls" };
            m_Mesh.MarkDynamic();
            m_PanelMaterial = CityMaterials.Lit(new Color(0.47f, 0.55f, 0.50f));
            m_PostMaterial = CityMaterials.Lit(new Color(0.35f, 0.37f, 0.38f));
        }

        void OnDestroy() => Destroy(m_Mesh);

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated || !MapSession.HasMap)
            {
                return;
            }

            EntityManager em = world.EntityManager;
            uint version = RoadNetworkEditor.GetVersion(em);
            uint terrain = MapSession.Current.DeltaRevision;
            if (version != m_BuiltVersion || terrain != m_BuiltTerrain)
            {
                m_BuiltVersion = version;
                m_BuiltTerrain = terrain;
                Rebuild(em);
            }

            if (m_Mesh.subMeshCount < Buckets) return;
            if (m_Mesh.GetSubMesh(Panel).indexCount > 0) Graphics.RenderMesh(new RenderParams(m_PanelMaterial), m_Mesh, Panel, Matrix4x4.identity);
            if (m_Mesh.GetSubMesh(Post).indexCount > 0) Graphics.RenderMesh(new RenderParams(m_PostMaterial), m_Mesh, Post, Matrix4x4.identity);
        }

        void Rebuild(EntityManager em)
        {
            m_Builder.Clear();
            TerrainMap map = MapSession.Current;
            using EntityQuery query = em.CreateEntityQuery(typeof(RoadSegment), typeof(RoadCrossSectionInfo));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                m_Walls.Clear();
                float height = NoiseSystem.AddWalls(em, entities[i], map, m_Walls);
                if (height <= 0f)
                {
                    continue;
                }

                foreach (NoiseWall wall in m_Walls)
                {
                    AddPanel(wall, height);
                }
            }

            m_Builder.ToMesh(m_Mesh);
        }

        /// <summary>One straight stretch of wall: panels between posts, each panel's foot at the road's height there.</summary>
        void AddPanel(in NoiseWall wall, float height)
        {
            var a = new float3(wall.X0, wall.Top0 - height, wall.Z0);
            var b = new float3(wall.X1, wall.Top1 - height, wall.Z1);
            float2 d = b.xz - a.xz;
            float length = math.length(d);
            if (length < 0.05f)
            {
                return;
            }

            float yaw = math.atan2(d.x, d.y);
            int bays = math.max(1, (int)math.round(length / PostSpacing));
            for (int k = 0; k < bays; k++)
            {
                float3 p0 = math.lerp(a, b, k / (float)bays), p1 = math.lerp(a, b, (k + 1) / (float)bays);
                float3 mid = (p0 + p1) * 0.5f;
                float foot = math.min(p0.y, p1.y) - Footing;
                float top = math.max(p0.y, p1.y) + height;
                m_Builder.AddBoxAt(Panel, mid, foot, yaw, new float3(PanelThickness, top - foot, length / bays));
                m_Builder.AddBoxAt(Post, p0, p0.y - Footing, yaw, new float3(PostThickness, height + Footing + 0.1f, PostThickness));
            }

            m_Builder.AddBoxAt(Post, b, b.y - Footing, yaw, new float3(PostThickness, height + Footing + 0.1f, PostThickness));
        }
    }
}
