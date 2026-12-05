using System;
using System.Collections.Generic;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Localization;

namespace OpenSquare.Core.People
{
    /// <summary>How a <see cref="PublicHoliday"/> finds its day each year.</summary>
    public enum PublicHolidayRule : byte
    {
        /// <summary>The same date every year.</summary>
        Date,

        /// <summary>So many days from Easter Sunday.</summary>
        Easter,

        /// <summary>A weekday of a month: the first to the fourth, or the last.</summary>
        WeekdayOfMonth,

        /// <summary>A date of the Islamic (tabular) calendar: Eid, the Islamic New Year (issue #829).</summary>
        Islamic,

        /// <summary>So many days from the Chinese New Year (issue #829).</summary>
        ChineseNewYear,
    }

    /// <summary>Where a holiday on a weekend is moved to (issue #829).</summary>
    public enum SubstituteRule : byte
    {
        /// <summary>It stays on its day.</summary>
        None,

        /// <summary>A Saturday or Sunday one is also kept on the Monday after (the United Kingdom).</summary>
        NextMonday,

        /// <summary>A Saturday one is also kept on the Friday before, a Sunday one on the Monday after (the United States).</summary>
        NearestWeekday,
    }

    /// <summary>One public holiday of a ruleset's <c>public_holidays</c> (issue #760).</summary>
    public sealed class PublicHoliday
    {
        /// <summary>English, translated when shown.</summary>
        public string Name { get; private set; }

        public PublicHolidayRule Rule { get; private set; }

        /// <summary>1 to 12, for a date or a weekday of a month.</summary>
        public int Month { get; private set; }

        /// <summary>The day of the month (a date), or days from Easter Sunday.</summary>
        public int Day { get; private set; }

        /// <summary>Monday = 0 to Sunday = 6, for a weekday of a month.</summary>
        public int Weekday { get; private set; }

        /// <summary>1 to 4, or -1 for the month's last, for a weekday of a month.</summary>
        public int Week { get; private set; }

        /// <summary>A day of celebrations: many more people go out.</summary>
        public bool Festival { get; private set; }

        /// <summary>Where it moves to on a weekend (issue #829).</summary>
        public SubstituteRule Substitute { get; private set; }

        /// <summary>
        /// The region or municipality that keeps it (issue #829), or null for
        /// the whole country. It counts only where the calendar's
        /// <see cref="PublicHolidayCalendar.Regions"/> hold it.
        /// </summary>
        public string Region { get; private set; }

        /// <summary>The same holiday moving to a weekday when on a weekend.</summary>
        public PublicHoliday WithSubstitute(SubstituteRule rule)
        {
            PublicHoliday h = (PublicHoliday)MemberwiseClone();
            h.Substitute = rule;
            return h;
        }

        /// <summary>The same holiday, kept only in the named region or municipality.</summary>
        public PublicHoliday InRegion(string region)
        {
            PublicHoliday h = (PublicHoliday)MemberwiseClone();
            h.Region = string.IsNullOrEmpty(region) ? null : region;
            return h;
        }

        /// <summary>A day of the Islamic calendar: month 1 (Muharram) to 12, day 1 to 30.</summary>
        public static PublicHoliday OnIslamicDate(string name, int month, int day, bool festival = false)
        {
            if (month < 1 || month > 12 || day < 1 || day > 30)
            {
                throw new ArgumentOutOfRangeException(nameof(day), "not an Islamic date");
            }

            return new PublicHoliday { Name = name, Rule = PublicHolidayRule.Islamic, Month = month, Day = day, Festival = festival };
        }

        /// <summary>The Chinese New Year, or so many days after it.</summary>
        public static PublicHoliday FromChineseNewYear(string name, int offset = 0, bool festival = false) =>
            new PublicHoliday { Name = name, Rule = PublicHolidayRule.ChineseNewYear, Day = offset, Festival = festival };

        public static PublicHoliday OnDate(string name, int month, int day, bool festival = false)
        {
            if (month < 1 || month > 12 || day < 1 || day > GameCalendar.DaysInMonth(2024, month))
            {
                throw new ArgumentOutOfRangeException(nameof(day), "not a date");
            }

            return new PublicHoliday { Name = name, Rule = PublicHolidayRule.Date, Month = month, Day = day, Festival = festival };
        }

        public static PublicHoliday FromEaster(string name, int offset, bool festival = false) =>
            new PublicHoliday { Name = name, Rule = PublicHolidayRule.Easter, Day = offset, Festival = festival };

        public static PublicHoliday OnWeekday(string name, int month, int weekday, int week, bool festival = false)
        {
            if (month < 1 || month > 12 || weekday < 0 || weekday > 6 || !(week == -1 || (week >= 1 && week <= 4)))
            {
                throw new ArgumentOutOfRangeException(nameof(week), "not a weekday of a month");
            }

            return new PublicHoliday
            {
                Name = name, Rule = PublicHolidayRule.WeekdayOfMonth, Month = month, Weekday = weekday, Week = week, Festival = festival,
            };
        }

        /// <summary>Whether <paramref name="day"/> (days since 1 January 1970) is this holiday.</summary>
        public bool FallsOn(int day)
        {
            if (FallsOnItsDay(day)) return true;
            switch (Substitute)
            {
                case SubstituteRule.NextMonday:
                    // A Monday after a Sunday, or after a Saturday two days back.
                    return Weekday7(day) == 0 && (FallsOnItsDay(day - 1) || FallsOnItsDay(day - 2));
                case SubstituteRule.NearestWeekday:
                    int dow = Weekday7(day);
                    return (dow == 0 && FallsOnItsDay(day - 1)) || (dow == 4 && FallsOnItsDay(day + 1));
                default:
                    return false;
            }
        }

        /// <summary>Monday = 0 to Sunday = 6.</summary>
        static int Weekday7(int day) => (int)(((long)day + 3) % 7 + 7) % 7;

        bool FallsOnItsDay(int day)
        {
            if (Rule == PublicHolidayRule.Islamic)
            {
                LunarCalendars.IslamicFromDays(day, out _, out int hm, out int hd);
                return hm == Month && hd == Day;
            }

            GameCalendar.CivilFromDays(day, out int year, out int month, out int dom);
            switch (Rule)
            {
                case PublicHolidayRule.Easter:
                    return day - GameCalendar.EasterSunday(year) == Day;
                case PublicHolidayRule.ChineseNewYear:
                    // Offsets run from -20 to 60 days, so the day is always in the new year's own Gregorian year.
                    int newYear = LunarCalendars.ChineseNewYear(year);
                    return newYear >= 0 && day - newYear == Day;
                case PublicHolidayRule.Date:
                    return month == Month && dom == Day;
                default:
                    if (month != Month || (int)(((long)day + 3) % 7 + 7) % 7 != Weekday) return false;
                    return Week == -1 ? dom + 7 > GameCalendar.DaysInMonth(year, month) : (dom - 1) / 7 + 1 == Week;
            }
        }
    }

    /// <summary>
    /// What kind of day it is, as far as public holidays go. Blittable, so the
    /// day planner's Burst job takes it by value; the default is an ordinary day.
    /// </summary>
    public struct HolidayDay
    {
        /// <summary>1 on a public holiday.</summary>
        public byte Holiday;

        /// <summary>1 when the next day is a public holiday.</summary>
        public byte Eve;

        /// <summary>1 on a holiday of celebrations.</summary>
        public byte Festival;

        public readonly bool IsHoliday => Holiday != 0;

        /// <summary>
        /// The weekday (Monday = 0) whose nights out the evening of
        /// <paramref name="dayOfWeek"/> is like: Saturday's on a festival,
        /// Friday's before a holiday, else its own.
        /// </summary>
        public readonly int NightDayOfWeek(int dayOfWeek)
        {
            if (Festival != 0) return 5;
            return Eve != 0 && dayOfWeek != 5 ? 4 : dayOfWeek;
        }
    }

    /// <summary>
    /// The public holidays in force: the ruleset's <c>public_holidays</c>
    /// (docs/RULESETS.md "Public holidays"), else <see cref="Default"/>. They
    /// follow from the ruleset and the date alone, so nothing is saved.
    /// </summary>
    public sealed class PublicHolidayCalendar
    {
        /// <summary>The most holidays a ruleset lists.</summary>
        public const int Capacity = 64;

        readonly PublicHoliday[] m_Days;
        readonly string[] m_Regions;

        public PublicHolidayCalendar(IEnumerable<PublicHoliday> days) : this(days, null)
        {
        }

        /// <param name="regions">The regions and municipalities the city lies in (issue #829): a holiday of a region not among them is not kept.</param>
        public PublicHolidayCalendar(IEnumerable<PublicHoliday> days, IEnumerable<string> regions)
        {
            m_Days = new List<PublicHoliday>(days).ToArray();
            m_Regions = regions == null ? Array.Empty<string>() : new List<string>(regions).ToArray();
        }

        /// <summary>The regions and municipalities in force.</summary>
        public IReadOnlyList<string> Regions => m_Regions;

        /// <summary>Whether <paramref name="holiday"/> is kept here: it has no region, or the city lies in it.</summary>
        public bool Keeps(PublicHoliday holiday)
        {
            if (holiday.Region == null) return true;
            foreach (string r in m_Regions)
            {
                if (string.Equals(r, holiday.Region, StringComparison.Ordinal)) return true;
            }

            return false;
        }

        public IReadOnlyList<PublicHoliday> Days => m_Days;

        /// <summary>Without a ruleset's list: New Year's Day only, kept in most of the world.</summary>
        public static readonly PublicHolidayCalendar Default =
            new PublicHolidayCalendar(new[] { PublicHoliday.OnDate(Translations.Mark("New Year's Day"), 1, 1) });

        static PublicHolidayCalendar s_Current;

        /// <summary>The calendar in force. Set when a ruleset activates; null brings back <see cref="Default"/>.</summary>
        public static PublicHolidayCalendar Current
        {
            get => s_Current ?? Default;
            set => s_Current = value;
        }

        /// <summary>The holiday on <paramref name="day"/>, or null. Of two on one day, a festival comes first, else the first listed.</summary>
        public PublicHoliday On(int day)
        {
            PublicHoliday found = null;
            foreach (PublicHoliday h in m_Days)
            {
                if (!Keeps(h) || !h.FallsOn(day)) continue;
                if (h.Festival) return h;
                found ??= h;
            }

            return found;
        }

        // The last day asked about and its answer, so a firm's hours checked for every firm in a tick look the holidays up once.
        // One long (day shifted left, holiday in the lowest bit) is written whole, so another thread never reads half of it.
        long m_Last = long.MinValue;

        public bool IsHoliday(int day)
        {
            long last = m_Last;
            if (last != long.MinValue && (last >> 1) == day) return (last & 1) != 0;
            bool holiday = On(day) != null;
            m_Last = ((long)day << 1) | (holiday ? 1L : 0L);
            return holiday;
        }

        /// <summary>The first year <see cref="ServiceDaysPerYear"/> averages over.</summary>
        const int AveragedFrom = 2000;

        /// <summary>The years it averages over: a whole cycle of the Gregorian weekdays.</summary>
        const int AveragedYears = 28;

        int[] m_ServiceDays;

        /// <summary>
        /// How many days of a year run each timetable (issue #829): weekdays,
        /// Saturdays, and Sundays with the public holidays (which run the
        /// Sunday's, see <c>Timetable.DayOf</c>), as the average of 28 years
        /// from 2000 so Easter, substitute days and lunar holidays are
        /// counted as they come. Costs of a line over a year follow from it.
        /// </summary>
        public int[] ServiceDaysPerYear()
        {
            if (m_ServiceDays != null) return m_ServiceDays;
            long weekdays = 0, saturdays = 0, sundays = 0;
            int first = (int)GameCalendar.DaysFromCivil(AveragedFrom, 1, 1);
            int last = (int)GameCalendar.DaysFromCivil(AveragedFrom + AveragedYears, 1, 1);
            for (int day = first; day < last; day++)
            {
                int dow = (int)(((long)day + 3) % 7 + 7) % 7;
                if (dow == 6 || IsHoliday(day)) sundays++;
                else if (dow == 5) saturdays++;
                else weekdays++;
            }

            m_ServiceDays = new[]
            {
                (int)Math.Round((double)weekdays / AveragedYears),
                (int)Math.Round((double)saturdays / AveragedYears),
                (int)Math.Round((double)sundays / AveragedYears),
            };
            return m_ServiceDays;
        }

        public HolidayDay At(int day)
        {
            PublicHoliday today = On(day);
            return new HolidayDay
            {
                Holiday = (byte)(today != null ? 1 : 0),
                Festival = (byte)(today != null && today.Festival ? 1 : 0),
                Eve = (byte)(IsHoliday(day + 1) ? 1 : 0),
            };
        }
    }
}
