using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Utilities;
using OpenSkylines.Simulation.Underground;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using Vector2 = System.Numerics.Vector2;

namespace OpenSkylines.Presentation.Underground
{
    /// <summary>
    /// What shows of an underground mall above ground (issue #572): its stair
    /// pavilions (<see cref="UndergroundMalls.Entrances"/>), the
    /// core.europe-transit mall-entrance model at each entrance (a glazed
    /// pavilion with its stair and escalator going down; a glazed box and a
    /// dark roof while it loads or without the pack); a flooded mall's have
    /// water standing in them, in a warning colour. The box below ground is
    /// drawn by the underground view.
    /// Rebuilt when the malls change; reads the simulation, never changes it.
    /// </summary>
    public sealed class MallPresenter : MonoBehaviour
    {
        const int Buckets = 3, Glass = 0, Roof = 1, Flooded = 2;
        const float RoofThickness = 0.4f;

        /// <summary>The pavilion's model, 5 m by 8 m by 3.5 m as <see cref="UndergroundMalls.EntranceWidth"/> and the rest.</summary>
        public const string EntranceModel = "core.europe-transit/mall-entrance";

        /// <summary>How deep the water stands in a flooded mall's pavilions, metres.</summary>
        const float FloodDepth = 0.35f;

        readonly ModelSet m_Models = new ModelSet();

        Mesh m_Mesh;
        Material[] m_Materials;
        readonly UtilityMeshBuilder m_Builder = new UtilityMeshBuilder(Buckets);
        int m_Shape;
        float m_NextLook;

        void Awake()
        {
            m_Mesh = new Mesh { name = "Mall entrances" };
            m_Materials = new[]
            {
                CityMaterials.Lit(new Color(0.55f, 0.7f, 0.78f), 0.8f),
                CityMaterials.Lit(new Color(0.22f, 0.24f, 0.26f)),
                CityMaterials.Lit(new Color(0.35f, 0.55f, 0.9f), 0.6f),
            };
        }

        void OnDestroy() => Destroy(m_Mesh);

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated || !MapSession.HasMap) return;

            if (Time.unscaledTime >= m_NextLook)
            {
                m_NextLook = Time.unscaledTime + 0.5f;
                Rebuild(world.EntityManager);
            }

            if (m_Shape == 0) return;
            m_Models.Draw();
            for (int i = 0; i < Buckets; i++)
            {
                Graphics.RenderMesh(new RenderParams(m_Materials[i]), m_Mesh, i, Matrix4x4.identity);
            }
        }

        void Rebuild(EntityManager em)
        {
            List<(Entity entity, UndergroundMall mall)> malls = UndergroundMallEditor.Malls(em);
            int shape = 17;
            var flooded = new bool[malls.Count];
            for (int i = 0; i < malls.Count; i++)
            {
                UndergroundMall m = malls[i].mall;
                MallType type = UndergroundMalls.Type(m.Type.ToString());
                flooded[i] = type != null && UndergroundMallEditor.IsFlooded(type, m);
                shape = shape * 31 + m.Position.GetHashCode();
                shape = shape * 31 + m.Yaw.GetHashCode();
                shape = shape * 31 + m.Type.GetHashCode();
                shape = shape * 31 + (flooded[i] ? 1 : 0);
            }

            uint model = AssetCatalog.Current?.Find(EntranceModel)?.Key ?? 0;
            bool loaded = model != 0 && AssetModels.TryGet(model, out _);
            shape = shape * 31 + (loaded ? (int)model : 0);
            shape = malls.Count == 0 ? 0 : shape;
            if (shape == m_Shape) return;
            m_Shape = shape;

            m_Builder.Clear();
            m_Models.Clear();
            for (int i = 0; i < malls.Count; i++)
            {
                UndergroundMall m = malls[i].mall;
                MallType type = UndergroundMalls.Type(m.Type.ToString());
                if (type == null) continue;
                float2 forward = m.Forward;
                List<Vector2> entrances = UndergroundMalls.Entrances(type, m.Position.x, m.Position.z, new Vector2(forward.x, forward.y));
                for (int k = 0; k < entrances.Count; k++)
                {
                    float yaw = k < 2 ? m.Yaw : m.Yaw + math.PI * 0.5f;
                    var at = new float3(entrances[k].X, 0f, entrances[k].Y);
                    float ground = MapSession.GroundHeight(at.x, at.z);
                    if (loaded)
                    {
                        m_Models.Add(model, Matrix4x4.TRS(new Vector3(at.x, ground, at.z), Quaternion.Euler(0f, math.degrees(yaw), 0f), Vector3.one));
                        if (flooded[i])
                        {
                            m_Builder.AddBoxAt(Flooded, at, ground + 0.05f, yaw,
                                new float3(UndergroundMalls.EntranceWidth - 0.2f, FloodDepth, UndergroundMalls.EntranceDepth - 0.2f));
                        }

                        continue;
                    }

                    m_Builder.AddBoxAt(flooded[i] ? Flooded : Glass, at, ground, yaw,
                        new float3(UndergroundMalls.EntranceWidth, UndergroundMalls.EntranceHeight - RoofThickness, UndergroundMalls.EntranceDepth));
                    m_Builder.AddBoxAt(Roof, at, ground + UndergroundMalls.EntranceHeight - RoofThickness, yaw,
                        new float3(UndergroundMalls.EntranceWidth + 0.6f, RoofThickness, UndergroundMalls.EntranceDepth + 0.6f));
                }
            }

            m_Builder.ToMesh(m_Mesh);
        }
    }
}
