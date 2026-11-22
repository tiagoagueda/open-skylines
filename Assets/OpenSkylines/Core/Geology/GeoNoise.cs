using System;

namespace OpenSkylines.Core.Geology
{
    /// <summary>
    /// Deterministic hashing and smooth value noise for geology, in plain
    /// integer and double arithmetic (no Unity.Mathematics, no System.Random),
    /// so the same seed gives the same ground everywhere.
    /// </summary>
    public static class GeoNoise
    {
        /// <summary>A well-mixed 32-bit hash of a seed and two integers.</summary>
        public static uint Hash(uint seed, int x, int z)
        {
            unchecked
            {
                uint h = seed * 0x9E3779B1u;
                h ^= (uint)x * 0x85EBCA77u;
                h = (h << 13) | (h >> 19);
                h ^= (uint)z * 0xC2B2AE3Du;
                h ^= h >> 16;
                h *= 0x7FEB352Du;
                h ^= h >> 15;
                h *= 0x846CA68Bu;
                h ^= h >> 16;
                return h;
            }
        }

        public static uint Hash(uint a, uint b) => Hash(a, (int)b, 0x5BD1E995);

        /// <summary>Hash to [0, 1).</summary>
        public static double Unit(uint seed, int x, int z) => (Hash(seed, x, z) >> 8) * (1.0 / (1 << 24));

        /// <summary>Smooth value noise in [0, 1], one feature per unit of x and z.</summary>
        public static double Value(uint seed, double x, double z)
        {
            double fx = Math.Floor(x), fz = Math.Floor(z);
            int ix = (int)fx, iz = (int)fz;
            double tx = x - fx, tz = z - fz;
            tx = tx * tx * (3.0 - 2.0 * tx);
            tz = tz * tz * (3.0 - 2.0 * tz);
            double a = Unit(seed, ix, iz), b = Unit(seed, ix + 1, iz);
            double c = Unit(seed, ix, iz + 1), d = Unit(seed, ix + 1, iz + 1);
            double ab = a + (b - a) * tx, cd = c + (d - c) * tx;
            return ab + (cd - ab) * tz;
        }

        /// <summary>Two octaves of value noise in [0, 1].</summary>
        public static double Fractal(uint seed, double x, double z) =>
            (Value(seed, x, z) * 2.0 + Value(seed ^ 0xA511E9B3u, x * 2.03 + 17.1, z * 2.03 - 5.3)) / 3.0;

        /// <summary>Tuned so <see cref="Uniformish"/> is close to uniform (checked by a test).</summary>
        internal const double Spread = 0.1;

        /// <summary>
        /// Roughly uniform in [0, 1): two-octave noise pushed through an
        /// approximation of its own distribution, so "below 0.3" covers about 30 % of the land.
        /// </summary>
        public static double Uniformish(uint seed, double x, double z)
        {
            double v = Fractal(seed, x, z);
            // The sum is roughly bell-shaped around 0.5; a sigmoid made of basic
            // operations only (exact in IEEE arithmetic on every platform) flattens it.
            double s = (v - 0.5) / Spread;
            double u = 0.5 + 0.5 * s / (1.0 + Math.Abs(s));
            return u >= 1.0 ? 0.999999 : u < 0.0 ? 0.0 : u;
        }
    }
}
