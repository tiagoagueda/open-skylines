using OpenSkylines.Core.Transit;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Singleton for the ferry lines as a whole (issue #215). <see cref="Version"/>
    /// changes on every edit, so the journey planner and the view know to rebuild.
    /// </summary>
    public struct FerryNetwork : IComponentData
    {
        public uint Version;

        /// <summary>Number the next ferry line gets (1, 2, 3...).</summary>
        public int NextNumber;

        /// <summary>The calendar month the riders and fares this month are for (<see cref="Core.Calendar.GameCalendar.MonthNumber"/>).</summary>
        public long Month;
    }

    /// <summary>
    /// A ferry line: its piers and its way over the water between them (a
    /// <see cref="FerryRoutePoint"/> buffer, planned when it was built and kept
    /// as built), its ferry type, its timetable (a <see cref="BusLinePeriod"/>
    /// buffer, as a bus line's) and what it carried. Vessels follow the
    /// timetable; where each is follows from the clock (<see cref="FerryService.VesselAt"/>).
    /// </summary>
    public struct FerryLine : IComponentData
    {
        /// <summary>Shown to the player: ferry 1, 2...</summary>
        public int Number;

        /// <summary><see cref="FerryType.Id"/>.</summary>
        public FixedString32Bytes Type;

        /// <summary>The line's colour, 0xRRGGBB; 0 for its number's.</summary>
        public int Colour;

        /// <summary>What its piers cost to build, cents (0 when the editor built it).</summary>
        public long CostCents;

        /// <summary>People who rode it this calendar month and last.</summary>
        public int RidersThisMonth;
        public int RidersLastMonth;

        /// <summary>Fares of journeys that started on it, this month and last, cents.</summary>
        public long FaresThisMonthCents;
        public long FaresLastMonthCents;

        /// <summary>Cars it carried this month and last, and what they paid, cents.</summary>
        public int CarsThisMonth;
        public int CarsLastMonth;
        public long CarFaresThisMonthCents;
        public long CarFaresLastMonthCents;

        /// <summary>The hour of the game (calendar hours since 1970) <see cref="CarsThisHour"/> counts, and the cars booked on its departures then: the car decks fill.</summary>
        public long CarHour;
        public int CarsThisHour;

        public readonly string TypeId => Type.IsEmpty ? FerryCatalog.Passenger : Type.ToString();

        public readonly int ColourRgb => LineColours.Of(Colour, Number);
    }

    /// <summary>A point of a <see cref="FerryLine"/>'s way over the water, in order; the first and last, and those marked, are its piers.</summary>
    [InternalBufferCapacity(0)]
    public struct FerryRoutePoint : IBufferElementData
    {
        public float2 Position;
        public bool Pier;

        /// <summary>
        /// A pier at a port's ferry terminal or linkspan (issue #213): the
        /// berth's key (<see cref="Core.Transport.PortBerth.Key"/>) it was
        /// opened at; 0 for a pier the line built itself.
        /// </summary>
        public long Berth;
    }
}
