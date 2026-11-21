using System;

namespace OpenSkylines.Core.Geology
{
    /// <summary>
    /// Invents plausible geology for a map that has none from real data: large
    /// provinces of bedrock (a few tens of kilometres across, with ragged
    /// borders), then what the landscape says on top of them: river sand and
    /// gravel on valley floors, marsh and dunes along low coasts, peat on wet
    /// uplands, old hard rock exposed in high mountains.
    ///
    /// A pure function of the seed, the sea level and layer 0, so it needs no
    /// storage and gives the same map everywhere.
    /// </summary>
    public sealed class GeologyGenerator
    {
        public readonly uint Seed;
        public readonly float SeaLevel;
        readonly GeologyModel.HeightFunc m_Height;

        /// <summary>Spacing of province centres, metres.</summary>
        public const double ProvinceSize = 18_000.0;

        /// <summary>How far province borders wander, metres.</summary>
        public const double BorderWarp = 5_000.0;

        /// <summary>Distance to the four points the valley test compares a point with, metres.</summary>
        public const float ValleyProbe = 500f;

        // Bedrock provinces and how often each occurs (sum 32).
        static readonly (GeologyUnit unit, int weight)[] s_Provinces =
        {
            (GeologyUnit.MarlBasin, 6),
            (GeologyUnit.Limestone, 4),
            (GeologyUnit.Sandstone, 4),
            (GeologyUnit.Granite, 4),
            (GeologyUnit.Schist, 4),
            (GeologyUnit.ClayVale, 3),
            (GeologyUnit.Chalk, 2),
            (GeologyUnit.GlacialTill, 2),
            (GeologyUnit.Volcanic, 1),
            (GeologyUnit.CoalMeasures, 1),
            (GeologyUnit.SaltBasin, 1),
        };

        public GeologyGenerator(uint seed, float seaLevel, GeologyModel.HeightFunc originalHeight)
        {
            Seed = seed;
            SeaLevel = seaLevel;
            m_Height = originalHeight ?? throw new ArgumentNullException(nameof(originalHeight));
        }

        /// <summary>The bedrock province at a point, ignoring the landscape.</summary>
        public GeologyUnit ProvinceAt(double x, double z)
        {
            // Warp the point, then take the nearest jittered centre (Voronoi cells).
            uint warpSeed = GeoNoise.Hash(Seed, 0x3A1, 7);
            double wx = x + (GeoNoise.Fractal(warpSeed, x / 9_000.0, z / 9_000.0) - 0.5) * 2.0 * BorderWarp;
            double wz = z + (GeoNoise.Fractal(warpSeed ^ 0x77u, x / 9_000.0 + 31.7, z / 9_000.0 - 12.9) - 0.5) * 2.0 * BorderWarp;
            double gx = wx / ProvinceSize, gz = wz / ProvinceSize;
            int cx = (int)Math.Floor(gx), cz = (int)Math.Floor(gz);
            double best = double.MaxValue;
            uint bestHash = 0;
            uint cellSeed = GeoNoise.Hash(Seed, 0xCE11, 3);
            for (int j = cz - 1; j <= cz + 1; j++)
            {
                for (int i = cx - 1; i <= cx + 1; i++)
                {
                    uint h = GeoNoise.Hash(cellSeed, i, j);
                    double px = i + (h & 0xFFFF) / 65536.0;
                    double pz = j + (h >> 16) / 65536.0;
                    double d = (px - gx) * (px - gx) + (pz - gz) * (pz - gz);
                    if (d < best)
                    {
                        best = d;
                        bestHash = GeoNoise.Hash(h, i, j);
                    }
                }
            }

            int pick = (int)(bestHash % 32u);
            foreach ((GeologyUnit unit, int weight) in s_Provinces)
            {
                if (pick < weight)
                {
                    return unit;
                }

                pick -= weight;
            }

            return GeologyUnit.MarlBasin;
        }

        /// <summary>The unit at a point, landscape included.</summary>
        public GeologyUnit UnitAt(float x, float z)
        {
            GeologyUnit province = ProvinceAt(x, z);
            float h = m_Height(x, z);
            float above = h - SeaLevel;
            uint seed = GeoNoise.Hash(Seed, 0x1A7D, 5);

            // Shallow sea floor and low coast.
            if (above < 0f)
            {
                return above > -15f ? GeologyUnit.CoastalMarsh : province;
            }

            if (above < 4f)
            {
                return GeoNoise.Value(seed, x / 1_500.0, z / 1_500.0) < 0.45 ? GeologyUnit.DuneSand : GeologyUnit.CoastalMarsh;
            }

            float mean = 0.25f * (m_Height(x + ValleyProbe, z) + m_Height(x - ValleyProbe, z) + m_Height(x, z + ValleyProbe) + m_Height(x, z - ValleyProbe));
            float relief = h - mean;

            // Valley floors below a few hundred metres fill with river deposits.
            if (relief < -6f && above < 400f && Slope(x, z, h) < 0.05f)
            {
                return GeologyUnit.Alluvium;
            }

            // High mountains: the soft cover has eroded away.
            if (above > 900f && IsSoftCover(province))
            {
                return GeoNoise.Value(seed ^ 0x2Bu, x / 6_000.0, z / 6_000.0) < 0.5 ? GeologyUnit.Granite : GeologyUnit.Schist;
            }

            // Wet, flat uplands on impermeable ground grow blanket bog.
            if ((province == GeologyUnit.GlacialTill || province == GeologyUnit.Granite || province == GeologyUnit.Schist) &&
                above > 200f && above < 800f && Math.Abs(relief) < 5f && GeoNoise.Value(seed ^ 0x9Fu, x / 2_000.0, z / 2_000.0) > 0.72)
            {
                return GeologyUnit.PeatBog;
            }

            return province;
        }

        float Slope(float x, float z, float h)
        {
            const float step = 32f;
            float sx = Math.Abs(m_Height(x + step, z) - h);
            float sz = Math.Abs(m_Height(x, z + step) - h);
            return Math.Max(sx, sz) / step;
        }

        static bool IsSoftCover(GeologyUnit unit) =>
            unit == GeologyUnit.MarlBasin || unit == GeologyUnit.ClayVale || unit == GeologyUnit.Chalk ||
            unit == GeologyUnit.SaltBasin || unit == GeologyUnit.CoalMeasures || unit == GeologyUnit.Sandstone;
    }
}
