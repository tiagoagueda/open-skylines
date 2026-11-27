using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// Connects the city's buildings to the utility networks: every finished
    /// building is a <see cref="UtilityConsumer"/>, asking for power and water
    /// and letting out sewage and rain like the stand-in demand blocks do, and
    /// gets a <see cref="UtilityService"/> each solve. A building under
    /// construction asks for nothing yet; one being demolished stops.
    /// Derived from the building, so not saved: it is added again after a load.
    /// One consumer per building, by its main use: homes for housing, jobs
    /// for the rest (a block of flats over shops counts as its flats).
    /// What an outage does to the people inside goes through the
    /// <see cref="SanitationField"/>, like sewage backing up.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]
    [UpdateBefore(typeof(UtilitySystem))]
    public partial class BuildingConsumerSystem : SystemBase
    {
        EntityQuery m_Unconnected, m_Demolishing;

        protected override void OnCreate()
        {
            m_Unconnected = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>() },
                None = new[]
                {
                    ComponentType.ReadOnly<UtilityConsumer>(), ComponentType.ReadOnly<UnderConstruction>(),
                    ComponentType.ReadOnly<UnderDemolition>(),
                },
            });
            m_Demolishing = GetEntityQuery(ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<UnderDemolition>(), ComponentType.ReadOnly<UtilityConsumer>());
        }

        protected override void OnUpdate()
        {
            if (!m_Demolishing.IsEmpty)
            {
                EntityManager.RemoveComponent<UtilityConsumer>(m_Demolishing);
            }

            if (m_Unconnected.IsEmpty)
            {
                return;
            }

            using NativeArray<Entity> entities = m_Unconnected.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = m_Unconnected.ToComponentDataArray<Building>(Allocator.Temp);
            AssetCatalog catalog = AssetCatalog.Current;
            for (int i = 0; i < entities.Length; i++)
            {
                Building b = buildings[i];
                CatalogAsset asset = b.AssetKey != 0 ? catalog?.Find(b.AssetKey) : null;
                UtilityConsumer c = ConsumerOf(b, asset != null && asset.Definition.Type == BuildingType.Service);
                EntityManager.AddComponentData(entities[i], c);
                if (!EntityManager.HasComponent<UtilityService>(entities[i]))
                {
                    EntityManager.AddComponentData(entities[i], new UtilityService());
                }

                // Whether it was ever connected (saved with the building, so kept when it comes back from a save).
                if (!EntityManager.HasComponent<UtilityHookup>(entities[i]))
                {
                    EntityManager.AddComponentData(entities[i], new UtilityHookup());
                }
            }
        }

        /// <summary>What a building asks of the networks: its main use, its homes or jobs, its floors, at the middle of its footprint.</summary>
        public static UtilityConsumer ConsumerOf(in Building b, bool publicService)
        {
            ConsumerCategory category = publicService ? ConsumerCategory.Public : b.MainUse switch
            {
                BuildingUse.Housing => ConsumerCategory.Residential,
                BuildingUse.Shops => ConsumerCategory.Commercial,
                BuildingUse.Offices => ConsumerCategory.Commercial,
                _ => ConsumerCategory.Industrial,
            };
            int units = category == ConsumerCategory.Residential ? b.Homes : b.Jobs;
            // The plot's front edge touches the street (Forward points to it); without a plot, the building's own front.
            Rect2 lot = b.Plot.Area > 0f ? b.Plot : b.Footprint;
            float2 front = lot.Point(new float2(0f, lot.HalfSize.y));
            return new UtilityConsumer
            {
                Position = new float3(b.Footprint.Centre.x, b.GroundLevel, b.Footprint.Centre.y),
                Front = new float3(front.x, b.GroundLevel, front.y),
                HasFront = true,
                Category = category,
                Units = math.max(1, units),
                Floors = math.max(1, (int)b.Floors),
                // Public services (clinics, schools, the town hall) are cut last in a shortage.
                Priority = publicService ? 2 : 0,
            };
        }
    }
}
