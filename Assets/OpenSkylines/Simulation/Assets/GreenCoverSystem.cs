using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Assets
{
    /// <summary>
    /// Keeps the map's tree cover and green space layers (<see cref="GreenCover"/>,
    /// issue #115) in step with what they are made from: rebuilt whenever a
    /// tree or green prop is placed or removed (<see cref="PlacedAssets.Version"/>),
    /// the land-use plan changes, the asset packages change or another map
    /// opens, and whenever a public service building (a park, issue #294) is
    /// put up or pulled down or the service types change, and when the forest
    /// stands grow or are laid out again (issue #311). Derived, never saved: a loaded game rebuilds them from its
    /// placed assets and plan. Consumers (heat island, land value, wellbeing)
    /// call <see cref="Update"/> first, or read them after <see cref="GreenCoverSystem"/>.
    /// </summary>
    public static class GreenCoverSession
    {
        static TerrainMap s_Map;
        static NumberLayer s_Trees, s_Green;
        static uint s_AssetsVersion;
        static uint s_ServicesVersion;
        static int s_ServiceTypesVersion = int.MinValue;
        static uint s_PlanRevision;
        static int s_CatalogGeneration = int.MinValue;
        static Core.Forestry.ForestStands s_Forest;
        static uint s_ForestRevision;

        /// <summary>Changes whenever the layers are rebuilt.</summary>
        public static uint Revision { get; private set; }

        /// <summary>Rebuilds the layers when any input changed since the last time; returns whether it did. Main thread.</summary>
        public static bool Update(EntityManager em)
        {
            if (!MapSession.HasMap) return false;
            TerrainMap map = MapSession.Current;
            NumberLayer trees = GreenCover.TreeCover(map.NumberLayers);
            NumberLayer green = GreenCover.GreenSpace(map.NumberLayers);
            CategoryLayer plan = map.LandUsePlan;
            uint version = PlacedAssets.Version(em);
            uint servicesVersion = Services.ServiceBuildings.Version(em);
            ServiceRegistry services = ServiceRegistry.Current;
            int serviceTypesVersion = services?.Version ?? 0;
            Core.Forestry.ForestStands forest = Zoning.ForestrySession.Current;
            uint forestRevision = forest?.Revision ?? 0u;
            if (map == s_Map && forest == s_Forest && forestRevision == s_ForestRevision && trees == s_Trees && green == s_Green && version == s_AssetsVersion
                && servicesVersion == s_ServicesVersion && serviceTypesVersion == s_ServiceTypesVersion
                && plan.Revision == s_PlanRevision && AssetCatalog.Generation == s_CatalogGeneration)
            {
                return false;
            }

            s_Map = map;
            s_Trees = trees;
            s_Green = green;
            s_AssetsVersion = version;
            s_ServicesVersion = servicesVersion;
            s_ServiceTypesVersion = serviceTypesVersion;
            s_PlanRevision = plan.Revision;
            s_CatalogGeneration = AssetCatalog.Generation;
            s_Forest = forest;
            s_ForestRevision = forestRevision;

            // By id, so every machine adds them in the same order.
            List<PlacedAsset> placed = PlacedAssets.All(em);
            var sources = new List<GreenCover.Source>();
            AssetCatalog catalog = AssetCatalog.Current;
            foreach (PlacedAsset a in placed)
            {
                GreenCover.Source? s = GreenCover.SourceOf(catalog.Find(a.AssetKey)?.Definition, a.Position.x, a.Position.y, a.Yaw);
                if (s.HasValue) sources.Add(s.Value);
            }

            // Then the public service buildings, by id: parks, squares and playgrounds
            // count their grounds' green-space per cent (open or closed: the grass stays).
            foreach (Services.ServiceBuilding b in Services.ServiceBuildings.All(em))
            {
                ServiceType type = services?.Find(b.TypeKey);
                int percent = type?.PointsOf(ServiceEffects.GreenSpace) ?? 0;
                GreenCover.Source? s = GreenCover.ServiceSource(catalog.Find(b.AssetKey)?.Definition, b.Position.x, b.Position.y, b.Yaw, percent);
                if (s.HasValue) sources.Add(s.Value);
            }

            // The forest stands' canopy on natural and protected land, as the trees grow and are felled (issue #311).
            GreenCover.Rebuild(trees, green, (x, z) => plan.At(new float2(x, z)), sources, forest != null && forest.Seeded ? forest.CanopyAt : null);
            Revision++;
            return true;
        }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Map = null;
            s_Trees = null;
            s_Green = null;
            s_AssetsVersion = 0;
            s_ServicesVersion = 0;
            s_ServiceTypesVersion = int.MinValue;
            s_PlanRevision = 0;
            s_CatalogGeneration = int.MinValue;
            s_Forest = null;
            s_ForestRevision = 0;
        }
    }

    /// <summary>Rebuilds the tree cover and green space after the tick's commands, when their inputs changed (<see cref="GreenCoverSession"/>).</summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    public partial class GreenCoverSystem : SystemBase
    {
        protected override void OnUpdate() => GreenCoverSession.Update(EntityManager);
    }
}
