using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Simulation.Disasters;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.Presentation.Disasters
{
    /// <summary>
    /// Draws god mode's giant monsters (issue #356, docs/design/DISASTERS.md
    /// "Giant-monster attack"): each active monster attack's creature
    /// (<see cref="MonsterKind.WalkOf"/>), its species' model
    /// (<see cref="MonsterSpecies.Asset"/>, core.creatures) standing on the
    /// ground where it walks, turned the way it faces, its legs swinging by
    /// the distance it has walked at its own stride. Below the sea it walks
    /// on the sea bed, so it rises out of the water as it comes ashore.
    /// Nothing is drawn while the model is not loaded. Reads the simulation only.
    /// </summary>
    public sealed class MonsterPresenter : MonoBehaviour
    {
        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated || !MapSession.HasMap) return;
            DisasterScheduler scheduler = DisasterSession.Scheduler;
            if (scheduler == null || scheduler.Active.Count == 0) return;
            AssetCatalog catalog = AssetCatalog.Current;
            if (catalog == null) return;

            foreach (Disaster d in scheduler.Active)
            {
                MonsterWalk walk = MonsterKind.WalkOf(d);
                if (walk == null || walk.Gone) continue;
                MonsterSpecies species = walk.Species;
                CatalogAsset model = catalog.Find(species.Asset);
                if (model == null) continue;

                // Its legs swing once a stride: the people's swing, scaled to its own stride.
                double travelled = species.StrideM > 0 ? walk.Travelled * ModelMotion.StrideMetres / species.StrideM : walk.Travelled;
                var pose = new ModelPose(travelled, 0f, 1f);
                float y = MapSession.GroundHeight(walk.X, walk.Z);
                AssetModels.Draw(model.Key, new Vector3(walk.X, y, walk.Z), walk.Yaw * Mathf.Rad2Deg, pose);
            }
        }
    }
}
