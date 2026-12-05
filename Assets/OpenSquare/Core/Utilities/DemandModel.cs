using System;
using System.Linq;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Networks;

namespace OpenSquare.Core.Utilities
{
    /// <summary>What kind of user a consumer is. Part of the save format.</summary>
    public enum ConsumerCategory : byte
    {
        /// <summary>Units are households.</summary>
        Residential,
        /// <summary>Shops and offices; units are jobs.</summary>
        Commercial,
        /// <summary>Units are jobs.</summary>
        Industrial,
        /// <summary>Schools, clinics, town halls; units are jobs.</summary>
        Public,
    }

    /// <summary>
    /// How much power and water consumers use at a given moment: a yearly
    /// average per unit (household or job), shaped by the hour of the day,
    /// weekday or weekend, and the weather (heating when cold, cooling and
    /// more water when hot). Figures are typical of Portugal.
    /// </summary>
    public static class DemandModel
    {
        sealed class Profile
        {
            /// <summary>Average per unit: watts for power, microlitres per second for water.</summary>
            public long Mean;

            /// <summary>What <see cref="Mean"/> is divided by to give the result's unit (1 for watts, 1000 from µL/s to mL/s).</summary>
            public long Scale;
            /// <summary>Thousandths of the mean at each hour, normalised to average 1000.</summary>
            public int[] Weekday;
            public int[] Weekend;
            /// <summary>Extra thousandths per °C below <see cref="HeatingBelowDeci"/>.</summary>
            public int HeatingPerDegree;
            /// <summary>Extra thousandths per °C above <see cref="CoolingAboveDeci"/>.</summary>
            public int CoolingPerDegree;
        }

        /// <summary>Heating and cooling start where the weather's own effects say (WeatherEffects.HeatingBase and CoolingBase), so every system agrees.</summary>
        public const int HeatingBelowDeci = 155;
        public const int CoolingAboveDeci = 220;

        // Index: category * 2 + (power ? 0 : 1).
        static readonly Profile[] s_Profiles = new Profile[8];

        static DemandModel()
        {
            // Homes: about 2 600 kWh a year per household (300 W), evening peak.
            // Water: about 180 L per person a day, 2.5 people (450 L, 5.2 mL/s), morning and evening peaks.
            Set(ConsumerCategory.Residential, true, 300,
                new[] { 600, 520, 480, 460, 460, 500, 700, 900, 950, 850, 800, 820, 900, 880, 820, 800, 880, 1100, 1400, 1600, 1550, 1350, 1050, 780 },
                new[] { 650, 560, 500, 470, 460, 470, 550, 700, 900, 1000, 1000, 1050, 1150, 1100, 980, 920, 950, 1100, 1350, 1500, 1450, 1300, 1050, 820 },
                heating: 25, cooling: 20);
            Set(ConsumerCategory.Residential, false, 5_200,
                new[] { 300, 200, 150, 150, 200, 500, 1300, 1900, 1600, 1200, 1000, 1000, 1100, 1000, 900, 900, 1000, 1200, 1400, 1500, 1400, 1100, 800, 500 },
                new[] { 350, 250, 180, 150, 150, 250, 500, 1000, 1500, 1700, 1500, 1300, 1300, 1150, 1000, 950, 1000, 1150, 1350, 1450, 1350, 1100, 850, 550 },
                heating: 0, cooling: 20);

            // Shops and offices: about 3 000 kWh a year per job (350 W), open hours; 50 L of water per job a day.
            Set(ConsumerCategory.Commercial, true, 350,
                new[] { 350, 330, 320, 320, 330, 380, 600, 1100, 1550, 1700, 1750, 1750, 1700, 1700, 1750, 1750, 1700, 1550, 1200, 900, 650, 500, 420, 380 },
                new[] { 350, 330, 320, 320, 320, 330, 380, 500, 750, 950, 1050, 1100, 1100, 1050, 1000, 950, 900, 850, 750, 600, 480, 420, 380, 360 },
                heating: 15, cooling: 40);
            Set(ConsumerCategory.Commercial, false, 580,
                new[] { 100, 80, 80, 80, 100, 200, 600, 1400, 1900, 1900, 1800, 1800, 1900, 1800, 1700, 1700, 1600, 1400, 1000, 600, 400, 250, 150, 120 },
                new[] { 100, 80, 80, 80, 80, 100, 200, 400, 700, 900, 1000, 1050, 1050, 1000, 950, 900, 850, 750, 600, 400, 250, 150, 120, 100 },
                heating: 0, cooling: 10);

            // Industry: about 17 500 kWh a year per job (2 kW), two shifts; 300 L of water per job a day.
            Set(ConsumerCategory.Industrial, true, 2_000,
                new[] { 700, 680, 670, 670, 690, 800, 1050, 1200, 1250, 1250, 1250, 1230, 1150, 1230, 1250, 1250, 1220, 1150, 1050, 950, 870, 800, 760, 720 },
                new[] { 600, 590, 580, 580, 590, 620, 680, 740, 780, 800, 800, 790, 770, 770, 770, 760, 740, 720, 700, 680, 660, 640, 620, 610 },
                heating: 5, cooling: 10);
            Set(ConsumerCategory.Industrial, false, 3_500,
                new[] { 600, 580, 570, 570, 600, 800, 1100, 1250, 1300, 1300, 1300, 1280, 1200, 1280, 1300, 1300, 1250, 1150, 1000, 900, 800, 720, 680, 640 },
                new[] { 500, 490, 480, 480, 490, 520, 600, 680, 720, 740, 740, 730, 700, 700, 700, 690, 670, 650, 620, 600, 580, 560, 540, 520 },
                heating: 0, cooling: 10);

            // Public services: schools and clinics, 2 500 kWh and 100 L per job.
            Set(ConsumerCategory.Public, true, 300,
                new[] { 400, 380, 370, 370, 380, 450, 700, 1300, 1700, 1750, 1750, 1700, 1650, 1700, 1700, 1650, 1450, 1150, 850, 650, 550, 480, 440, 410 },
                new[] { 400, 380, 370, 370, 370, 380, 420, 500, 600, 650, 650, 650, 640, 620, 600, 580, 560, 540, 520, 480, 450, 430, 410, 400 },
                heating: 25, cooling: 30);
            Set(ConsumerCategory.Public, false, 1_160,
                new[] { 150, 120, 120, 120, 150, 300, 700, 1500, 1900, 1800, 1700, 1800, 2000, 1800, 1600, 1500, 1300, 1000, 700, 500, 350, 250, 200, 160 },
                new[] { 150, 120, 120, 120, 120, 150, 250, 400, 600, 700, 700, 700, 700, 650, 600, 550, 500, 450, 400, 350, 280, 220, 180, 160 },
                heating: 0, cooling: 15);
        }

        static void Set(ConsumerCategory category, bool power, long mean, int[] weekday, int[] weekend, int heating, int cooling)
        {
            if (weekday.Length != 24 || weekend.Length != 24)
            {
                throw new ArgumentException("a profile needs 24 hourly values");
            }

            // Scale both days together so a whole week averages exactly 1000,
            // keeping the weekend's level relative to the weekdays.
            long week = 5 * weekday.Sum() + 2 * weekend.Sum();
            s_Profiles[(int)category * 2 + (power ? 0 : 1)] = new Profile
            {
                Mean = mean,
                Scale = power ? 1 : 1000,
                Weekday = weekday.Select(h => (int)(h * 7 * 24_000L / week)).ToArray(),
                Weekend = weekend.Select(h => (int)(h * 7 * 24_000L / week)).ToArray(),
                HeatingPerDegree = heating,
                CoolingPerDegree = cooling,
            };
        }

        /// <summary>Monday is 0, Sunday 6.</summary>
        /// <remarks>Day 0, 1 January 1970, was a Thursday.</remarks>
        public static int DayOfWeek(long calendarMs) => (int)(((GameCalendar.DayNumber(calendarMs) + 3) % 7 + 7) % 7);

        public static bool IsWeekend(long calendarMs) => DayOfWeek(calendarMs) >= 5;

        /// <summary>A weekend, or a public holiday, which has a Sunday's shape (issue #829).</summary>
        public static bool IsRestDay(long calendarMs) =>
            IsWeekend(calendarMs) || Core.People.PublicHolidayCalendar.Current.IsHoliday((int)GameCalendar.DayNumber(calendarMs));

        /// <summary>
        /// Demand of <paramref name="units"/> households or jobs at a moment:
        /// watts for <see cref="UtilityKind.Power"/>, millilitres per second
        /// for <see cref="UtilityKind.Water"/>.
        /// </summary>
        public static long Demand(UtilityKind kind, ConsumerCategory category, int units, long calendarMs, in WeatherSample weather)
        {
            if (units <= 0 || (kind != UtilityKind.Power && kind != UtilityKind.Water))
            {
                return 0;
            }

            Profile p = s_Profiles[(int)category * 2 + (kind == UtilityKind.Power ? 0 : 1)];
            long msOfDay = calendarMs - GameCalendar.DayNumber(calendarMs) * GameCalendar.MsPerDay;
            int minute = (int)(msOfDay / GameCalendar.MsPerMinute);
            int[] shape = IsRestDay(calendarMs) ? p.Weekend : p.Weekday;

            // Straight lines between the hourly values (each value is the middle of its hour).
            int pos = minute - 30;
            int h0 = (int)GameCalendar.FloorDiv(pos, 60);
            int frac = pos - h0 * 60;
            int v0 = shape[(h0 + 24) % 24];
            int v1 = shape[(h0 + 25) % 24];
            long factor = v0 + (v1 - v0) * frac / 60;

            int t = weather.TemperatureDeci;
            if (t < HeatingBelowDeci)
            {
                factor += (HeatingBelowDeci - t) * p.HeatingPerDegree / 10;
            }
            else if (t > CoolingAboveDeci)
            {
                factor += (t - CoolingAboveDeci) * p.CoolingPerDegree / 10;
            }

            return p.Mean * units * factor / 1000 / p.Scale;
        }

        // Heat per unit: hot water all year, and space heating per °C below HeatingBelowDeci (watts).
        // Index: category. Homes: about 2 200 kWh of hot water and, in a Lisbon winter, 3 kW at 0 °C.
        static readonly int[] s_HotWaterWatts = { 250, 40, 150, 60 };
        static readonly int[] s_HeatPerDegreeWatts = { 180, 35, 40, 50 };

        /// <summary>Cooking on gas, watts per household (a hob and an oven, averaged).</summary>
        public const int CookingWattsPerHome = 60;

        /// <summary>
        /// Heat a building needs now, watts: hot water, and space heating when
        /// it is colder than <see cref="HeatingBelowDeci"/>. Met by district
        /// heating or gas where the building has them, else by electricity
        /// (part of <see cref="Demand"/> for power).
        /// </summary>
        public static long HeatWatts(ConsumerCategory category, int units, in WeatherSample weather)
        {
            if (units <= 0) return 0;
            int c = (int)category;
            long perUnit = s_HotWaterWatts[c] + (long)Math.Max(0, HeatingBelowDeci - weather.TemperatureDeci) * s_HeatPerDegreeWatts[c] / 10;
            return perUnit * units;
        }

        /// <summary>Whether it is cold enough that a building without heat is felt (space heating on).</summary>
        public static bool HeatingOn(in WeatherSample weather) => weather.TemperatureDeci < HeatingBelowDeci;

        /// <summary>Gas a building burns now, watts: its heat when gas heats it, and cooking in homes.</summary>
        public static long GasWatts(ConsumerCategory category, int units, in WeatherSample weather, bool gasHeating) =>
            (gasHeating ? HeatWatts(category, units, weather) : 0) + (category == ConsumerCategory.Residential ? (long)Math.Max(0, units) * CookingWattsPerHome : 0);

        /// <summary>
        /// Premises a building has on a fibre network: one per home, one per
        /// ten jobs (a firm's line), at least one.
        /// </summary>
        public static long FibrePremises(ConsumerCategory category, int units) =>
            units <= 0 ? 0 : category == ConsumerCategory.Residential ? units : Math.Max(1, (units + 9) / 10);

        /// <summary>
        /// Weather as a building heated by gas or district heating feels it on
        /// its electricity meter: no space heating (the cold no longer raises
        /// its power demand).
        /// </summary>
        public static WeatherSample WithoutElectricHeating(in WeatherSample weather) =>
            weather.TemperatureDeci >= HeatingBelowDeci ? weather
                : new WeatherSample(HeatingBelowDeci, weather.CloudPermille, weather.RainDeciMmPerHour, weather.RunoffDeciMmPerHour);

        /// <summary>The yearly average per unit, ignoring time and weather: watts or millilitres per second.</summary>
        public static long MeanPerUnit(UtilityKind kind, ConsumerCategory category) =>
            kind == UtilityKind.Power || kind == UtilityKind.Water ? s_Profiles[(int)category * 2 + (kind == UtilityKind.Power ? 0 : 1)].Mean / s_Profiles[(int)category * 2 + (kind == UtilityKind.Power ? 0 : 1)].Scale : 0;
    }
}
