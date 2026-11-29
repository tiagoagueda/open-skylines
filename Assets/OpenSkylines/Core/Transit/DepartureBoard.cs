using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Transit
{
    /// <summary>A line's vehicle as a departure board sees it.</summary>
    public struct BoardVehicle
    {
        /// <summary>The place in the line's round it stands at or last left; below 0 at the depot (not on the board until it reaches a stop).</summary>
        public int At;

        /// <summary>Whether it is under way from <see cref="At"/> to the next place.</summary>
        public bool OnLeg;

        /// <summary>Under way: seconds since it left <see cref="At"/>.</summary>
        public float LegElapsedSeconds;

        /// <summary>Standing at <see cref="At"/>: seconds until it may leave.</summary>
        public float WaitSeconds;
    }

    /// <summary>One departure expected from a stop.</summary>
    public struct BoardDeparture
    {
        public int Line;

        /// <summary>The place in the line's round it leaves from (a two-way line calls at most stops twice, once each way).</summary>
        public int Place;

        /// <summary>Seconds from now, on the movement clock (the one headways and waits are in).</summary>
        public float Seconds;

        /// <summary>Which of the line's vehicles, by its index in the list given.</summary>
        public int Vehicle;
    }

    /// <summary>
    /// A stop's next departures (issue #676), from where each line's vehicles
    /// are now: each runs the rest of its leg and the legs after it at the
    /// times the line has learnt (running and dwell), rests the layover at a
    /// terminus, and leaves a terminus only the headway after the one before
    /// it. An estimate, as a real board's: traffic, full vehicles and signals
    /// change it. While a line does not run (no headway), a vehicle runs on to
    /// its next terminus and stays there. For display; it changes nothing.
    /// </summary>
    public static class DepartureBoard
    {
        /// <summary>
        /// The next departures of one line from the places of its round in
        /// <paramref name="places"/>, soonest first, at most
        /// <paramref name="perPlace"/> from each place.
        /// </summary>
        /// <param name="legSeconds">Seconds from each place of the round to the next.</param>
        /// <param name="termini">The places where vehicles rest.</param>
        /// <param name="layoverSeconds">The rest at a terminus.</param>
        /// <param name="headwaySeconds">Seconds between departures from a terminus now; 0 while the line does not run.</param>
        /// <param name="sinceLastDeparture">At a terminus, seconds since a vehicle last left it; below 0 when none has.</param>
        public static List<BoardDeparture> Estimate(int line, IReadOnlyList<float> legSeconds, IReadOnlyList<int> termini, float layoverSeconds,
            int headwaySeconds, Func<int, float> sinceLastDeparture, IReadOnlyList<BoardVehicle> vehicles, IReadOnlyList<int> places, int perPlace)
        {
            var result = new List<BoardDeparture>();
            int n = legSeconds?.Count ?? 0;
            if (n < 2 || vehicles == null || places == null || places.Count == 0 || perPlace <= 0)
            {
                return result;
            }

            var terminus = new bool[n];
            if (termini != null)
            {
                foreach (int t in termini)
                {
                    if (t >= 0 && t < n) terminus[t] = true;
                }
            }

            var wanted = new int[n];
            int left = 0;
            foreach (int p in places)
            {
                if (p >= 0 && p < n && wanted[p] == 0)
                {
                    wanted[p] = perPlace;
                    left += perPlace;
                }
            }

            // When each terminus may next be left.
            var free = new float[n];
            for (int p = 0; p < n; p++)
            {
                float since = terminus[p] && sinceLastDeparture != null ? sinceLastDeparture(p) : -1f;
                free[p] = since < 0f ? 0f : Math.Max(0f, headwaySeconds - since);
            }

            // Each vehicle's next departure: the place and the earliest time.
            var place = new int[vehicles.Count];
            var time = new float[vehicles.Count];
            var running = new bool[vehicles.Count];
            for (int i = 0; i < vehicles.Count; i++)
            {
                BoardVehicle v = vehicles[i];
                if (v.At < 0 || v.At >= n)
                {
                    continue;
                }

                running[i] = true;
                if (v.OnLeg)
                {
                    place[i] = (v.At + 1) % n;
                    time[i] = Math.Max(0f, legSeconds[v.At] - v.LegElapsedSeconds) + (terminus[place[i]] ? layoverSeconds : 0f);
                }
                else
                {
                    place[i] = v.At;
                    time[i] = Math.Max(0f, v.WaitSeconds);
                }
            }

            // Departures in the order they happen, so a terminus's headway holds whichever vehicle is there first.
            int steps = n * vehicles.Count * (perPlace + 1) * 2;
            while (left > 0 && steps-- > 0)
            {
                int next = -1;
                float at = 0f;
                for (int i = 0; i < vehicles.Count; i++)
                {
                    if (!running[i]) continue;
                    float leaves = terminus[place[i]] ? Math.Max(time[i], free[place[i]]) : time[i];
                    if (next < 0 || leaves < at)
                    {
                        next = i;
                        at = leaves;
                    }
                }

                if (next < 0)
                {
                    break;
                }

                int from = place[next];
                if (terminus[from])
                {
                    if (headwaySeconds <= 0)
                    {
                        running[next] = false;
                        continue;
                    }

                    free[from] = at + headwaySeconds;
                }

                if (wanted[from] > 0)
                {
                    wanted[from]--;
                    left--;
                    result.Add(new BoardDeparture { Line = line, Place = from, Seconds = at, Vehicle = next });
                }

                int to = (from + 1) % n;
                place[next] = to;
                time[next] = at + Math.Max(1f, legSeconds[from]) + (terminus[to] ? layoverSeconds : 0f);
            }

            result.Sort(Compare);
            return result;
        }

        /// <summary>Soonest first; ties by line, place and vehicle, so a board does not shuffle.</summary>
        public static int Compare(BoardDeparture a, BoardDeparture b)
        {
            int c = a.Seconds.CompareTo(b.Seconds);
            if (c != 0) return c;
            c = a.Line.CompareTo(b.Line);
            if (c != 0) return c;
            c = a.Place.CompareTo(b.Place);
            return c != 0 ? c : a.Vehicle.CompareTo(b.Vehicle);
        }

        /// <summary>
        /// The minute of a service day from which the timetable next runs:
        /// <paramref name="minute"/> itself while it runs, a later period's
        /// start, or -1 when there is no more service that day.
        /// </summary>
        public static int ServiceFrom(Timetable timetable, ServiceDay day, int minute)
        {
            if (timetable == null)
            {
                return -1;
            }

            foreach (ServicePeriod p in timetable.Periods(day))
            {
                if (p.HeadwaySeconds > 0 && p.EndMinute > minute)
                {
                    return Math.Max(minute, p.StartMinute);
                }
            }

            return -1;
        }
    }
}
