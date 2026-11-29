using System;
using System.Collections.Generic;
using System.Linq;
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

        /// <summary>1 when the game is on a map of a real place (made from geographic data), else 0.</summary>
        public const string RealPlace = "real_place";

        public static readonly IReadOnlyList<string> Names = new[] { YearsPlayed, DaysPlayed, ObjectivesMet, ScenarioWon, RealPlace };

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
    /// When the game looks at its achievements (docs/ACHIEVEMENTS.md
    /// "Tracking"): every condition on the first tick of each calendar day,
    /// and every <see cref="EventTicks"/> simulation ticks those that read only
    /// <see cref="IsLive"/> statistics, so a line built or a district drawn is
    /// rewarded within seconds. Both come from saved state (the tick count and
    /// the calendar), so every machine looks on the same ticks.
    /// </summary>
    public static class AchievementSchedule
    {
        /// <summary>Simulation ticks between the quick checks: three seconds of play at normal speed.</summary>
        public const int EventTicks = 90;

        /// <summary>
        /// Statistics that read saved state as it is at any tick: what the
        /// player built, the treasury, the calendar and politics. Not here:
        /// the population figures (recounted daily, and again when a panel of
        /// one machine asks) and what the utility solves measure, which are
        /// read on the day's boundary only.
        /// </summary>
        static readonly HashSet<string> s_Live = new HashSet<string>(StringComparer.Ordinal)
        {
            "road_length_m", "transit_lines", "bus_lines", "tram_lines", "metro_lines", "rail_lines", "ferry_lines",
            "districts", "buildings", "money", "debt", "player_is_mayor", "mayor_terms", "promises_kept",
            AchievementStats.YearsPlayed, AchievementStats.DaysPlayed, AchievementStats.ObjectivesMet,
            AchievementStats.ScenarioWon, AchievementStats.RealPlace,
        };

        public static bool IsLiveStat(string name) => name != null && s_Live.Contains(name);

        /// <summary>True when every statistic its condition reads is live, so it may be checked between days.</summary>
        public static bool IsLive(Achievement achievement)
        {
            foreach (IReadOnlyList<Comparison> group in achievement.Condition.AnyOf)
            {
                foreach (Comparison c in group)
                {
                    if (!s_Live.Contains(c.Stat))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        /// <summary>True when the tick calls for a check; <paramref name="liveOnly"/> says only the live conditions are looked at.</summary>
        public static bool Due(bool startedNewDay, ulong tick, out bool liveOnly)
        {
            liveOnly = !startedNewDay;
            return startedNewDay || tick % EventTicks == 0;
        }

        /// <summary>A statistic reader that reads each statistic once, for one check of many conditions.</summary>
        public static Func<string, double?> Cached(Func<string, double?> read)
        {
            var seen = new Dictionary<string, double?>(StringComparer.Ordinal);
            return name =>
            {
                if (!seen.TryGetValue(name, out double? value))
                {
                    seen[name] = value = read(name);
                }

                return value;
            };
        }
    }

    /// <summary>
    /// Checks a game's achievements against its statistics and records the
    /// ones that unlock in the player's profile. Deterministic: it reads only
    /// simulation statistics and the calendar, and the game calls it on the
    /// ticks of <see cref="AchievementSchedule"/>, so every machine agrees on
    /// when an achievement unlocks. The real time it notes is for the player's
    /// list only.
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

        /// <summary>
        /// What may keep achievements from counting in a game with these
        /// settings: any cheat, any community package. Which ones it actually
        /// turns off depends on what each allows (<see cref="Achievement.BlockedBy"/>).
        /// None when every achievement counts.
        /// </summary>
        public static AchievementBlock BlockedBy(Cheats cheats, ModKind moddedKinds) =>
            (cheats != Cheats.None ? AchievementBlock.Cheats : AchievementBlock.None)
            | (moddedKinds != ModKind.None ? AchievementBlock.Mods : AchievementBlock.None);

        /// <summary>What may keep this game's achievements from counting; None when every one counts.</summary>
        public AchievementBlock Blocked => BlockedBy(Cheats, ModdedKinds);

        /// <summary>The achievements of the catalog this game turns off, by what each does not allow.</summary>
        public int CountTurnedOff => Catalog.All.Count(a => !a.CountsWith(Cheats, ModdedKinds));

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
        /// null when nothing provides it. <paramref name="consider"/>, when
        /// given, limits which are looked at (<see cref="AchievementSchedule"/>).
        /// The caller saves the profile.
        /// </summary>
        public List<Achievement> Check(Func<string, double?> read, long calendarMs, DateTime utcNow, Func<Achievement, bool> consider = null)
        {
            var unlocked = new List<Achievement>();
            foreach (Achievement a in Catalog.All)
            {
                if (Profile.IsUnlocked(a.FullId) || !a.CountsWith(Cheats, ModdedKinds) || consider != null && !consider(a))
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

        /// <summary>
        /// The achievements this game earns now for its own unlocks
        /// (<see cref="GameSetup.Achievements"/>): those that count in it, that
        /// it does not have yet and whose condition holds, in catalog order.
        /// Unlike <see cref="Check"/> it ignores the local profile, so every
        /// machine running the game earns the same ones on the same tick.
        /// </summary>
        public List<Achievement> EarnedInGame(IEnumerable<string> have, Func<string, double?> read, Func<Achievement, bool> consider = null)
        {
            var had = new HashSet<string>(have ?? Array.Empty<string>(), StringComparer.Ordinal);
            var earned = new List<Achievement>();
            foreach (Achievement a in Catalog.All)
            {
                if (!had.Contains(a.FullId) && a.CountsWith(Cheats, ModdedKinds) && (consider == null || consider(a)) && a.Condition.Holds(read))
                {
                    earned.Add(a);
                }
            }

            return earned;
        }
    }
}
