using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Simulation.Services;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.Presentation.Traffic
{
    /// <summary>
    /// Draws the service helicopters (issue #221, docs/design/SERVICES.md
    /// "Helicopters and heliports"): every vehicle out whose type flies
    /// (<see cref="ServiceVehicles.Flies"/>), on its heliport's pad while the
    /// crew launches, in the air along its <see cref="ServiceFlight"/> path,
    /// and landed beside the call while on site. The model is the type's
    /// vehicle asset, else any air vehicle of its kind; nothing is drawn
    /// while none is loaded. Ground vehicles are the traffic presenter's.
    /// Reads the simulation only.
    /// </summary>
    public sealed class ServiceFlightPresenter : MonoBehaviour
    {
        /// <summary>The heliports' pads stand this far above the ground (Tools/assets/europe_services.py, "heliport").</summary>
        const float PadHeight = 0.34f;

        World m_ClockWorld;
        EntityQuery m_Clock;
        readonly Dictionary<string, CatalogAsset> m_Models = new Dictionary<string, CatalogAsset>();
        int m_ModelsFor = -1;

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated || !MapSession.HasMap) return;
            ServiceDispatcher dispatcher = ServiceDispatchSystem.Of(world);
            if (dispatcher == null || dispatcher.VehiclesOut == 0) return;
            if (m_ClockWorld != world)
            {
                m_ClockWorld = world;
                m_Clock = world.EntityManager.CreateEntityQuery(typeof(SimClock));
            }

            if (!m_Clock.TryGetSingleton(out SimClock clock)) return;
            if (m_ModelsFor != AssetCatalog.Generation)
            {
                m_Models.Clear();
                m_ModelsFor = AssetCatalog.Generation;
            }

            ModelPose standing = ModelPose.Standing(clock);
            foreach (ServiceVehicle v in dispatcher.Vehicles)
            {
                ServiceVehicles spec = dispatcher.Registry.Find(v.TypeId)?.Vehicles;
                if (!ServiceFlight.TryPose(v, spec, clock.Tick, out ServiceFlight.Pose pose)) continue;
                CatalogAsset model = ModelOf(spec);
                if (model == null) continue;
                float y = MapSession.GroundHeight(pose.X, pose.Z) + pose.Height;
                if (!pose.Airborne && pose.X == v.HomeX && pose.Z == v.HomeZ) y += PadHeight;
                Quaternion turn = Quaternion.Euler(-pose.Pitch * Mathf.Rad2Deg, pose.Yaw * Mathf.Rad2Deg, 0f);
                AssetModels.Draw(model.Key, Matrix4x4.TRS(new Vector3(pose.X, y, pose.Z), turn, Vector3.one), standing);
            }
        }

        /// <summary>The type's own model (<see cref="ServiceVehicles.Asset"/>), else the first air vehicle of its kind; cached per catalog.</summary>
        CatalogAsset ModelOf(ServiceVehicles spec)
        {
            string key = spec.Asset + "|" + spec.Kind;
            if (m_Models.TryGetValue(key, out CatalogAsset found)) return found;
            AssetCatalog catalog = AssetCatalog.Current;
            CatalogAsset model = catalog?.Find(spec.Asset);
            if (model == null && catalog != null)
            {
                List<CatalogAsset> air = catalog.VehiclesFor(spec.Kind, VehicleMode.Air);
                if (air.Count > 0) model = air[0];
            }

            m_Models[key] = model;
            return model;
        }
    }
}
