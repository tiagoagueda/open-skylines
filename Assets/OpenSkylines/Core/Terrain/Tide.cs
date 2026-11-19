using System;
using Unity.Mathematics;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>
    /// The tide on a map's coast: the sea level is a value that changes over
    /// time, not a constant. Part of the map, editable in the scenario editor.
    ///
    /// Real places carry the five main harmonic constituents (M2, S2, N2, K1,
    /// O1: amplitude in metres, Greenwich phase lag in degrees) from the shipped
    /// EOT20 table, and the tide is their sum at the real astronomical
    /// arguments of the calendar date, so high water comes at the right hour
    /// and springs follow the real moon. Maps without them (invented maps, or a
    /// range typed by hand) use a simple lunar tide with a spring-neap cycle.
    /// </summary>
    [Serializable]
    public struct Tide
    {
        public const double LunarPeriodHours = 12.4206;
        public const double SpringNeapPeriodHours = 14.7653 * 24.0;

        /// <summary>Simple model: difference between high and low water at spring tides, in metres. 0 for no tide.</summary>
        public float SpringRange;

        /// <summary>Simple model: neap range as a fraction of the spring range.</summary>
        public float NeapFraction;

        /// <summary>Simple model: calendar hours after the epoch (1 January 1970) of a high water.</summary>
        public float HighWaterHour;

        /// <summary>Simple model: calendar hours after the epoch of a spring tide.</summary>
        public float SpringHour;

        // Harmonic constituents: amplitude (m) and Greenwich phase lag (degrees).
        public float M2Amplitude, M2Phase;
        public float S2Amplitude, S2Phase;
        public float N2Amplitude, N2Phase;
        public float K1Amplitude, K1Phase;
        public float O1Amplitude, O1Phase;

        public static Tide None => new Tide { SpringRange = 0f, NeapFraction = 0.5f };

        public static Tide WithRange(float springRange) => new Tide { SpringRange = springRange, NeapFraction = 0.5f };

        public readonly bool IsHarmonic => M2Amplitude + S2Amplitude + N2Amplitude + K1Amplitude + O1Amplitude > 0f;

        /// <summary>Highest the sea can get above mean sea level, in metres.</summary>
        public readonly float MaxRise => IsHarmonic
            ? M2Amplitude + S2Amplitude + N2Amplitude + K1Amplitude + O1Amplitude
            : SpringRange * 0.5f;

        /// <summary>Typical spring range (high minus low water at springs), in metres.</summary>
        public readonly float TypicalSpringRange => IsHarmonic ? 2f * (M2Amplitude + S2Amplitude) : SpringRange;

        /// <summary>Height of the sea above mean sea level at a moment of calendar time (UTC hours since 1 January 1970).</summary>
        public readonly float Offset(double hoursSinceEpoch)
        {
            if (IsHarmonic)
            {
                Astronomy(hoursSinceEpoch, out double t0, out double s, out double h, out double p);
                double sum =
                    M2Amplitude * Cos(2 * t0 - 2 * s + 2 * h - M2Phase) +
                    S2Amplitude * Cos(2 * t0 - S2Phase) +
                    N2Amplitude * Cos(2 * t0 - 3 * s + 2 * h + p - N2Phase) +
                    K1Amplitude * Cos(t0 + h + 90 - K1Phase) +
                    O1Amplitude * Cos(t0 - 2 * s + h - 90 - O1Phase);
                return (float)sum;
            }

            if (SpringRange <= 0f)
            {
                return 0f;
            }

            double springNeap = 0.5 * (1.0 + Math.Cos(2.0 * Math.PI * (hoursSinceEpoch - SpringHour) / SpringNeapPeriodHours));
            double amplitude = 0.5 * SpringRange * math.lerp(NeapFraction, 1f, (float)springNeap);
            return (float)(amplitude * Math.Cos(2.0 * Math.PI * (hoursSinceEpoch - HighWaterHour) / LunarPeriodHours));
        }

        static double Cos(double degrees) => Math.Cos(degrees * Math.PI / 180.0);

        /// <summary>
        /// Mean astronomical arguments in degrees: hour angle of the mean sun
        /// (t0), mean longitudes of the moon (s) and sun (h), and of the lunar
        /// perigee (p). Nodal corrections (a few per cent) are left out.
        /// </summary>
        static void Astronomy(double hoursSinceEpoch, out double t0, out double s, out double h, out double p)
        {
            double julianDay = 2440587.5 + hoursSinceEpoch / 24.0;
            double centuries = (julianDay - 2451545.0) / 36525.0;
            double hourOfDay = hoursSinceEpoch - Math.Floor(hoursSinceEpoch / 24.0) * 24.0;
            t0 = 15.0 * hourOfDay + 180.0;
            s = 218.3164477 + 481267.88123421 * centuries;
            h = 280.46646 + 36000.76983 * centuries;
            p = 83.3532465 + 4069.0137287 * centuries;
        }
    }
}
