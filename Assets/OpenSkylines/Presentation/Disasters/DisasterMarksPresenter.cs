using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Simulation.Disasters;
using OpenSkylines.Simulation.Roads;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Disasters
{
    /// <summary>
    /// What disasters leave in the open, drawn where the simulation keeps it (#580):
    /// <list type="bullet">
    /// <item>molten lava (<see cref="LavaField"/>): each cell still flowing glows,
    /// orange where it is thick, deep red where it is thinning and crusting over;</item>
    /// <item>flames on every cell a wildfire is burning (<see cref="Wildfires.Cells"/>),
    /// tongues of fire flickering with the frame clock, taller on a fresh fire;</item>
    /// <item>trees thrown across roads a disaster blocked (<see cref="RoadBlocks"/>,
    /// road works of <see cref="RoadWorksKind.DebrisClearance"/>), lying across the
    /// carriageway until they are cleared; none where lava set on the road.</item>
    /// </list>
    /// Also the outline of each warned disaster's area (#766).
    /// Downed power lines are drawn by the utility view. Presentation only.
    /// </summary>
    public sealed class DisasterMarksPresenter : MonoBehaviour
    {
        /// <summary>The tree drawn fallen across a blocked road.</summary>
        public const string FallenTreeModel = "core.europe-starter/tree-plane";

        /// <summary>Molten lava thicker than this glows bright, metres; thinner, it is crusting over; under the least, it is not drawn.</summary>
        const float HotLavaM = 1f, LeastLavaM = 0.05f;

        /// <summary>Flame tongues on each burning cell, and their tallest, metres.</summary>
        const int Tongues = 3;
        const float FlameHeight = 6f;

        /// <summary>How far apart fallen trees lie along a blocked road, metres.</summary>
        const float TreeSpacing = 35f;

        static readonly Color HotLava = new(1f, 0.45f, 0.08f), CoolingLava = new(0.55f, 0.08f, 0.03f), FlameOrange = new(1f, 0.42f, 0.05f), FlameYellow = new(1f, 0.82f, 0.25f);

        readonly List<Matrix4x4> m_Hot = new(), m_Cooling = new(), m_Orange = new(), m_Yellow = new();
        readonly Matrix4x4[] m_Buffer = new Matrix4x4[1023];
        readonly ModelSet m_Trees = new();
        readonly List<Matrix4x4> m_Warned = new();
        readonly List<WarningCountdown> m_Countdowns = new();
        Mesh m_Cube;
        float m_NextLava, m_NextRoads, m_NextWarnings;
        World m_World;
        EntityQuery m_Works;

        void Awake() => m_Cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");

        void LateUpdate()
        {
            if (!MapSession.HasMap) return;
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return;
            if (world != m_World)
            {
                m_World = world;
                m_Works = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<RoadWorks>(), ComponentType.ReadOnly<RoadSegment>());
            }

            // Lava moves a cell in minutes; the blocked roads change by the day: looked at again a few times a second, or once a second.
            if (Time.unscaledTime >= m_NextLava)
            {
                m_NextLava = Time.unscaledTime + 0.5f;
                BuildLava();
            }

            if (Time.unscaledTime >= m_NextRoads)
            {
                m_NextRoads = Time.unscaledTime + 1f;
                BuildFallenTrees(world.EntityManager);
            }

            if (Time.unscaledTime >= m_NextWarnings)
            {
                m_NextWarnings = Time.unscaledTime + 0.5f;
                BuildWarningAreas(world.EntityManager);
            }

            Render(m_Warned, AreaOutline.Orange, false);
            BuildFlames();
            m_Trees.Draw();
            Render(m_Hot, HotLava, false);
            Render(m_Cooling, CoolingLava, false);
            Render(m_Orange, FlameOrange, false);
            Render(m_Yellow, FlameYellow, false);
        }

        void BuildLava()
        {
            m_Hot.Clear();
            m_Cooling.Clear();
            foreach (Disaster d in VolcanoSession.Active())
            {
                LavaField lava = (d.Data as VolcanoEruption)?.Lava;
                if (lava == null || lava.MaxI < lava.MinI) continue;
                for (int j = math.max(0, lava.MinJ); j <= math.min(LavaField.Size - 1, lava.MaxJ); j++)
                {
                    for (int i = math.max(0, lava.MinI); i <= math.min(LavaField.Size - 1, lava.MaxI); i++)
                    {
                        float molten = lava.MoltenOf(i, j);
                        if (molten < LeastLavaM) continue;
                        float x = lava.OriginX + (i + 0.5f) * LavaField.CellM, z = lava.OriginZ + (j + 0.5f) * LavaField.CellM;
                        float y = MapSession.GroundHeight(x, z);
                        (molten >= HotLavaM ? m_Hot : m_Cooling).Add(Matrix4x4.TRS(new Vector3(x, y + 0.08f, z), Quaternion.identity,
                            new Vector3(LavaField.CellM, 0.2f, LavaField.CellM)));
                    }
                }
            }
        }

        void BuildFlames()
        {
            m_Orange.Clear();
            m_Yellow.Clear();
            Wildfires fires = WildfireSession.Current;
            if (fires == null || fires.BurningCount == 0) return;
            float t = Time.time;
            float spread = FireRisk.CellMetres * 0.3f;
            foreach (WildfireCell c in fires.Cells)
            {
                if (c.Out) continue;
                float ground = MapSession.GroundHeight(c.X, c.Z);
                // A fire just caught burns tallest; one burning a long while dies down.
                float vigour = math.clamp(1.2f - c.BurnSeconds / 7200f, 0.35f, 1f);
                for (int k = 0; k < Tongues; k++)
                {
                    float seed = c.I * 0.37f + c.J * 0.71f + k * 2.1f;
                    float flicker = 0.75f + 0.25f * math.sin(t * (5f + k) + seed * 3f);
                    float h = FlameHeight * vigour * flicker * (k == 0 ? 1f : 0.7f);
                    var at = new Vector3(c.X + math.sin(seed * 5f) * spread, ground + h * 0.5f, c.Z + math.cos(seed * 7f) * spread);
                    Quaternion turn = Quaternion.Euler(0f, seed * 57.3f, 0f);
                    m_Orange.Add(Matrix4x4.TRS(at, turn, new Vector3(2.2f, h, 2.2f)));
                    m_Yellow.Add(Matrix4x4.TRS(at - new Vector3(0f, h * 0.2f, 0f), turn, new Vector3(1.2f, h * 0.6f, 1.2f)));
                }
            }
        }

        /// <summary>
        /// The outline of every warned area still to be reached (#766,
        /// <see cref="WarningCountdowns"/>), following the ground; the part
        /// beyond the map is left out. Its name and countdown are the HUD's.
        /// </summary>
        void BuildWarningAreas(EntityManager em)
        {
            m_Warned.Clear();
            SimClock clock = DisasterDamage.Clock(em);
            WarningCountdowns.Collect(WarningSession.Centre.Active, clock.CalendarMs, (long)(clock.MovementSeconds * 1000d), m_Countdowns);
            foreach (WarningCountdown area in m_Countdowns) AreaOutline.Add(m_Warned, area.X, area.Z, area.RadiusM);
        }

        void BuildFallenTrees(EntityManager em)
        {
            m_Trees.Clear();
            uint tree = AssetCatalog.Current?.Find(FallenTreeModel)?.Key ?? 0;
            if (tree == 0) return;
            using NativeArray<Entity> entities = m_Works.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadWorks> works = m_Works.ToComponentDataArray<RoadWorks>(Allocator.Temp);
            for (int n = 0; n < entities.Length; n++)
            {
                if (works[n].Kind != RoadWorksKind.DebrisClearance) continue;
                RoadSegment s = em.GetComponentData<RoadSegment>(entities[n]);
                Bezier3 curve = s.TrimmedCurve;
                CrossSection section = SegmentCrossSection.Read(em, entities[n]);
                float half = section != null ? section.HalfWidth : 4f;
                float length = math.max(1f, curve.Length());
                int count = math.max(1, (int)math.floor(length / TreeSpacing));
                for (int k = 0; k < count; k++)
                {
                    float u = (k + 0.5f) / count;
                    float3 p = curve.Position(u);
                    // Lava set on the road blocks it too: no trees there.
                    if (LavaAt(p.x, p.z)) continue;
                    float3 right = curve.Right(u);
                    // Fallen from one side of the road across it, its crown over the far side.
                    float side = ((entities[n].Index + k) & 1) == 0 ? 1f : -1f;
                    float3 trunkFoot = p + right * (side * (half + 1f));
                    trunkFoot.y = MapSession.GroundHeight(trunkFoot.x, trunkFoot.z);
                    float3 across = -right * side;
                    float yaw = AssetModels.YawOf(math.normalizesafe(across.xz)) + (k % 3 - 1) * 12f;
                    // Lying: the tree's up (+Y) turned along the road surface, across it.
                    Matrix4x4 world = Matrix4x4.TRS(trunkFoot + new float3(0f, 0.4f, 0f), Quaternion.Euler(0f, yaw, 0f) * Quaternion.Euler(90f, 0f, 0f), Vector3.one);
                    m_Trees.Add(tree, world);
                }
            }
        }

        static bool LavaAt(float x, float z)
        {
            foreach (Disaster d in VolcanoSession.Active())
            {
                LavaField lava = (d.Data as VolcanoEruption)?.Lava;
                if (lava != null && lava.CellOf(x, z, out int i, out int j) && lava.ThicknessOf(i, j) > 0.01f) return true;
            }

            return false;
        }

        void Render(List<Matrix4x4> matrices, Color color, bool shadows) => AreaOutline.Draw(m_Cube, matrices, m_Buffer, color, shadows);
    }

    /// <summary>
    /// The outline of a disaster's area on the map (a warned one's, #766; the
    /// reach under god mode's pointer, #820): short orange bars round the
    /// circle, each a little above the ground, or above the water where there
    /// is water, so it shows over hills, rivers and the sea. The part beyond
    /// the map is left out.
    /// </summary>
    public static class AreaOutline
    {
        public static readonly Color Orange = new(1f, 0.6f, 0.1f);

        /// <summary>How far above the ground or water the bars lie, and the longest one wanted, metres.</summary>
        const float Lift = 2f, SegmentM = 40f;

        /// <summary>Adds the bars of a circle's outline (instances of a unit cube).</summary>
        public static void Add(List<Matrix4x4> into, float x, float z, float radiusM)
        {
            TerrainMap map = MapSession.Current;
            if (map == null || !(radiusM > 0f)) return;
            float halfWidth = map.Definition.Width / 2f, halfLength = map.Definition.Length / 2f;
            int sides = math.clamp((int)(2f * math.PI * radiusM / SegmentM), 48, 1023);
            float width = math.clamp(radiusM * 0.012f, 4f, 30f);
            for (int k = 0; k < sides; k++)
            {
                float a0 = 2f * math.PI * k / sides, a1 = 2f * math.PI * (k + 1) / sides;
                var from = new Vector3(x + math.cos(a0) * radiusM, 0f, z + math.sin(a0) * radiusM);
                var to = new Vector3(x + math.cos(a1) * radiusM, 0f, z + math.sin(a1) * radiusM);
                if (math.abs(from.x) > halfWidth || math.abs(from.z) > halfLength || math.abs(to.x) > halfWidth || math.abs(to.z) > halfLength) continue;
                from.y = Top(map, from.x, from.z) + Lift;
                to.y = Top(map, to.x, to.z) + Lift;
                Vector3 along = to - from;
                float length = along.magnitude;
                if (length < 0.01f) continue;
                into.Add(Matrix4x4.TRS((from + to) * 0.5f, Quaternion.LookRotation(along / length), new Vector3(width, 1f, length)));
            }
        }

        /// <summary>The ground, or the water's surface over it.</summary>
        static float Top(TerrainMap map, float x, float z)
        {
            float ground = map.HeightAt(new float2(x, z));
            float water = map.WaterSurfaceAt(new float2(x, z));
            return float.IsNaN(water) ? ground : math.max(ground, water);
        }

        /// <summary>Draws instances of a cube in one flat colour, through <paramref name="buffer"/> (1023 long).</summary>
        public static void Draw(Mesh cube, List<Matrix4x4> matrices, Matrix4x4[] buffer, Color color, bool shadows = false)
        {
            if (matrices.Count == 0 || cube == null) return;
            var parameters = new RenderParams(CityMaterials.Unlit(color))
            {
                shadowCastingMode = shadows ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.Off,
                receiveShadows = false,
            };
            for (int start = 0; start < matrices.Count; start += buffer.Length)
            {
                int count = Mathf.Min(buffer.Length, matrices.Count - start);
                matrices.CopyTo(start, buffer, 0, count);
                parameters.worldBounds = InstanceBounds.Of(cube, buffer, 0, count);
                GraphicsGuard.RenderMeshInstanced(parameters, cube, 0, buffer, count);
            }
        }
    }
}
