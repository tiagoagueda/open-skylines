using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>Who wades through a flooded street: each copes with a different depth.</summary>
    public enum Wader : byte
    {
        Walk,
        Bike,

        /// <summary>Cars, vans and (for now) lorries.</summary>
        Car,

        /// <summary>Buses and coaches: high floors and air intakes, they go deeper.</summary>
        Bus,
    }

    /// <summary>
    /// Water standing on a street, and what it does to the people and
    /// vehicles using it. Pure and in whole numbers, so every run of a game
    /// floods the same streets at the same time.
    ///
    /// <para><b>Depth.</b> Every utility solve, the rain the street's drains
    /// could not take (<see cref="Step"/>'s excess) raises the water; flat
    /// streets collect what runs off the ground around them, steep ones shed
    /// most of it downhill. With no excess the water goes down by what the
    /// drains (or, without drains, the gutters and verges) take away.</para>
    ///
    /// <para><b>Traffic.</b> Below <see cref="DampMm"/> nothing changes. Above
    /// it everyone slows down (<see cref="SpeedCap"/>), and from the depth each
    /// kind of traveller cannot wade (<see cref="WadeLimitMm"/>) the street is
    /// closed to them and routes go round it. Figures follow the usual advice
    /// to drivers: 30 cm of water floats a car, 15 cm reaches a bicycle's hubs,
    /// buses keep going to about 45 cm.</para>
    ///
    /// <para><b>Between streets.</b> Water runs between streets meeting at a
    /// junction, downhill and towards an even level (<see cref="Flow"/>);
    /// junctions hold the water reaching over them (<see cref="JunctionDepthsUm"/>);
    /// flooded roofs pour onto their street (<see cref="SpillDeciMmPerHour"/>).</para>
    /// </summary>
    public static class StreetFlooding
    {
        /// <summary>Water shallower than this is just a wet street, millimetres.</summary>
        public const int DampMm = 20;

        /// <summary>Kerbs overtopped and doorsteps reached from here: the street counts as flooded, millimetres.</summary>
        public const int FloodedMm = 50;

        /// <summary>Deepest water a street holds before it spills into the next, millimetres.</summary>
        public const int MaxDepthMm = 800;

        /// <summary>Rate a street with drains that have room again sheds its water, millimetres per hour.</summary>
        public const int DrainedRecedeMmPerHour = 40;

        /// <summary>Rate a street with no drains sheds its water through gutters, verges and soaking in, millimetres per hour.</summary>
        public const int UndrainedRecedeMmPerHour = 6;

        /// <summary>Grades (thousandths) below which a street is flat, and above which it is steep.</summary>
        public const int FlatGradePermille = 10, SteepGradePermille = 40;

        /// <summary>
        /// Share of the excess rain that stays on the street, thousandths: a
        /// flat street also gathers what runs off the land around it, a steep
        /// one sends most of it on downhill.
        /// </summary>
        public static int PondingPermille(int gradePermille)
        {
            int grade = Math.Abs(gradePermille);
            return grade < FlatGradePermille ? 2500 : grade < SteepGradePermille ? 1000 : 300;
        }

        /// <summary>
        /// The water on a street after <paramref name="seconds"/>, micrometres.
        /// <paramref name="excessDeciMmPerHour"/> is the rain falling on it that
        /// its drains (or gutters) could not take, tenths of a millimetre per
        /// hour; 0 or less lets the water go down.
        /// </summary>
        /// <param name="pouredDeciMmPerHour">Water poured straight onto the street, tenths of a mm per hour over its area: roofs of flooded buildings spilling onto it. Taken as it comes (no ponding); while it pours the water does not go down.</param>
        public static long Step(long depthUm, int excessDeciMmPerHour, bool drained, int gradePermille, long seconds, int pouredDeciMmPerHour = 0)
        {
            if (seconds <= 0)
            {
                return Math.Max(0, depthUm);
            }

            long depth = Math.Max(0, depthUm);
            if (excessDeciMmPerHour > 0 || pouredDeciMmPerHour > 0)
            {
                // tenths of mm per hour, x ponding / 1000 -> micrometres per second: x 100 / 3600.
                depth += (long)Math.Max(0, excessDeciMmPerHour) * PondingPermille(gradePermille) * seconds / 36_000;
                depth += (long)Math.Max(0, pouredDeciMmPerHour) * seconds / 36;
            }
            else
            {
                long recede = drained ? DrainedRecedeMmPerHour : UndrainedRecedeMmPerHour;
                depth -= recede * 1000 * seconds / 3600;
            }

            return Math.Min(Math.Max(0, depth), MaxDepthMm * 1000L);
        }

        /// <summary>Share of the difference in water level between two streets meeting at a junction that evens out per minute, thousandths.</summary>
        public const int FlowPermillePerMinute = 200;

        /// <summary>
        /// A street as a cell of standing water for <see cref="Flow"/> and
        /// <see cref="JunctionDepthsUm"/>: the junctions at its two ends
        /// (indices into the junctions), the height of the ground in its middle
        /// and the area of its carriageway.
        /// </summary>
        public struct Cell
        {
            public int NodeA, NodeB;
            public long GroundMm;
            public long AreaM2;
        }

        /// <summary>
        /// Lets the water on the streets run between neighbours over
        /// <paramref name="seconds"/>: at every junction, water goes from the
        /// street whose surface (ground plus water) stands higher to the lower
        /// one, towards an even level (<see cref="FlowPermillePerMinute"/>).
        /// Water runs downhill onto dry streets too, never uphill. No water is
        /// made (rounding only ever loses a little), and the result is the same whatever the
        /// order of the junctions: every move is worked out from the levels
        /// before the step, and no street gives more than it holds.
        /// <paramref name="depthUm"/> is changed in place.
        /// </summary>
        public static void Flow(long[] depthUm, Cell[] cells, int nodeCount, long seconds)
        {
            if (seconds <= 0 || cells.Length < 2 || nodeCount <= 0)
            {
                return;
            }

            // The streets meeting at each junction, in street order.
            var at = new List<int>[nodeCount];
            for (int i = 0; i < cells.Length; i++)
            {
                AddAt(at, cells[i].NodeA, i);
                if (cells[i].NodeB != cells[i].NodeA)
                {
                    AddAt(at, cells[i].NodeB, i);
                }
            }

            // How many neighbours each street shares a junction with (twice for one met at both ends).
            var neighbours = new int[cells.Length];
            foreach (List<int> streets in at)
            {
                if (streets != null)
                {
                    foreach (int s in streets)
                    {
                        neighbours[s] += streets.Count - 1;
                    }
                }
            }

            long share = Math.Min(1000L, FlowPermillePerMinute * seconds / 60);
            var before = (long[])depthUm.Clone();
            var moved = new long[cells.Length];   // micrometres x square metres (millilitres)
            foreach (List<int> streets in at)
            {
                if (streets == null)
                {
                    continue;
                }

                for (int a = 0; a < streets.Count; a++)
                {
                    for (int b = a + 1; b < streets.Count; b++)
                    {
                        int i = streets[a], j = streets[b];
                        long hi = cells[i].GroundMm * 1000 + before[i], hj = cells[j].GroundMm * 1000 + before[j];
                        if (hi == hj)
                        {
                            continue;
                        }

                        int from = hi > hj ? i : j, to = hi > hj ? j : i;
                        long areaFrom = Math.Max(1, cells[from].AreaM2), areaTo = Math.Max(1, cells[to].AreaM2);
                        long even = Math.Abs(hi - hj) * areaFrom / (areaFrom + areaTo) * areaTo;
                        long volume = Math.Min(before[from] * areaFrom, even) * share / 1000 / Math.Max(neighbours[from], neighbours[to]);
                        moved[from] -= volume;
                        moved[to] += volume;
                    }
                }
            }

            for (int i = 0; i < cells.Length; i++)
            {
                if (moved[i] != 0)
                {
                    // Round what a street gives up, and what it gets, down: water is never made.
                    long area = Math.Max(1, cells[i].AreaM2);
                    long change = moved[i] >= 0 ? moved[i] / area : -((-moved[i] + area - 1) / area);
                    long depth = before[i] + change;
                    depthUm[i] = Math.Min(Math.Max(0, depth), MaxDepthMm * 1000L);
                }
            }
        }

        static void AddAt(List<int>[] at, int node, int street)
        {
            if (node >= 0 && node < at.Length)
            {
                (at[node] ??= new List<int>()).Add(street);
            }
        }

        /// <summary>
        /// The water standing in each junction, micrometres: the deepest of the
        /// streets meeting there whose surface reaches over the junction's
        /// ground (and no deeper than that street's water). A junction a little
        /// above a flooded street stays shallower or dry; one level with it
        /// floods as deep.
        /// </summary>
        public static long[] JunctionDepthsUm(long[] depthUm, Cell[] cells, long[] nodeGroundMm)
        {
            var result = new long[nodeGroundMm.Length];
            for (int i = 0; i < cells.Length; i++)
            {
                long d = depthUm[i];
                if (d <= 0)
                {
                    continue;
                }

                Reach(result, cells[i].NodeA, cells[i].GroundMm * 1000 + d, d, nodeGroundMm);
                Reach(result, cells[i].NodeB, cells[i].GroundMm * 1000 + d, d, nodeGroundMm);
            }

            return result;
        }

        static void Reach(long[] result, int node, long surfaceUm, long depthUm, long[] nodeGroundMm)
        {
            if (node < 0 || node >= result.Length)
            {
                return;
            }

            long water = Math.Min(depthUm, surfaceUm - nodeGroundMm[node] * 1000);
            if (water > result[node])
            {
                result[node] = water;
            }
        }

        /// <summary>
        /// Roof water spilling onto a street, tenths of a mm per hour over the
        /// street's <paramref name="areaM2"/>, from the flow off flooded roofs
        /// in millilitres per second (1 mm on 1 m² is 1 litre).
        /// </summary>
        public static int SpillDeciMmPerHour(long flowMlPerS, long areaM2) =>
            flowMlPerS <= 0 ? 0 : (int)Math.Min(int.MaxValue, flowMlPerS * 36 / Math.Max(1, areaM2));

        /// <summary>The deepest water each kind of traveller still goes through, millimetres; at this depth and above the street is closed to them.</summary>
        public static int WadeLimitMm(Wader wader) => wader switch
        {
            Wader.Walk => 250,
            Wader.Bike => 150,
            Wader.Bus => 450,
            _ => 300,
        };

        /// <summary>Whether a traveller can use a street with this much water on it.</summary>
        public static bool Passable(Wader wader, int depthMm) => depthMm < WadeLimitMm(wader);

        /// <summary>
        /// The fastest anyone goes through water this deep, metres per second,
        /// or <see cref="float.PositiveInfinity"/> when it does not slow them.
        /// Past the wade limit the street is closed; this then gives a crawl,
        /// for whoever was already on it.
        /// </summary>
        public static float SpeedCap(Wader wader, int depthMm)
        {
            if (depthMm < DampMm)
            {
                return float.PositiveInfinity;
            }

            switch (wader)
            {
                case Wader.Walk:
                    return depthMm < 100 ? 1.0f : 0.6f;
                case Wader.Bike:
                    return depthMm < 75 ? 3.0f : 1.5f;
                case Wader.Bus:
                    return depthMm < 150 ? 5.6f : 2.2f;            // 20 km/h, then 8 km/h
                default:
                    return depthMm < 100 ? 8.3f : depthMm < 150 ? 5.6f : 2.8f; // 30, 20, 10 km/h
            }
        }
    }
}
