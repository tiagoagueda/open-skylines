using System;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Core.Roads
{
    /// <summary>
    /// The steps the road panel's speed limit control moves by, in the units the
    /// player reads: 10 km/h from 10 to 130 km/h, or 5 mph from 5 to 80 mph.
    /// A limit off the grid (a ruleset's 45 km/h, 50 km/h read in mph) moves to
    /// the next step in the direction asked. Limits are kept in m/s, as on the
    /// cross-section. Pure.
    /// </summary>
    public static class RoadSpeedSteps
    {
        const double KilometresPerHourPerMph = DisplayUnits.KilometresPerHourPerMph;

        /// <summary>How close to a step counts as on it, in display units.</summary>
        const double OnStep = 0.05;

        public const int MetricStepKmh = 10;
        public const int MetricMinKmh = 10;
        public const int MetricMaxKmh = 130;
        public const int ImperialStepMph = 5;
        public const int ImperialMinMph = 5;
        public const int ImperialMaxMph = 80;

        /// <summary>A limit in m/s in the units shown (km/h or mph).</summary>
        public static double ToDisplay(float metresPerSecond, UnitSystem system) =>
            system == UnitSystem.Imperial ? metresPerSecond * 3.6 / KilometresPerHourPerMph : metresPerSecond * 3.6;

        /// <summary>A limit in the units shown back to m/s.</summary>
        public static float FromDisplay(double value, UnitSystem system) =>
            (float)((system == UnitSystem.Imperial ? value * KilometresPerHourPerMph : value) / 3.6);

        /// <summary>The limit one step up (or down) from <paramref name="metresPerSecond"/>, m/s, held between the lowest and highest step.</summary>
        public static float Step(float metresPerSecond, bool up, UnitSystem system)
        {
            bool imperial = system == UnitSystem.Imperial;
            int step = imperial ? ImperialStepMph : MetricStepKmh;
            int min = imperial ? ImperialMinMph : MetricMinKmh;
            int max = imperial ? ImperialMaxMph : MetricMaxKmh;
            double shown = ToDisplay(metresPerSecond, system);
            double next = up
                ? (Math.Floor((shown + OnStep) / step) + 1) * step
                : (Math.Ceiling((shown - OnStep) / step) - 1) * step;
            return FromDisplay(Math.Max(min, Math.Min(max, next)), system);
        }

        /// <summary>Whether two limits read the same, m/s (the class default and the chosen limit).</summary>
        public static bool Same(float a, float b) => Math.Abs(a - b) < 0.05f;
    }
}
