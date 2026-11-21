using System;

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
        public static long Step(long depthUm, int excessDeciMmPerHour, bool drained, int gradePermille, long seconds)
        {
            if (seconds <= 0)
            {
                return Math.Max(0, depthUm);
            }

            long depth = Math.Max(0, depthUm);
            if (excessDeciMmPerHour > 0)
            {
                // tenths of mm per hour, x ponding / 1000 -> micrometres per second: x 100 / 3600.
                depth += (long)excessDeciMmPerHour * PondingPermille(gradePermille) * seconds / 36_000;
            }
            else
            {
                long recede = drained ? DrainedRecedeMmPerHour : UndrainedRecedeMmPerHour;
                depth -= recede * 1000 * seconds / 3600;
            }

            return Math.Min(Math.Max(0, depth), MaxDepthMm * 1000L);
        }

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
