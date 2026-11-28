using OpenSkylines.Core.Transit;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Singleton for the monorails as a whole (issue #199). <see cref="Version"/>
    /// changes on every edit, so the journey planner and the view know to rebuild.
    /// </summary>
    public struct MonorailNetwork : IComponentData
    {
        public uint Version;

        /// <summary>Number the next monorail line gets (1, 2, 3...).</summary>
        public int NextNumber;

        /// <summary>The calendar month the riders, fares and costs this month are for (<see cref="Core.Calendar.GameCalendar.MonthNumber"/>).</summary>
        public long Month;
    }

    /// <summary>
    /// A monorail line: its beam (stations, piers and the points of its curves,
    /// in a <see cref="MonorailBeamPoint"/> buffer, laid out when it was built
    /// and kept as built), its type, its trains and its riders. Trains run
    /// whenever it is open; where they are follows from the clock
    /// (<see cref="MonorailRun"/>).
    /// </summary>
    public struct MonorailLine : IComponentData
    {
        /// <summary>Shown to the player: monorail 1, 2...</summary>
        public int Number;

        /// <summary><see cref="MonorailType.Id"/>.</summary>
        public FixedString32Bytes Type;

        /// <summary>The line's colour, 0xRRGGBB; 0 for its number's.</summary>
        public int Colour;

        /// <summary>Trains the city owns for the line (at least one).</summary>
        public int Trains;

        /// <summary>What it cost to build, with its trains, cents (0 when the editor built it).</summary>
        public long CostCents;

        /// <summary>People who rode it this calendar month and last.</summary>
        public int RidersThisMonth;
        public int RidersLastMonth;

        /// <summary>Fares of journeys that started on it, this month and last, cents.</summary>
        public long FaresThisMonthCents;
        public long FaresLastMonthCents;

        /// <summary>The trains' running costs (power, crews), this month and last, cents.</summary>
        public long RunningThisMonthCents;
        public long RunningLastMonthCents;

        public readonly string TypeId => Type.IsEmpty ? MonorailCatalog.Straddle : Type.ToString();

        public readonly int ColourRgb => LineColours.Of(Colour, Number);
    }

    /// <summary>
    /// A point of a <see cref="MonorailLine"/>'s beam, in order along it: a
    /// station, a pier, or a point of a curve. <see cref="Position"/>'s y is
    /// the running surface's height there.
    /// </summary>
    [InternalBufferCapacity(0)]
    public struct MonorailBeamPoint : IBufferElementData
    {
        public float3 Position;
        public bool Station;
        public bool Pier;
    }
}
