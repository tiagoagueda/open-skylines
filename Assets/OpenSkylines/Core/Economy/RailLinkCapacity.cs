using System;
using System.Collections.Generic;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// What a railway leaving the map carries to and from the outside world
    /// (issue #211; docs/design/TRAFFIC.md, "Railways at the map edge").
    /// Freight: each track takes <see cref="FreightTrainsPerTrackPerDay"/>
    /// freight trains a day (both ways, between the passenger trains) of
    /// <see cref="KgPerFreightTrain"/> each; high-speed track carries none.
    /// In-commuters: the seats of the passenger lines that come in by it
    /// (<see cref="OutsideLinks"/>), over the weekday morning from
    /// <see cref="MorningFromMinute"/> to <see cref="MorningToMinute"/>;
    /// none without such a line. Metro and light rail track at the edge is no
    /// external connection. Whole-number arithmetic only.
    /// </summary>
    public static class RailLinkCapacity
    {
        /// <summary>Net load of a freight train, kilograms (about 1 000 t on a main line).</summary>
        public const long KgPerFreightTrain = 1_000_000;

        /// <summary>The weekday morning in which in-commuters arrive, calendar minutes.</summary>
        public const int MorningFromMinute = 6 * 60;
        public const int MorningToMinute = 10 * 60;

        /// <summary>Whether railway of this kind at the map edge is an external connection.</summary>
        public static bool IsLink(RailKind kind) => kind == RailKind.Commuter || kind == RailKind.Heavy || kind == RailKind.HighSpeed;

        /// <summary>Freight trains a track takes in a day, both ways together.</summary>
        public static int FreightTrainsPerTrackPerDay(RailKind kind) => kind switch
        {
            RailKind.Heavy => 30,
            RailKind.Commuter => 10,
            _ => 0,
        };

        /// <summary>Freight a day both ways over <paramref name="tracks"/> tracks, kilograms; 0 when the kind carries none.</summary>
        public static long FreightKgPerDay(RailKind kind, int tracks) =>
            (long)Math.Max(0, tracks) * FreightTrainsPerTrackPerDay(kind) * KgPerFreightTrain;

        /// <summary>
        /// In-commuters the lines coming in by a railway bring each weekday morning:
        /// each line's departures in the morning (<see cref="Timetable.DepartureMinutes"/>)
        /// times its vehicles' places. -1 (none) without any line.
        /// </summary>
        public static int CommutersPerDay(IReadOnlyList<(Timetable timetable, int places)> lines)
        {
            if (lines == null || lines.Count == 0)
            {
                return -1;
            }

            long seats = 0;
            foreach ((Timetable timetable, int places) in lines)
            {
                if (timetable == null)
                {
                    continue;
                }

                int runs = 0;
                foreach (int minute in timetable.DepartureMinutes(ServiceDay.Weekday))
                {
                    if (minute >= MorningFromMinute && minute < MorningToMinute) runs++;
                }

                seats += (long)runs * Math.Max(0, places);
            }

            return (int)Math.Min(int.MaxValue, seats);
        }

        /// <summary>
        /// The link view's capacities for a railway of the kind with these tracks and
        /// passenger lines: no freight is -1 (<see cref="ExternalLinkView.CapacityKgPerDay"/>), not "no limit".
        /// </summary>
        public static void Apply(ref ExternalLinkView view, RailKind kind, int tracks, IReadOnlyList<(Timetable timetable, int places)> lines)
        {
            long kg = FreightKgPerDay(kind, tracks);
            view.CapacityKgPerDay = kg > 0 ? kg : -1;
            view.CommutersPerDay = CommutersPerDay(lines);
        }
    }
}
