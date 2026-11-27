using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Services;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Puts up a public service building (docs/design/SERVICES.md): a type
    /// from <see cref="ServiceRegistry"/>, named by its id or by one of its
    /// assets ("package/asset"), at a map position (x, z) with a heading in
    /// degrees clockwise from north. The municipality pays the type's build
    /// cost (not in the scenario editor); its upkeep goes on the budget from
    /// the next tick. Refused, with <see cref="Reason"/>, for an unknown
    /// service, a point off the map or a city that cannot afford it. The
    /// placement tool (issue #278) issues this. Needs
    /// <c>services.build</c>, or <c>state.services</c> for a service the
    /// ruleset gives the state (<see cref="ServiceOwnership"/>, issue #282).
    /// </summary>
    public sealed class PlaceServiceBuildingCommand : ISimCommand, IGovernedCommand
    {
        /// <summary>A service type id, or an asset's full id.</summary>
        public readonly string Service;
        public readonly float2 Position;
        public readonly float Yaw;
        public readonly bool Editor;

        /// <summary>The new building's id, 0 when refused.</summary>
        public int Placed { get; private set; }

        /// <summary>Why it was refused (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Reason { get; private set; }

        public long CostCents { get; private set; }

        public PlaceServiceBuildingCommand(string service, float2 position, float yaw = 0f)
            : this(service, position, yaw, GameSession.IsScenarioEditor)
        {
        }

        public PlaceServiceBuildingCommand(string service, float2 position, float yaw, bool editor)
        {
            Service = service;
            Position = math.round(position * 100f) / 100f;
            Yaw = yaw;
            Editor = editor;
        }

        public string Permission => ServiceOwnership.BuildPermission(ServiceRegistry.Current.Find(Service) ?? ServiceRegistry.Current.ForAsset(Service));

        public void Apply(EntityManager entityManager, ulong tick)
        {
            ServiceRegistry registry = ServiceRegistry.Current;
            ServiceType type = registry.Find(Service) ?? registry.ForAsset(Service);
            if (type == null)
            {
                Reason = Translations.Mark("There is no such public service.");
                return;
            }

            if (!Editor && !ServiceOwnership.PlayerRuns(type.CategoryId))
            {
                Reason = Translations.Mark("The state runs this service.");
                return;
            }

            if (MapSession.HasMap)
            {
                float2 min = MapSession.Current.Definition.Min, max = MapSession.Current.Definition.Max;
                if (Position.x < min.x || Position.y < min.y || Position.x > max.x || Position.y > max.y)
                {
                    Reason = Translations.Mark("That is off the map.");
                    return;
                }

                // Protected areas (issue #118): the scenario editor may build anywhere.
                Reason = Core.Terrain.Layers.ProtectedAreas.BuildingRefusal(MapSession.Current, Position, Core.Terrain.Layers.ProtectedBuilding.PublicService, Editor);
                if (Reason != null) return;
            }

            MunicipalBudget budget = EconomySession.Current?.Budget;
            // The city pays its share only: nothing for a state-run or private service (god mode too).
            long cost = Editor ? 0 : ServiceOwnership.CityCost(type.CategoryId, type.BuildCostCents);
            if (budget != null && cost > 0 && !budget.CanAfford(cost))
            {
                Reason = Translations.Mark("The city cannot afford it.");
                return;
            }

            CatalogAsset asset = AssetCatalog.Current?.Find(Service);
            if (asset == null && type.AssetIds.Count > 0) asset = AssetCatalog.Current?.Find(type.AssetIds[0]);
            using (EntityQuery q = entityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>()))
            {
                int today = q.TryGetSingleton(out SimClock clock) ? (int)clock.DayNumber : 0;
                Placed = ServiceBuildings.Place(entityManager, type, asset?.Key ?? 0u, Position, Yaw, today);
            }

            if (budget != null && cost > 0)
            {
                CostCents = cost;
                budget.Pay("construction:services", cost);
                budget.ReportProject(cost, Departments.Services, type.CategoryId);
            }
        }
    }

    /// <summary>
    /// Pulls down a service building, by its id. Its clients go unserved until
    /// the next month's assignment. Needs <c>services.build</c> (<c>state.services</c>
    /// for a state-run service).
    /// </summary>
    public sealed class RemoveServiceBuildingCommand : ISimCommand, IWorldGovernedCommand
    {
        public readonly int Id;

        public bool Removed { get; private set; }

        public RemoveServiceBuildingCommand(int id) => Id = id;

        public string PermissionIn(EntityManager em) => ServiceOwnership.BuildPermission(ServiceCommandTypes.Of(em, Id));

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!ServiceCommandTypes.PlayerRuns(entityManager, Id)) return;
            Removed = ServiceBuildings.Remove(entityManager, Id);
        }
    }

    /// <summary>
    /// Opens or closes a service building, by its id. A closed one serves
    /// nobody and costs nothing. Running a service: needs <c>services.level</c>
    /// (<c>state.services</c> for a state-run service).
    /// </summary>
    public sealed class SetServiceBuildingOpenCommand : ISimCommand, IWorldGovernedCommand
    {
        public readonly int Id;
        public readonly bool Open;

        public bool Done { get; private set; }

        public SetServiceBuildingOpenCommand(int id, bool open)
        {
            Id = id;
            Open = open;
        }

        public string PermissionIn(EntityManager em) => ServiceOwnership.LevelPermission(ServiceCommandTypes.Of(em, Id)?.CategoryId);

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!ServiceCommandTypes.PlayerRuns(entityManager, Id)) return;
            Done = ServiceBuildings.SetOpen(entityManager, Id, Open);
        }
    }

    /// <summary>
    /// Sets a service category's service level (issue #282): the share of
    /// its buildings' staff the city pays for, 0 to 10 000 basis points
    /// (10 000, full service, by default). It scales the category's upkeep
    /// at once and its buildings' staffing, so their capacity and effects;
    /// the department's budget level applies on top. Needs
    /// <c>services.level</c>, or <c>state.services</c> for a state-run
    /// service. Refused, with <see cref="Reason"/>, for an unknown category.
    /// </summary>
    public sealed class SetServiceLevelCommand : ISimCommand, IGovernedCommand
    {
        public readonly string Category;
        public readonly int LevelBp;

        public bool Done { get; private set; }

        /// <summary>Why it was refused (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Reason { get; private set; }

        public SetServiceLevelCommand(string category, int levelBp)
        {
            Category = category;
            LevelBp = math.clamp(levelBp, 0, ServiceLevels.FullBp);
        }

        public string Permission => ServiceOwnership.LevelPermission(Category);

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (ServiceRegistry.Current.FindCategory(Category) == null)
            {
                Reason = Translations.Mark("There is no such public service.");
                return;
            }

            if (!ServiceOwnership.PlayerRuns(Category))
            {
                Reason = Translations.Mark("The state runs this service.");
                return;
            }

            ServiceLevelStore.Set(entityManager, Category, LevelBp);
            Done = true;
        }
    }

    /// <summary>What the service commands acting on a building by id look up.</summary>
    static class ServiceCommandTypes
    {
        /// <summary>The type of the building with that id, or null.</summary>
        public static ServiceType Of(EntityManager em, int id) =>
            ServiceBuildings.TryFind(em, id, out _, out ServiceBuilding b) ? ServiceRegistry.Current.Find(b.TypeKey) : null;

        /// <summary>False for a state-run service outside god mode (checked even without governance).</summary>
        public static bool PlayerRuns(EntityManager em, int id) => GameSession.IsScenarioEditor || ServiceOwnership.PlayerRuns(Of(em, id)?.CategoryId);
    }
}
