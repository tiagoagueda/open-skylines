using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Calendar dates as the player reads them, in their language. Month and
    /// day names are translated in the "month" and "weekday" contexts, and
    /// the order of a date's parts is itself a translatable pattern, so
    /// languages that write "quinta, 1 de janeiro de 2026" or "1月1日" can.
    /// </summary>
    public static class GameDates
    {
        static readonly string[] s_Months =
        {
            Translations.Mark("month", "January"), Translations.Mark("month", "February"), Translations.Mark("month", "March"),
            Translations.Mark("month", "April"), Translations.Mark("month", "May"), Translations.Mark("month", "June"),
            Translations.Mark("month", "July"), Translations.Mark("month", "August"), Translations.Mark("month", "September"),
            Translations.Mark("month", "October"), Translations.Mark("month", "November"), Translations.Mark("month", "December"),
        };

        // TRANSLATORS: short day names, shown before the date on the top bar.
        static readonly string[] s_Days =
        {
            Translations.Mark("weekday", "Mon"), Translations.Mark("weekday", "Tue"), Translations.Mark("weekday", "Wed"),
            Translations.Mark("weekday", "Thu"), Translations.Mark("weekday", "Fri"), Translations.Mark("weekday", "Sat"),
            Translations.Mark("weekday", "Sun"),
        };

        public static string MonthName(int month) => Translations.TC("month", s_Months[(month - 1 + 12) % 12]);

        /// <summary>Day of the week, 0 = Monday. Day 0 (1 January 1970) was a Thursday.</summary>
        public static int Weekday(long dayNumber) => (int)(((dayNumber + 3) % 7 + 7) % 7);

        /// <summary>"Thu 1 January 2026".</summary>
        public static string Day(long calendarMs)
        {
            CalendarDate d = GameCalendar.ToDate(calendarMs);
            string weekday = Translations.TC("weekday", s_Days[Weekday(GameCalendar.DayNumber(calendarMs))]);
            // TRANSLATORS: {0} short weekday, {1} day of the month, {2} month name, {3} year.
            return Translations.TC("date", "{0} {1} {2} {3}", weekday, d.Day, MonthName(d.Month), d.Year.ToString("0", System.Globalization.CultureInfo.InvariantCulture));
        }

        /// <summary>"06:30".</summary>
        public static string Time(long calendarMs)
        {
            CalendarDate d = GameCalendar.ToDate(calendarMs);
            return $"{d.Hour:00}:{d.Minute:00}";
        }

        /// <summary>"1 January 2026, 06:30" for the timeline.</summary>
        public static string Short(long calendarMs)
        {
            CalendarDate d = GameCalendar.ToDate(calendarMs);
            // TRANSLATORS: {0} day of the month, {1} month name, {2} year, {3} time of day.
            return Translations.TC("date", "{0} {1} {2}, {3}", d.Day, MonthName(d.Month), d.Year.ToString("0", System.Globalization.CultureInfo.InvariantCulture), Time(calendarMs));
        }
    }
}
