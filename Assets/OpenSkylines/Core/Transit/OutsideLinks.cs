using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// Lines that leave the map through an external connection: coach lines by
    /// a road off the edge (#185, <see cref="CoachLinks"/>) and train lines by a
    /// railway off the edge (#211): commuter, intercity and high-speed trains.
    /// The shared rules, by the line's kind: which kinds may leave, how fast
    /// they run beyond the map, how long they rest at the far town, the
    /// distances the player may set, and the passengers they carry to and from
    /// the outside world (summed groups of riders, <see cref="IsOutsideRider"/>,
    /// who need no trip in town; commuters and visitors as people of their own
    /// are #212). The line's far terminus is the map edge, a stop of its round
    /// with <see cref="CoachLinks.EdgeKey"/> that riders in town do not walk to.
    /// Whole-number arithmetic only, so every machine gets the same numbers.
    /// See docs/TRANSIT.md, "Lines beyond the map".
    /// </summary>
    public static class OutsideLinks
    {
        /// <summary>Whether a line of this kind may leave the map: coaches, and commuter, intercity and high-speed trains.</summary>
        public static bool CanLeaveMap(TransitMode mode) =>
            mode == TransitMode.Coach || mode == TransitMode.CommuterRail || mode == TransitMode.HeavyRail || mode == TransitMode.HighSpeedRail;

        /// <summary>Whether such a line leaves by a railway (else by a road).</summary>
        public static bool ByRail(TransitMode mode) =>
            mode == TransitMode.CommuterRail || mode == TransitMode.HeavyRail || mode == TransitMode.HighSpeedRail || mode == TransitMode.Freight;

        /// <summary>Average speed beyond the map, stops included, km/h.</summary>
        public static int OutsideKmh(TransitMode mode) => mode switch
        {
            TransitMode.CommuterRail => 60,
            TransitMode.HeavyRail => 110,
            TransitMode.HighSpeedRail => 220,
            TransitMode.Freight => 70, // freight trains wait in loops for the passenger trains (#207)
            _ => CoachLinks.OutsideKmh,
        };

        /// <summary>The rest at the far town between arriving and leaving again, seconds.</summary>
        public static int FarLayoverSeconds(TransitMode mode) => mode switch
        {
            TransitMode.CommuterRail => 10 * 60,
            TransitMode.HeavyRail or TransitMode.HighSpeedRail or TransitMode.Freight => 30 * 60,
            _ => CoachLinks.FarLayoverSeconds,
        };

        /// <summary>The far town's distance a new line gets, km.</summary>
        public static int DefaultDistanceKm(TransitMode mode) => mode switch
        {
            TransitMode.CommuterRail => 30,
            TransitMode.HeavyRail => 150,
            TransitMode.HighSpeedRail => 300,
            _ => CoachLinks.DefaultDistanceKm,
        };

        public static int MinDistanceKm(TransitMode mode) => CoachLinks.MinDistanceKm;

        /// <summary>The furthest the far town may be: commuter trains 150 km, other trains 1 500, coaches as <see cref="CoachLinks.MaxDistanceKm"/>.</summary>
        public static int MaxDistanceKm(TransitMode mode) => mode switch
        {
            TransitMode.CommuterRail => 150,
            TransitMode.HeavyRail or TransitMode.HighSpeedRail or TransitMode.Freight => 1500,
            _ => CoachLinks.MaxDistanceKm,
        };

        /// <summary>The distance as the player may set it for this kind of line.</summary>
        public static int ClampKm(TransitMode mode, int km) => Math.Max(MinDistanceKm(mode), Math.Min(MaxDistanceKm(mode), km));

        /// <summary>Metres a vehicle runs beyond the map on one trip out and back.</summary>
        public static float OutsideMetres(TransitMode mode, int distanceKm) => 2f * ClampKm(mode, distanceKm) * 1000f;

        /// <summary>
        /// Metres one leg of a line stands for: its run on the map and, on the leg that
        /// leaves the map, the run beyond it. The accounts (vehicle-km) and the fleet's
        /// odometer (wear, breakdowns, battery, retirement) both count this (#539).
        /// </summary>
        public static float LegMetres(float onMapMetres, bool leavesMap, float outsideMetres) =>
            onMapMetres + (leavesMap ? outsideMetres : 0f);

        /// <summary>Seconds a vehicle is away beyond the map: out, the rest at the far town, and back.</summary>
        public static int OutsideSeconds(TransitMode mode, int distanceKm)
        {
            int kmh = OutsideKmh(mode);
            return (2 * ClampKm(mode, distanceKm) * 3600 + kmh - 1) / kmh + FarLayoverSeconds(mode);
        }

        // ------------------------------------------------------------ passengers

        /// <summary>
        /// How full a vehicle runs to or from the outside world in a calendar
        /// hour, thousandths of its capacity: into town most in the morning
        /// peak (7-9), out most in the evening one (16-19), half full or less
        /// in the day and evening, few at night. Commuter trains swing more
        /// between the peaks, intercity and high-speed trains and coaches less.
        /// </summary>
        public static int LoadPermille(TransitMode mode, int hour, bool intoTown)
        {
            hour = ((hour % 24) + 24) % 24;
            bool commuter = mode == TransitMode.CommuterRail;
            int towardsPeak = hour >= 7 && hour < 9 ? (intoTown ? 1 : -1)
                : hour >= 16 && hour < 19 ? (intoTown ? -1 : 1)
                : 0;
            if (hour < 6 || hour >= 23)
            {
                return 100;
            }

            return towardsPeak switch
            {
                1 => commuter ? 850 : 700,
                -1 => commuter ? 250 : 350,
                _ => hour >= 20 ? 250 : 400,
            };
        }

        /// <summary>Passengers to or from the outside world on one vehicle of <paramref name="capacity"/> places in a calendar hour.</summary>
        public static int Passengers(TransitMode mode, int capacity, int hour, bool intoTown) =>
            (int)((long)Math.Max(0, capacity) * LoadPermille(mode, hour, intoTown) / 1000);

        /// <summary>
        /// A ticket to or from a town <paramref name="distanceKm"/> beyond the map,
        /// cents: a base fare and a rate a kilometre (coaches cheapest, high-speed dearest).
        /// </summary>
        public static long FareCents(TransitMode mode, int distanceKm)
        {
            int km = ClampKm(mode, distanceKm);
            return mode switch
            {
                TransitMode.CommuterRail => 150 + 8L * km,
                TransitMode.HeavyRail => 300 + 9L * km,
                TransitMode.HighSpeedRail => 500 + 13L * km,
                _ => 200 + 6L * km,
            };
        }

        /// <summary>
        /// <paramref name="total"/> split over <paramref name="places"/> as evenly as
        /// whole numbers allow, the first places getting one more; empty for no places.
        /// </summary>
        public static int[] Spread(int total, int places)
        {
            if (places <= 0)
            {
                return Array.Empty<int>();
            }

            total = Math.Max(0, total);
            var shares = new int[places];
            for (int i = 0; i < places; i++)
            {
                shares[i] = total / places + (i < total % places ? 1 : 0);
            }

            return shares;
        }

        // ------------------------------------------------------------ riders

        /// <summary>Trip ids of riders to and from the outside world carry this bit; the people model's never do.</summary>
        public const ulong RiderTag = 1UL << 63;

        /// <summary>Whether a rider stands for passengers to or from the outside world rather than a trip of someone in town.</summary>
        public static bool IsOutsideRider(Rider rider) => rider != null && (rider.TripId & RiderTag) != 0;

        /// <summary>
        /// A group of <paramref name="count"/> passengers to or from the outside world on line
        /// <paramref name="line"/>, boarding at round place <paramref name="boardAt"/> and
        /// getting off at <paramref name="alightAt"/>; <paramref name="serial"/> tells groups apart.
        /// </summary>
        public static Rider MakeRider(int line, int boardAt, int alightAt, int count, ulong serial)
        {
            var rider = new Rider { TripId = RiderTag | (serial & ~RiderTag), Count = Math.Max(1, count) };
            rider.Legs.Add(new TransitLeg(line, boardAt, alightAt));
            return rider;
        }

        /// <summary>
        /// The places of a round (of <paramref name="roundCount"/> places, the edge at
        /// <paramref name="edgeIndex"/>) where passengers for the outside world get on: the
        /// places before the edge. Passengers from outside get off at the places after it, round to the first.
        /// </summary>
        public static List<int> TownPlaces(int roundCount, int edgeIndex, bool beforeEdge)
        {
            var list = new List<int>();
            if (edgeIndex < 0 || edgeIndex >= roundCount)
            {
                return list;
            }

            if (beforeEdge)
            {
                for (int i = 0; i < edgeIndex; i++) list.Add(i);
            }
            else
            {
                for (int i = edgeIndex + 1; i < roundCount; i++) list.Add(i);
                if (edgeIndex != 0) list.Add(0);
            }

            return list;
        }
    }
}
