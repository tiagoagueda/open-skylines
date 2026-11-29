using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Setup;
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
    /// A service the ruleset lists as a contested project (issue #315, a
    /// landfill: <see cref="ContestedProjects"/>) goes to politics first and
    /// is built from its approved copy once enacted; the scenario editor and
    /// god mode skip it. Any other building the city pays for is public works
    /// (issue #323, <see cref="PublicWorks"/>): above the ruleset's tier for
    /// the mayor alone it is proposed the same way, by its cost.
    /// </summary>
    public sealed class PlaceServiceBuildingCommand : ISimCommand, IGovernedCommand, IProposalPayload, IPlacedCommand, IIssuedCommand
    {
        /// <summary>Who issued it (set by ApplyCommandsSystem): its proposal, when it goes to politics, is their party's (issue #546).</summary>
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        /// <summary>A service type id, or an asset's full id.</summary>
        public readonly string Service;
        public readonly float2 Position;
        public readonly float Yaw;
        [Net.RulesOnly] public readonly bool Editor;

        /// <summary>Politics approved it (the copy carried out once enacted): no consent asked again.</summary>
        [Net.RulesOnly] public readonly bool Approved;

        /// <summary>Politics took it as a contested project: nothing is built until it is approved.</summary>
        public bool Proposed { get; private set; }

        /// <summary>The new building's id, 0 when refused.</summary>
        public int Placed { get; private set; }

        /// <summary>Why it was refused (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Reason { get; private set; }

        public long CostCents { get; private set; }

        public PlaceServiceBuildingCommand(string service, float2 position, float yaw = 0f)
            : this(service, position, yaw, GameSession.IsScenarioEditor)
        {
        }

        public PlaceServiceBuildingCommand(string service, float2 position, float yaw, bool editor, bool approved = false)
        {
            Service = service;
            Position = math.round(position * 100f) / 100f;
            Yaw = yaw;
            Editor = editor;
            Approved = approved;
        }

        /// <summary>Where it goes: a territorial office builds only inside its district (issue #327).</summary>
        public System.Collections.Generic.IEnumerable<float2> PlacesIn(EntityManager em) => new[] { Position };

        /// <summary>The copy politics carries out once it approves the building.</summary>
        public PlaceServiceBuildingCommand AsApproved() => new PlaceServiceBuildingCommand(Service, Position, Yaw, Editor, approved: true);

        // Kept in saved games while its proposal is open.
        public string PayloadId => "services.building";

        public void WritePayload(System.IO.BinaryWriter o)
        {
            o.Write(Service ?? string.Empty);
            o.Write(Position.x);
            o.Write(Position.y);
            o.Write(Yaw);
            o.Write(Editor);
        }

        [ProposalPayloadReader("services.building")]
        static PlaceServiceBuildingCommand ReadPayload(System.IO.BinaryReader i)
        {
            string service = i.ReadString();
            var position = new float2(i.ReadSingle(), i.ReadSingle());
            float yaw = i.ReadSingle();
            return new PlaceServiceBuildingCommand(service, position, yaw, i.ReadBoolean(), approved: true);
        }

        /// <summary>The model a type is put up as: the asset named, else the type's first.</summary>
        CatalogAsset ModelOf(ServiceType type)
        {
            CatalogAsset asset = AssetCatalog.Current?.Find(Service);
            if (asset == null && type.AssetIds.Count > 0) asset = AssetCatalog.Current?.Find(type.AssetIds[0]);
            return asset;
        }

        /// <summary>Stand-in size of a type with no model, metres (as the service tool's <c>ServicePlacement.StandInSize</c>).</summary>
        const float StandInSize = 20f, StandInHeight = 8f;

        /// <summary>
        /// Why a service building of this model may not stand here for its
        /// height (issue #573): above a height limit, or too tall under a
        /// bridge, standing on the lowest ground under its corners as the
        /// service tool does; null when it fits.
        /// </summary>
        public static string HeightRefusal(EntityManager em, CatalogAsset asset, float2 position, float yawDegrees)
        {
            AssetDefinition d = asset?.Definition;
            bool sized = d != null && d.WidthMetres > 0 && d.DepthMetres > 0;
            float width = sized ? (float)d.WidthMetres : StandInSize, depth = sized ? (float)d.DepthMetres : StandInSize;
            float height = sized ? (float)math.max(3.0, d.HeightMetres) : StandInHeight;
            float yaw = math.radians(yawDegrees);
            var forward = new float2(math.sin(yaw), math.cos(yaw));
            var right = new float2(forward.y, -forward.x);
            var footprint = new Core.Zoning.Rect2(position, forward, new float2(width, depth) * 0.5f);
            float low = MapSession.GroundHeight(position.x, position.y);
            for (int c = 0; c < 4; c++)
            {
                float2 corner = position + right * (c % 2 == 0 ? -0.5f : 0.5f) * width + forward * (c < 2 ? -0.5f : 0.5f) * depth;
                low = math.min(low, MapSession.GroundHeight(corner.x, corner.y));
            }

            return Simulation.Roads.OverheadStructures.BuildingRefusal(em, footprint, low, height);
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

                // Height limits and bridges overhead (issues #119, #573): the model's own height, as the service tool checks it,
                // so a command from a script, a peer or the console cannot put a tower in an airport cone or a protected view.
                Reason = HeightRefusal(entityManager, ModelOf(type), Position, Yaw);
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

            // A contested project (issue #315) needs consent first; it is built from the approved copy once enacted.
            if (!Editor && !Approved && !GameSetup.Current.Has(Cheats.GodModeGovernment))
            {
                string project = ContestedProjects.OfService(type.Id);
                if (!ContestedProjects.Consent(project, () => ContestedProjects.Request(CommandSponsor.Of(this), project, type.Name,
                        type.BuildCostCents, Position.x, Position.y, 1_000, AsApproved()), out _))
                {
                    Proposed = true;
                    Reason = Translations.Mark("Proposed: a contested project, it is built once it is approved.");
                    return;
                }
            }

            // Public works over the mayor's own tier (issue #323): the ruleset's `works` approvals, by what the city pays.
            if (!Editor && !Approved && cost > 0 && !GameSetup.Current.Has(Cheats.GodModeGovernment) &&
                !ContestedProjects.Listed(ContestedProjects.OfService(type.Id)) &&
                !PublicWorks.Consent(cost, CommandSponsor.Of(this), () => PublicWorks.Request(CommandSponsor.Of(this), type.Name, cost, Position.x, Position.y, 300, AsApproved()), out _))
            {
                Proposed = true;
                Reason = Translations.Mark("Proposed: public works above the mayor's limit, built once approved.");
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
                budget.ReportProject(cost, new ProjectSite(type.Name, Position.x, Position.y), ProjectTags.ForService(type.CategoryId));
            }

            // A park or a school the city builds keeps the promise of one (issue #316); the editor's do not count.
            if (Placed > 0 && !Editor)
            {
                Core.Politics.PoliticsSession.Current?.ReportBuilt(Core.Politics.PromiseTags.ForService(type.CategoryId));
            }
        }
    }

    /// <summary>
    /// Pulls down a service building, by its id. Its clients go unserved until
    /// the next month's assignment. Needs <c>services.build</c> (<c>state.services</c>
    /// for a state-run service).
    /// </summary>
    public sealed class RemoveServiceBuildingCommand : ISimCommand, IWorldGovernedCommand, IPlacedCommand
    {
        public readonly int Id;

        public bool Removed { get; private set; }

        /// <summary>Why it still stands (translatable), or null.</summary>
        public string Reason { get; private set; }

        public RemoveServiceBuildingCommand(int id) => Id = id;

        public string PermissionIn(EntityManager em) => ServiceOwnership.BuildPermission(ServiceCommandTypes.Of(em, Id));

        public System.Collections.Generic.IEnumerable<float2> PlacesIn(EntityManager em) => ServiceCommandTypes.PlaceOf(em, Id);

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!ServiceCommandTypes.PlayerRuns(entityManager, Id))
            {
                Reason = Translations.Mark("The state runs this service.");   // issue #632
                return;
            }

            Removed = ServiceBuildings.Remove(entityManager, Id);
        }
    }

    /// <summary>
    /// Opens or closes a service building, by its id. A closed one serves
    /// nobody and costs nothing. Running a service: needs <c>services.level</c>
    /// (<c>state.services</c> for a state-run service).
    /// </summary>
    public sealed class SetServiceBuildingOpenCommand : ISimCommand, IWorldGovernedCommand, IPlacedCommand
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

        /// <summary>The building's place: a parish president opens and closes only their parish's (issue #327).</summary>
        public System.Collections.Generic.IEnumerable<float2> PlacesIn(EntityManager em) => ServiceCommandTypes.PlaceOf(em, Id);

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
    public sealed class SetServiceLevelCommand : ISimCommand, IGovernedCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Range("LevelBp", LevelBp, 0, ServiceLevels.FullBp);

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

        /// <summary>The building's position, or nothing when there is no such building (the command then acts nowhere: city-wide for the permission check).</summary>
        public static float2[] PlaceOf(EntityManager em, int id) =>
            ServiceBuildings.TryFind(em, id, out _, out ServiceBuilding b) ? new[] { b.Position } : System.Array.Empty<float2>();
    }
}
