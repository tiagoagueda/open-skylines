using System;
using OpenSkylines.Core.Zoning;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>The two sounds of a building or demolition site.</summary>
    public enum SiteSoundKind
    {
        /// <summary>A crane's motors and gears as it lifts and slews.</summary>
        Crane = 0,

        /// <summary>Drills and breakers.</summary>
        Drill = 1,
    }

    /// <summary>
    /// How building sites are heard (issue #794, docs/AUDIO.md "Building
    /// sites"): from what the site shows at its progress
    /// (<see cref="SiteLook"/>), a crane where one stands and drills while there
    /// is something to drill or break, each in bursts of its own, by day only.
    /// Unity-free so it can be tested. Presentation only.
    /// </summary>
    public static class SiteSoundRules
    {
        public const string Crane = "site.crane";
        public const string Drill = "site.drill";

        /// <summary>Cranes and drills heard at once, at most.</summary>
        public const int CraneVoices = 2;
        public const int DrillVoices = 3;

        public const float CraneRange = 220f, CraneNear = 25f, CraneLoudness = 0.3f;
        public const float DrillRange = 260f, DrillNear = 15f, DrillLoudness = 0.4f;

        /// <summary>The hours sites work, on the city's clock: quiet at night.</summary>
        public const float WorkFromHour = 7f, WorkToHour = 19f;

        public static string SoundId(SiteSoundKind kind) => kind == SiteSoundKind.Crane ? Crane : Drill;

        public static bool IsSiteSound(string id) => id == Crane || id == Drill;

        public static bool Working(float hourOfDay) => hourOfDay >= WorkFromHour && hourOfDay < WorkToHour;

        /// <summary>Whether a crane lifts on the site: a tower or mobile crane stands there (never on a demolition).</summary>
        public static bool HasCrane(in SiteLook look) => !look.IsDemolition && (look.TowerCrane || look.MobileCrane);

        /// <summary>How hard the drills and breakers go, 0 (none: the site being set up, or finished) to 1.</summary>
        public static float Drilling(in SiteLook look)
        {
            if (look.IsDemolition)
            {
                return look.Demolition switch
                {
                    DemolitionPhase.StripOut => 0.5f,
                    DemolitionPhase.TakeDown => 1f,
                    DemolitionPhase.Clearance => 0.8f,
                    _ => 0f,
                };
            }

            return look.Phase switch
            {
                SitePhase.Excavation => 0.7f,
                SitePhase.Foundations => 1f,
                SitePhase.Structure => 0.85f,
                SitePhase.Envelope => 0.6f,
                SitePhase.Finishing => 0.35f,
                _ => 0f,
            };
        }

        /// <summary>
        /// Whether a site's crane or drill is going at <paramref name="seconds"/>
        /// of real time: bursts with rests between, each site and kind at a
        /// period and a phase of its own, so a row of sites never sounds in step.
        /// </summary>
        public static bool InBurst(SiteSoundKind kind, int site, double seconds)
        {
            unchecked
            {
                uint h = (uint)site * 2654435761u + (uint)kind * 40503u;
                h ^= h >> 15;
                h *= 2246822519u;
                h ^= h >> 13;
                double own = (h & 1023) / 1023.0, phase = ((h >> 10) & 1023) / 1023.0;
                double period = kind == SiteSoundKind.Crane ? 16.0 + 8.0 * own : 7.0 + 5.0 * own;
                double share = kind == SiteSoundKind.Crane ? 0.55 : 0.4;
                double t = seconds / period + phase;
                return t - Math.Floor(t) < share;
            }
        }
    }

    /// <summary>
    /// Synthesises the site loops, for when no package provides a
    /// <c>site.*</c> sound file: deterministic, seamless and made at load, as
    /// <see cref="VehicleSynth"/> makes the vehicles' (CC0).
    /// </summary>
    public static class SiteSynth
    {
        public const int SampleRate = VehicleSynth.SampleRate;

        /// <summary>Length of each loop, in seconds.</summary>
        public const float Seconds = 2f;

        /// <summary>Blows of the drill in a loop (18 a second).</summary>
        const int Blows = 36;

        /// <summary>A mono loop for a kind, samples from -1 to 1.</summary>
        public static float[] Render(SiteSoundKind kind, int sampleRate = SampleRate)
        {
            int n = (int)(sampleRate * Seconds);
            float loop = n / (float)sampleRate;
            var random = new Random(2000 + (int)kind);
            var samples = new float[n];
            if (kind == SiteSoundKind.Crane)
            {
                // The winch motor's hum, the gears' whine over it and a little rattle.
                VehicleSynth.AddNoise(samples, random, sampleRate, 400f, 0.25f);
                VehicleSynth.AddTone(samples, sampleRate, loop, 98f, 0.22f);
                VehicleSynth.AddTone(samples, sampleRate, loop, 196f, 0.1f);
                VehicleSynth.AddTone(samples, sampleRate, loop, 640f, 0.06f);
                VehicleSynth.AddTone(samples, sampleRate, loop, 647f, 0.05f);
            }
            else
            {
                VehicleSynth.AddNoise(samples, random, sampleRate, 900f, 0.12f);
                for (int i = 0; i < Blows; i++)
                {
                    VehicleSynth.AddClack(samples, random, sampleRate, i * loop / Blows, 0.55f + 0.2f * (float)random.NextDouble());
                }
            }

            VehicleSynth.Normalise(samples, 0.8f);
            return samples;
        }
    }
}
