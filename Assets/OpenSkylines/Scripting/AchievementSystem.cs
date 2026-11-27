using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Achievements;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Rules;
using OpenSkylines.Core.Setup;
using OpenSkylines.Simulation;
using Unity.Entities;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// The achievements of the game in play: which ones count (cheats and
    /// community packages turn them off) and the statistics their conditions
    /// read. Main thread. See docs/ACHIEVEMENTS.md.
    /// </summary>
    public static class GameAchievements
    {
        /// <summary>Kinds of community packages in the running game (none before a game starts).</summary>
        public static ModKind ModdedKinds => GameContent.Loaded?.ModdedKinds ?? ModKind.None;

        /// <summary>A tracker for the running game: its catalog, the local profile, its cheats and packages.</summary>
        public static AchievementTracker Tracker() =>
            new AchievementTracker(AchievementCatalog.Current, AchievementProfile.Local, GameSetup.Current.Cheats, ModdedKinds);

        /// <summary>What keeps the running game's achievements from counting; None when they count.</summary>
        public static AchievementBlock Blocked => AchievementTracker.BlockedBy(GameSetup.Current.Cheats, ModdedKinds);

        /// <summary>
        /// A statistic as conditions see it: the achievements' own
        /// (<see cref="AchievementStats"/>), then the rule statistics in the
        /// units scripts see. Null when nothing provides it, so a condition on
        /// a statistic the game does not measure yet never unlocks.
        /// </summary>
        public static double? Read(EntityManager em, SimClock clock, string name)
        {
            switch (name)
            {
                case AchievementStats.YearsPlayed:
                    return AchievementStats.WholeYears(GameSetup.Current.StartCalendarMs, clock.CalendarMs);
                case AchievementStats.DaysPlayed:
                    return AchievementStats.WholeDays(GameSetup.Current.StartCalendarMs, clock.CalendarMs);
                case AchievementStats.ObjectivesMet:
                    return ObjectivesMet(em);
                case AchievementStats.ScenarioWon:
                    return RulesStateAccess.State(em).Outcome == ScenarioOutcome.Won ? 1 : 0;
            }

            return RuleStats.Has(name) ? RuleStats.ReadForScript(name) : (double?)null;
        }

        static int ObjectivesMet(EntityManager em)
        {
            if (!RulesStateAccess.TryGet(em, out Entity e))
            {
                return 0;
            }

            int met = 0;
            foreach (ObjectiveResult o in em.GetBuffer<ObjectiveResult>(e, true))
            {
                if (!o.Failed)
                {
                    met++;
                }
            }

            return met;
        }
    }

    /// <summary>
    /// Checks the achievements on the first tick of every calendar month,
    /// after the scenario's checks, and records what unlocks in the player's
    /// profile (outside the save). Reads simulation statistics only, so the
    /// same game unlocks the same achievements on the same day on every
    /// machine. Changes nothing in the simulation.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(ScenarioSystem))]
    public partial class AchievementSystem : SystemBase
    {
        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!clock.StartedNewMonth || AchievementCatalog.Current.Count == 0)
            {
                return;
            }

            AchievementTracker tracker = GameAchievements.Tracker();
            if (!tracker.AnyCounts)
            {
                return;
            }

            EntityManager em = EntityManager;
            List<Achievement> unlocked = tracker.Check(name => GameAchievements.Read(em, clock, name), clock.CalendarMs, DateTime.UtcNow);
            if (unlocked.Count == 0)
            {
                return;
            }

            try
            {
                tracker.Profile.Save();
            }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
            {
                UnityEngine.Debug.LogWarning("OpenSkylines: could not save achievements: " + e.Message);
            }

            foreach (Achievement a in unlocked)
            {
                NotificationFeed.Post(clock.CalendarMs, NotificationArea.General, Importance.Notable,
                    Translations.T("Achievement unlocked: {0}", Translations.T(a.Name)),
                    string.IsNullOrEmpty(a.Description) ? null : Translations.T(a.Description), source: "achievements");
            }
        }
    }
}
