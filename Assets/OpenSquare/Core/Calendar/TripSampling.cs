using System;

namespace OpenSquare.Core.Calendar
{
    /// <summary>
    /// How trips are sampled at each pace and how the sample scales back up
    /// into statistics (docs/PEOPLE.md, "Sampling and statistics").
    ///
    /// <para>At the default pace every planned trip is handed out. At faster
    /// paces one trip in <see cref="SampleEvery"/> is, and it carries that
    /// number as its weight: the real trips it stands for. Every statistic of
    /// trips (trips made, travel time, mode share, transit ridership, fares)
    /// adds the weight, not 1. What a trip does to the city as an agent
    /// (a vehicle on a road, a rider on a bus, a household's commute) happens
    /// once, as simulated, and is not multiplied.</para>
    ///
    /// <para>All of it is integer arithmetic on weights fixed when the day is
    /// planned, so replays and saves give the same figures.</para>
    /// </summary>
    public static class TripSampling
    {
        /// <summary>One trip in this many is handed out: 1, 7, 30 or 90 by pace.</summary>
        public static int SampleEvery(CalendarPace pace) => pace switch
        {
            CalendarPace.WeekPerHour => 7,
            CalendarPace.MonthPerHour => 30,
            CalendarPace.QuarterPerHour => 90,
            _ => 1,
        };

        /// <summary>
        /// The real trips one trip stands for: its own weight, or
        /// <paramref name="fallback"/> (the day's sampling rate) when it has
        /// none, as outcomes from older saves; never less than 1.
        /// </summary>
        public static int WeightOf(int weight, int fallback) => weight > 0 ? weight : Math.Max(1, fallback);

        /// <summary>
        /// Set in the trip id of the part of a sampled trip split off to go another way
        /// (issue #541: more people than shared bikes, the rest choosing again). Its outcome
        /// counts in the statistics by its weight, but the person's agent-level effects (the
        /// household's commute) come from the trip it was split from only. Day numbers keep
        /// well below this bit; bit 63 tags riders from beyond the map.
        /// </summary>
        public const ulong SplitBit = 1UL << 62;

        /// <summary>The trip id of a part split off <paramref name="tripId"/> (<see cref="SplitBit"/>).</summary>
        public static ulong SplitOff(ulong tripId) => tripId | SplitBit;

        /// <summary>Whether a trip is a part split off another (<see cref="SplitBit"/>).</summary>
        public static bool IsSplitOff(ulong tripId) => (tripId & SplitBit) != 0;

        /// <summary>
        /// Adds one finished trip to a day's weighted counters: it counts as
        /// <paramref name="weight"/> trips of <paramref name="travelSeconds"/> each.
        /// </summary>
        public static void Count(ref int trips, ref long travelSeconds, int seconds, int weight)
        {
            int w = Math.Max(1, weight);
            trips += w;
            travelSeconds += (long)seconds * w;
        }

        /// <summary>Average seconds per trip of weighted counters (0 with no trips).</summary>
        public static int AverageSeconds(int trips, long travelSeconds) => trips > 0 ? (int)(travelSeconds / trips) : 0;
    }
}
