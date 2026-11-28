using OpenSkylines.Core.Calendar;
using Unity.Collections;

namespace OpenSkylines.Core.People
{
    /// <summary>
    /// One holiday period: fixed dates (month * 100 + day, inclusive, may wrap
    /// over the new year) or days counted from Easter Sunday (inclusive).
    /// </summary>
    public struct HolidayPeriod
    {
        /// <summary>1 when <see cref="From"/> and <see cref="To"/> are days from Easter Sunday.</summary>
        public byte Easter;
        public short From;
        public short To;

        public static HolidayPeriod Dates(int fromMonth, int fromDay, int toMonth, int toDay) =>
            new HolidayPeriod { From = (short)(fromMonth * 100 + fromDay), To = (short)(toMonth * 100 + toDay) };

        public static HolidayPeriod FromEaster(int firstDay, int days) =>
            new HolidayPeriod { Easter = 1, From = (short)firstDay, To = (short)(firstDay + days - 1) };

        /// <summary>Whether <paramref name="day"/> (days since 1 January 1970) falls in the period.</summary>
        public readonly bool Contains(int day)
        {
            GameCalendar.CivilFromDays(day, out int year, out int month, out int dom);
            if (Easter != 0)
            {
                int offset = day - SchoolCalendar.EasterSunday(year);
                return offset >= From && offset <= To;
            }

            int md = month * 100 + dom;
            return From <= To ? md >= From && md <= To : md >= From || md <= To;
        }
    }

    /// <summary>
    /// When schools and day care close, from the ruleset's
    /// <c>school_calendar</c> (docs/RULESETS.md "School calendar"). Blittable,
    /// so the day planner's Burst job takes it by value. Weekends are always
    /// off; these are the holidays on top.
    /// </summary>
    public struct SchoolCalendar
    {
        /// <summary>School (and university) holidays.</summary>
        public FixedList128Bytes<HolidayPeriod> School;

        /// <summary>Days day care is closed (it stays open through most school holidays).</summary>
        public FixedList128Bytes<HolidayPeriod> DayCare;

        public readonly bool IsSchoolHoliday(int day) => Any(School, day);

        public readonly bool IsDayCareClosed(int day) => Any(DayCare, day);

        static bool Any(in FixedList128Bytes<HolidayPeriod> periods, int day)
        {
            for (int i = 0; i < periods.Length; i++)
            {
                if (periods[i].Contains(day))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Most periods a list holds.</summary>
        public static int Capacity => new FixedList128Bytes<HolidayPeriod>().Capacity;

        /// <summary>
        /// The calendar without a ruleset (or one without <c>school_calendar</c>):
        /// summer in July and August and a week over Christmas; day care shuts
        /// for the first half of August and on Christmas and New Year's Day.
        /// </summary>
        public static SchoolCalendar Default
        {
            get
            {
                var c = new SchoolCalendar();
                c.School.Add(HolidayPeriod.Dates(7, 1, 8, 31));
                c.School.Add(HolidayPeriod.Dates(12, 24, 1, 1));
                c.DayCare.Add(HolidayPeriod.Dates(8, 1, 8, 15));
                c.DayCare.Add(HolidayPeriod.Dates(12, 25, 12, 25));
                c.DayCare.Add(HolidayPeriod.Dates(1, 1, 1, 1));
                return c;
            }
        }

        // The calendar in force lives in a separate static class, not in a
        // `static SchoolCalendar?` field here: a struct holding a static
        // Nullable of itself cannot be laid out by the runtime (TypeLoadException
        // in .NET, a crash at start-up in the player's Mono).

        /// <summary>The calendar in force: the ruleset's, else <see cref="Default"/>. Set when a ruleset activates.</summary>
        public static SchoolCalendar Current
        {
            get => SchoolCalendarInForce.Set ? SchoolCalendarInForce.Value : Default;
            set
            {
                SchoolCalendarInForce.Value = value;
                SchoolCalendarInForce.Set = true;
            }
        }

        /// <summary>Back to <see cref="Default"/> (no ruleset, or one without a calendar).</summary>
        public static void UseDefault()
        {
            SchoolCalendarInForce.Set = false;
            SchoolCalendarInForce.Value = default;
        }

        /// <summary>Easter Sunday of the Gregorian <paramref name="year"/>, as a day number (anonymous Gregorian algorithm).</summary>
        public static int EasterSunday(int year) => GameCalendar.EasterSunday(year);
    }

    /// <summary>The calendar a ruleset set for <see cref="SchoolCalendar.Current"/>; kept out of the struct itself (see there).</summary>
    static class SchoolCalendarInForce
    {
        internal static bool Set;
        internal static SchoolCalendar Value;
    }
}
