using System;

namespace OpenSquare.Presentation.Sky
{
    /// <summary>
    /// Building at night (issue #596, docs/SKY.md "Building at night"). While a
    /// tool is in hand the ambient light and the night's main light are lifted,
    /// and fade back when it is put down; the sky, the lamps and the lit
    /// windows keep the real night. As an option, a soft pool of light follows the pointer.
    /// Only the view changes; the clock and the simulation are untouched.
    /// Unity-free, so the rules are tested in .NET.
    /// </summary>
    public static class NightWork
    {
        /// <summary>The settings' "Spotlight under the cursor at night" (Settings, Graphics). Off by default.</summary>
        public static bool Spotlight { get; set; }

        /// <summary>The lift's starting strength, and the settings' default (issue #596): about dusk, and two and a half bright full moons.</summary>
        public const float DefaultLift = 0.3f;

        /// <summary>The strongest lift the settings offer.</summary>
        public const float MaxLift = 0.6f;

        /// <summary>
        /// The settings' "Light while building at night" (Settings, Graphics),
        /// 0 (off) to <see cref="MaxLift"/>: both <see cref="LiftedDaylight"/> and <see cref="LiftedMoonlight"/>.
        /// </summary>
        public static float LiftStrength
        {
            get => s_Lift;
            set => s_Lift = value < 0f || float.IsNaN(value) ? 0f : value > MaxLift ? MaxLift : value;
        }

        static float s_Lift = DefaultLift;

        /// <summary>The daylight the ambient light is drawn with, at least, while a tool is in hand: about dusk (sun 2° down) at the default.</summary>
        public static float LiftedDaylight => s_Lift;

        /// <summary>
        /// The night's main light (the moon, or faint light from overhead with
        /// no moon up), at least, while a tool is in hand: about a bright full
        /// moon's 0.12 times two and a half. The ambient alone did not show in
        /// a player build (the terrain looked the same), the main light does.
        /// </summary>
        public static float LiftedMoonlight => s_Lift;

        /// <summary>Real seconds the lift takes to come in or go (a time constant).</summary>
        public const float LiftSeconds = 0.5f;

        /// <summary>The spotlight's radius, metres: about 100 m across near the ground to 200 m from high up.</summary>
        public const float SpotMinRadius = 50f, SpotMaxRadius = 100f;

        /// <summary>
        /// The daylight (0 night to 1 day) the ambient light is drawn with:
        /// the real <paramref name="daylight"/> raised towards
        /// <see cref="LiftedDaylight"/> by <paramref name="lift"/> (0 to 1).
        /// Daylight above it is never lowered.
        /// </summary>
        public static float ShownDaylight(float daylight, float lift)
        {
            float l = Clamp01(lift);
            return daylight + l * Math.Max(0f, LiftedDaylight - daylight);
        }

        /// <summary>The night's main light intensity shown: the real <paramref name="moonlight"/> raised towards <see cref="LiftedMoonlight"/> by <paramref name="lift"/>.</summary>
        public static float ShownMoonlight(float moonlight, float lift) =>
            moonlight + Clamp01(lift) * Math.Max(0f, LiftedMoonlight - moonlight);

        /// <summary>The lift a moment later: towards 1 with a tool in hand, towards 0 without, over <see cref="LiftSeconds"/>.</summary>
        public static float NextLift(float lift, bool toolInHand, float seconds)
        {
            float target = toolInHand ? 1f : 0f;
            float ease = 1f - (float)Math.Exp(-Math.Max(0f, seconds) / LiftSeconds);
            float next = lift + (target - lift) * ease;
            return Math.Abs(next - target) < 0.001f ? target : next;
        }

        /// <summary>The spotlight's radius for a camera <paramref name="height"/> metres above the ground under the pointer.</summary>
        public static float SpotRadius(float height) =>
            Math.Min(SpotMaxRadius, Math.Max(SpotMinRadius, height * 0.25f));

        /// <summary>Whether the spotlight shows: the setting on, a tool in hand, and the street lamps on (it fades with them).</summary>
        public static bool ShowsSpotlight(bool setting, bool toolInHand, float streetLights) =>
            setting && toolInHand && streetLights > 0.01f;

        static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
    }
}
