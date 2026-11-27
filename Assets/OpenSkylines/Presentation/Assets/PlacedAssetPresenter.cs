using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using System.Collections.Generic;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Assets;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.Presentation.Assets
{
    /// <summary>
    /// Draws the hand-placed assets (trees, street furniture) as their package
    /// models, standing on the ground. Reads the simulation only. Ground
    /// heights are taken again every half second, so props follow terraforming.
    /// </summary>
    public sealed class PlacedAssetPresenter : MonoBehaviour
    {
        const float RefreshSeconds = 0.5f;

        readonly List<(uint key, Matrix4x4 world)> m_Instances = new List<(uint, Matrix4x4)>();
        uint m_BuiltVersion = uint.MaxValue;
        TerrainMap m_BuiltMap;
        float m_NextRefresh;

        public int Count => m_Instances.Count;

        World m_ClockWorld;
        EntityQuery m_Clock;

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated || !MapSession.HasMap) return;
            EntityManager em = world.EntityManager;
            uint version = PlacedAssets.Version(em);
            if (version != m_BuiltVersion || MapSession.Current != m_BuiltMap || Time.unscaledTime >= m_NextRefresh)
            {
                Rebuild(em);
                m_BuiltVersion = version;
                m_BuiltMap = MapSession.Current;
                m_NextRefresh = Time.unscaledTime + RefreshSeconds;
            }

            // Swings, roundabouts, gates and sails move with the clock.
            if (m_ClockWorld != world)
            {
                m_ClockWorld = world;
                m_Clock = em.CreateEntityQuery(typeof(SimClock));
            }

            ModelPose pose = ModelPose.Standing(m_Clock.TryGetSingleton(out SimClock clock) ? clock : default);
            foreach ((uint key, Matrix4x4 m) in m_Instances)
            {
                AssetModels.Draw(key, m, pose);
            }
        }

        void Rebuild(EntityManager em)
        {
            m_Instances.Clear();
            foreach (PlacedAsset a in PlacedAssets.All(em))
            {
                // On the ground, but for a structure drawn in heights above sea level (a bridge, a viaduct).
                float y = StructureSpec.BaseHeight(AssetCatalog.Current?.Find(a.AssetKey)?.Definition,
                    MapSession.GroundHeight(a.Position.x, a.Position.y), MapSession.Current.Definition.SeaLevel);
                m_Instances.Add((a.AssetKey, Matrix4x4.TRS(new Vector3(a.Position.x, y, a.Position.y), Quaternion.Euler(0f, a.Yaw, 0f), Vector3.one)));
            }
        }
    }
}
