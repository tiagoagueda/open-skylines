using System;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Calendar
{
    /// <summary>
    /// What a <see cref="CalendarPace"/> means in play terms (issues #634 and
    /// #713): how long a day, a month or a house takes at the keyboard, and
    /// what else the pace changes. Text and arithmetic only, shown by the
    /// new-game screen, the clock button, the timeline and the console. The
    /// building time comes from the ruleset in force, so every region's own
    /// permits and works show.
    /// </summary>
    public static class PaceExplanation
    {
        /// <summary>The days a month counts as in the pace of a month an hour.</summary>
        const int DaysPerMonthOfPlay = (int)CalendarPace.MonthPerHour;

        /// <summary>Real seconds of play that <paramref name="calendarDays"/> take at a pace and a game speed.</summary>
        public static double RealSeconds(double calendarDays, CalendarPace pace, int speed = 1) =>
            calendarDays * 3600.0 / (int)pace / Math.Max(1, speed);

        /// <summary>A length of play, rounded as a person would say it: seconds under a minute and a half, minutes under an hour and a half, then hours.</summary>
        public static string Duration(double realSeconds)
        {
            double s = Math.Max(0.0, realSeconds);
            if (s < 90.0)
            {
                long seconds = Math.Max(1L, Round(s));
                return Translations.N(seconds, "{0} second", "{0} seconds");
            }

            if (s < 5400.0)
            {
                return Translations.N(Round(s / 60.0), "{0} minute", "{0} minutes");
            }

            double hours = s / 3600.0;
            if (hours < 10.0)
            {
                double shown = Math.Round(hours, 1, MidpointRounding.AwayFromZero);
                return shown == Math.Floor(shown)
                    ? Translations.N((long)shown, "{0} hour", "{0} hours")
                    : Translations.T("{0:0.0} hours", shown);
            }

            return Translations.N(Round(hours), "{0} hour", "{0} hours");
        }

        static long Round(double v) => (long)Math.Round(v, MidpointRounding.AwayFromZero);

        /// <summary>How long a day and a month of the calendar take to play at 1×.</summary>
        public static string Calendar(CalendarPace pace) => Translations.T(
            "At 1× speed a day on the calendar takes {0} of play and 30 days take {1}; budgets, rents and growth follow the calendar.",
            Duration(RealSeconds(1, pace)), Duration(RealSeconds(DaysPerMonthOfPlay, pace)));

        /// <summary>How long a house takes, permit and building works, at 1× and at the fastest speed.</summary>
        public static string House(CalendarPace pace, int houseDays, int fastestSpeed) => Translations.T(
            "Once someone wants to build one, a new house takes about {0} of play, or {1} at {2}× speed.",
            Duration(RealSeconds(houseDays, pace)), Duration(RealSeconds(houseDays, pace, fastestSpeed)), fastestSpeed);

        /// <summary>What the pace does and does not change on the streets.</summary>
        public static string Streets(CalendarPace pace)
        {
            int sample = TripSampling.SampleEvery(pace);
            return sample <= 1
                ? Translations.T("Cars and people move at their real speed at any pace; every trip people plan is made.")
                : Translations.T("Cars and people move at their real speed at any pace; one trip in {0} is made on the streets and stands for {0} in the figures.", sample);
        }

        /// <summary>The whole explanation, a sentence a line.</summary>
        public static string Full(CalendarPace pace, int houseDays, int fastestSpeed) =>
            Calendar(pace) + "\n" + House(pace, houseDays, fastestSpeed) + "\n" + Streets(pace);
    }
}
