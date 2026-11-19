using OpenSkylines.Core;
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
            return cents;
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
    /// point, as a module of its cross-section. A stand-in until the roads'
    /// own cross-section command does this; then this command goes.
    /// </summary>
    public sealed class SetRoadModuleCommand : ISimCommand
    {
        public readonly float3 Point;
        public readonly UtilityKind Kind;
        public readonly ushort Rating;
        public readonly bool Add;
        public readonly bool Editor;

        public bool Changed { get; private set; }
        public long CostCents { get; private set; }

        public SetRoadModuleCommand(float3 point, UtilityKind kind, ushort rating, bool add = true)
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

            Changed = UtilityEditor.SetRoadModule(entityManager, Point, Kind, Rating, Add, out long cost);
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
