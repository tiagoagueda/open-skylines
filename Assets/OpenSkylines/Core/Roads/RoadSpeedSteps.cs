using System;
using System.Collections.Generic;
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

    /// <summary>
    /// The rules of painting a speed limit over an area (issue #734), the same
    /// for the command, the tool's preview and the signs. Pure.
    /// </summary>
    public static class SpeedZones
    {
        /// <summary>The brush's smallest, first and largest radius, metres.</summary>
        public const float MinRadius = 16f, DefaultRadius = 64f, MaxRadius = 500f;

        /// <summary>The lowest and highest limit a zone may be given, m/s: below 5 mph and above 130 km/h are no signs.</summary>
        public const float MinLimit = 2.2f, MaxLimit = 130.5f / 3.6f;

        /// <summary>The limit the tool starts with, m/s: 30 km/h, or 20 mph.</summary>
        public static float DefaultLimit(UnitSystem system) =>
            RoadSpeedSteps.FromDisplay(system == UnitSystem.Imperial ? 20 : 30, system);

        /// <summary>
        /// Whether the brush takes a road: its middle is inside the circle, or
        /// the circle's centre is on the road (so a click signs the road under it).
        /// </summary>
        /// <param name="toMiddle">From the circle's centre to the road's middle, metres.</param>
        /// <param name="toRoad">From the circle's centre to the nearest point of the road's centre line, metres.</param>
        public static bool Covers(float radius, float toMiddle, float toRoad, float halfWidth) => toMiddle <= radius || toRoad <= halfWidth;

        /// <summary>
        /// Whether traffic turning into a road at a junction is shown its limit:
        /// there are other roads there and none has the same one. So a zone is
        /// signed where it is entered, and not at the junctions inside it.
        /// </summary>
        /// <param name="limit">The limit of the road being entered, m/s.</param>
        /// <param name="others">The limits of the other roads at the junction, m/s.</param>
        public static bool NeedsSign(float limit, IReadOnlyList<float> others)
        {
            if (others == null || others.Count == 0) return false;
            foreach (float other in others)
            {
                if (RoadSpeedSteps.Same(other, limit)) return false;
            }

            return true;
        }
    }
}
