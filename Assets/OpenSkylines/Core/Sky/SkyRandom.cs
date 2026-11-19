using System;

namespace OpenSkylines.Core.Sky
{
    /// <summary>
    /// A small deterministic random stream for the weather, seeded from the
    /// world seed, a stream id and a day or hour number. Plain integer
    /// arithmetic (SplitMix64), so it gives the same numbers on every machine
    /// and in plain .NET tests, and the weather of any hour depends only on
    /// the seed and the hours before it, not on frame rate or update order.
    /// </summary>
    public struct SkyRandom
    {
        ulong m_State;

        public SkyRandom(uint worldSeed, uint streamId, long index)
        {
            m_State = ((ulong)worldSeed << 32) ^ streamId ^ (ulong)index * 0x9E3779B97F4A7C15UL;
            // Mix the seed so neighbouring indices start far apart.
            NextULong();
            NextULong();
        }

        public ulong NextULong()
        {
            ulong z = m_State += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        /// <summary>Uniform in [0, 1).</summary>
        public float NextFloat() => (NextULong() >> 40) * (1f / (1 << 24));

        /// <summary>Uniform in [min, max).</summary>
        public float Range(float min, float max) => min + (max - min) * NextFloat();

        /// <summary>Uniform integer in [min, max).</summary>
        public int Range(int min, int max) => max <= min ? min : min + (int)(NextULong() % (ulong)(max - min));

        public bool Chance(float probability) => NextFloat() < probability;

        /// <summary>
        /// Roughly normal, mean 0 and standard deviation 1, from four uniform
        /// draws: no logarithm, so it is exact on every machine. Bounded to ±3.5.
        /// </summary>
        public float Normal() => (NextFloat() + NextFloat() + NextFloat() + NextFloat() - 2f) * 1.7320508f;

        /// <summary>
        /// Exponentially distributed with the given mean, cut at 6 times the
        /// mean: how much a wet day brings, most days a little, a few a lot.
        /// </summary>
        public float Exponential(float mean)
        {
            float u = NextFloat();
            return mean * Math.Min(6f, (float)-Math.Log(1.0 - u));
        }
    }
}
