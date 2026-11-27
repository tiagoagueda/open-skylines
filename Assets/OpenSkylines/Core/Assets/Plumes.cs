using System;
using OpenSkylines.Core.Sky;

namespace OpenSkylines.Core.Assets
{
    /// <summary>The look of one kind of plume: how its puffs rise, grow, fade and how dark they are.</summary>
    public readonly struct PlumeStyle
    {
        /// <summary>Puffs in the air at once from one point.</summary>
        public readonly int Puffs;

        /// <summary>Seconds a puff lives, from the chimney's mouth until it has faded away.</summary>
        public readonly float Life;

        /// <summary>How fast a puff leaves the mouth, metres a second; it slows as it cools.</summary>
        public readonly float Rise;

        /// <summary>A puff's radius at the mouth and how much it grows a second, metres.</summary>
        public readonly float Radius, Growth;

        /// <summary>How opaque a fresh puff is, 0 to 1.</summary>
        public readonly float Opacity;

        /// <summary>Its colour, 0 (soot black) to 1 (white steam).</summary>
        public readonly float Shade;

        public PlumeStyle(int puffs, float life, float rise, float radius, float growth, float opacity, float shade)
        {
            Puffs = puffs;
            Life = life;
            Rise = rise;
            Radius = radius;
            Growth = growth;
            Opacity = opacity;
            Shade = shade;
        }
    }

    /// <summary>One puff of a plume at a moment: where it is from the point it came out of, metres, how big and how opaque.</summary>
    public readonly struct Puff
    {
        public readonly float X, Y, Z;
        public readonly float Radius;
        public readonly float Opacity;

        public Puff(float x, float y, float z, float radius, float opacity)
        {
            X = x;
            Y = y;
            Z = z;
            Radius = radius;
            Opacity = opacity;
        }
    }

    /// <summary>
    /// Chimney smoke and steam (#382), as plain arithmetic so it can be
    /// tested and stays the same frame to frame: each point of a living
    /// <c>smoke</c> or <c>steam</c> effect (<see cref="AssetAnimation"/>) gives
    /// off a few puffs, each at a phase of its life worked out from the
    /// movement clock alone, so there is no particle state to keep, save or
    /// pool. The effect's driver (use) thins the plume out; the wind
    /// (<see cref="WindField"/>) carries it downwind and bends it over; the
    /// camera's distance fades it. Presentation only: nothing
    /// here feeds back into the simulation.
    /// </summary>
    public static class Plumes
    {
        /// <summary>Coal, wood and oil smoke: grey, slow, lingering.</summary>
        public static readonly PlumeStyle Smoke = new PlumeStyle(8, 10f, 1.6f, 1.0f, 0.45f, 0.55f, 0.38f);

        /// <summary>Water vapour from cooling towers, vents and laundries: white, fast, gone quickly.</summary>
        public static readonly PlumeStyle Steam = new PlumeStyle(7, 6f, 2.6f, 1.6f, 0.9f, 0.75f, 0.96f);

        /// <summary>The style of an effect name, or false for effects that are not plumes (water, shimmer).</summary>
        public static bool TryStyle(string effect, out PlumeStyle style)
        {
            switch (effect)
            {
                case "smoke":
                    style = Smoke;
                    return true;
                case "steam":
                    style = Steam;
                    return true;
                default:
                    style = default;
                    return false;
            }
        }

        /// <summary>Plumes are drawn in full this near the camera, metres, and fade out to nothing at <see cref="FadeTo"/>.</summary>
        public const float FadeFrom = 700f, FadeTo = 2600f;

        /// <summary>How much of a plume shows from this far off, 1 near to 0 beyond <see cref="FadeTo"/>.</summary>
        public static float DistanceFade(float metres)
        {
            if (metres <= FadeFrom) return 1f;
            if (metres >= FadeTo) return 0f;
            float t = (metres - FadeFrom) / (FadeTo - FadeFrom);
            return 1f - t * t * (3f - 2f * t);
        }

        /// <summary>How fast the air carries a plume sideways, metres a second: a light air when calm, a gale at 1.</summary>
        public static float DriftSpeed(float wind) => 0.6f + 9f * Clamp01(wind);

        /// <summary>A number from 0 to 1 fixed for a point in the world, so that neighbouring chimneys do not puff in step.</summary>
        public static float Seed(float x, float y, float z)
        {
            unchecked
            {
                uint h = (uint)(int)MathF.Round(x * 4f) * 0x9E3779B1u;
                h ^= (uint)(int)MathF.Round(y * 4f) * 0x85EBCA77u;
                h ^= (uint)(int)MathF.Round(z * 4f) * 0xC2B2AE3Du;
                h ^= h >> 15;
                h *= 0x2C1B3C6Du;
                h ^= h >> 12;
                return (h & 0xFFFFFF) / (float)0x1000000;
            }
        }

        /// <summary>
        /// Puff <paramref name="index"/> (0 to <see cref="PlumeStyle.Puffs"/> - 1)
        /// of a plume at <paramref name="seconds"/> of the movement clock, from a
        /// point with this <paramref name="seed"/>, at the effect's strength
        /// <paramref name="value"/> (0 to 1), in this <paramref name="wind"/>
        /// (<see cref="WindField.Now"/>): carried downwind faster and laid over
        /// more the stronger it is. Its opacity is 0 when it does not show.
        /// </summary>
        public static Puff At(in PlumeStyle style, int index, double seconds, float seed, float value, in WindSample wind)
        {
            value = Clamp01(value);
            if (value <= 0f || style.Puffs <= 0 || style.Life <= 0f) return default;

            // Each puff's own place in the cycle; the seed shifts the whole plume.
            double cycle = seconds / style.Life + (index + seed) / style.Puffs;
            float phase = (float)(cycle - Math.Floor(cycle));
            float age = phase * style.Life;

            // A weak plume (a building barely in use) puffs less: some puffs stay out.
            float keep = Hash01(index, (long)Math.Floor(cycle), seed);
            if (keep > 0.25f + 0.75f * value) return default;

            // It rises, slowing as it cools, and leans over more the stronger the wind.
            float strength = wind.Strength;
            float lean = 1f / (1f + 3f * strength);
            float y = style.Rise * style.Life * (1f - MathF.Exp(-age / (0.45f * style.Life))) * 0.55f * lean + 0.2f;
            float dx = wind.DownwindX, dz = wind.DownwindZ;
            float across = DriftSpeed(strength) * age;

            // A little sideways wander, its own for each puff.
            float wobble = 0.25f * style.Radius * (1f + age);
            float w = (index * 2.39996f) + seed * 6.2832f;
            float x = dx * across + wobble * MathF.Sin(w + age * 0.7f);
            float z = dz * across + wobble * MathF.Cos(w * 1.3f + age * 0.6f);

            float radius = (style.Radius + style.Growth * age) * (0.7f + 0.3f * value);

            // Fades in at the mouth, thins out as it spreads.
            float fadeIn = Clamp01(phase / 0.08f);
            float fadeOut = (1f - phase) * MathF.Sqrt(1f - phase);
            float opacity = style.Opacity * fadeIn * fadeOut * (0.5f + 0.5f * value);
            return new Puff(x, y, z, radius, opacity);
        }

        static float Hash01(int index, long round, float seed)
        {
            unchecked
            {
                uint h = (uint)index * 0x27D4EB2Fu ^ (uint)round * 0x165667B1u ^ (uint)(seed * 16777216f) * 0x9E3779B1u;
                h ^= h >> 15;
                h *= 0x85EBCA77u;
                h ^= h >> 13;
                return (h & 0xFFFF) / 65536f;
            }
        }

        static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
    }
}
