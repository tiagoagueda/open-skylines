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
    /// community packages turn off those that do not allow them) and the statistics their conditions
    /// read. Main thread. See docs/ACHIEVEMENTS.md.
    /// </summary>
    public static class GameAchievements
    {
        /// <summary>Kinds of community packages in the running game (none before a game starts).</summary>
        public static ModKind ModdedKinds => GameContent.Loaded?.ModdedKinds ?? ModKind.None;

        /// <summary>A tracker for the running game: its catalog, the local profile, its cheats and packages.</summary>
        public static AchievementTracker Tracker() =>
            new AchievementTracker(AchievementCatalog.Current, AchievementProfile.Local, GameSetup.Current.Cheats, ModdedKinds);

        /// <summary>What may turn off the running game's achievements (each allows some cheats and package kinds); None when every one counts.</summary>
        public static AchievementBlock Blocked => AchievementTracker.BlockedBy(GameSetup.Current.Cheats, ModdedKinds);

        /// <summary>
        /// The achievements a new game starts with for its unlocks
        /// (<see cref="GameSetup.Achievements"/>): the local player's profile,
        /// or every achievement of the catalog in the scenario editor, where
        /// nothing is gated. Call once the game's packages are loaded.
        /// </summary>
        public static string[] ForNewGame(bool editor) =>
            AchievementContent.With(null, editor
                ? System.Linq.Enumerable.Select(AchievementCatalog.Current.All, a => a.FullId)
                : System.Linq.Enumerable.Select(AchievementProfile.Local.All, u => u.FullId));

        /// <summary>
        /// Adds the achievements the running game earns now to its setup
        /// (<see cref="AchievementTracker.EarnedInGame"/>), so what they unlock
        /// is offered from this tick on, and says so on the timeline when they
        /// unlock something. Deterministic: reads only the game's statistics
        /// and setup, never the local profile.
        /// </summary>
        public static void EarnInGame(AchievementTracker tracker, Func<string, double?> read, long calendarMs)
        {
            GameSetup setup = GameSetup.Current;
            List<Achievement> earned = tracker.EarnedInGame(setup.Achievements, read);
            if (earned.Count == 0)
            {
                return;
            }

            setup.Achievements = AchievementContent.With(setup.Achievements, System.Linq.Enumerable.Select(earned, a => a.FullId));
            Core.Assets.AssetAvailability.RulesChanged();
            foreach (Achievement a in earned)
            {
                if (a.Unlocks.Count == 0)
                {
                    continue;
                }

                NotificationFeed.Post(calendarMs, NotificationArea.General, Importance.Notable,
                    new Core.Politics.LocalText("Unlocked by {0}", new Core.Politics.LocalText(a.Name)), // with its message id (#513)
                    string.Join(", ", System.Linq.Enumerable.Select(a.Unlocks, UnlockName)), source: "achievements");
            }
        }

        /// <summary>An unlock as the player reads it: the asset's or feature's name where known, else its id.</summary>
        public static string UnlockName(ContentUnlock unlock)
        {
            if (unlock.Kind == UnlockKind.Asset)
            {
                Core.Assets.CatalogAsset asset = Core.Assets.AssetCatalog.Current.Find(unlock.Id);
                return asset != null && !string.IsNullOrEmpty(asset.Definition.Name) ? Translations.T(asset.Definition.Name) : unlock.Id;
            }

            return unlock.Id;
        }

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
                case AchievementStats.RealPlace:
                    return Core.Terrain.MapSession.HasMap && Core.Terrain.MapSession.Current.Definition.IsGeographic ? 1 : 0;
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
    /// machine. The only game state it changes is the achievements whose
    /// unlocks the game has (<see cref="GameSetup.Achievements"/>), from the
    /// game's statistics alone (<see cref="GameAchievements.EarnInGame"/>).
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
            GameAchievements.EarnInGame(tracker, name => GameAchievements.Read(em, clock, name), clock.CalendarMs);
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
                    new Core.Politics.LocalText("Achievement unlocked: {0}", new Core.Politics.LocalText(a.Name)), // with its message id (#513)
                    string.IsNullOrEmpty(a.Description) ? null : Translations.T(a.Description), source: "achievements");
            }
        }
    }
}
