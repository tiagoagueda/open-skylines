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
    /// Draws the buildings, building sites and demolition sites. Meshes are
    /// grouped in square chunks of the map and rebuilt when a building is
    /// placed, finished or removed, and once a calendar day while there are
    /// sites (so frames rise and come down storey by storey, see
    /// <see cref="SiteStages"/>). Each frame it also turns the tower cranes'
    /// jibs and draws the site kit (cabins, plant, materials) from
    /// core.europe-construction. Reads simulation data, never writes it.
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
        readonly Dictionary<long, List<(Building building, SiteLook look)>> m_Groups =
            new Dictionary<long, List<(Building, SiteLook)>>();

        /// <summary>A tower crane's turning top: where its mast ends, which way it faces at rest, and how far the jib reaches.</summary>
        struct CraneTop
        {
            public Vector3 Top;
            public float RestYaw;
            public float Jib;
            public float Phase;
        }

        readonly List<CraneTop> m_Cranes = new List<CraneTop>();
        readonly List<(string fullId, Vector3 position, float yaw)> m_Kit = new List<(string, Vector3, float)>();
        Mesh m_Cube;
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

            // A unit box (1 m each way, base at the origin) for the cranes' moving parts.
            var cube = new BuildingMeshBuilder();
            cube.AddBox(new Rect2(float2.zero, new float2(0f, 1f), new float2(0.5f, 0.5f)), 0f, 1f, BuildingMeshBuilder.Crane, top: true, bottom: true);
            m_Cube = new Mesh { name = "Crane part" };
            cube.ToMesh(m_Cube);
        }

        void OnDestroy()
        {
            foreach (Chunk c in m_Chunks.Values) Destroy(c.Mesh);
            m_Chunks.Clear();
            if (m_Cube != null) Destroy(m_Cube);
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
            ModelPose pose = ModelPose.Standing(clock);
            foreach ((uint key, Matrix4x4 model) in m_Models)
            {
                AssetModels.Draw(key, model, pose);
            }

            // The site kit: cabins, plant and materials, when their package is loaded.
            foreach (var (fullId, position, yaw) in m_Kit)
            {
                AssetModels.Draw(fullId, position, yaw);
            }

            DrawCranes();

            // After dark, lit windows and shop fronts glow over the glass (the use comes from each building's uv2).
            Material glow = Core.Assets.LitWindows.GlowFor(Shader.GetGlobalFloat(DarknessId)) > 0.001f
                ? AssetModels.WindowGlow(Core.Assets.WindowUse.Home) : null;
            foreach (Chunk chunk in m_Chunks.Values)
            {
                if (!chunk.Used) continue;
                for (int s = 0; s < BuildingMeshBuilder.SlotCount; s++)
                {
                    Graphics.RenderMesh(new RenderParams(m_Materials[s]) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On, receiveShadows = true },
                        chunk.Mesh, s, Matrix4x4.identity);
                }

                if (glow == null) continue;
                var lit = new RenderParams(glow) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off, receiveShadows = false };
                Graphics.RenderMesh(lit, chunk.Mesh, BuildingMeshBuilder.Windows, Matrix4x4.identity);
                Graphics.RenderMesh(lit, chunk.Mesh, BuildingMeshBuilder.ShopFront, Matrix4x4.identity);
            }
        }

        static readonly int DarknessId = Shader.PropertyToID("_OsDarkness");

        /// <summary>
        /// Tower cranes slew back and forth over their sites, the trolley runs
        /// along the jib and the hook rises and falls. Presentation only: the
        /// motion follows the frame clock and changes nothing in the city.
        /// </summary>
        void DrawCranes()
        {
            if (m_Cranes.Count == 0) return;
            float t = Time.time;
            var rp = new RenderParams(m_Materials[BuildingMeshBuilder.Crane]) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On, receiveShadows = true };
            foreach (CraneTop c in m_Cranes)
            {
                float yaw = c.RestYaw + 70f * Mathf.Sin(t * 0.05f + c.Phase);
                Quaternion turn = Quaternion.Euler(0f, yaw, 0f);
                Vector3 along = turn * Vector3.forward;
                // Slewing ring and cab.
                Part(rp, c.Top, turn, new Vector3(2.2f, 1.2f, 2.2f));
                Part(rp, c.Top + Vector3.up * 1.2f + turn * new Vector3(1.4f, 0f, 0.8f), turn, new Vector3(1.6f, 2.2f, 1.6f));
                // Jib forward, counter-jib and its weights behind, the tower top above.
                Part(rp, c.Top + Vector3.up * 1.2f + along * (c.Jib * 0.5f), turn, new Vector3(1.2f, 1.4f, c.Jib));
                Part(rp, c.Top + Vector3.up * 1.2f - along * 6f, turn, new Vector3(1.2f, 1.0f, 12f));
                Part(rp, c.Top + Vector3.up * 0.4f - along * 10.5f, turn, new Vector3(2.4f, 2.0f, 3f));
                Part(rp, c.Top + Vector3.up * 1.2f, turn, new Vector3(0.9f, 6f, 0.9f));
                // Trolley and hook on its rope.
                float run = 6f + (c.Jib - 8f) * (0.5f + 0.45f * Mathf.Sin(t * 0.11f + c.Phase * 2f));
                float drop = (c.Top.y - 2f) * (0.25f + 0.2f * (1f + Mathf.Sin(t * 0.17f + c.Phase * 3f)));
                Vector3 trolley = c.Top + Vector3.up * 0.9f + along * run;
                Part(rp, trolley - Vector3.up * drop, turn, new Vector3(0.06f, drop, 0.06f));
                Part(rp, trolley - Vector3.up * (drop + 0.8f), turn, new Vector3(0.7f, 0.8f, 0.7f));
            }
        }

        void Part(in RenderParams rp, Vector3 baseCentre, Quaternion turn, Vector3 size) =>
            Graphics.RenderMesh(rp, m_Cube, BuildingMeshBuilder.Crane, Matrix4x4.TRS(baseCentre, turn, size));

        static float Height(TerrainMap map, float2 p, float fallback) => map != null ? map.HeightAt(p) : fallback;

        /// <summary>
        /// Lays out the site kit for one site: cabins in the roomiest gap
        /// between the footprint and the plot edge, plant where it works.
        /// The same site always gets the same layout.
        /// </summary>
        void AddKit(in Building b, in SiteLook look, TerrainMap map)
        {
            Rect2 f = b.Footprint, plot = b.Plot;
            float yaw = AssetModels.YawOf(f.Forward);
            float2 rel = f.Centre - plot.Centre;
            float2 local = new float2(math.dot(rel, plot.Right), math.dot(rel, plot.Forward));
            float ground = b.GroundLevel; // local functions cannot capture the in parameter
            // Room between the footprint and the plot edge on each side: front, back, right, left.
            float front = plot.HalfSize.y - (local.y + f.HalfSize.y), back = plot.HalfSize.y + (local.y - f.HalfSize.y);
            float right = plot.HalfSize.x - (local.x + f.HalfSize.x), left = plot.HalfSize.x + (local.x - f.HalfSize.x);

            void Put(string id, float2 p, float turn)
            {
                m_Kit.Add(($"{SiteStages.KitPackage}/{id}", new Vector3(p.x, Height(map, p, ground), p.y), yaw + turn));
            }

            // Cabins stand along the front if there is room, else the back, else just outside the footprint's side.
            bool atFront = front >= 3.4f || front >= back;
            float gap = atFront ? front : back;
            float along = atFront ? f.HalfSize.y + math.max(1.6f, gap * 0.5f) : -f.HalfSize.y - math.max(1.6f, gap * 0.5f);
            float x0 = -f.HalfSize.x + 3.2f;
            for (int i = 0; i < look.Cabins; i++)
            {
                Put(SiteStages.Cabin, f.Point(new float2(x0 + i * 6.4f, along)), 90f);
            }

            Put(SiteStages.Toilet, f.Point(new float2(x0 + look.Cabins * 6.4f - 2f, along)), 0f);

            float side = math.max(right, left);
            float sx = right >= left ? f.HalfSize.x + math.max(2f, side * 0.5f) : -f.HalfSize.x - math.max(2f, side * 0.5f);
            if (look.Skip) Put(SiteStages.SkipAsset, f.Point(new float2(sx, f.HalfSize.y * 0.5f)), 0f);
            if (look.Materials)
            {
                Put(SiteStages.Bricks, f.Point(new float2(sx, -f.HalfSize.y * 0.1f)), 0f);
                Put(SiteStages.Rebar, f.Point(new float2(-sx, f.HalfSize.y * 0.4f)), 0f);
            }

            // Along the street, the lorry (9 m long) and the mobile crane (15 m) stay apart even on a narrow plot.
            float2 street = f.Point(new float2(math.max(f.HalfSize.x * 0.4f, 5.5f), f.HalfSize.y + math.max(3f, front * 0.5f)));
            if (look.MixerLorry) Put(SiteStages.MixerAsset, street, 90f);
            if (look.MobileCrane) Put(SiteStages.MobileCraneAsset, f.Point(new float2(-math.max(f.HalfSize.x * 0.5f, 8.5f), f.HalfSize.y + math.max(3.5f, front * 0.5f))), 90f);
            if (look.Excavator) Put(SiteStages.ExcavatorAsset, f.Point(new float2(-f.HalfSize.x * 0.3f, f.HalfSize.y * 0.2f)), 180f + (look.PhaseProgress * 120f % 90f));
            if (look.DemolitionExcavator) Put(SiteStages.DemolitionExcavatorAsset, f.Point(new float2(0f, f.HalfSize.y + 7f)), 180f);
        }

        void Rebuild(EntityManager em, in SimClock clock)
        {
            foreach (var list in m_Groups.Values) list.Clear();
            m_Models.Clear();
            m_Cranes.Clear();
            m_Kit.Clear();
            using NativeArray<Entity> entities = m_Buildings.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = m_Buildings.ToComponentDataArray<Building>(Allocator.Temp);
            BuildingCount = buildings.Length;
            SiteCount = 0;
            TerrainMap terrain = MapSession.Current;
            for (int i = 0; i < buildings.Length; i++)
            {
                Building b = buildings[i];
                SiteLook look;
                if (em.HasComponent<UnderConstruction>(entities[i]))
                {
                    look = SiteStages.Construction(b.SiteShape, em.GetComponentData<UnderConstruction>(entities[i]).Progress(clock.CalendarMs));
                }
                else if (em.HasComponent<UnderDemolition>(entities[i]))
                {
                    UnderDemolition work = em.GetComponentData<UnderDemolition>(entities[i]);
                    look = SiteStages.Demolition(b.SiteShape, work.Progress(clock.CalendarMs), work.StandingHeight);
                }
                else
                {
                    look = SiteStages.Construction(b.SiteShape, 1f);
                }

                bool site = look.Phase != SitePhase.Done || look.IsDemolition;
                if (site)
                {
                    SiteCount++;
                    AddKit(b, look, terrain);
                    if (look.TowerCrane)
                    {
                        float2 at = BuildingMeshBuilder.CraneBase(b.Footprint);
                        float reach = math.max(b.Footprint.HalfSize.x, b.Footprint.HalfSize.y) * 2f + 8f;
                        m_Cranes.Add(new CraneTop
                        {
                            Top = new Vector3(at.x, b.GroundLevel + look.CraneHeight, at.y),
                            RestYaw = AssetModels.YawOf(-b.Footprint.Right),
                            Jib = math.clamp(reach, 25f, 70f),
                            Phase = (b.StyleSeed % 1000u) * 0.0063f,
                        });
                    }
                }

                long key = ChunkKey(b.Footprint.Centre);
                if (!m_Groups.TryGetValue(key, out var list)) m_Groups[key] = list = new List<(Building, SiteLook)>();
                list.Add((b, look));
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
                foreach (var (building, look) in pair.Value)
                {
                    float lowest = LowestGround(map, building.Footprint);
                    bool site = look.Phase != SitePhase.Done || look.IsDemolition;
                    if (site) m_Builder.AddSite(building, look, lowest);
                    if (!look.ShowBuilding) continue;
                    if (building.AssetKey != 0 && AssetModels.TryGet(building.AssetKey, out _))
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
