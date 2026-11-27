using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Places a utility facility: a plant, a substation, a reservoir, a pump, or
    /// an outside connection (a request to the national or regional operator,
    /// which builds it). Refused, with <see cref="Reason"/>, where the ruleset
    /// does not let the municipality build that layer, off the map, on another
    /// facility, or away from the water an intake needs.
    /// </summary>
    public sealed class PlaceUtilityFacilityCommand : ISimCommand
    {
        public readonly string Type;
        public readonly float3 Position;
        public readonly float Yaw;
        public readonly bool Editor;
        public readonly long CapacityOverride;

        public Entity Placed { get; private set; }
        public string Reason { get; private set; }
        public long CostCents { get; private set; }

        public PlaceUtilityFacilityCommand(string type, float3 position, float yaw = 0f, long capacityOverride = 0)
            : this(type, position, yaw, GameSession.IsScenarioEditor, capacityOverride)
        {
        }

        public PlaceUtilityFacilityCommand(string type, float3 position, float yaw, bool editor, long capacityOverride = 0)
        {
            Type = type;
            Position = position;
            Yaw = yaw;
            Editor = editor;
            CapacityOverride = capacityOverride;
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

            if (type != null && (Reason = CannotAfford(entityManager, type.Layer, type.CostCents, Editor)) != null)
            {
                return;
            }

            Placed = UtilityEditor.PlaceFacility(entityManager, type, Position, Yaw, Editor, CapacityOverride, out string reason, out long cost);
            Reason = reason;
            if (Placed != Entity.Null)
            {
                CostCents = Charge(entityManager, type.Layer, cost, Editor);
            }
        }

        /// <summary>Books a building cost to the city, or to the concessionaire when one runs the layer. Returns what the city pays.</summary>
        internal static long Charge(EntityManager em, UtilityLayer layer, long cents, bool editor)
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
                budget.ReportProject(cents, ProjectTags.ForUtility(layer));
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
    /// joint.
    /// </summary>
    public sealed class BuildUtilityLineCommand : ISimCommand
    {
        public readonly string Type;
        public readonly float3 From;
        public readonly float3 To;
        public readonly bool Editor;

        public Entity Built { get; private set; }
        public string Reason { get; private set; }
        public long CostCents { get; private set; }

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
            long estimate = UtilityEditor.LineCostCents(type, From, To);
            if (type != null && (Reason = PlaceUtilityFacilityCommand.CannotAfford(entityManager, type.Layer, estimate, Editor)) != null)
            {
                return;
            }

            Built = UtilityEditor.BuildLine(entityManager, type, From, To, Editor, out string reason, out long cost);
            Reason = reason;
            if (Built != Entity.Null)
            {
                CostCents = PlaceUtilityFacilityCommand.Charge(entityManager, type.Layer, cost, Editor);
            }
        }
    }

    /// <summary>Removes the utility facility at a point, or else the line nearest it. Addressed by position so replays do not depend on entity ids.</summary>
    public sealed class RemoveUtilityCommand : ISimCommand
    {
        public readonly float3 Point;
        public readonly float Radius;

        /// <summary>Type id of what was removed, or null.</summary>
        public string Removed { get; private set; }

        public RemoveUtilityCommand(float3 point, float radius = 8f)
        {
            Point = point;
            Radius = radius;
        }

        public void Apply(EntityManager entityManager, ulong tick) => Removed = UtilityEditor.Remove(entityManager, Point, Radius);
    }

    /// <summary>
    /// Lays (or takes out) a power cable or water main under the road nearest a
    /// point. The road's cross-section gains or loses the module through the
    /// roads' own edit; this command adds what utilities decide: whether the
    /// ruleset and scenario let the municipality build it, and who pays.
    /// </summary>
    public sealed class LayRoadUtilityCommand : ISimCommand
    {
        public readonly float3 Point;
        public readonly UtilityKind Kind;
        public readonly ushort Rating;
        public readonly bool Add;
        public readonly bool Editor;

        public bool Changed { get; private set; }
        public long CostCents { get; private set; }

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
            LineType type = UtilityCatalog.ForModule(Kind, Rating);
            if (type == null || (!Editor && (!UtilityRules.Current.PlayerMayBuild(type.Layer) || !UtilityEditor.Unlocked(entityManager, Kind))))
            {
                return;
            }

            Changed = UtilityEditor.SetRoadModule(entityManager, Point, Kind, Rating, Add, GameSession.TerraformContext, out long cost);
            if (Changed)
            {
                CostCents = PlaceUtilityFacilityCommand.Charge(entityManager, type.Layer, cost, Editor);
            }
        }
    }

    /// <summary>Runs a municipal utility layer directly or hands it to a concessionaire, as the ruleset allows.</summary>
    public sealed class SetUtilityOperatorCommand : ISimCommand
    {
        public readonly UtilityLayer Layer;
        public readonly UtilityOperator Operator;

        public string Reason { get; private set; }

        public SetUtilityOperatorCommand(UtilityLayer layer, UtilityOperator op)
        {
            Layer = layer;
            Operator = op;
        }

        public void Apply(EntityManager entityManager, ulong tick) => Reason = UtilityEditor.SetOperator(entityManager, Layer, Operator);
    }
}
