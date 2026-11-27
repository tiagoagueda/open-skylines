using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Roads;
using Unity.Entities;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// Works on a road segment (#152): a new road being built, a rebuild, repairs
    /// (#154). From <see cref="StartMs"/> on the calendar for <see cref="Days"/>;
    /// the segment is closed meanwhile, all of it, or (phased works) half its
    /// cross-section at a time (<see cref="RoadWorksRules.ClosedStrips"/>). Removed
    /// when the works are done (<see cref="RoadWorksSystem"/>). Saved in the
    /// <c>core.roadworks</c> section.
    /// </summary>
    public struct RoadWorks : IComponentData
    {
        public RoadWorksKind Kind;

        /// <summary>The calendar time the works started, ms.</summary>
        public long StartMs;

        /// <summary>How long they take, days.</summary>
        public int Days;

        /// <summary>Half the cross-section at a time, the rest open; otherwise the whole segment is closed.</summary>
        public bool Phased;

        /// <summary>The half being worked on (0 or 1) as the lane network has it; moved on by <see cref="RoadWorksSystem.Run"/>.</summary>
        public byte Phase;

        /// <summary>The calendar time the works end.</summary>
        public readonly long EndMs => StartMs + Days * GameCalendar.MsPerDay;

        /// <summary>Whole days left at <paramref name="nowMs"/>.</summary>
        public readonly int DaysLeft(long nowMs) =>
            nowMs >= EndMs ? 0 : (int)((EndMs - nowMs + GameCalendar.MsPerDay - 1) / GameCalendar.MsPerDay);

        /// <summary>The phase phased works are in at <paramref name="nowMs"/>; 0 for works that close it all.</summary>
        public readonly byte PhaseAt(long nowMs) =>
            Phased ? (byte)RoadWorksRules.PhaseAt(Days, (nowMs - StartMs) / (double)GameCalendar.MsPerDay) : (byte)0;
    }
}
