using System;
using System.Collections.Generic;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Core.Achievements
{
    /// <summary>Why achievements do not count in a game. Flags: both can apply.</summary>
    [Flags]
    public enum AchievementBlock : byte
    {
        None = 0,

        /// <summary>A cheat was chosen when the game started.</summary>
        Cheats = 1,

        /// <summary>Community packages (assets, Lua or C#) are loaded.</summary>
        Mods = 2,
    }

    /// <summary>
    /// The statistics achievements read besides the ones rulesets read
    /// (<c>game.stat</c>): how long the game has run and how its scenario went.
    /// </summary>
    public static class AchievementStats
    {
        /// <summary>Whole calendar years since the game started (a year counts on its anniversary).</summary>
        public const string YearsPlayed = "years_played";

        /// <summary>Whole calendar days since the game started.</summary>
        public const string DaysPlayed = "days_played";

        /// <summary>Scenario objectives met so far (0 in sandbox).</summary>
        public const string ObjectivesMet = "objectives_met";

        /// <summary>1 once the game's scenario is won, else 0.</summary>
        public const string ScenarioWon = "scenario_won";

        public static readonly IReadOnlyList<string> Names = new[] { YearsPlayed, DaysPlayed, ObjectivesMet, ScenarioWon };

        public static long WholeYears(long startCalendarMs, long nowCalendarMs)
        {
            if (nowCalendarMs <= startCalendarMs)
            {
                return 0;
            }

            CalendarDate start = GameCalendar.ToDate(startCalendarMs);
            CalendarDate now = GameCalendar.ToDate(nowCalendarMs);
            long years = now.Year - start.Year;
            // Not yet at this year's anniversary of the start (29 February counts on 1 March).
            long msOfDay = startCalendarMs - GameCalendar.ToMilliseconds(start.Year, start.Month, start.Day);
            if (nowCalendarMs < AnniversaryIn(now.Year, start, msOfDay))
            {
                years--;
            }

            return Math.Max(0, years);
        }

        public static long WholeDays(long startCalendarMs, long nowCalendarMs) =>
            Math.Max(0, GameCalendar.DayNumber(nowCalendarMs) - GameCalendar.DayNumber(startCalendarMs));

        static long AnniversaryIn(int year, CalendarDate start, long msOfDay)
        {
            int day = Math.Min(start.Day, GameCalendar.DaysInMonth(year, start.Month));
            long ms = GameCalendar.ToMilliseconds(year, start.Month, day) + msOfDay;
            return day < start.Day ? ms + GameCalendar.MsPerDay : ms;
        }
    }

    /// <summary>
    /// Checks a game's achievements against its statistics and records the
    /// ones that unlock in the player's profile. Deterministic: it reads only
    /// simulation statistics and the calendar, and the game calls it on
    /// calendar boundaries (the first tick of each month), so every machine
    /// agrees on when an achievement unlocks. The real time it notes is for
    /// the player's list only.
    ///
    /// Whether an achievement counts is decided per achievement
    /// (<see cref="Achievement.CountsWith"/>) from the game's cheats and the
    /// kinds of community packages loaded (<see cref="ModResolution.ModdedKinds"/>).
    /// </summary>
    public sealed class AchievementTracker
    {
        public AchievementCatalog Catalog { get; }
        public AchievementProfile Profile { get; }
        public Cheats Cheats { get; }
        public ModKind ModdedKinds { get; }

        public AchievementTracker(AchievementCatalog catalog, AchievementProfile profile, Cheats cheats, ModKind moddedKinds)
        {
            Catalog = catalog ?? AchievementCatalog.Empty;
            Profile = profile ?? new AchievementProfile();
            Cheats = cheats;
            ModdedKinds = moddedKinds;
        }

        /// <summary>What keeps achievements from counting in a game with these settings; None when they count.</summary>
        public static AchievementBlock BlockedBy(Cheats cheats, ModKind moddedKinds) =>
            (cheats != Cheats.None ? AchievementBlock.Cheats : AchievementBlock.None)
            | (moddedKinds != ModKind.None ? AchievementBlock.Mods : AchievementBlock.None);

        /// <summary>What keeps this game's achievements from counting; None when they count.</summary>
        public AchievementBlock Blocked => BlockedBy(Cheats, ModdedKinds);

        /// <summary>True when at least one achievement of the catalog can be earned in this game.</summary>
        public bool AnyCounts
        {
            get
            {
                foreach (Achievement a in Catalog.All)
                {
                    if (a.CountsWith(Cheats, ModdedKinds))
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        /// <summary>
        /// Checks every achievement that counts in this game and is not yet
        /// unlocked; unlocks those whose condition holds, in catalog order,
        /// and returns them. <paramref name="read"/> gives a statistic, or
        /// null when nothing provides it. The caller saves the profile.
        /// </summary>
        public List<Achievement> Check(Func<string, double?> read, long calendarMs, DateTime utcNow)
        {
            var unlocked = new List<Achievement>();
            foreach (Achievement a in Catalog.All)
            {
                if (Profile.IsUnlocked(a.FullId) || !a.CountsWith(Cheats, ModdedKinds))
                {
                    continue;
                }

                if (a.Condition.Holds(read) && Profile.Unlock(a.FullId, utcNow, calendarMs))
                {
                    unlocked.Add(a);
                }
            }

            return unlocked;
        }
    }
}
