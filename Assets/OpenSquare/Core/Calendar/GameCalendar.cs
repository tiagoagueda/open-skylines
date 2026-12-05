using System;

namespace OpenSquare.Core.Calendar
{
    /// <summary>
    /// How fast the calendar runs against real play time at 1x speed. The value
    /// is the number of simulated calendar days per real hour of play.
    /// Vehicles and people are not affected: they always move at their real
    /// speeds on the movement clock (see <see cref="SimClock"/>).
    /// </summary>
    public enum CalendarPace : byte
    {
        /// <summary>1 hour of play = 1 simulated day.</summary>
        DayPerHour = 1,

        /// <summary>1 hour of play = 1 simulated week.</summary>
        WeekPerHour = 7,

        /// <summary>1 hour of play = 30 simulated days (a month, counted as 30 days so every tick advances the same amount). A new game's default.</summary>
        MonthPerHour = 30,

        /// <summary>
        /// 1 hour of play = 90 simulated days (a quarter of 3 months of 30), for
        /// stories of many years (issue #653). Chosen on the new-game screen, by a
        /// scenario or on the console; the clock button's cycle skips it.
        /// </summary>
        QuarterPerHour = 90,
    }

    /// <summary>Seasons of the temperate year, by meteorological months.</summary>
    public enum Season : byte
    {
        Winter,
        Spring,
        Summer,
        Autumn,
    }

    /// <summary>
    /// A calendar date and time of day, decoded from calendar milliseconds.
    /// Plain data so it can be shown in the UI and compared in tests.
    /// </summary>
    public readonly struct CalendarDate : IEquatable<CalendarDate>
    {
        public readonly int Year;
        /// <summary>1 to 12.</summary>
        public readonly int Month;
        /// <summary>1 to 31.</summary>
        public readonly int Day;
        public readonly int Hour;
        public readonly int Minute;
        public readonly int Second;

        public CalendarDate(int year, int month, int day, int hour = 0, int minute = 0, int second = 0)
        {
            Year = year;
            Month = month;
            Day = day;
            Hour = hour;
            Minute = minute;
            Second = second;
        }

        public bool Equals(CalendarDate o) =>
            Year == o.Year && Month == o.Month && Day == o.Day && Hour == o.Hour && Minute == o.Minute && Second == o.Second;

        public override bool Equals(object obj) => obj is CalendarDate o && Equals(o);
        public override int GetHashCode() => ((((Year * 13 + Month) * 32 + Day) * 24 + Hour) * 60 + Minute) * 60 + Second;
        public override string ToString() => $"{Year:0000}-{Month:00}-{Day:00} {Hour:00}:{Minute:00}";
    }

    /// <summary>
    /// The calendar clock: proleptic Gregorian dates counted in whole
    /// milliseconds since 1 January 1970 00:00. Integer arithmetic only, so the
    /// same tick gives the same date on every machine, and Burst can compile it.
    /// </summary>
    public static class GameCalendar
    {
        public const long MsPerSecond = 1000;
        public const long MsPerMinute = 60 * MsPerSecond;
        public const long MsPerHour = 60 * MsPerMinute;
        public const long MsPerDay = 24 * MsPerHour;

        /// <summary>
        /// Calendar milliseconds one tick adds at a pace of one day per real hour:
        /// 86 400 000 ms / (3600 s * 30 ticks) = 800 ms. Other paces multiply it.
        /// </summary>
        public const int MsPerTickPerDayOfPace = (int)(MsPerDay / (3600L * SimConstants.TicksPerSecond));

        /// <summary>
        /// The pace a new game starts with unless the player picks another: a
        /// month an hour (issue #634), the one at which a first house goes up in
        /// an evening's play (<see cref="PaceExplanation"/>). Saved games keep
        /// their own pace.
        /// </summary>
        public const CalendarPace DefaultPace = CalendarPace.MonthPerHour;

        /// <summary>
        /// The pace of a clock no game has set up (<see cref="SimClock.Create"/>
        /// without one: the world before a game starts, content checks, tests):
        /// the slowest, one tick being <see cref="MsPerTickPerDayOfPace"/>.
        /// </summary>
        public const CalendarPace ClockPace = CalendarPace.DayPerHour;

        /// <summary>The pace the clock button and F6 go to after <paramref name="pace"/>.</summary>
        public static CalendarPace NextPace(CalendarPace pace) => pace switch
        {
            CalendarPace.DayPerHour => CalendarPace.WeekPerHour,
            CalendarPace.WeekPerHour => CalendarPace.MonthPerHour,
            _ => CalendarPace.DayPerHour, // after a month, and after a quarter, which the cycle never goes to
        };

        /// <summary>
        /// Where a new game's calendar starts until the new-game screen lets the
        /// player choose: 1 January 2026, 06:00. A constant so Burst code can use it.
        /// </summary>
        public const long DefaultStartMs = 1_767_247_200_000L;

        /// <summary>Calendar milliseconds added per tick at the given pace.</summary>
        public static int MsPerTick(CalendarPace pace) => MsPerTickPerDayOfPace * (int)pace;

        public static bool IsValid(CalendarPace pace) =>
            pace == CalendarPace.DayPerHour || pace == CalendarPace.WeekPerHour || pace == CalendarPace.MonthPerHour || pace == CalendarPace.QuarterPerHour;

        /// <summary>Floor division, so dates before 1970 decode correctly.</summary>
        public static long FloorDiv(long a, long b)
        {
            long q = a / b;
            return (a % b != 0 && ((a < 0) != (b < 0))) ? q - 1 : q;
        }

        /// <summary>Day number since 1 January 1970 for a calendar millisecond.</summary>
        public static long DayNumber(long calendarMs) => FloorDiv(calendarMs, MsPerDay);

        public static long ToMilliseconds(int year, int month, int day, int hour = 0, int minute = 0, int second = 0) =>
            DaysFromCivil(year, month, day) * MsPerDay + hour * MsPerHour + minute * MsPerMinute + second * MsPerSecond;

        public static long ToMilliseconds(CalendarDate d) => ToMilliseconds(d.Year, d.Month, d.Day, d.Hour, d.Minute, d.Second);

        public static CalendarDate ToDate(long calendarMs)
        {
            long days = DayNumber(calendarMs);
            long msOfDay = calendarMs - days * MsPerDay;
            CivilFromDays(days, out int year, out int month, out int day);
            return new CalendarDate(year, month, day,
                (int)(msOfDay / MsPerHour), (int)(msOfDay % MsPerHour / MsPerMinute), (int)(msOfDay % MsPerMinute / MsPerSecond));
        }

        /// <summary>Months since January 1970, for "a new month started" checks.</summary>
        public static long MonthNumber(long calendarMs)
        {
            CivilFromDays(DayNumber(calendarMs), out int year, out int month, out _);
            return (long)(year - 1970) * 12 + (month - 1);
        }

        public static int YearOf(long calendarMs)
        {
            CivilFromDays(DayNumber(calendarMs), out int year, out _, out _);
            return year;
        }

        /// <summary>
        /// Meteorological season for a month. Maps south of the equator get the
        /// opposite season.
        /// </summary>
        public static Season SeasonOf(int month, bool southernHemisphere = false)
        {
            int s = (month % 12) / 3; // Dec-Feb 0, Mar-May 1, Jun-Aug 2, Sep-Nov 3
            if (southernHemisphere)
            {
                s = (s + 2) % 4;
            }

            return (Season)s;
        }

        public static bool IsLeapYear(int year) => (year % 4 == 0 && year % 100 != 0) || year % 400 == 0;

        public static int DaysInMonth(int year, int month)
        {
            switch (month)
            {
                case 2: return IsLeapYear(year) ? 29 : 28;
                case 4: case 6: case 9: case 11: return 30;
                default: return 31;
            }
        }

        // Howard Hinnant's days_from_civil / civil_from_days (public domain algorithms).
        public static long DaysFromCivil(int year, int month, int day)
        {
            long y = month <= 2 ? year - 1 : year;
            long era = FloorDiv(y, 400);
            long yoe = y - era * 400;
            long mp = (month + 9) % 12;
            long doy = (153 * mp + 2) / 5 + day - 1;
            long doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
            return era * 146097 + doe - 719468;
        }

        public static void CivilFromDays(long days, out int year, out int month, out int day)
        {
            long z = days + 719468;
            long era = FloorDiv(z, 146097);
            long doe = z - era * 146097;
            long yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
            long doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
            long mp = (5 * doy + 2) / 153;
            day = (int)(doy - (153 * mp + 2) / 5 + 1);
            month = (int)(mp < 10 ? mp + 3 : mp - 9);
            year = (int)(yoe + era * 400 + (month <= 2 ? 1 : 0));
        }

        /// <summary>Easter Sunday of the Gregorian <paramref name="year"/>, as a day number (anonymous Gregorian algorithm).</summary>
        public static int EasterSunday(int year)
        {
            int a = year % 19;
            int b = year / 100;
            int c = year % 100;
            int d = b / 4;
            int e = b % 4;
            int f = (b + 8) / 25;
            int g = (b - f + 1) / 3;
            int h = (19 * a + b - d - g + 15) % 30;
            int i = c / 4;
            int k = c % 4;
            int l = (32 + 2 * e + 2 * i - h - k) % 7;
            int m = (a + 11 * h + 22 * l) / 451;
            int month = (h + l - 7 * m + 114) / 31;
            int dom = (h + l - 7 * m + 114) % 31 + 1;
            return (int)DaysFromCivil(year, month, dom);
        }
    }
}
