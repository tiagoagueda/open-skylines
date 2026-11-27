using System;

namespace OpenSkylines.Core.Transport
{
    /// <summary>
    /// How a car with no free bay where it is going cruises for one (issue
    /// #173; see docs/design/TRAFFIC.md, "Cruising for a space"). It drives to
    /// the road by the door first; there, and after every loop, it looks again
    /// for a free bay, within a walk that widens each loop
    /// (<see cref="SearchMetres"/>). With none, it drives a loop: out to a point
    /// on a ring round the destination (<see cref="LoopTarget"/>), one of eight
    /// compass points, turning three points on each loop so it sweeps every side
    /// of the block. The order is fixed by the trip's id, so runs replay the
    /// same. After <see cref="MaxLoops"/> loops or <see cref="MaxSeconds"/> of
    /// cruising it gives up and leaves the car at the roadside where it is,
    /// unlawfully (<see cref="GivesUp"/>; fines and time limits come with
    /// issues #176 and #183). Unity-free so it can be tested on its own.
    /// </summary>
    public static class ParkingCruise
    {
        /// <summary>Loops a car drives before it gives up.</summary>
        public const int MaxLoops = 6;

        /// <summary>Longest a car cruises before it gives up, seconds (from reaching the door).</summary>
        public const double MaxSeconds = 15 * 60;

        /// <summary>How much further the driver will walk after each loop, metres.</summary>
        public const double WidenMetres = 100;

        /// <summary>Farthest a cruising driver will park from the door, metres.</summary>
        public const double MaxSearchMetres = 800;

        /// <summary>Radius of the first loop round the destination, and how much each loop goes further out, metres.</summary>
        public const double FirstLoopMetres = 120;
        public const double LoopStepMetres = 80;

        /// <summary>Directions a loop may be tried in when the first has no road: the opposite side, then the two across.</summary>
        public const int DirectionsTried = 4;

        static readonly int[] s_Fallback = { 0, 4, 2, 6 };

        const double Diagonal = 0.70710678118654752;

        /// <summary>The eight compass points, east first, anticlockwise (exact, so every machine finds the same lanes).</summary>
        static readonly double[] s_X = { 1, Diagonal, 0, -Diagonal, -1, -Diagonal, 0, Diagonal };
        static readonly double[] s_Z = { 0, Diagonal, 1, Diagonal, 0, -Diagonal, -1, -Diagonal };

        /// <summary>How far from the door a free bay is looked for after <paramref name="loops"/> loops (0 on reaching the door), metres.</summary>
        public static double SearchMetres(double walkMetres, int loops) => Math.Min(Math.Max(walkMetres, 0) + Math.Max(loops, 0) * WidenMetres, Math.Max(walkMetres, MaxSearchMetres));

        /// <summary>Radius of loop number <paramref name="loop"/> (0 the first), metres: never beyond where bays are looked for.</summary>
        public static double LoopRadius(double walkMetres, int loop) => Math.Min(FirstLoopMetres + Math.Max(loop, 0) * LoopStepMetres, SearchMetres(walkMetres, loop + 1));

        /// <summary>The compass point (0-7, east first, anticlockwise) loop <paramref name="loop"/> heads for, on its <paramref name="attempt"/>th try.</summary>
        public static int Direction(ulong tripId, int loop, int attempt)
        {
            ulong mixed = tripId * 0x9E3779B97F4A7C15UL;
            int first = (int)(mixed >> 61);
            return (first + Math.Max(loop, 0) * 3 + s_Fallback[Math.Abs(attempt) % DirectionsTried]) & 7;
        }

        /// <summary>The point loop <paramref name="loop"/> drives to round a destination at (<paramref name="x"/>, <paramref name="z"/>), map metres.</summary>
        public static (double x, double z) LoopTarget(double x, double z, double walkMetres, ulong tripId, int loop, int attempt)
        {
            int d = Direction(tripId, loop, attempt);
            double r = LoopRadius(walkMetres, loop);
            return (x + s_X[d] * r, z + s_Z[d] * r);
        }

        /// <summary>Whether a car that has driven <paramref name="loops"/> loops in <paramref name="seconds"/> of cruising stops looking.</summary>
        public static bool GivesUp(int loops, double seconds) => loops >= MaxLoops || seconds >= MaxSeconds;

        /// <summary>Share of car trips that cruised (0-1).</summary>
        public static double Share(int cruised, int carTrips) => carTrips <= 0 ? 0 : Math.Min(1.0, Math.Max(0, cruised) / (double)carTrips);

        /// <summary>Average cruise of the trips that cruised: seconds and metres each.</summary>
        public static double Average(double total, int cruised) => cruised <= 0 ? 0 : total / cruised;
    }
}
