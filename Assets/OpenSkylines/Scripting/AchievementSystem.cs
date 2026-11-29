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
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;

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
        public static void EarnInGame(AchievementTracker tracker, Func<string, double?> read, long calendarMs, Func<Achievement, bool> consider = null)
        {
            GameSetup setup = GameSetup.Current;
            List<Achievement> earned = tracker.EarnedInGame(setup.Achievements, read, consider);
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

        /// <summary>
        /// Raised when the local player's profile unlocks an achievement in
        /// the running game, with the place that earned it where one is known:
        /// the HUD celebrates it (docs/ACHIEVEMENTS.md "Celebration"). Local to
        /// this machine; nothing in the simulation listens.
        /// </summary>
        public static event Action<Achievement, float3?> Celebrated;

        internal static void Celebrate(Achievement achievement, float3? cause) => Celebrated?.Invoke(achievement, cause);

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Celebrated = null;

        /// <summary>
        /// Where the cause of an achievement is, for the camera to glance at:
        /// for one about transit lines, the first stop of the newest line of
        /// that kind. Null when there is no one place (residents, money, a
        /// share of demand). Reads saved state only.
        /// </summary>
        public static float3? CauseOf(EntityManager em, Achievement achievement)
        {
            foreach (string stat in achievement.Condition.Stats)
            {
                CityRuleStatsSystem.LineGroup? group;
                switch (stat)
                {
                    case "transit_lines": group = null; break;
                    case "bus_lines": group = CityRuleStatsSystem.LineGroup.Bus; break;
                    case "tram_lines": group = CityRuleStatsSystem.LineGroup.Tram; break;
                    case "metro_lines": group = CityRuleStatsSystem.LineGroup.Metro; break;
                    case "rail_lines": group = CityRuleStatsSystem.LineGroup.Rail; break;
                    default: continue;
                }

                int newest = int.MinValue;
                float3? at = null;
                foreach ((Entity e, BusLine line) in TransportEditor.Lines(em))
                {
                    if (line.Number <= newest || group.HasValue && CityRuleStatsSystem.GroupOf(line.Mode) != group.Value)
                    {
                        continue;
                    }

                    DynamicBuffer<BusLineStop> stops = em.GetBuffer<BusLineStop>(e, true);
                    if (stops.Length > 0 && em.Exists(stops[0].Stop) && em.HasComponent<TransportFacility>(stops[0].Stop))
                    {
                        newest = line.Number;
                        at = em.GetComponentData<TransportFacility>(stops[0].Stop).Position;
                    }
                }

                if (at.HasValue)
                {
                    return at;
                }
            }

            return null;
        }

        /// <summary>
        /// What a locked feature says unlocks it, translated: the achievements
        /// that do, and the scenario's own unlock condition ("at 2,000
        /// residents") when it locks it too. Null when nothing locks it.
        /// </summary>
        public static string WhyLocked(EntityManager em, string featureId)
        {
            if (string.IsNullOrEmpty(featureId))
            {
                return null;
            }

            var parts = new List<string>();
            if (AchievementContent.Current.IsFeatureLocked(featureId))
            {
                parts.Add(AchievementHint(ContentUnlock.Feature(featureId)));
            }

            if (RulesStateAccess.IsLockedByScenario(em, featureId))
            {
                string hint = null;
                if (Scenarios.Current != null)
                {
                    foreach (UnlockRule rule in Scenarios.Current.Unlocks)
                    {
                        if (rule.Feature == featureId)
                        {
                            hint = rule.Hint();
                            break;
                        }
                    }
                }

                parts.Add(hint ?? Translations.T("locked by the scenario"));
            }

            return UnlockHints.All(parts);
        }

        /// <summary>What a locked asset says unlocks it; null when no achievement locks it.</summary>
        public static string WhyAssetLocked(string assetFullId) =>
            AchievementContent.Current.IsAssetLocked(assetFullId) ? AchievementHint(ContentUnlock.Asset(assetFullId)) : null;

        static string AchievementHint(ContentUnlock unlock)
        {
            IReadOnlyList<Achievement> by = AchievementContent.Current.UnlockedBy(unlock);
            var counting = new List<Achievement>();
            foreach (Achievement a in by)
            {
                if (a.CountsWith(GameSetup.Current.Cheats, ModdedKinds))
                {
                    counting.Add(a);
                }
            }

            return counting.Count > 0
                ? UnlockHints.Achievements(counting)
                : Translations.T("{0}; it does not count in this game", UnlockHints.Achievements(by));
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
    /// Checks the achievements on the ticks of <see cref="AchievementSchedule"/>
    /// (every day, and every few seconds those about what the player built),
    /// after the scenario's checks, and records what unlocks in the player's
    /// profile (outside the save). Reads simulation statistics only, so the
    /// same game unlocks the same achievements on the same tick on every
    /// machine. The only game state it changes is the achievements whose
    /// unlocks the game has (<see cref="GameSetup.Achievements"/>), from the
    /// game's statistics alone (<see cref="GameAchievements.EarnInGame"/>).
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(ScenarioSystem))]
    public partial class AchievementSystem : SystemBase
    {
        static readonly Func<Achievement, bool> s_LiveOnly = AchievementSchedule.IsLive;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!AchievementSchedule.Due(clock.StartedNewDay, clock.Tick, out bool liveOnly) || AchievementCatalog.Current.Count == 0)
            {
                return;
            }

            AchievementTracker tracker = GameAchievements.Tracker();
            if (!tracker.AnyCounts)
            {
                return;
            }

            EntityManager em = EntityManager;
            // Each statistic is read once however many conditions name it.
            Func<string, double?> read = AchievementSchedule.Cached(name => GameAchievements.Read(em, clock, name));
            Func<Achievement, bool> consider = liveOnly ? s_LiveOnly : null;
            GameAchievements.EarnInGame(tracker, read, clock.CalendarMs, consider);
            List<Achievement> unlocked = tracker.Check(read, clock.CalendarMs, DateTime.UtcNow, consider);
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
                float3? cause = GameAchievements.CauseOf(em, a);
                NotificationFeed.Post(clock.CalendarMs, NotificationArea.General, Importance.Notable,
                    new Core.Politics.LocalText("Achievement unlocked: {0}", new Core.Politics.LocalText(a.Name)), // with its message id (#513)
                    string.IsNullOrEmpty(a.Description) ? null : Translations.T(a.Description), cause, "achievements");
                if (!NotificationFeed.Silent)
                {
                    GameAchievements.Celebrate(a, cause);
                }
            }
        }
    }
}
