using System;
using System.Collections.Generic;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.People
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
            GameCalendar.CivilFromDays(day, out int year, out int month, out int dom);
            switch (Rule)
            {
                case PublicHolidayRule.Easter:
                    return day - GameCalendar.EasterSunday(year) == Day;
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

        public PublicHolidayCalendar(IEnumerable<PublicHoliday> days)
        {
            m_Days = new List<PublicHoliday>(days).ToArray();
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
                if (!h.FallsOn(day)) continue;
                if (h.Festival) return h;
                found ??= h;
            }

            return found;
        }

        public bool IsHoliday(int day) => On(day) != null;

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
