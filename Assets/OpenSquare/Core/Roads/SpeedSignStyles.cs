using System;
using System.Collections.Generic;
using OpenSquare.Core.Setup;

namespace OpenSquare.Core.Roads
{
    /// <summary>
    /// One look of speed limit signs (issue #829): the units its numbers are
    /// in, the models of its signs, which limits it has a sign for, and
    /// whether it has plates for the entry to a speed zone. A region's pack
    /// adds a style; nothing else in the code names a sign. Pure.
    /// </summary>
    public sealed class SpeedSignStyle
    {
        /// <summary>The style's id, such as "vienna" or "us".</summary>
        public string Id { get; }

        /// <summary>The units the numbers on the signs are in.</summary>
        public UnitSystem Units { get; }

        /// <summary>The full model id of a limit sign, before the number: "core.europe-signs/speed-limit-".</summary>
        public string ModelPrefix { get; }

        /// <summary>The limits there is a sign for, in the style's units.</summary>
        public IReadOnlyCollection<int> Limits => m_Limits;

        /// <summary>The full model id of a zone entry plate, before the number; null where the style has none.</summary>
        public string ZonePrefix { get; }

        /// <summary>The limits there is a zone entry plate for, in the style's units.</summary>
        public IReadOnlyCollection<int> ZoneLimits => m_ZoneLimits;

        readonly HashSet<int> m_Limits, m_ZoneLimits;

        public SpeedSignStyle(string id, UnitSystem units, string modelPrefix, IEnumerable<int> limits, string zonePrefix = null, IEnumerable<int> zoneLimits = null)
        {
            Id = id;
            Units = units;
            ModelPrefix = modelPrefix;
            m_Limits = new HashSet<int>(limits);
            ZonePrefix = zonePrefix;
            m_ZoneLimits = new HashSet<int>(zoneLimits ?? Array.Empty<int>());
        }

        /// <summary>The limit in the style's units when it is a whole number there with a sign for it, else 0.</summary>
        public int Whole(float metresPerSecond)
        {
            double shown = RoadSpeedSteps.ToDisplay(metresPerSecond, Units);
            int whole = (int)Math.Round(shown);
            return Math.Abs(shown - whole) <= 0.2 && m_Limits.Contains(whole) ? whole : 0;
        }

        /// <summary>The model of the sign for a limit, m/s, or null where the style has none.</summary>
        public string ModelFor(float metresPerSecond)
        {
            int whole = Whole(metresPerSecond);
            return whole == 0 ? null : ModelPrefix + whole;
        }

        /// <summary>
        /// The model of the plate for entering a zone with this limit, or null:
        /// the style has plates, the limit has one, and every road at the
        /// junction it comes from has a higher limit.
        /// </summary>
        public string ZoneModelFor(float metresPerSecond, IReadOnlyList<float> others)
        {
            if (ZonePrefix == null || others == null || others.Count == 0) return null;
            int whole = Whole(metresPerSecond);
            if (whole == 0 || !m_ZoneLimits.Contains(whole)) return null;
            foreach (float other in others)
            {
                if (other <= metresPerSecond + 0.05f) return null;
            }

            return ZonePrefix + whole;
        }
    }

    /// <summary>
    /// The speed sign styles there are, and which one a setup uses (issue
    /// #829): the one whose units are the player's, the first registered
    /// winning. The Vienna Convention's red ring in km/h, with zone plates;
    /// the United States' white rectangle in mph.
    /// </summary>
    public static class SpeedSignStyles
    {
        static readonly int[] KmhLimits = { 10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130 };
        static readonly int[] MphLimits = { 5, 10, 15, 20, 25, 30, 35, 40, 45, 50, 55, 60, 65, 70, 75, 80 };
        static readonly int[] KmhZones = { 20, 30, 40, 50 };

        public static readonly SpeedSignStyle Vienna = new SpeedSignStyle(
            "vienna", UnitSystem.Metric, "core.europe-signs/speed-limit-", KmhLimits, "core.europe-signs/zone-", KmhZones);

        public static readonly SpeedSignStyle UnitedStates = new SpeedSignStyle(
            "us", UnitSystem.Imperial, "core.europe-signs/speed-limit-mph-", MphLimits);

        static readonly List<SpeedSignStyle> s_Styles = new List<SpeedSignStyle> { Vienna, UnitedStates };

        public static IReadOnlyList<SpeedSignStyle> All => s_Styles;

        /// <summary>Adds a region pack's style, ahead of the built-in ones for its units.</summary>
        public static void Register(SpeedSignStyle style)
        {
            if (style != null) s_Styles.Insert(0, style);
        }

        /// <summary>Takes a style added with <see cref="Register"/> away again.</summary>
        public static void Unregister(SpeedSignStyle style) => s_Styles.Remove(style);

        /// <summary>The style for the units the player reads limits in.</summary>
        public static SpeedSignStyle For(UnitSystem units)
        {
            foreach (SpeedSignStyle style in s_Styles)
            {
                if (style.Units == units) return style;
            }

            return Vienna;
        }
    }
}
