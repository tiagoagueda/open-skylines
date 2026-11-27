using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Tools;
using OpenSkylines.Presentation.Utilities;
using OpenSkylines.Simulation.Services;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Assets
{
    /// <summary>
    /// Draws the public service buildings (issue #278, docs/design/SERVICES.md)
    /// as their package models, on the lowest ground under their corners;
    /// a plain box stands in for one whose model has not loaded or whose
    /// package is gone. Reads the simulation only. Rebuilt when a building
    /// is added, removed, opened or closed, and every half second so the
    /// buildings follow terraforming.
    /// </summary>
    public sealed class ServiceBuildingPresenter : MonoBehaviour
    {
        const float RefreshSeconds = 0.5f;

        struct Instance
        {
            public uint Key;
            public Matrix4x4 Matrix;
            public float3 Size;
            public float2 Position;
            public float BaseY;
            public float Yaw;
        }

        readonly List<Instance> m_Instances = new List<Instance>();
        readonly UtilityMeshBuilder m_StandIns = new UtilityMeshBuilder(1);
        Mesh m_StandInMesh;
        Material m_StandInMaterial;
        uint m_BuiltVersion = uint.MaxValue;
        bool m_StandInsDirty = true;
        int m_StandInModels = -1;
        TerrainMap m_BuiltMap;
        float m_NextRefresh;

        World m_ClockWorld;
        EntityQuery m_Clock;

        public int Count => m_Instances.Count;

        void Awake()
        {
            m_StandInMesh = new Mesh { name = "Service building stand-ins" };
            m_StandInMaterial = CityMaterials.Lit(new Color(0.78f, 0.76f, 0.72f));
        }

        void OnDestroy() => Destroy(m_StandInMesh);

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated || !MapSession.HasMap) return;
            EntityManager em = world.EntityManager;
            uint version = ServiceBuildings.Version(em);
            if (version != m_BuiltVersion || MapSession.Current != m_BuiltMap || Time.unscaledTime >= m_NextRefresh)
            {
                Rebuild(em);
                m_BuiltVersion = version;
                m_BuiltMap = MapSession.Current;
                m_NextRefresh = Time.unscaledTime + RefreshSeconds;
            }

            if (m_ClockWorld != world)
            {
                m_ClockWorld = world;
                m_Clock = em.CreateEntityQuery(typeof(SimClock));
            }

            ModelPose pose = ModelPose.Standing(m_Clock.TryGetSingleton(out SimClock clock) ? clock : default);
            bool missing = false;
            foreach (Instance i in m_Instances)
            {
                if (!AssetModels.Draw(i.Key, i.Matrix, pose)) missing = true;
            }

            if (!missing) return;

            // Stand-ins for the models not drawn, rebuilt when the buildings change or another model has loaded.
            if (m_StandInsDirty || m_StandInModels != AssetModels.LoadedCount)
            {
                BuildStandIns();
                m_StandInsDirty = false;
                m_StandInModels = AssetModels.LoadedCount;
            }

            if (m_StandInMesh.GetSubMesh(0).indexCount > 0)
            {
                Graphics.RenderMesh(new RenderParams(m_StandInMaterial), m_StandInMesh, 0, Matrix4x4.identity);
            }
        }

        void Rebuild(EntityManager em)
        {
            m_Instances.Clear();
            AssetCatalog catalog = AssetCatalog.Current;
            foreach (ServiceBuilding b in ServiceBuildings.All(em))
            {
                float3 size = ServiceTool.SizeOf(catalog?.Find(b.AssetKey));
                float y = ServiceTool.BaseHeight(size, b.Position, b.Yaw);
                m_Instances.Add(new Instance
                {
                    Key = b.AssetKey,
                    Matrix = Matrix4x4.TRS(new Vector3(b.Position.x, y, b.Position.y), Quaternion.Euler(0f, b.Yaw, 0f), Vector3.one),
                    Size = size, Position = b.Position, BaseY = y, Yaw = b.Yaw,
                });
            }

            m_StandInsDirty = true;
        }

        void BuildStandIns()
        {
            m_StandIns.Clear();
            foreach (Instance i in m_Instances)
            {
                if (i.Key != 0 && AssetModels.TryGet(i.Key, out _)) continue;
                m_StandIns.AddBoxAt(0, new float3(i.Position.x, i.BaseY, i.Position.y), i.BaseY, math.radians(i.Yaw), i.Size);
            }

            m_StandIns.ToMesh(m_StandInMesh);
        }
    }
}
