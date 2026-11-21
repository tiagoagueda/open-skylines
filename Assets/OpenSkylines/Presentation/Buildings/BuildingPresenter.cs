using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Buildings
{
    /// <summary>
    /// Draws the buildings and building sites. Meshes are grouped in square
    /// chunks of the map and rebuilt when a building is placed, finished or
    /// removed, and once a calendar day while sites are being built (so the
    /// frames rise). Reads simulation data, never writes it.
    /// </summary>
    public sealed class BuildingPresenter : MonoBehaviour
    {
        const float ChunkSize = 512f;

        sealed class Chunk
        {
            public Mesh Mesh;
            public bool Used;
        }

        readonly Dictionary<long, Chunk> m_Chunks = new Dictionary<long, Chunk>();
        readonly Dictionary<long, List<(Building building, bool site, float progress)>> m_Groups =
            new Dictionary<long, List<(Building, bool, float)>>();
        readonly BuildingMeshBuilder m_Builder = new BuildingMeshBuilder();
        Material[] m_Materials;
        readonly List<(uint key, Matrix4x4 world)> m_Models = new List<(uint, Matrix4x4)>();
        int m_BuiltModels = -1;
        uint m_BuiltVersion = uint.MaxValue;
        long m_BuiltDay = long.MinValue;
        TerrainMap m_BuiltMap;
        World m_World;
        EntityQuery m_Buildings;
        EntityQuery m_Clock;
        EntityQuery m_Registry;

        public int BuildingCount { get; private set; }
        public int SiteCount { get; private set; }

        void Awake()
        {
            m_Materials = new Material[BuildingMeshBuilder.SlotCount];
            for (int i = 0; i < m_Materials.Length; i++)
            {
                m_Materials[i] = CityMaterials.Lit(BuildingMeshBuilder.SlotColours[i], i == BuildingMeshBuilder.ShopFront || i == BuildingMeshBuilder.Windows ? 0.6f : 0.1f);
            }
        }

        void OnDestroy()
        {
            foreach (Chunk c in m_Chunks.Values) Destroy(c.Mesh);
            m_Chunks.Clear();
            DisposeQueries();
        }

        void DisposeQueries()
        {
            if (m_World != null && m_World.IsCreated)
            {
                m_Buildings.Dispose();
                m_Clock.Dispose();
                m_Registry.Dispose();
            }

            m_World = null;
        }

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated || !MapSession.HasMap)
            {
                return;
            }

            if (world != m_World)
            {
                DisposeQueries();
                m_World = world;
                EntityManager em = world.EntityManager;
                m_Buildings = em.CreateEntityQuery(typeof(Building));
                m_Clock = em.CreateEntityQuery(typeof(SimClock));
                m_Registry = em.CreateEntityQuery(typeof(BuildingRegistry));
                m_BuiltVersion = uint.MaxValue;
            }

            uint version = m_Registry.TryGetSingleton(out BuildingRegistry registry) ? registry.Version : 0u;
            SimClock clock = m_Clock.TryGetSingleton(out SimClock c) ? c : default;
            long day = SiteCount > 0 ? clock.DayNumber : m_BuiltDay;
            if (version != m_BuiltVersion || day != m_BuiltDay || MapSession.Current != m_BuiltMap || AssetModels.Version != m_BuiltModels)
            {
                m_BuiltModels = AssetModels.Version;
                Rebuild(world.EntityManager, clock);
                m_BuiltVersion = version;
                m_BuiltDay = clock.DayNumber;
                m_BuiltMap = MapSession.Current;
            }

            // Buildings grown from package models: drawn as the models themselves.
            foreach ((uint key, Matrix4x4 model) in m_Models)
            {
                AssetModels.Draw(key, model);
            }

            foreach (Chunk chunk in m_Chunks.Values)
            {
                if (!chunk.Used) continue;
                for (int s = 0; s < BuildingMeshBuilder.SlotCount; s++)
                {
                    Graphics.RenderMesh(new RenderParams(m_Materials[s]) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On, receiveShadows = true },
                        chunk.Mesh, s, Matrix4x4.identity);
                }
            }
        }

        void Rebuild(EntityManager em, in SimClock clock)
        {
            foreach (var list in m_Groups.Values) list.Clear();
            m_Models.Clear();
            using NativeArray<Entity> entities = m_Buildings.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = m_Buildings.ToComponentDataArray<Building>(Allocator.Temp);
            BuildingCount = buildings.Length;
            SiteCount = 0;
            for (int i = 0; i < buildings.Length; i++)
            {
                bool site = em.HasComponent<UnderConstruction>(entities[i]);
                float progress = site ? em.GetComponentData<UnderConstruction>(entities[i]).Progress(clock.CalendarMs) : 1f;
                if (site) SiteCount++;
                long key = ChunkKey(buildings[i].Footprint.Centre);
                if (!m_Groups.TryGetValue(key, out var list)) m_Groups[key] = list = new List<(Building, bool, float)>();
                list.Add((buildings[i], site, progress));
            }

            foreach (Chunk chunk in m_Chunks.Values) chunk.Used = false;
            TerrainMap map = MapSession.Current;
            foreach (var pair in m_Groups)
            {
                if (pair.Value.Count == 0) continue;
                if (!m_Chunks.TryGetValue(pair.Key, out Chunk chunk))
                {
                    m_Chunks[pair.Key] = chunk = new Chunk { Mesh = new Mesh { name = "Buildings" } };
                    chunk.Mesh.MarkDynamic();
                }

                m_Builder.Clear();
                foreach (var (building, site, progress) in pair.Value)
                {
                    float lowest = LowestGround(map, building.Footprint);
                    if (site) m_Builder.AddSite(building, progress, lowest);
                    else if (building.AssetKey != 0 && AssetModels.TryGet(building.AssetKey, out _))
                    {
                        // The model stands on the highest corner; a plinth fills the slope below it.
                        if (building.GroundLevel - lowest > 0.05f)
                            m_Builder.AddBox(building.Footprint, lowest, building.GroundLevel, BuildingMeshBuilder.Concrete);
                        float2 c = building.Footprint.Centre;
                        m_Models.Add((building.AssetKey, Matrix4x4.TRS(new Vector3(c.x, building.GroundLevel, c.y),
                            Quaternion.Euler(0f, AssetModels.YawOf(building.Footprint.Forward), 0f), Vector3.one)));
                    }
                    else m_Builder.AddBuilding(building, lowest);
                }

                m_Builder.ToMesh(chunk.Mesh);
                chunk.Used = true;
            }
        }

        static float LowestGround(TerrainMap map, in Rect2 footprint)
        {
            System.Span<float2> corners = stackalloc float2[4];
            footprint.Corners(corners);
            float lowest = float.MaxValue;
            foreach (float2 p in corners) lowest = math.min(lowest, map.HeightAt(p));
            return lowest;
        }

        static long ChunkKey(float2 p)
        {
            int2 c = (int2)math.floor(p / ChunkSize);
            return ((long)c.x << 32) ^ (uint)c.y;
        }
    }
}
