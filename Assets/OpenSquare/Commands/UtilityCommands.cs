using OpenSquare.Core;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Networks;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Utilities;
using OpenSquare.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Commands
{
    /// <summary>
    /// Places a utility facility: a plant, a substation, a reservoir, a pump, or
    /// an outside connection (a request to the national or regional operator,
    /// which builds it). Refused, with <see cref="Reason"/>, where the ruleset
    /// does not let the municipality build that layer, off the map, on another
    /// facility, or away from the water an intake needs. A substation or
    /// line of a power layer the ruleset gives the state (the 150 to 400 kV
    /// grid, issue #249) is built by the state when <see cref="AsState"/>:
    /// that needs <c>state.grid</c> (god mode) and costs the city nothing.
    /// A facility the ruleset lists as a contested project (issue #315, a
    /// coal or nuclear plant, a large sewage works: <see cref="ContestedProjects"/>)
    /// goes to politics first and is built from its approved copy once
    /// enacted; the scenario editor, the state's work and god mode skip it.
    /// </summary>
    public sealed class PlaceUtilityFacilityCommand : ISimCommand, IWorldGovernedCommand, IProposalPayload, IIssuedCommand
    {
        /// <summary>Who issued it (set by ApplyCommandsSystem): its proposal, when it goes to politics, is their party's (issue #546).</summary>
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        public readonly string Type;
        public readonly float3 Position;
        public readonly float Yaw;
        [Net.RulesOnly] public readonly bool Editor;
        [Net.RulesOnly] public readonly long CapacityOverride;

        /// <summary>Politics approved it (the copy carried out once enacted): no consent asked again.</summary>
        [Net.RulesOnly] public readonly bool Approved;

        /// <summary>Politics took it as a contested project: nothing is built until it is approved.</summary>
        public bool Proposed { get; private set; }

        public Entity Placed { get; private set; }
        public string Reason { get; private set; }
        public long CostCents { get; private set; }

        /// <summary>
        /// Asked of the state (issue #249): where the ruleset gives the layer to
        /// the state (<see cref="Transmission.StateBuilds(UtilityRules, FacilityType)"/>),
        /// the state builds and pays, and the issuer needs <c>state.grid</c>.
        /// Without it such work is refused, as the municipality's to build it is not.
        /// </summary>
        public bool AsState { get; set; }

        /// <summary>Whether this is the state's work: asked of the state, on a power or gas layer the ruleset gives it.</summary>
        internal static bool StateWork(bool asState, bool editor, FacilityType type) =>
            Transmission.IsStateWork(UtilityRules.Current, asState, editor, type);

        public string PermissionIn(EntityManager em) =>
            StateWork(AsState, Editor, UtilityCatalog.Facility(Type)) ? Permissions.StateGrid : Permissions.UtilitiesBuild;

        public PlaceUtilityFacilityCommand(string type, float3 position, float yaw = 0f, long capacityOverride = 0)
            : this(type, position, yaw, GameSession.IsScenarioEditor, capacityOverride)
        {
        }

        public PlaceUtilityFacilityCommand(string type, float3 position, float yaw, bool editor, long capacityOverride = 0, bool approved = false)
        {
            Type = type;
            Position = position;
            Yaw = yaw;
            Editor = editor;
            CapacityOverride = capacityOverride;
            Approved = approved;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            FacilityType type = UtilityCatalog.Facility(Type);
            if (type != null && type.SolarSite)
            {
                Reason = Translations.Mark("A solar power plant is built by drawing its site.");   // BuildSolarPlantCommand (issue #42)
                return;
            }

            if (type != null && Core.Terrain.MapSession.HasMap &&
                (Reason = Core.Terrain.Layers.ProtectedAreas.BuildingRefusal(Core.Terrain.MapSession.Current, Position.xz, Core.Terrain.Layers.ProtectedBuilding.Utility, Editor)) != null)
            {
                return;
            }

            // The state's work skips the municipality's checks and budget, like the editor's.
            bool free = Editor || StateWork(AsState, Editor, type);
            if (type != null && (Reason = CannotAfford(entityManager, type.Layer, type.CostCents, free)) != null)
            {
                return;
            }

            // A contested project (issue #315) needs consent first; only a site it could be built on is put to the vote.
            if (type != null && !free && !Approved && !GameSetup.Current.Has(Cheats.GodModeGovernment))
            {
                string project = ContestedProjects.OfUtility(type.Id);
                if (ContestedProjects.Listed(project))
                {
                    if ((Reason = UtilityEditor.CheckFacility(entityManager, type, Position, free)) != null)
                    {
                        return;
                    }

                    int radius = (int)math.max(1_000f, type.Size * 10f);
                    if (!ContestedProjects.Consent(project, () => ContestedProjects.Request(CommandSponsor.Of(this), project, type.Name,
                            type.CostCents, Position.x, Position.z, radius, AsApproved()), out _))
                    {
                        Proposed = true;
                        Reason = Translations.Mark("Proposed: a contested project, it is built once it is approved.");
                        return;
                    }
                }
                else if (type.CostCents > 0 && UtilityEditor.OperatorOf(entityManager, type.Layer) != UtilityOperator.Concession &&
                         !PublicWorks.MayorsOwn(type.CostCents, CommandSponsor.Of(this)))
                {
                    // Public works over the mayor's own tier (issue #323): the ruleset's `works` approvals, by what the city pays.
                    if ((Reason = UtilityEditor.CheckFacility(entityManager, type, Position, free)) != null)
                    {
                        return;
                    }

                    if (!PublicWorks.Consent(type.CostCents, CommandSponsor.Of(this), () => PublicWorks.Request(CommandSponsor.Of(this), type.Name, type.CostCents,
                            Position.x, Position.z, (int)math.max(300f, type.Size * 3f), AsApproved()), out _))
                    {
                        Proposed = true;
                        Reason = Translations.Mark("Proposed: public works above the mayor's limit, built once approved.");
                        return;
                    }
                }
            }

            Placed = UtilityEditor.PlaceFacility(entityManager, type, Position, Yaw, free, CapacityOverride, out string reason, out long cost);
            Reason = reason;
            if (Placed != Entity.Null)
            {
                CostCents = Charge(entityManager, type.Layer, cost, free, new ProjectSite(type.EnglishName, Position.x, Position.z));
            }
        }

        /// <summary>The copy politics carries out once it approves the facility.</summary>
        public PlaceUtilityFacilityCommand AsApproved() => new PlaceUtilityFacilityCommand(Type, Position, Yaw, Editor, CapacityOverride, approved: true);

        // Kept in saved games while its proposal is open.
        public string PayloadId => "utilities.facility";

        public void WritePayload(System.IO.BinaryWriter o)
        {
            o.Write(Type ?? string.Empty);
            o.Write(Position.x);
            o.Write(Position.y);
            o.Write(Position.z);
            o.Write(Yaw);
            o.Write(Editor);
            o.Write(CapacityOverride);
        }

        [ProposalPayloadReader("utilities.facility")]
        static PlaceUtilityFacilityCommand ReadPayload(System.IO.BinaryReader i)
        {
            string type = i.ReadString();
            var position = new float3(i.ReadSingle(), i.ReadSingle(), i.ReadSingle());
            float yaw = i.ReadSingle();
            bool editor = i.ReadBoolean();
            return new PlaceUtilityFacilityCommand(type, position, yaw, editor, i.ReadInt64(), approved: true);
        }

        /// <summary>
        /// Books a building cost to the city, or to the concessionaire when one
        /// runs the layer. Returns what the city pays. <paramref name="site"/>
        /// says what was built and where, for its opening ceremony (#762).
        /// </summary>
        internal static long Charge(EntityManager em, UtilityLayer layer, long cents, bool editor, ProjectSite site = default)
        {
            if (editor || cents <= 0)
            {
                return 0;
            }

            if (UtilityEditor.OperatorOf(em, layer) == UtilityOperator.Concession)
            {
                GameSession.ConcessionSpent += cents / 100.0;
                return 0;
            }

            GameSession.UtilitySpent += cents / 100.0;
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget != null)
            {
                budget.Pay("construction:utilities", cents);
                budget.ReportProject(cents, site, ProjectTags.ForUtility(layer));
            }

            return cents;
        }

        /// <summary>Why the city cannot pay for this now (it runs the layer itself and the budget is short), or null.</summary>
        internal static string CannotAfford(EntityManager em, UtilityLayer layer, long cents, bool editor)
        {
            if (editor || cents <= 0 || UtilityEditor.OperatorOf(em, layer) == UtilityOperator.Concession)
            {
                return null;
            }

            MunicipalBudget budget = EconomySession.Current?.Budget;
            return budget == null || budget.CanAfford(cents) ? null : Translations.Mark("The city cannot afford it.");
        }
    }

    /// <summary>
    /// Draws a power line, cable or water main from one point to another. Each
    /// end joins an existing point of the same network within the snap radius
    /// (same voltage for power), or a road junction, or becomes a new pole or
    /// joint. A line of a power layer the ruleset gives the state (150 to
    /// 400 kV, issue #249) is the state's to build when <see cref="AsState"/>,
    /// with <c>state.grid</c>, at no cost to the city.
    /// </summary>
    public sealed class BuildUtilityLineCommand : ISimCommand, IWorldGovernedCommand
    {
        public readonly string Type;
        public readonly float3 From;
        public readonly float3 To;
        [Net.RulesOnly] public readonly bool Editor;

        public Entity Built { get; private set; }
        public string Reason { get; private set; }
        public long CostCents { get; private set; }

        /// <summary>Asked of the state (see <see cref="PlaceUtilityFacilityCommand.AsState"/>).</summary>
        public bool AsState { get; set; }

        bool StateWork(LineType type) => Transmission.IsStateWork(UtilityRules.Current, AsState, Editor, type);

        public string PermissionIn(EntityManager em) => StateWork(UtilityCatalog.Line(Type)) ? Permissions.StateGrid : Permissions.UtilitiesBuild;

        public BuildUtilityLineCommand(string type, float3 from, float3 to) : this(type, from, to, GameSession.IsScenarioEditor)
        {
        }

        public BuildUtilityLineCommand(string type, float3 from, float3 to, bool editor)
        {
            Type = type;
            From = from;
            To = to;
            Editor = editor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            LineType type = UtilityCatalog.Line(Type);
            bool free = Editor || StateWork(type);
            long estimate = UtilityEditor.LineCostCents(type, From, To);
            if (type != null && (Reason = PlaceUtilityFacilityCommand.CannotAfford(entityManager, type.Layer, estimate, free)) != null)
            {
                return;
            }

            Built = UtilityEditor.BuildLine(entityManager, type, From, To, free, out string reason, out long cost);
            Reason = reason;
            if (Built != Entity.Null)
            {
                CostCents = PlaceUtilityFacilityCommand.Charge(entityManager, type.Layer, cost, free,
                    new ProjectSite(type.EnglishName, (From.x + To.x) * 0.5f, (From.z + To.z) * 0.5f));
            }
        }
    }

    /// <summary>
    /// Removes the utility facility at a point, or else the line nearest it.
    /// Addressed by position so replays do not depend on entity ids. A line or
    /// facility the municipality may not build (another level's,
    /// <see cref="Transmission.StateOwns(UtilityRules, LineType)"/>) it may not
    /// remove either (issue #818): only the scenario editor, or the state
    /// (<see cref="AsState"/>, with <c>state.grid</c>). Taking out the town's
    /// own facility leaves the state's lines joined to it in place.
    /// </summary>
    public sealed class RemoveUtilityCommand : ISimCommand, IWorldGovernedCommand
    {
        public readonly float3 Point;
        public readonly float Radius;
        [Net.RulesOnly] public readonly bool Editor = GameSession.IsScenarioEditor;

        /// <summary>Type id of what was removed, or null.</summary>
        public string Removed { get; private set; }

        /// <summary>Why nothing was removed (translatable), or null.</summary>
        public string Reason { get; private set; }

        /// <summary>Done as the state: needs <c>state.grid</c> when anything of the state's would go.</summary>
        public bool AsState { get; set; }

        public string PermissionIn(EntityManager em) =>
            AsState && !Editor && UtilityEditor.RemovalTouchesState(em, Point, Radius, out _) ? Permissions.StateGrid : Permissions.UtilitiesRemove;

        public RemoveUtilityCommand(float3 point, float radius = 8f)
        {
            Point = point;
            Radius = radius;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Reason = UtilityEditor.CheckRemove(entityManager, Point, Radius, Editor, AsState);
            if (Reason == null)
            {
                Removed = UtilityEditor.Remove(entityManager, Point, Radius, takeStateLines: Editor || AsState);
                if (Removed == null)
                {
                    // Nothing there, or a landmark's own pipe or cable bridge, which goes only with the landmark (issue #632).
                    Entity line = UtilityEditor.FindLine(entityManager, Point, Radius);
                    Reason = line != Entity.Null && entityManager.HasComponent<Simulation.Roads.LandmarkUtilityRun>(line)
                        ? Translations.Mark("This line belongs to a landmark: it goes only with the landmark.")
                        : Translations.Mark("There is no utility line or facility there.");
                }
            }
        }
    }

    /// <summary>
    /// Lays (or takes out) a power cable or water main under the road nearest a
    /// point. The road's cross-section gains or loses the module through the
    /// roads' own edit; this command adds what utilities decide: whether the
    /// ruleset and scenario let the municipality build it, and who pays. On a
    /// layer the ruleset gives the state (<see cref="Transmission.StateBuilds(UtilityRules, LineType)"/>:
    /// power and gas) it is the state's work when <see cref="AsState"/>, with
    /// <c>state.grid</c>, at no cost to the city, as for a drawn line. What
    /// already lies under the road is checked too: replacing or taking out the
    /// state's module needs the same, whatever rating is sent.
    /// </summary>
    public sealed class LayRoadUtilityCommand : ISimCommand, IWorldGovernedCommand
    {
        public readonly float3 Point;
        public readonly UtilityKind Kind;
        public readonly ushort Rating;
        public readonly bool Add;
        [Net.RulesOnly] public readonly bool Editor;

        public bool Changed { get; private set; }
        public long CostCents { get; private set; }

        /// <summary>Asked of the state (see <see cref="PlaceUtilityFacilityCommand.AsState"/>).</summary>
        public bool AsState { get; set; }

        bool StateWork(LineType type) => Transmission.IsStateWork(UtilityRules.Current, AsState, Editor, type);

        /// <summary><c>state.grid</c> when asked of the state and anything laid, replaced or taken out is the state's.</summary>
        public string PermissionIn(EntityManager em)
        {
            foreach (LineType type in UtilityEditor.RoadModuleTypes(em, Point, Kind, Rating, Add))
            {
                if (StateWork(type))
                {
                    return Permissions.StateGrid;
                }
            }

            return Permissions.UtilitiesBuild;
        }

        public LayRoadUtilityCommand(float3 point, UtilityKind kind, ushort rating, bool add = true)
        {
            Point = point;
            Kind = kind;
            Rating = rating;
            Add = add;
            Editor = GameSession.IsScenarioEditor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (UtilityEditor.CheckRoadModule(entityManager, Point, Kind, Rating, Add, Editor, AsState) != null)
            {
                return;
            }

            LineType type = UtilityCatalog.ForModule(Kind, Rating);
            bool free = Editor || StateWork(type);

            Changed = UtilityEditor.SetRoadModule(entityManager, Point, Kind, Rating, Add, GameSession.TerraformContext, out long cost);
            if (Changed)
            {
                CostCents = PlaceUtilityFacilityCommand.Charge(entityManager, type.Layer, cost, free);
            }
        }
    }

    /// <summary>
    /// Runs a municipal utility layer directly or hands it to a concessionaire,
    /// as the ruleset allows. Handing it over signs a contract under the
    /// ruleset's terms; taking it back before the term ends pays the
    /// concessionaire compensation, unless it is in default (issue #243).
    /// </summary>
    public sealed class SetUtilityOperatorCommand : ISimCommand
    {
        public readonly UtilityLayer Layer;
        public readonly UtilityOperator Operator;
        [Net.RulesOnly] public readonly bool Editor;

        public string Reason { get; private set; }

        /// <summary>What the city paid to end a contract early, cents.</summary>
        public long CompensationCents { get; private set; }

        public SetUtilityOperatorCommand(UtilityLayer layer, UtilityOperator op) : this(layer, op, GameSession.IsScenarioEditor)
        {
        }

        public SetUtilityOperatorCommand(UtilityLayer layer, UtilityOperator op, bool editor)
        {
            Layer = layer;
            Operator = op;
            Editor = editor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            UtilityOperator before = UtilityEditor.OperatorOf(entityManager, Layer);
            long? now = ConcessionContracts.Now(entityManager);
            long due = 0;
            MunicipalBudget budget = Editor ? null : EconomySession.Current?.Budget;
            if (before == UtilityOperator.Concession && Operator == UtilityOperator.Direct && now.HasValue && budget != null)
            {
                due = ConcessionContracts.CompensationDue(entityManager, Layer, now.Value);
                if (due > 0 && !budget.CanAfford(due))
                {
                    Reason = Translations.Mark("The city cannot afford to buy out the concession.");
                    return;
                }
            }

            Reason = UtilityEditor.SetOperator(entityManager, Layer, Operator);
            if (Reason != null || before == Operator)
            {
                return;
            }

            if (Operator == UtilityOperator.Concession)
            {
                if (now.HasValue) ConcessionContracts.Sign(entityManager, Layer, now.Value);
                return;
            }

            ConcessionContracts.End(entityManager, Layer);
            if (due > 0)
            {
                budget.Pay(UtilityConcessionSystem.CompensationLine, due);
                CompensationCents = due;
            }
        }
    }
}
