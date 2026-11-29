namespace OpenSkylines.Presentation
{
    /// <summary>
    /// The reduced-motion setting and what it changes: lightning that glows
    /// faintly and rarely instead of flashing, and a camera that cuts to a
    /// view instead of flying there. Put in force by the settings
    /// (<c>UserSettings.Apply</c>). Only the view changes; the thunder and the
    /// city are as before. Unity-free, so the rules are tested in .NET.
    /// </summary>
    public static class MotionComfort
    {
        public static bool Reduced { get; set; }

        /// <summary>How much of a lightning flash's light is shown.</summary>
        public static float FlashStrength => Reduced ? 0.12f : 1f;

        /// <summary>How fast a flash fades, in strength per second.</summary>
        public static float FlashFade => Reduced ? 1.5f : 8f;

        /// <summary>Real seconds between flashes that light the scene, at least; 0 shows every strike.</summary>
        public static float FlashGap => Reduced ? 6f : 0f;

        /// <summary>Whether a strike at <paramref name="now"/> seconds lights the scene, the last that did being at <paramref name="last"/>.</summary>
        public static bool ShowsFlash(float now, float last) => now - last >= FlashGap;

        /// <summary>How quickly the chase view swings round behind a turning target (a damping sharpness).</summary>
        public static float ChaseTurnSharpness => Reduced ? 0.8f : 3f;
    }
}
