using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Builds a public street lift between two points, either order: the lower
    /// becomes the foot of the shaft, the upper where its footbridge lands (see
    /// <see cref="StreetLiftEditor"/>). The municipality pays its price.
    /// Refused, with <see cref="Reason"/>, where the city cannot afford it, the
    /// climb does not suit the lift, or either end has no street in reach.
    /// </summary>
    public sealed class PlaceStreetLiftCommand : ISimCommand, IGovernedCommand
    {
        public readonly string Type;
        public readonly float3 A;
        public readonly float3 B;
        [Net.RulesOnly] public readonly bool Editor;

        public Entity Placed { get; private set; }
        public string Reason { get; private set; }
        public long CostCents { get; private set; }

        public string Permission => Permissions.TransportFacilities;

        public PlaceStreetLiftCommand(string type, float3 a, float3 b)
            : this(type, a, b, GameSession.IsScenarioEditor)
        {
        }

        public PlaceStreetLiftCommand(string type, float3 a, float3 b, bool editor)
        {
            Type = type;
            A = a;
            B = b;
            Editor = editor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            StreetLiftType type = StreetLifts.Type(Type);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (type != null && !Editor && budget != null && !budget.CanAfford(StreetLiftEditor.CostCents(type, A, B)))
            {
                Reason = Translations.Mark("The city cannot afford it.");
                return;
            }

            Placed = StreetLiftEditor.Place(entityManager, type, A, B, Editor, out string reason, out long cost);
            Reason = reason;
            if (Placed != Entity.Null && cost > 0)
            {
                CostCents = cost;
                budget?.Pay("construction:transport", cost);
            }
        }
    }

    /// <summary>Takes down the street lift whose foot or top landing is at a point. Addressed by position so replays do not depend on entity ids.</summary>
    public sealed class RemoveStreetLiftCommand : ISimCommand, IGovernedCommand
    {
        public readonly float3 Point;
        public readonly float Radius;

        /// <summary>Type id of what was removed, or null.</summary>
        public string Removed { get; private set; }

        public string Permission => Permissions.TransportRemove;

        public RemoveStreetLiftCommand(float3 point, float radius = 10f)
        {
            Point = point;
            Radius = radius;
        }

        public void Apply(EntityManager entityManager, ulong tick) => Removed = StreetLiftEditor.Remove(entityManager, Point, Radius);
    }
}
