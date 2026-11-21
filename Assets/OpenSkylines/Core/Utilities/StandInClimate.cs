using System;
using OpenSkylines.Core.Calendar;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>The weather that matters to utility demand, at one moment.</summary>
    public readonly struct WeatherSample
    {
        /// <summary>Air temperature, tenths of a degree Celsius.</summary>
        public readonly int TemperatureDeci;

        /// <summary>Cloud cover, thousandths (0 clear, 1000 overcast).</summary>
        public readonly int CloudPermille;

        /// <summary>Rain (and melting snow) falling now, tenths of a millimetre per hour.</summary>
        public readonly int RainDeciMmPerHour;

        /// <summary>What of it runs off sealed ground into the drains, tenths of a millimetre per hour.</summary>
        public readonly int RunoffDeciMmPerHour;

        public WeatherSample(int temperatureDeci, int cloudPermille, int rainDeciMmPerHour = 0, int runoffDeciMmPerHour = -1)
        {
            TemperatureDeci = temperatureDeci;
            CloudPermille = cloudPermille;
            RainDeciMmPerHour = Math.Max(0, rainDeciMmPerHour);
            RunoffDeciMmPerHour = runoffDeciMmPerHour < 0 ? RainDeciMmPerHour * 8 / 10 : runoffDeciMmPerHour;
        }

        public float TemperatureC => TemperatureDeci / 10f;

        public float RainMmPerHour => RainDeciMmPerHour / 10f;

        public override string ToString() => RainDeciMmPerHour > 0
            ? $"{TemperatureC:0.0} °C, {CloudPermille / 10}% cloud, rain {RainMmPerHour:0.0} mm/h"
            : $"{TemperatureC:0.0} °C, {CloudPermille / 10}% cloud";
    }

    /// <summary>
    /// The utilities' fallback climate, used where no weather runs (tests,
    /// worlds without the sky's WeatherNow): temperature
    /// and cloud from monthly normals for Lisbon, a daily swing, and a few days'
    /// spells of warmer, colder or cloudier weather drawn from the world seed,
    /// including the odd summer heat wave. Integer only, so the same seed and
    /// date give the same weather everywhere.
    /// </summary>
    public static class StandInClimate
    {
        // Lisbon 1991-2020 normals, rounded: daily mean temperature (tenths of °C),
        // daily temperature range (tenths), cloud cover (permille), day length (minutes).
        static readonly int[] s_MeanDeci = { 116, 125, 146, 160, 184, 213, 232, 236, 220, 192, 152, 125 };
        static readonly int[] s_RangeDeci = { 70, 75, 85, 85, 90, 95, 100, 100, 95, 80, 70, 65 };
        static readonly int[] s_CloudPermille = { 600, 560, 520, 480, 400, 260, 150, 150, 260, 450, 560, 610 };
        static readonly int[] s_DayMinutes = { 576, 625, 690, 760, 823, 858, 845, 790, 722, 654, 593, 563 };

        /// <summary>Length of a weather spell, days. Spells are blended so weather changes gradually.</summary>
        const int SpellDays = 3;

        public static WeatherSample Sample(uint worldSeed, long calendarMs)
        {
            long day = GameCalendar.DayNumber(calendarMs);
            int month = GameCalendar.ToDate(calendarMs).Month - 1;
            long msOfDay = calendarMs - day * GameCalendar.MsPerDay;
            int minuteOfDay = (int)(msOfDay / GameCalendar.MsPerMinute);

            // Spell anomaly: value noise between knots every few days, ±3.5 °C.
            long knot = FloorDiv(day, SpellDays);
            int along = (int)(day - knot * SpellDays) * 1440 + minuteOfDay;   // minutes since the knot
            int span = SpellDays * 1440;
            int a0 = Noise(worldSeed, knot, 1, 35);
            int a1 = Noise(worldSeed, knot + 1, 1, 35);
            int anomaly = a0 + (a1 - a0) * along / span;

            // A heat wave: in June to September, about one spell in eight is 6 °C hotter.
            if (month >= 5 && month <= 8)
            {
                int h0 = Hash(worldSeed, knot, 2) % 8 == 0 ? 60 : 0;
                int h1 = Hash(worldSeed, knot + 1, 2) % 8 == 0 ? 60 : 0;
                anomaly += h0 + (h1 - h0) * along / span;
            }

            // Daily swing: coldest around 06:00, warmest around 15:00, in straight
            // lines between (midnight is a sixth of the range below the mean).
            int range = s_RangeDeci[month];
            int swing;
            if (minuteOfDay < 360)
            {
                swing = Lerp(-range / 6, -range / 2, minuteOfDay, 360);
            }
            else if (minuteOfDay < 900)
            {
                swing = Lerp(-range / 2, range / 2, minuteOfDay - 360, 540);
            }
            else
            {
                swing = Lerp(range / 2, -range / 6, minuteOfDay - 900, 540);
            }

            int cloudBase = s_CloudPermille[month];
            int c0 = Noise(worldSeed, knot, 3, 300);
            int c1 = Noise(worldSeed, knot + 1, 3, 300);
            int cloud = Math.Clamp(cloudBase + c0 + (c1 - c0) * along / span, 0, 1000);

            return new WeatherSample(s_MeanDeci[month] + anomaly + swing, cloud, Rain(worldSeed, day, month, minuteOfDay));
        }

        // Lisbon: days with at least 1 mm of rain, and rain per month, mm.
        static readonly int[] s_WetDays = { 11, 10, 8, 9, 7, 2, 1, 1, 4, 9, 11, 12 };
        static readonly int[] s_RainMm = { 100, 90, 55, 65, 52, 14, 4, 6, 33, 98, 113, 127 };

        /// <summary>Hours it rains on a wet day, in one spell.</summary>
        const int RainHours = 6;

        /// <summary>
        /// Rain now, tenths of a mm per hour: wet days come as often as the
        /// month's normal, each with one spell of <see cref="RainHours"/> hours
        /// starting at a seeded hour, heavier on about one wet day in six.
        /// </summary>
        static int Rain(uint worldSeed, long day, int month, int minuteOfDay)
        {
            int roll = Hash(worldSeed, day, 5) % 1000;
            if (roll >= s_WetDays[month] * 1000 / 30)
            {
                return 0;
            }

            int start = Hash(worldSeed, day, 6) % (24 - RainHours) * 60;
            if (minuteOfDay < start || minuteOfDay >= start + RainHours * 60)
            {
                return 0;
            }

            int perDayDeci = s_RainMm[month] * 10 / Math.Max(1, s_WetDays[month]);
            int heavy = Hash(worldSeed, day, 7) % 6 == 0 ? 3 : 1;
            return perDayDeci * heavy / RainHours;
        }

        /// <summary>
        /// Output of a solar farm as thousandths of its peak: zero at night,
        /// a sine arch between sunrise and sunset (centred on 13:30 local
        /// time), lower in winter, less under cloud.
        /// </summary>
        public static int SolarFactorPermille(uint worldSeed, long calendarMs)
        {
            long day = GameCalendar.DayNumber(calendarMs);
            int month = GameCalendar.ToDate(calendarMs).Month - 1;
            int minute = (int)((calendarMs - day * GameCalendar.MsPerDay) / GameCalendar.MsPerMinute);
            int dayLength = s_DayMinutes[month];
            int sunrise = 810 - dayLength / 2;
            int t = minute - sunrise;
            if (t <= 0 || t >= dayLength)
            {
                return 0;
            }

            // sin(pi * t / dayLength), in permille, from a table-free polynomial: 4x(1-x) is within 6 % of the sine arch.
            long x = t * 1000L / dayLength;
            long arch = 4 * x * (1000 - x) / 1000;

            // Midsummer sun is higher: peak output 1000 in June, about 550 in December.
            int seasonal = 550 + (dayLength - 563) * 450 / (858 - 563);
            int cloud = Sample(worldSeed, calendarMs).CloudPermille;
            long clearness = 1000 - cloud * 7 / 10;
            return (int)(arch * seasonal / 1000 * clearness / 1000);
        }

        /// <summary>Flow of rivers through the year, thousandths of the yearly mean: high in winter, low in late summer (Iberian regime).</summary>
        public static int RiverFlowPermille(long calendarMs)
        {
            int month = GameCalendar.ToDate(calendarMs).Month - 1;
            return s_RiverFlow[month];
        }

        static readonly int[] s_RiverFlow = { 1700, 1750, 1450, 1200, 900, 600, 400, 350, 400, 700, 1100, 1450 };

        static int Lerp(int from, int to, int t, int span) => from + (to - from) * t / span;

        static long FloorDiv(long a, long b) => a >= 0 ? a / b : -((-a + b - 1) / b);

        /// <summary>A value from -amplitude to +amplitude for a knot.</summary>
        static int Noise(uint seed, long knot, uint stream, int amplitude) =>
            (int)(Hash(seed, knot, stream) % (uint)(2 * amplitude + 1)) - amplitude;

        static int Hash(uint seed, long knot, uint stream)
        {
            unchecked
            {
                uint h = seed ^ 0x9E3779B9u * stream;
                h ^= (uint)knot * 0x85EBCA6Bu;
                h ^= (uint)(knot >> 32) * 0xC2B2AE35u;
                h ^= h >> 16;
                h *= 0x7FEB352Du;
                h ^= h >> 15;
                h *= 0x846CA68Bu;
                h ^= h >> 16;
                return (int)(h & 0x7FFFFFFF);
            }
        }
    }
}
