using OpenSkylines.Core.Transit;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Singleton for the cable cars as a whole (issue #196). <see cref="Version"/>
    /// changes on every edit, so the journey planner and the view know to rebuild.
    /// </summary>
    public struct RopewayNetwork : IComponentData
    {
        public uint Version;

        /// <summary>Number the next cable car line gets (1, 2, 3...).</summary>
        public int NextNumber;

        /// <summary>The calendar month the riders and fares this month are for (<see cref="Core.Calendar.GameCalendar.MonthNumber"/>).</summary>
        public long Month;
    }

    /// <summary>
    /// A cable car line: its stations and towers (in a <see cref="CableCarSupport"/>
    /// buffer, laid out when it was built and kept as built), its type and its
    /// riders. Cabins run whenever it is open; where they are follows from the
    /// clock (<see cref="RopewayRun"/>).
    /// </summary>
    public struct CableCarLine : IComponentData
    {
        /// <summary>Shown to the player: cable car 1, 2...</summary>
        public int Number;

        /// <summary><see cref="RopewayType.Id"/>.</summary>
        public FixedString32Bytes Type;

        /// <summary>The line's colour, 0xRRGGBB; 0 for its number's.</summary>
        public int Colour;

        /// <summary>What it cost to build, cents (0 when the editor built it).</summary>
        public long CostCents;

        /// <summary>People who rode it this calendar month and last.</summary>
        public int RidersThisMonth;
        public int RidersLastMonth;

        /// <summary>Fares of journeys that started on it, this month and last, cents.</summary>
        public long FaresThisMonthCents;
        public long FaresLastMonthCents;

        public readonly string TypeId => Type.IsEmpty ? RopewayCatalog.Gondola : Type.ToString();

        public readonly int ColourRgb => LineColours.Of(Colour, Number);
    }

    /// <summary>A station or tower of a <see cref="CableCarLine"/>, in order along it. <see cref="Position"/>'s y is the rope's height there.</summary>
    [InternalBufferCapacity(0)]
    public struct CableCarSupport : IBufferElementData
    {
        public float3 Position;
        public bool Station;
    }
}
