using System;

namespace OpenSquare.Core.Calendar
{
    /// <summary>
    /// Lunar and lunisolar calendars for public holidays (issue #829): the
    /// Islamic calendar (Eid, the Islamic New Year, ...) and the Chinese New
    /// Year. All days are days since 1 January 1970, as in <see cref="GameCalendar"/>.
    /// </summary>
    public static class LunarCalendars
    {
        /// <summary>Julian day number of 1 January 1970.</summary>
        const long UnixEpochJdn = 2440588;

        /// <summary>Julian day number of 1 Muharram, year 1 (Friday 16 July 622, Julian), the civil epoch.</summary>
        const long IslamicEpochJdn = 1948440;

        /// <summary>The first and last year <see cref="ChineseNewYear"/> knows.</summary>
        public const int FirstChineseYear = 1900;

        public const int LastChineseYear = 2100;

        /// <summary>The Julian day number of a date of the tabular Islamic calendar.</summary>
        static long IslamicToJdn(long year, int month, int day) =>
            day + (59 * (month - 1) + 1) / 2 + (year - 1) * 354 + GameCalendar.FloorDiv(3 + 11 * year, 30) + IslamicEpochJdn - 1;

        /// <summary>
        /// The tabular (arithmetic) Islamic calendar's date of <paramref name="day"/>:
        /// the civil-epoch tabular calendar of 30-year cycles with 11 leap years,
        /// as in Reingold and Dershowitz, "Calendrical Calculations". The real
        /// calendar starts each month with the sighting of the new moon, so a
        /// holiday it gives can be a day or two off the one a country announces
        /// (and countries differ among themselves).
        /// </summary>
        public static void IslamicFromDays(long day, out long year, out int month, out int dayOfMonth)
        {
            long jdn = day + UnixEpochJdn;
            year = GameCalendar.FloorDiv(30 * (jdn - IslamicEpochJdn) + 10646, 10631);
            month = 1;
            for (int m = 2; m <= 12; m++)
            {
                if (IslamicToJdn(year, m, 1) <= jdn) month = m;
            }

            dayOfMonth = (int)(jdn - IslamicToJdn(year, month, 1) + 1);
        }

        /// <summary>
        /// Days (since 1 January 1970) of the Chinese New Year of the
        /// Gregorian <paramref name="year"/>, or -1 outside 1900 to 2100.
        /// </summary>
        /// <remarks>
        /// The table was computed from Jean Meeus, "Astronomical Algorithms"
        /// (2nd ed.), chapter 49 (new moons) and chapter 25 (the sun's
        /// longitude), with the Espenak and Meeus delta-T polynomials, taking
        /// days in China Standard Time (UTC+8). Month 1 follows the traditional
        /// rule: month 11 holds the winter solstice, the leap month is the
        /// first of a 13-month year with no major solar term. It matches the
        /// dates published by the Hong Kong Observatory for the years checked
        /// (for example 31 January 1900, 5 February 2000, 10 February 2024 and
        /// 17 February 2026). The year is stored as days after 21 January,
        /// as a letter counted from '0'.
        /// </remarks>
        public static int ChineseNewYear(int year)
        {
            if (year < FirstChineseYear || year > LastChineseYear) return -1;
            int offset = s_ChineseNewYear[year - FirstChineseYear] - '0';
            return (int)GameCalendar.DaysFromCivil(year, 1, 21) + offset;
        }

        static readonly string s_ChineseNewYear =
            ":MB8J>4G<1D9L@5H>2E;NB7J?3G<2D9K@5H>3E:MB6I?4G<1D8" +
            "K@6H=3F:LB7I?4G<0C9K@6I=2E:LA7J?4G<NC8K@6I>2D:MA7J" +
            "?3F;1C8LA5H=2D:MB7J?4F;1D8K@5G=2E:MB7I>3F;1D9K@5H<" +
            "2E;MB7I>3F<0C8K?5H=2E:MA6I?3F<1C8K@5H=3D9LA6I?4F;0" +
            "C";
    }
}
