using OpenSquare.Core;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Underground;
using OpenSquare.Simulation.Underground;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Commands
{
    /// <summary>
    /// Builds an underground shopping mall under a street or square (see
    /// <see cref="UndergroundMallEditor"/>): the municipality pays for the box
    /// and for moving the utility lines in its way, and lets its shop units to
    /// firms. Refused, with <see cref="Reason"/>, where the city cannot afford
    /// it, no street is near, or something below ground is in the way.
    /// <see cref="Levels"/> is the number of shopping levels (0: the default);
    /// <see cref="Mitigation"/> how it is kept dry below the water table, the
    /// player's choice (issue #572), with its premium on the price.
    /// </summary>
    public sealed class PlaceUndergroundMallCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy (issue #500).</summary>
        public string Validate() => CommandLimits.First(CommandLimits.Range("Levels", Levels, 0, 16),
            GroundMitigations.IsKnown(Mitigation) ? null : "Mitigation is not one the game knows");

        public readonly string Type;
        public readonly float3 Position;
        public readonly float Yaw;
        public readonly int Levels;
        public readonly GroundMitigation Mitigation;
        [Net.RulesOnly] public readonly bool Editor;

        public Entity Placed { get; private set; }
        public string Reason { get; private set; }
        public long CostCents { get; private set; }

        public PlaceUndergroundMallCommand(string type, float3 position, float yaw = 0f, int levels = 0, GroundMitigation mitigation = GroundMitigation.Auto)
            : this(type, position, yaw, levels, GameSession.IsScenarioEditor, mitigation)
        {
        }

        public PlaceUndergroundMallCommand(string type, float3 position, float yaw, int levels, bool editor, GroundMitigation mitigation = GroundMitigation.Auto)
        {
            Type = type;
            Position = position;
            Yaw = yaw;
            Levels = math.clamp(levels, 0, 16);
            Editor = editor;
            Mitigation = GroundMitigations.IsKnown(mitigation) ? mitigation : GroundMitigation.Auto;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            MallType type = UndergroundMalls.Type(Type);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (type != null && !Editor && budget != null && !budget.CanAfford(UndergroundMallEditor.CostCents(type, Position, Levels, Mitigation)))
            {
                Reason = Translations.Mark("The city cannot afford it.");
                return;
            }

            Placed = UndergroundMallEditor.Place(entityManager, type, Position, Yaw, Levels, Editor, out string reason, out long cost, Mitigation);
            Reason = reason;
            if (Placed != Entity.Null && cost > 0)
            {
                CostCents = cost;
                if (budget != null)
                {
                    budget.Pay("construction:underground", cost);
                }
            }
        }
    }

    /// <summary>Fills in the underground mall at a point; its firms lose their premises. Addressed by position so replays do not depend on entity ids.</summary>
    public sealed class RemoveUndergroundMallCommand : ISimCommand
    {
        public readonly float3 Point;
        public readonly float Radius;

        /// <summary>Type id of what was removed, or null.</summary>
        public string Removed { get; private set; }

        /// <summary>Why nothing was removed (English, marked for translation), or null.</summary>
        public string Reason { get; private set; }

        public RemoveUndergroundMallCommand(float3 point, float radius = 4f)
        {
            Point = point;
            Radius = radius;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Removed = UndergroundMallEditor.Remove(entityManager, Point, Radius);
            if (Removed == null)
            {
                Reason = Translations.Mark("There is no underground mall there.");
            }
        }
    }
}
