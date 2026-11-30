using System;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Setup
{
    /// <summary>
    /// The timing of the game's splash screen (issue #830), a city that builds
    /// itself: the road rolls out, buildings rise one after another, the name
    /// appears and the windows light up, with a playful status line under it.
    /// Pure sums over the seconds since it began; <c>UI/Menu/SplashScreen.cs</c>
    /// draws them. With reduced motion the finished city is shown at once and
    /// for less time.
    /// </summary>
    public static class SplashPlan
    {
        public const float Seconds = 5f, ReducedSeconds = 2.2f;

        /// <summary>The fade into the start menu, at the end or when skipped, seconds.</summary>
        public const float FadeSeconds = 0.35f;

        /// <summary>How long each status line stays, seconds.</summary>
        public const float LineSeconds = 1.25f;

        public const int Buildings = 9;

        const float RoadFrom = 0.15f, RoadFor = 1.1f;
        const float FirstBuildingAt = 0.7f, BuildingEvery = 0.27f, BuildingFor = 0.85f;
        const float TitleAt = 1.9f, TitleFor = 0.6f;
        const float LightsAt = 3.3f, LightsFor = 1.2f;

        // The order the plots are built in, left to right being 0 to 8: here and there, not a sweep.
        static readonly int[] s_Order = { 4, 1, 6, 3, 8, 0, 5, 2, 7 };

        static readonly string[] s_Lines =
        {
            Translations.Mark("Surveying the land…"),
            Translations.Mark("Pouring foundations…"),
            Translations.Mark("Arguing about roundabouts…"),
            Translations.Mark("Asking the ducks to move upstream…"),
            Translations.Mark("Planting trees nobody asked for…"),
            Translations.Mark("Teaching the traffic lights to count…"),
            Translations.Mark("Untangling the water mains…"),
            Translations.Mark("Waiting for the crane operator's coffee…"),
            Translations.Mark("Naming streets after nobody in particular…"),
            Translations.Mark("Convincing the first residents…"),
            Translations.Mark("Painting the bus stops…"),
            Translations.Mark("Hiding the substation behind a hedge…"),
        };

        public static int LineCount => s_Lines.Length;

        /// <summary>
        /// Whether a launch shows the splash: not in batch mode, and not with
        /// any of the game's developer or automation switches (<c>-os…</c>),
        /// except <c>-ossplashshot</c>, which pictures it.
        /// </summary>
        public static bool ShouldShow(string[] arguments, bool batchMode)
        {
            if (batchMode) return false;
            bool other = false;
            foreach (string a in arguments ?? Array.Empty<string>())
            {
                if (string.Equals(a, ShotSwitch, StringComparison.OrdinalIgnoreCase)) return true;
                other |= a != null && a.StartsWith("-os", StringComparison.OrdinalIgnoreCase);
            }

            return !other;
        }

        /// <summary><c>-ossplashshot file.png</c>: saves a picture of the splash near its end and quits.</summary>
        public const string ShotSwitch = "-ossplashshot";

        public static float Length(bool reducedMotion) => reducedMotion ? ReducedSeconds : Seconds;

        /// <summary>The time the picture is drawn for: with reduced motion, always the finished city.</summary>
        public static float SceneTime(float seconds, bool reducedMotion) => reducedMotion ? Seconds : Math.Max(0f, Math.Min(seconds, Seconds));

        /// <summary>How much of the road is laid, 0 to 1.</summary>
        public static float Road(float t) => Ease((t - RoadFrom) / RoadFor);

        /// <summary>How tall a plot's building has risen, 0 to 1; plots are numbered from the left.</summary>
        public static float Building(int plot, float t) => Ease((t - StartOf(plot)) / BuildingFor);

        /// <summary>The plot the crane works at: the latest one started and not finished, or -1 when none is.</summary>
        public static int CranePlot(float t)
        {
            int plot = -1;
            float latest = float.MinValue;
            for (int i = 0; i < Buildings; i++)
            {
                float start = StartOf(i);
                if (t >= start && t < start + BuildingFor && start > latest)
                {
                    latest = start;
                    plot = i;
                }
            }

            return plot;
        }

        /// <summary>How far the game's name has appeared, 0 to 1.</summary>
        public static float Title(float t) => Ease((t - TitleAt) / TitleFor);

        /// <summary>The share of windows lit, 0 to 1.</summary>
        public static float Lights(float t) => Clamp((t - LightsAt) / LightsFor);

        /// <summary>
        /// The status line (English, marked for translation) at a time:
        /// <paramref name="seed"/> picks where in the list this launch starts, and
        /// no line repeats while the splash lasts.
        /// </summary>
        public static string Line(float seconds, int seed)
        {
            int start = (int)((uint)seed % (uint)s_Lines.Length);
            int step = (int)(Math.Max(0f, seconds) / LineSeconds);
            return s_Lines[(start + step) % s_Lines.Length];
        }

        static float StartOf(int plot)
        {
            int turn = Array.IndexOf(s_Order, plot);
            return FirstBuildingAt + BuildingEvery * Math.Max(0, turn);
        }

        static float Clamp(float x) => x < 0f ? 0f : x > 1f ? 1f : x;

        // Fast at first, settling in.
        static float Ease(float x)
        {
            float rest = 1f - Clamp(x);
            return 1f - rest * rest * rest;
        }
    }
}
