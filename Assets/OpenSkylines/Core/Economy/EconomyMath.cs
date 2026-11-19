using System;

namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// Fixed-point units of the economy. Every amount is a whole number so
    /// the simulation gives the same result on every machine:
    /// <list type="bullet">
    /// <item>money in <b>cents</b> (<c>long</c>);</item>
    /// <item>quantities of goods in <b>milli-units</b> ("mu"): 1 tonne = 1000 mu
    /// (one mu is a kilogram), 1 hour of service = 1000 mu;</item>
    /// <item>prices in <b>cents per whole unit</b> (per tonne, per hour, per item);</item>
    /// <item>rates and shares in <b>basis points</b> (100 bp = 1 %);</item>
    /// <item>positions in whole <b>metres</b>, map coordinates.</item>
    /// </list>
    /// </summary>
    public static class EconomyMath
    {
        public const long MilliPerUnit = 1000;
        public const int BasisPoints = 10_000;
        public const long MsPerHour = 3_600_000;
        public const long MsPerDay = 24 * MsPerHour;

        /// <summary>a * b / c, rounded towards zero, without overflowing on the way (decimal is exact and deterministic).</summary>
        public static long MulDiv(long a, long b, long c)
        {
            if (c == 0)
            {
                return 0;
            }

            decimal r = (decimal)a * b / c;
            if (r >= long.MaxValue) return long.MaxValue;
            if (r <= long.MinValue) return long.MinValue;
            return (long)decimal.Truncate(r);
        }

        /// <summary>Value in cents of <paramref name="quantityMu"/> milli-units at <paramref name="priceCents"/> per unit.</summary>
        public static long Value(long quantityMu, long priceCents) => MulDiv(quantityMu, priceCents, MilliPerUnit);

        /// <summary>How many milli-units <paramref name="cents"/> buy at <paramref name="priceCents"/> per unit.</summary>
        public static long Affordable(long cents, long priceCents) => priceCents <= 0 ? long.MaxValue : MulDiv(cents, MilliPerUnit, priceCents);

        /// <summary>amount * bp / 10 000.</summary>
        public static long ApplyBp(long amount, long bp) => MulDiv(amount, bp, BasisPoints);

        public static long Clamp(long v, long min, long max) => v < min ? min : v > max ? max : v;

        /// <summary>Integer square root (floor), for distances.</summary>
        public static long Sqrt(long v)
        {
            if (v <= 0)
            {
                return 0;
            }

            long r = (long)Math.Sqrt(v);
            // Correct the double's rounding so the result is exact on every machine.
            while (r * r > v) r--;
            while ((r + 1) * (r + 1) <= v) r++;
            return r;
        }

        /// <summary>Whole hours since 1970 of a calendar time.</summary>
        public static long HourNumber(long calendarMs) => FloorDiv(calendarMs, MsPerHour);

        public static long FloorDiv(long a, long b) => a >= 0 ? a / b : -((-a + b - 1) / b);
    }

    /// <summary>A point on the map in whole metres (X east, Z north, as the terrain).</summary>
    [Serializable]
    public readonly struct MapPoint : IEquatable<MapPoint>
    {
        public readonly int X;
        public readonly int Z;

        public MapPoint(int x, int z)
        {
            X = x;
            Z = z;
        }

        /// <summary>Straight-line distance in metres.</summary>
        public long DistanceTo(MapPoint other)
        {
            long dx = (long)other.X - X, dz = (long)other.Z - Z;
            return EconomyMath.Sqrt(dx * dx + dz * dz);
        }

        public bool Equals(MapPoint other) => X == other.X && Z == other.Z;
        public override bool Equals(object obj) => obj is MapPoint p && Equals(p);
        public override int GetHashCode() => (X * 397) ^ Z;
        public override string ToString() => $"({X} m, {Z} m)";
    }

    /// <summary>
    /// Small deterministic random generator (SplitMix64) for the economy, so
    /// the model stays plain C#. Seed it from the world seed, a stream id and
    /// the calendar hour; never from the wall clock.
    /// </summary>
    public struct EconomyRandom
    {
        ulong m_State;

        public EconomyRandom(uint worldSeed, uint stream, long hour)
        {
            m_State = ((ulong)worldSeed << 32) ^ stream * 0x9E3779B97F4A7C15UL ^ (ulong)hour * 0xBF58476D1CE4E5B9UL;
            Next();
        }

        public ulong Next()
        {
            ulong z = m_State += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        /// <summary>Whole number from 0 to <paramref name="max"/> - 1.</summary>
        public int Range(int max) => max <= 0 ? 0 : (int)(Next() % (ulong)max);

        /// <summary>True with probability <paramref name="bp"/> / 10 000.</summary>
        public bool Chance(long bp) => bp > 0 && (long)(Next() % EconomyMath.BasisPoints) < bp;
    }
}
