using OpenSquare.Core;
using OpenSquare.Core.Air;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Politics;
using OpenSquare.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Commands
{
    /// <summary>
    /// Builds an airport (issue #219, see <see cref="AirportEditor"/>): its
    /// runway's middle, heading and length (whole 60 m pieces within the
    /// type's range), and the side of the runway the terminal stands on
    /// (+1 right of the heading, -1 left). The municipality pays for it.
    /// Refused, with <see cref="Reason"/>, where the city cannot afford it or
    /// the ground or what is built there does not allow it.
    /// </summary>
    public sealed class PlaceAirportCommand : ISimCommand, IGovernedCommand
    {
        public readonly string Type;
        public readonly float2 Centre;
        public readonly float HeadingDeg;
        public readonly float LengthM;
        public readonly int Side;
        [Net.RulesOnly] public readonly bool Editor;

        /// <summary>The airport's number once built, 0 otherwise.</summary>
        public int Placed { get; private set; }
        public string Reason { get; private set; }
        public long CostCents { get; private set; }

        public string Permission => Permissions.TransportFacilities;

        public PlaceAirportCommand(string type, float2 centre, float headingDeg, float lengthM, int side)
            : this(type, centre, headingDeg, lengthM, side, GameSession.IsScenarioEditor)
        {
        }

        public PlaceAirportCommand(string type, float2 centre, float headingDeg, float lengthM, int side, bool editor)
        {
            Type = type;
            Centre = centre;
            HeadingDeg = headingDeg;
            LengthM = lengthM;
            Side = side < 0 ? -1 : 1;
            Editor = editor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            AirportType type = Airports.Type(Type);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (type != null && !Editor && budget != null)
            {
                long estimate = AirportEditor.CostCents(entityManager, type, Centre, HeadingDeg, LengthM, Side);
                if (estimate > 0 && !budget.CanAfford(estimate))
                {
                    Reason = Translations.Mark("The city cannot afford it.");
                    return;
                }
            }

            Airport airport = AirportEditor.Place(entityManager, type, Centre, HeadingDeg, LengthM, Side, tick, Editor, out string reason, out long cost);
            Reason = reason;
            if (airport == null)
            {
                return;
            }

            Placed = airport.Number;
            CostCents = cost;
            if (cost > 0 && budget != null)
            {
                budget.Pay("construction:transport", cost);
                budget.ReportProject(cost, new ProjectSite(type.Name, Centre.x, Centre.y), ProjectTags.Transport);   // what and where, for its opening (#762)
            }
        }
    }

    /// <summary>Closes the airport whose ground holds a point. Addressed by position so replays do not depend on numbers.</summary>
    public sealed class RemoveAirportCommand : ISimCommand, IGovernedCommand
    {
        public readonly float2 Point;
        public readonly float Radius;

        /// <summary>Type id of what was removed, or null.</summary>
        public string Removed { get; private set; }

        public string Permission => Permissions.TransportRemove;

        public RemoveAirportCommand(float2 point, float radius = 0f)
        {
            Point = point;
            Radius = radius;
        }

        public void Apply(EntityManager entityManager, ulong tick) => Removed = AirportEditor.Remove(entityManager, Point, Radius);
    }
}
