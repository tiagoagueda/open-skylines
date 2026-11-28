using System;
using System.Collections.Generic;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Sky;

namespace OpenSkylines.Core.People
{
    /// <summary>
    /// When visitors come (issue #309, docs/ECONOMY.md "Seasons of tourism"):
    /// the share of an average day's hotel guests that arrive on a given day,
    /// in thousandths, for leisure and for business. Leisure follows the
    /// climate (warm, dry months draw more, the more so for a city whose sights
    /// are beaches), the school holidays and the festivals (Easter, the new
    /// year); business travel dips in the summer holiday month and between
    /// Christmas and the new year. The southern hemisphere's holidays fall
    /// six months on. Whole numbers only (the climate's normals are rounded
    /// to tenths of a degree and thousandths first), so the same day, climate
    /// and calendar give the same figure.
    /// </summary>
    public static class TourismSeason
    {
        /// <summary>Least and most of an average day's guests a season brings, thousandths.</summary>
        public const int MinPermille = 200;
        public const int MaxPermille = 3000;

        /// <summary>How much the climate moves leisure guests in a city without beaches, thousandths of its swing (a beach city's is the whole swing).</summary>
        public const int InlandClimateWeight = 400;

        /// <summary>Leisure guests on a school holiday (families travel), thousandths.</summary>
        public const int SchoolHolidayPermille = 1250;

        /// <summary>Leisure guests over Easter (Good Friday to Easter Monday) and over the new year (30 December to 1 January), thousandths.</summary>
        public const int EasterPermille = 1200;
        public const int NewYearPermille = 1300;

        /// <summary>Leisure guests on Christmas Eve and Christmas Day (people stay home), thousandths.</summary>
        public const int ChristmasPermille = 600;

        /// <summary>Business guests between 22 December and 2 January, in the Easter week, in the summer holiday month and the month before, thousandths.</summary>
        public const int BusinessChristmasPermille = 300;
        public const int BusinessEasterPermille = 700;
        public const int BusinessHolidayMonthPermille = 600;
        public const int BusinessEarlySummerPermille = 850;

        /// <summary>How inviting each month is without a climate (January first, northern hemisphere), thousandths.</summary>
        static readonly int[] s_DefaultAppeal = { 450, 480, 600, 750, 880, 980, 1000, 1000, 900, 720, 520, 450 };

        /// <summary>The beaches' share of the attractions' points, thousandths (0 without attractions).</summary>
        public static int BeachPermille(IReadOnlyList<Attraction> attractions)
        {
            long all = 0, beach = 0;
            if (attractions != null)
            {
                foreach (Attraction a in attractions)
                {
                    if (a.Spec == null) continue;
                    int points = Math.Max(0, a.Spec.Points);
                    all += points;
                    if (a.Spec.Kind == AttractionKind.Beach) beach += points;
                }
            }

            return all <= 0 ? 0 : (int)(beach * 1000 / all);
        }

        /// <summary>Whether a map at <paramref name="latitude"/> has the southern hemisphere's seasons.</summary>
        public static bool Southern(double latitude) => latitude < 0;

        /// <summary>
        /// Leisure guests arriving on <paramref name="day"/>, thousandths of an
        /// average day: the climate's month (<see cref="ClimatePermille"/>), times
        /// <see cref="SchoolHolidayPermille"/> in <paramref name="schoolHoliday"/>,
        /// times the festival (<see cref="FestivalPermille"/>), between
        /// <see cref="MinPermille"/> and <see cref="MaxPermille"/>.
        /// <paramref name="beachPermille"/>: the beaches' share of the city's
        /// attraction points, thousandths.
        /// </summary>
        public static int LeisurePermille(int day, Climate climate, bool southern, bool schoolHoliday, int beachPermille)
        {
            long p = ClimatePermille(day, climate, southern, beachPermille);
            if (schoolHoliday) p = p * SchoolHolidayPermille / 1000;
            p = p * FestivalPermille(day) / 1000;
            return (int)Math.Max(MinPermille, Math.Min(MaxPermille, p));
        }

        /// <summary>
        /// The climate's part: how inviting the day's month is (warmth near
        /// 24 °C, few wet days; blended with the next or last month towards
        /// its ends) over the year's average, its swing weighted by
        /// <see cref="InlandClimateWeight"/> rising to all of it as
        /// <paramref name="beachPermille"/> reaches 1000. Averages 1000 over
        /// the year. Without a climate, a temperate one by hemisphere.
        /// </summary>
        public static int ClimatePermille(int day, Climate climate, bool southern, int beachPermille)
        {
            var appeal = new long[12];
            long sum = 0;
            for (int m = 0; m < 12; m++)
            {
                appeal[m] = MonthAppeal(climate, southern, m);
                sum += appeal[m];
            }

            if (sum <= 0) return 1000;
            GameCalendar.CivilFromDays(day, out _, out int month, out int dom);
            int cur = month - 1;
            int offset = dom - 15;
            int other = offset < 0 ? (cur + 11) % 12 : (cur + 1) % 12;
            long w = Math.Min(500, Math.Abs(offset) * 1000L / 30);
            long a = (appeal[cur] * (1000 - w) + appeal[other] * w) / 1000;
            long norm = a * 12_000 / sum;
            long weight = InlandClimateWeight + (1000L - InlandClimateWeight) * Math.Max(0, Math.Min(1000, beachPermille)) / 1000;
            return (int)(1000 + (norm - 1000) * weight / 1000);
        }

        /// <summary>How inviting month <paramref name="monthIndex"/> (0 = January) is, thousandths.</summary>
        public static long MonthAppeal(Climate climate, bool southern, int monthIndex)
        {
            if (climate?.MeanTemperature == null || climate.MeanTemperature.Length < 12 || climate.WetDays == null || climate.WetDays.Length < 12)
                return s_DefaultAppeal[southern ? (monthIndex + 6) % 12 : monthIndex];
            int tenths = (int)Math.Round(climate.MeanTemperature[monthIndex] * 10.0);
            int warmth = Math.Max(150, Math.Min(1000, 1000 - Math.Abs(tenths - 240) * 4));
            int wet = (int)Math.Round(climate.WetDayChance(monthIndex) * 1000.0);
            return (long)warmth * (1000 - wet / 2) / 1000;
        }

        /// <summary>Festivals' leisure guests on <paramref name="day"/>: Easter, Christmas, the new year; 1000 on other days.</summary>
        public static int FestivalPermille(int day)
        {
            GameCalendar.CivilFromDays(day, out int year, out int month, out int dom);
            int md = month * 100 + dom;
            if (md == 1224 || md == 1225) return ChristmasPermille;
            if (md >= 1230 || md == 101) return NewYearPermille;
            int fromEaster = day - GameCalendar.EasterSunday(year);
            if (fromEaster >= -2 && fromEaster <= 1) return EasterPermille;
            return 1000;
        }

        /// <summary>
        /// Business guests arriving on <paramref name="day"/>, thousandths of an
        /// average day: low between 22 December and 2 January and in the Easter
        /// week, and in the summer holiday month (August, or January south of
        /// the equator) and less so the month before.
        /// </summary>
        public static int BusinessPermille(int day, bool southern)
        {
            GameCalendar.CivilFromDays(day, out int year, out int month, out int dom);
            int md = month * 100 + dom;
            if (md >= 1222 || md <= 102) return BusinessChristmasPermille;
            int fromEaster = day - GameCalendar.EasterSunday(year);
            if (fromEaster >= -3 && fromEaster <= 1) return BusinessEasterPermille;
            int holidayMonth = southern ? 1 : 8;
            if (month == holidayMonth) return BusinessHolidayMonthPermille;
            if (month == (southern ? 12 : 7)) return BusinessEarlySummerPermille;
            return 1000;
        }
    }
}
