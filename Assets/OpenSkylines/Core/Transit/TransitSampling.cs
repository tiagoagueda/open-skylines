using System;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// Which public transport trips ride as simulated passengers. Vehicles move
    /// on the movement clock, at real speeds and real headways, while people
    /// plan their day on the calendar clock, which runs faster (24 times at
    /// the default pace of a day an hour, after the people model's own trip
    /// sampling at faster paces). A whole day of trips therefore reaches the
    /// stops in one movement-hour. Letting all of them ride would put a day's
    /// passengers on an hour's buses; one in <see cref="Factor"/> rides
    /// instead, so loads, crowding and waits on each vehicle are those of an
    /// average real hour, and statistics multiply riders back up to trips.
    /// The others are counted at once with the journey the planner found.
    /// </summary>
    public static class TransitSampling
    {
        /// <summary>Movement-clock milliseconds in a tick (30 ticks a second).</summary>
        public const double MovementMsPerTick = 1000.0 / 30.0;

        /// <summary>
        /// Real trips per simulated rider: calendar time per movement time,
        /// divided by the trips each request already stands for. 24 at every
        /// pace the game has (24/1, 168/7, 720/30).
        /// </summary>
        public static int Factor(long calendarMsPerTick, int tripWeight)
        {
            double ratio = calendarMsPerTick / MovementMsPerTick / Math.Max(1, tripWeight);
            return Math.Max(1, (int)Math.Round(ratio));
        }

        /// <summary>
        /// Real trips one simulated rider stands for in statistics: the
        /// requests per rider (<see cref="Factor"/>) times the real trips each
        /// request stands for. 24 at the default pace, 168 at a week an hour,
        /// 720 at a month an hour, so ridership per calendar day is the same
        /// at every pace.
        /// </summary>
        public static int RealTripsPerRider(long calendarMsPerTick, int tripWeight) =>
            Factor(calendarMsPerTick, tripWeight) * Math.Max(1, tripWeight);

        /// <summary>Whether a trip rides, from its id: a fixed one in <paramref name="factor"/>, the same in every replay.</summary>
        public static bool Rides(ulong tripId, ulong personId, int factor)
        {
            if (factor <= 1)
            {
                return true;
            }

            ulong h = (tripId ^ (personId * 0x9E3779B97F4A7C15UL)) * 0xBF58476D1CE4E5B9UL;
            h ^= h >> 31;
            return h % (ulong)factor == 0;
        }
    }
}
