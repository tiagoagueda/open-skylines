using System;

namespace OpenSkylines.Core.Sky
{
    /// <summary>
    /// The pattern of broken cloud for cloud shadows and for the stars and
    /// moon that clouds hide: a fixed, seamlessly tiling noise field, cut at
    /// the level that covers the weather's cloud fraction, drifting with the
    /// wind. Plain C#, so the presenter only copies it into a texture
    /// (tested in <c>NightSkyTests</c>).
    /// </summary>
    public sealed class CloudLayer
    {
        /// <summary>Softness of the cloud edges, in noise units either side of the cut.</summary>
        public const float EdgeSoftness = 0.05f;

        /// <summary>Darkest a cloud shadow gets under broken cloud (1 - this of the sunlight gets through).</summary>
        public const float MaxShadow = 0.6f;

        /// <summary>Clouds drift faster than the wind at the ground: about twice, at cloud height.</summary>
        public const float CloudWindFactor = 2f;

        public readonly int Size;
        readonly float[] m_Noise;
        readonly float[] m_Sorted;

        /// <summary>A tiling field of <paramref name="size"/> × <paramref name="size"/> cells (a power of two of 32 or more).</summary>
        public CloudLayer(int size = 128, uint seed = 0xC10D5u)
        {
            if (size < 32 || (size & (size - 1)) != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(size), "a power of two of 32 or more");
            }

            Size = size;
            m_Noise = new float[size * size];
            // Four octaves of tiling value noise: 4, 8, 16 and 32 cells across, each half as strong.
            float amplitude = 1f;
            for (int octave = 0, cells = 4; octave < 4; octave++, cells *= 2, amplitude *= 0.5f)
            {
                var lattice = new float[cells * cells];
                var random = new SkyRandom(seed, 0xC1u, octave);
                for (int i = 0; i < lattice.Length; i++)
                {
                    lattice[i] = random.NextFloat();
                }

                float step = (float)cells / size;
                for (int y = 0; y < size; y++)
                {
                    float fy = y * step;
                    int y0 = (int)fy;
                    float ty = Smooth(fy - y0);
                    int y1 = (y0 + 1) % cells;
                    for (int x = 0; x < size; x++)
                    {
                        float fx = x * step;
                        int x0 = (int)fx;
                        float tx = Smooth(fx - x0);
                        int x1 = (x0 + 1) % cells;
                        float a = lattice[y0 * cells + x0] + (lattice[y0 * cells + x1] - lattice[y0 * cells + x0]) * tx;
                        float b = lattice[y1 * cells + x0] + (lattice[y1 * cells + x1] - lattice[y1 * cells + x0]) * tx;
                        m_Noise[y * size + x] += (a + (b - a) * ty) * amplitude;
                    }
                }
            }

            // Stretch to [0, 1].
            float min = float.MaxValue, max = float.MinValue;
            foreach (float v in m_Noise)
            {
                min = Math.Min(min, v);
                max = Math.Max(max, v);
            }

            float range = Math.Max(max - min, 1e-6f);
            for (int i = 0; i < m_Noise.Length; i++)
            {
                m_Noise[i] = (m_Noise[i] - min) / range;
            }

            m_Sorted = (float[])m_Noise.Clone();
            Array.Sort(m_Sorted);
        }

        static float Smooth(float t) => t * t * (3f - 2f * t);

        /// <summary>The raw noise, 0 to 1, wrapping at the edges.</summary>
        public float NoiseAt(int x, int y) => m_Noise[(y & (Size - 1)) * Size + (x & (Size - 1))];

        /// <summary>
        /// The noise level above which a cell is cloud, so that the share of
        /// cloud is <paramref name="cover"/>: the field's own quantile, so a
        /// cover of 0.3 really clouds 30 % of the ground.
        /// </summary>
        public float Threshold(float cover)
        {
            if (cover <= 0f)
            {
                return 1f + 2f * EdgeSoftness;
            }

            if (cover >= 1f)
            {
                return -2f * EdgeSoftness;
            }

            int index = (int)Math.Round((1.0 - cover) * (m_Sorted.Length - 1));
            return m_Sorted[index];
        }

        /// <summary>Cloud density of a cell, 0 (clear) to 1, for the cut of <see cref="Threshold"/>.</summary>
        public float DensityAt(int x, int y, float threshold)
        {
            float t = Climate.Clamp01((NoiseAt(x, y) - (threshold - EdgeSoftness)) / (2f * EdgeSoftness));
            return t * t * (3f - 2f * t);
        }

        /// <summary>
        /// Share of the direct light that reaches the ground under a cloud of
        /// <paramref name="density"/>, 1 in the clear. The shadows fade out as
        /// the sky closes over, since an overcast sky is evenly dim and the
        /// sky presenter already dims the light for it.
        /// </summary>
        public static float ShadowTransmission(float density, float cover)
        {
            float c = Climate.Clamp01(cover);
            float contrast = 1f - c * c * c * c;
            return 1f - MaxShadow * Climate.Clamp01(density) * contrast;
        }

        /// <summary>
        /// How far the clouds move over <paramref name="seconds"/> in a wind
        /// blowing from <paramref name="windFromDegrees"/> (azimuth) at
        /// <paramref name="windSpeed"/> metres a second at the ground: X east
        /// and Z north, in metres, downwind.
        /// </summary>
        public static (double X, double Z) Drift(float windFromDegrees, float windSpeed, double seconds)
        {
            double to = Astronomy.Rad(windFromDegrees + 180.0);
            double distance = Math.Max(0f, windSpeed) * CloudWindFactor * seconds;
            return (Math.Sin(to) * distance, Math.Cos(to) * distance);
        }
    }
}
