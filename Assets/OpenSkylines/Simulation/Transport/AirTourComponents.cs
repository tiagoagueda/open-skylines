using OpenSkylines.Core.Transit;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Singleton for the balloon fields and airship masts as a whole (issue
    /// #222). <see cref="Version"/> changes whenever a site is built or taken
    /// down, so the view and the tourism planner know to look again.
    /// </summary>
    public struct AirTourNetwork : IComponentData
    {
        public uint Version;

        /// <summary>Number the next launch site gets (1, 2, 3...).</summary>
        public int NextNumber;

        /// <summary>The calendar month the counts this month are for (<see cref="Core.Calendar.GameCalendar.MonthNumber"/>).</summary>
        public long Month;
    }

    /// <summary>
    /// A launch site for pleasure flights: a hot-air balloon field or an
    /// airship's mast and hangar (<see cref="AirTourType"/>), where it stands,
    /// the tourists it has served so far and its flights by calendar month.
    /// The craft in the air are an <see cref="AirTourFlightElement"/> buffer on
    /// the same entity.
    /// </summary>
    public struct AirTourSite : IComponentData
    {
        /// <summary>Shown to the player: launch site 1, 2...</summary>
        public int Number;

        /// <summary><see cref="AirTourType.Id"/>.</summary>
        public FixedString32Bytes Type;

        /// <summary>The middle of the site on the ground, and the way its long side faces (radians about the vertical, 0 along +Z).</summary>
        public float3 Position;
        public float Heading;

        /// <summary>What it cost to build, cents (0 when the editor built it).</summary>
        public long CostCents;

        /// <summary>
        /// Tourists who chose it (the tourism log's visitors there) already
        /// flown, grounded or turned away: those beyond it are waiting for a flight.
        /// </summary>
        public long TouristsSeen;

        /// <summary>How the last round went (<see cref="FlightVerdict"/>), and when it was due, calendar ms (0: none yet).</summary>
        public byte LastVerdict;
        public long LastSlotMs;

        /// <summary>Craft flights (one balloon up and down is one) this calendar month and last.</summary>
        public int FlightsThisMonth;
        public int FlightsLastMonth;

        /// <summary>Rounds the weather grounded, this month and last.</summary>
        public int GroundedThisMonth;
        public int GroundedLastMonth;

        /// <summary>Passengers flown, and people who wanted to fly and could not, this month and last.</summary>
        public int PassengersThisMonth;
        public int PassengersLastMonth;
        public int TurnedAwayThisMonth;
        public int TurnedAwayLastMonth;

        /// <summary>Tickets sold, cents, this month and last.</summary>
        public long TicketsThisMonthCents;
        public long TicketsLastMonthCents;

        /// <summary>Passengers flown since it opened.</summary>
        public long PassengersTotal;

        public readonly string TypeId => Type.IsEmpty ? AirTourCatalog.BalloonField : Type.ToString();
    }

    /// <summary>A craft of an <see cref="AirTourSite"/> in the air, until it lands.</summary>
    [InternalBufferCapacity(0)]
    public struct AirTourFlightElement : IBufferElementData
    {
        public AirTourFlight Flight;
    }
}
