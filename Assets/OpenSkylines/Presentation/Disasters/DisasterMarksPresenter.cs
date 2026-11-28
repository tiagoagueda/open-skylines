using System.Collections.Generic;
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
        Mesh m_Cube;
        float m_NextLava, m_NextRoads;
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

        void Render(List<Matrix4x4> matrices, Color color, bool shadows)
        {
            if (matrices.Count == 0 || m_Cube == null) return;
            var parameters = new RenderParams(CityMaterials.Unlit(color))
            {
                shadowCastingMode = shadows ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.Off,
                receiveShadows = false,
            };
            for (int start = 0; start < matrices.Count; start += m_Buffer.Length)
            {
                int count = Mathf.Min(m_Buffer.Length, matrices.Count - start);
                matrices.CopyTo(start, m_Buffer, 0, count);
                parameters.worldBounds = InstanceBounds.Of(m_Cube, m_Buffer, 0, count);
                GraphicsGuard.RenderMeshInstanced(parameters, m_Cube, 0, m_Buffer, count);
            }
        }
    }
}
