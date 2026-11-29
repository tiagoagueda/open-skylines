using System;
using System.Collections.Generic;

namespace OpenSkylines.Presentation.Sky
{
    /// <summary>One point of light of a celebration: where it is from the show's place, its colour and how wide it glows (metres).</summary>
    public readonly struct FireworkGlow
    {
        public readonly float X, Y, Z, Size;

        /// <summary>0 to <see cref="FireworkShow.Colours"/> - 1.</summary>
        public readonly int Colour;

        public FireworkGlow(float x, float y, float z, float size, int colour)
        {
            X = x;
            Y = y;
            Z = z;
            Size = size;
            Colour = colour;
        }
    }

    /// <summary>
    /// The shows waiting for the night (issue #782, docs/SKY.md "Fireworks"):
    /// a milestone or a landmark's opening is celebrated at once after dark,
    /// else on the next night the sky shows. One show at a time; places close
    /// together share one, and past <see cref="MostWaiting"/> no more queue.
    /// Unity-free so it can be tested. Local to this machine, never saved.
    /// </summary>
    public sealed class FireworkNights
    {
        /// <summary>It is night enough when the daylight (0 night to 1 day) is under this.</summary>
        public const double NightUnder = 0.2;

        public const int MostWaiting = 3;

        /// <summary>Two places closer than this share one show, metres.</summary>
        public const float MergeWithin = 200f;

        /// <summary>A show's place; without one it is wherever the player looks when it starts.</summary>
        public struct Show
        {
            public bool HasPlace;
            public float X, Y, Z;

            /// <summary>Picks the show's pattern.</summary>
            public int Seed;
        }

        readonly List<Show> m_Waiting = new List<Show>();
        int m_Asked;

        public int Waiting => m_Waiting.Count;

        public bool Showing { get; private set; }

        /// <summary>The show going on; meaningful while <see cref="Showing"/>.</summary>
        public Show Current { get; private set; }

        /// <summary>Real seconds since the show began.</summary>
        public float Elapsed { get; private set; }

        /// <summary>Asks for a show at a place; false when one already going or waiting covers it, or too many wait.</summary>
        public bool AddAt(float x, float y, float z)
        {
            var show = new Show { HasPlace = true, X = x, Y = y, Z = z, Seed = ++m_Asked };
            if (Showing && Current.HasPlace && Near(Current, show)) return false;
            for (int i = 0; i < m_Waiting.Count; i++)
            {
                if (!m_Waiting[i].HasPlace)
                {
                    m_Waiting[i] = show; // the show with a place takes over the one with none
                    return true;
                }

                if (Near(m_Waiting[i], show)) return false;
            }

            if (m_Waiting.Count >= MostWaiting) return false;
            m_Waiting.Add(show);
            return true;
        }

        /// <summary>Asks for a show with no place of its own: any other waiting or going on celebrates it too.</summary>
        public bool AddAnywhere()
        {
            if (Showing || m_Waiting.Count > 0) return false;
            m_Waiting.Add(new Show { Seed = ++m_Asked });
            return true;
        }

        /// <summary>
        /// Passes <paramref name="seconds"/> of real time under
        /// <paramref name="daylight"/>; true when a show has just begun. A show
        /// begun goes on to its end.
        /// </summary>
        public bool Pass(float seconds, double daylight)
        {
            if (Showing)
            {
                Elapsed += Math.Max(0f, seconds);
                if (Elapsed < FireworkShow.Seconds) return false;
                Showing = false;
            }

            if (m_Waiting.Count == 0 || !(daylight < NightUnder)) return false;
            Current = m_Waiting[0];
            m_Waiting.RemoveAt(0);
            Elapsed = 0f;
            Showing = true;
            return true;
        }

        /// <summary>Gives the show going on, which had no place, the one it is held at.</summary>
        public void Place(float x, float y, float z)
        {
            Show show = Current;
            show.HasPlace = true;
            show.X = x;
            show.Y = y;
            show.Z = z;
            Current = show;
        }

        static bool Near(in Show a, in Show b)
        {
            float dx = a.X - b.X, dz = a.Z - b.Z;
            return dx * dx + dz * dz <= MergeWithin * MergeWithin;
        }
    }

    /// <summary>
    /// What a show looks like at a moment, as points of light, from its time
    /// and seed alone: rockets that climb and burst (<see cref="Rockets"/>), or,
    /// with reduced motion, a ring of still lights that fade in and out
    /// (<see cref="Lights"/>): nothing flashes or flies.
    /// </summary>
    public static class FireworkShow
    {
        /// <summary>How long a show lasts, real seconds.</summary>
        public const float Seconds = 24f;

        public const int Colours = 5;

        public const int RocketCount = 14;
        public const int SparksPerRocket = 42;
        public const float FirstLaunch = 0.3f, BetweenLaunches = 1.4f, Climb = 1.6f, SparkLife = 2.4f;

        public const int LightCount = 16;
        public const float LightRingRadius = 45f, LightFade = 5f;

        /// <summary>Adds the rockets climbing and the sparks burning at <paramref name="elapsed"/> seconds.</summary>
        public static void Rockets(float elapsed, int seed, List<FireworkGlow> into)
        {
            for (int r = 0; r < RocketCount; r++)
            {
                float t = elapsed - FirstLaunch - r * BetweenLaunches;
                if (t < 0f || t >= Climb + SparkLife) continue;
                float angle = Roll(seed, r, 1) * 2f * MathF.PI;
                float aside = 10f + 40f * Roll(seed, r, 2);
                float x = MathF.Cos(angle) * aside, z = MathF.Sin(angle) * aside;
                float top = 90f + 70f * Roll(seed, r, 3);
                int colour = Math.Min(Colours - 1, (int)(Roll(seed, r, 4) * Colours));
                if (t < Climb)
                {
                    float u = 1f - t / Climb;
                    into.Add(new FireworkGlow(x, top * (1f - u * u), z, 2.5f, 0));
                    continue;
                }

                float s = t - Climb;
                // Sparks fly apart against the air's drag and fall, shrinking as they burn out.
                float spread = 62f / 1.8f * (1f - MathF.Exp(-1.8f * s));
                float fall = 4f * s * s;
                float size = 3.2f * (1f - s / SparkLife);
                for (int i = 0; i < SparksPerRocket; i++)
                {
                    // Evenly over a sphere (a golden-angle spiral), turned differently for each rocket.
                    float up = 1f - 2f * (i + 0.5f) / SparksPerRocket;
                    float flat = MathF.Sqrt(MathF.Max(0f, 1f - up * up));
                    float turn = i * 2.39996323f + angle;
                    into.Add(new FireworkGlow(x + MathF.Cos(turn) * flat * spread, top + up * spread - fall,
                        z + MathF.Sin(turn) * flat * spread, size, colour));
                }
            }
        }

        /// <summary>Adds the still lights of the reduced-motion celebration at <paramref name="elapsed"/> seconds.</summary>
        public static void Lights(float elapsed, int seed, List<FireworkGlow> into)
        {
            float fade = MathF.Min(1f, MathF.Min(elapsed, Seconds - elapsed) / LightFade);
            if (!(fade > 0f)) return;
            for (int i = 0; i < LightCount; i++)
            {
                float angle = i * 2f * MathF.PI / LightCount;
                into.Add(new FireworkGlow(MathF.Cos(angle) * LightRingRadius, 22f + 14f * (i & 1),
                    MathF.Sin(angle) * LightRingRadius, 7f * fade, (i + seed) % Colours));
            }
        }

        /// <summary>A fixed number from 0 to 1 for one thing of one rocket of one show.</summary>
        static float Roll(int seed, int rocket, int salt)
        {
            unchecked
            {
                uint h = (uint)seed * 2654435761u ^ (uint)rocket * 2246822519u ^ (uint)salt * 3266489917u;
                h ^= h >> 15;
                h *= 668265263u;
                h ^= h >> 13;
                return (h & 0xFFFF) / 65535f;
            }
        }
    }
}
