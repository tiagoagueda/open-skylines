using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.UI
{
    /// <summary>Calendar dates as the player reads them, in their language.</summary>
    public static class GameDates
    {
        static readonly string[] s_Months =
        {
            "January", "February", "March", "April", "May", "June",
            "July", "August", "September", "October", "November", "December",
        };

        static readonly string[] s_Days = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };

        public static string MonthName(int month) => Translations.T(s_Months[(month - 1 + 12) % 12]);

        /// <summary>Day of the week, 0 = Monday. Day 0 (1 January 1970) was a Thursday.</summary>
        public static int Weekday(long dayNumber) => (int)(((dayNumber + 3) % 7 + 7) % 7);

        /// <summary>"Thu 1 January 2026".</summary>
        public static string Day(long calendarMs)
        {
            CalendarDate d = GameCalendar.ToDate(calendarMs);
            return $"{Translations.T(s_Days[Weekday(GameCalendar.DayNumber(calendarMs))])} {d.Day} {MonthName(d.Month)} {d.Year}";
        }

        /// <summary>"06:30".</summary>
        public static string Time(long calendarMs)
        {
            CalendarDate d = GameCalendar.ToDate(calendarMs);
            return $"{d.Hour:00}:{d.Minute:00}";
        }

        /// <summary>"1 Jan 2026" style for the timeline: day, month name and year.</summary>
        public static string Short(long calendarMs)
        {
            CalendarDate d = GameCalendar.ToDate(calendarMs);
            return $"{d.Day} {MonthName(d.Month)} {d.Year}, {d.Hour:00}:{d.Minute:00}";
        }
    }
}
