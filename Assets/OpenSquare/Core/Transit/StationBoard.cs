using System;
using System.Collections.Generic;

namespace OpenSquare.Core.Transit
{
    /// <summary>One departure of a line's cycle: from which station, which way, and when in the cycle.</summary>
    public readonly struct CycleDeparture
    {
        public readonly int Station;

        /// <summary>On the way back (a there-and-back line's second pass).</summary>
        public readonly bool Return;

        /// <summary>Seconds into the cycle at which a vehicle at the start of the cycle leaves.</summary>
        public readonly double Offset;

        public CycleDeparture(int station, bool isReturn, double offset)
        {
            Station = station;
            Return = isReturn;
            Offset = offset;
        }
    }

    /// <summary>
    /// Departure boards for the lines whose vehicles run a fixed cycle on the
    /// movement clock, so nothing is saved and nothing needs the vehicles'
    /// places (issue #829): a ferry, a monorail, a funicular, and a helicopter
    /// shuttle's timetable. Each line gives the departures of its cycle
    /// (<see cref="OutAndBack"/>, <see cref="Shuttle"/>); the board says when
    /// the evenly spread vehicles next leave a station
    /// (<see cref="Cyclic"/>). Estimates for display; they change nothing.
    /// </summary>
    public static class StationBoard
    {
        /// <summary>
        /// The departures of a vehicle that goes out through the stations and
        /// back: <paramref name="sectionSeconds"/> from each station to the
        /// next, <paramref name="dwellSeconds"/> at each station on the way,
        /// <paramref name="turnSeconds"/> at each end. At the start of the
        /// cycle it leaves station 0. The cycle is
        /// <see cref="OutAndBackCycle"/> long.
        /// </summary>
        public static List<CycleDeparture> OutAndBack(IReadOnlyList<double> sectionSeconds, double dwellSeconds, double turnSeconds)
        {
            var list = new List<CycleDeparture>();
            int n = sectionSeconds?.Count ?? 0;
            if (n == 0)
            {
                return list;
            }

            double t = 0;
            for (int k = 0; k < n; k++)
            {
                list.Add(new CycleDeparture(k, false, t));
                t += sectionSeconds[k] + (k < n - 1 ? dwellSeconds : 0);
            }

            t += turnSeconds;
            for (int k = n - 1; k >= 0; k--)
            {
                list.Add(new CycleDeparture(k + 1, true, t));
                t += sectionSeconds[k] + (k > 0 ? dwellSeconds : 0);
            }

            return list;
        }

        /// <summary>Seconds of the cycle <see cref="OutAndBack"/> describes.</summary>
        public static double OutAndBackCycle(IReadOnlyList<double> sectionSeconds, double dwellSeconds, double turnSeconds)
        {
            int n = sectionSeconds?.Count ?? 0;
            if (n == 0)
            {
                return 0;
            }

            double trips = 0;
            foreach (double s in sectionSeconds) trips += s;
            return 2 * trips + 2.0 * (n - 1) * dwellSeconds + 2.0 * turnSeconds;
        }

        /// <summary>
        /// Two stations, a car leaving each after the dwell of every trip
        /// (a funicular: both cars stand for the dwell, then both go). The
        /// cycle is one trip: dwell and run.
        /// </summary>
        public static List<CycleDeparture> Shuttle(double dwellSeconds) =>
            new List<CycleDeparture> { new CycleDeparture(0, false, dwellSeconds), new CycleDeparture(1, true, dwellSeconds) };

        /// <summary>
        /// The next departures from one station of a line whose
        /// <paramref name="vehicles"/> are spread evenly round a cycle of
        /// <paramref name="cycleSeconds"/>, vehicle <c>j</c> being <c>j/vehicles</c>
        /// of the cycle on at <paramref name="nowSeconds"/> of service. At most
        /// <paramref name="perDeparture"/> from each of the cycle's departures
        /// from that station (each way, on a line there and back), soonest
        /// first; <see cref="BoardDeparture.Place"/> is the index in
        /// <paramref name="cycle"/>.
        /// </summary>
        public static List<BoardDeparture> Cyclic(int line, double cycleSeconds, int vehicles, double nowSeconds,
            IReadOnlyList<CycleDeparture> cycle, int station, int perDeparture)
        {
            var result = new List<BoardDeparture>();
            if (cycle == null || cycleSeconds <= 0 || vehicles <= 0 || perDeparture <= 0)
            {
                return result;
            }

            for (int i = 0; i < cycle.Count; i++)
            {
                if (cycle[i].Station != station)
                {
                    continue;
                }

                var own = new List<BoardDeparture>();
                for (int j = 0; j < vehicles; j++)
                {
                    double into = (nowSeconds + j * (cycleSeconds / vehicles)) % cycleSeconds;
                    if (into < 0) into += cycleSeconds;
                    double wait = (cycle[i].Offset - into) % cycleSeconds;
                    if (wait < 0) wait += cycleSeconds;
                    for (int round = 0; round < perDeparture; round++)
                    {
                        own.Add(new BoardDeparture { Line = line, Place = i, Seconds = (float)(wait + round * cycleSeconds), Vehicle = j });
                    }
                }

                own.Sort(DepartureBoard.Compare);
                if (own.Count > perDeparture) own.RemoveRange(perDeparture, own.Count - perDeparture);
                result.AddRange(own);
            }

            result.Sort(DepartureBoard.Compare);
            return result;
        }

        /// <summary>
        /// The departures with their offsets stretched by <paramref name="to"/> over <paramref name="from"/>: a
        /// cycle worked out from the line's centre line, fitted to the cycle
        /// the vehicles really run (a monorail's beams lie either side of it).
        /// </summary>
        public static List<CycleDeparture> Scale(IReadOnlyList<CycleDeparture> cycle, double from, double to)
        {
            var list = new List<CycleDeparture>();
            if (cycle == null)
            {
                return list;
            }

            double k = from > 0 && to > 0 ? to / from : 1.0;
            foreach (CycleDeparture d in cycle) list.Add(new CycleDeparture(d.Station, d.Return, d.Offset * k));
            return list;
        }

        /// <summary>
        /// A helicopter shuttle's next departures from a pad: one every
        /// <paramref name="headwayMinutes"/> from <paramref name="openMinute"/>
        /// up to, not including, <paramref name="closeMinute"/> (as
        /// <see cref="HeliFlights"/>), the same minutes from each pad. The
        /// times are seconds from <paramref name="minuteOfDay"/>, in game
        /// minutes; empty when no more leave today.
        /// </summary>
        public static List<BoardDeparture> Helicopter(int line, int place, int openMinute, int closeMinute, int headwayMinutes, double minuteOfDay, int count)
        {
            var result = new List<BoardDeparture>();
            if (headwayMinutes <= 0 || closeMinute <= openMinute || count <= 0)
            {
                return result;
            }

            int departures = (closeMinute - openMinute + headwayMinutes - 1) / headwayMinutes;
            for (int k = 0; k < departures && result.Count < count; k++)
            {
                double minute = openMinute + k * headwayMinutes;
                if (minute < minuteOfDay)
                {
                    continue;
                }

                result.Add(new BoardDeparture { Line = line, Place = place, Seconds = (float)((minute - minuteOfDay) * 60.0), Vehicle = -1 });
            }

            return result;
        }

        /// <summary>
        /// The minute the day's service next starts after <paramref name="minuteOfDay"/>: the opening when it is still ahead, else -1 (no more today).
        /// </summary>
        public static int OpensAt(int openMinute, int closeMinute, double minuteOfDay) =>
            closeMinute <= openMinute ? -1 : minuteOfDay < openMinute ? openMinute : -1;
    }
}
