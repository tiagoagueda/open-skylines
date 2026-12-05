using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSquare.Core.Achievements;
using OpenSquare.Core.Assets;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Modding;
using OpenSquare.Core.Setup;
using OpenSquare.UI;

namespace OpenSquare.Tests
{
    /// <summary>
    /// Rewards felt at once: when achievements are checked (docs/ACHIEVEMENTS.md
    /// "Tracking"), what a locked thing says (#648), the celebration's banner
    /// and camera glance (#649) and the sandbox's next-goal card (#650).
    /// Unity-free.
    /// </summary>
    public class RewardsTests
    {
        const string Manifest = "id = \"tiago.goals\"\nversion = \"1.0.0\"\nachievements = [\"achievements/a.toml\"]\n";

        const string File =
            "[trams]\nname = \"Tram network\"\ndescription = \"Run three tram lines.\"\ncondition = \"tram_lines >= 3\"\nunlocks = \"asset:test.props/kiosk\"\n\n" +
            "[town]\nname = \"Town\"\ncondition = \"population >= 2000\"\nunlocks = \"feature:transport.metro\"\n\n" +
            "[rich]\nname = \"Rich\"\ncondition = \"money >= 1000 and debt == 0\"\n\n" +
            "[mixed]\nname = \"Mixed\"\ncondition = \"bus_lines >= 1 or population >= 10\"\n";

        static AchievementCatalog Catalog()
        {
            using ModPackage package = ModPackage.FromMemory(Manifest, new Dictionary<string, string> { ["achievements/a.toml"] = File });
            var errors = new List<string>();
            AchievementCatalog catalog = AchievementCatalog.Build(new[] { package }, errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            return catalog;
        }

        // ------------------------------------------------------------------ when achievements are checked

        [Test]
        public void EveryDayAndEveryFewSecondsTheGameLooks()
        {
            Assert.That(AchievementSchedule.Due(true, 7, out bool live), Is.True);
            Assert.That(live, Is.False, "a new day looks at everything, on whatever tick");
            Assert.That(AchievementSchedule.Due(false, AchievementSchedule.EventTicks * 3, out live), Is.True);
            Assert.That(live, Is.True);
            Assert.That(AchievementSchedule.Due(false, AchievementSchedule.EventTicks * 3 + 1, out _), Is.False);
        }

        [Test]
        public void OnlyWhatReadsSavedStateIsCheckedBetweenDays()
        {
            AchievementCatalog catalog = Catalog();
            Assert.That(catalog.All.Where(AchievementSchedule.IsLive).Select(a => a.Id), Is.EqualTo(new[] { "trams", "rich" }));

            var tracker = new AchievementTracker(catalog, new AchievementProfile(), Cheats.None, ModKind.None);
            Func<string, double?> read = name => name == "debt" ? 0 : 5000;
            Assert.That(tracker.EarnedInGame(Array.Empty<string>(), read, AchievementSchedule.IsLive).Select(a => a.Id), Is.EqualTo(new[] { "trams", "rich" }));
            Assert.That(tracker.Check(read, 0, DateTime.UtcNow, AchievementSchedule.IsLive).Select(a => a.Id), Is.EqualTo(new[] { "trams", "rich" }));
            Assert.That(tracker.Check(read, 0, DateTime.UtcNow).Select(a => a.Id), Is.EqualTo(new[] { "town", "mixed" }), "the day's check takes the rest, once");
        }

        [Test]
        public void ACheckReadsEachStatisticOnce()
        {
            int reads = 0;
            Func<string, double?> read = AchievementSchedule.Cached(name =>
            {
                reads++;
                return name == "money" ? 1 : (double?)null;
            });
            Assert.That(read("money"), Is.EqualTo(1));
            Assert.That(read("money"), Is.EqualTo(1));
            Assert.That(read("unknown"), Is.Null);
            Assert.That(read("unknown"), Is.Null);
            Assert.That(reads, Is.EqualTo(2));
        }

        [Test]
        public void EveryShippedConditionAboutLinesIsFeltAtOnce()
        {
            foreach (string stat in new[] { "transit_lines", "bus_lines", "tram_lines", "metro_lines", "rail_lines", "ferry_lines", "road_length_m", "districts" })
            {
                Assert.That(AchievementSchedule.IsLiveStat(stat), Is.True, stat);
            }

            // Recounted daily, or when one machine's panel asks: the day's boundary only.
            Assert.That(AchievementSchedule.IsLiveStat("population"), Is.False);
            Assert.That(AchievementSchedule.IsLiveStat("power_supplied"), Is.False);
        }

        // ------------------------------------------------------------------ what a locked thing says

        [Test]
        public void LockedThingsSayWhatUnlocksThem()
        {
            AchievementCatalog catalog = Catalog();
            var content = new AchievementContent(catalog, Array.Empty<string>());
            Assert.That(UnlockHints.Achievements(content.UnlockedBy(ContentUnlock.Asset("test.props/kiosk"))),
                Is.EqualTo("achievement: Tram network (Run three tram lines)"));
            Assert.That(UnlockHints.Achievements(content.UnlockedBy(ContentUnlock.Feature("transport.metro"))), Is.EqualTo("achievement: Town"));
            Assert.That(UnlockHints.Achievements(content.UnlockedBy(ContentUnlock.Feature("transport.bus"))), Is.Null);
        }

        [Test]
        public void ConditionsReadAsThePlayerSaysThem()
        {
            Assert.That(UnlockHints.Conditions(AchievementCondition.Parse("population >= 2000").AnyOf), Is.EqualTo("at 2,000 residents"));
            Assert.That(UnlockHints.Conditions(AchievementCondition.Parse("tram_lines >= 3 and money > 500").AnyOf),
                Is.EqualTo("with 3 tram lines, with 500 in the bank"));
            Assert.That(UnlockHints.Conditions(AchievementCondition.Parse("metro_lines >= 1 or population >= 100").AnyOf),
                Is.EqualTo("with 1 metro line or at 100 residents"));
            Assert.That(UnlockHints.Conditions(AchievementCondition.Parse("debt <= 0").AnyOf), Is.EqualTo("when debt is at most 0"));
        }

        [Test]
        public void PickersGreyOnlyWhatTheAchievementAloneKeepsBack()
        {
            string Prop(string id, string extra) => $"id = \"{id}\"\ntype = \"prop\"\nmodel = \"model.glb\"\nwidth_m = 1\ndepth_m = 1\nheight_m = 1\n{extra}";
            var files = new Dictionary<string, string>
            {
                ["assets/kiosk/asset.toml"] = Prop("kiosk", "available = \"1990\"\n"),
                ["assets/kiosk/model.glb"] = "x",
                ["assets/bench/asset.toml"] = Prop("bench", string.Empty),
                ["assets/bench/model.glb"] = "x",
            };
            using ModPackage props = ModPackage.FromMemory("id = \"test.props\"\nname = \"t\"\nversion = \"1.0.0\"\n", files);
            AssetCatalog assets = AssetCatalog.Build(new[] { props }, new List<string>());
            CatalogAsset kiosk = assets.FindLoose("kiosk");

            AchievementCatalog oldCatalog = AchievementCatalog.Current;
            GameSetup oldSetup = GameSetup.Current;
            AssetAvailability.ClearRules();
            try
            {
                AchievementCatalog.Current = Catalog();
                GameSetup.Current = new GameSetup();
                AssetAvailability.AddRule(AchievementAssetRule.Instance);
                CalendarDate now = GameCalendar.ToDate(GameCalendar.ToMilliseconds(2000, 1, 1));
                CalendarDate before = GameCalendar.ToDate(GameCalendar.ToMilliseconds(1980, 1, 1));

                Assert.That(AchievementAssetRule.HidesOnly(kiosk, now), Is.True);
                Assert.That(AchievementAssetRule.HidesOnly(kiosk, before), Is.False, "not made yet: left out as before");
                Assert.That(AchievementAssetRule.HidesOnly(assets.FindLoose("bench"), now), Is.False);

                // What an editor's refusal says of it (#828).
                Assert.That(UnlockHints.ForAsset(kiosk.FullId), Is.EqualTo("achievement: Tram network (Run three tram lines)"));
                Assert.That(UnlockHints.ForAsset("test.props/bench"), Is.Null);
                Assert.That(UnlockHints.ForAsset(null), Is.Null);

                GameSetup.Current.Achievements = new[] { "tiago.goals/trams" };
                Assert.That(AchievementAssetRule.HidesOnly(kiosk, now), Is.False, "unlocked");
            }
            finally
            {
                AssetAvailability.ClearRules();
                AchievementCatalog.Current = oldCatalog;
                GameSetup.Current = oldSetup;
            }
        }

        // ------------------------------------------------------------------ the celebration

        [Test]
        public void BannersComeOneAtATimeAndAFloodIsCounted()
        {
            var queue = new CelebrationQueue<int>();
            Assert.That(queue.Add(1), Is.True);
            for (int i = 2; i <= 7; i++) Assert.That(queue.Add(i), Is.False);
            Assert.That(queue.Current, Is.EqualTo(1));
            Assert.That(queue.More, Is.EqualTo(7 - 1 - CelebrationQueue<int>.MaxWaiting));

            Assert.That(queue.Pass(CelebrationQueue<int>.BannerSeconds - 1f), Is.False);
            Assert.That(queue.Pass(1.5f), Is.True);
            Assert.That(queue.Current, Is.EqualTo(2));
            queue.Dismiss();
            queue.Dismiss();
            Assert.That(queue.Current, Is.EqualTo(4));
            queue.Dismiss();
            Assert.That(queue.Showing, Is.False);
            Assert.That(queue.More, Is.Zero);
            Assert.That(queue.Pass(100f), Is.False);
        }

        [Test]
        public void TheGlanceComesBackUnlessThePlayerTakesTheCamera()
        {
            var home = new GlanceView(0, 0, 10, 900, 0);
            var there = new GlanceView(500, 200, 10, CameraGlance.Distance, 0);
            var glance = new CameraGlance();

            glance.Begin(home, there);
            Assert.That(glance.Pass(there, CameraGlance.HoldSeconds - 0.5f), Is.False);
            Assert.That(glance.Pass(there, 1f), Is.True);
            Assert.That(glance.Looking, Is.False);
            Assert.That(glance.Home.Same(home), Is.True);

            glance.Begin(home, there);
            Assert.That(glance.Pass(new GlanceView(520, 200, 10, CameraGlance.Distance, 0), 0.1f), Is.False, "the player panned");
            Assert.That(glance.Looking, Is.False);
            Assert.That(glance.Pass(there, 100f), Is.False);

            glance.Begin(home, there);
            glance.Stay();
            Assert.That(glance.Pass(there, 100f), Is.False);
        }

        [Test]
        public void ASecondGlanceStillComesBackToWhereThePlayerWas()
        {
            var home = new GlanceView(0, 0, 0, 900, 0);
            var first = new GlanceView(500, 0, 0, CameraGlance.Distance, 0);
            var second = new GlanceView(-500, 0, 0, CameraGlance.Distance, 0);
            var glance = new CameraGlance();
            glance.Begin(home, first);
            glance.Begin(first, second);
            Assert.That(glance.Home.Same(home), Is.True);
        }

        [Test]
        public void NoGlanceWhenOffBusyOrWithNowhereToLook()
        {
            Assert.That(CameraGlance.May(true, true, false, false), Is.True);
            Assert.That(CameraGlance.May(false, true, false, false), Is.False, "switched off");
            Assert.That(CameraGlance.May(true, false, false, false), Is.False, "no place");
            Assert.That(CameraGlance.May(true, true, true, false), Is.False, "following or cinematic");
            Assert.That(CameraGlance.May(true, true, false, true), Is.False, "building something");
        }

        // ------------------------------------------------------------------ the next-goal card

        static CityFacts Town(int residents = 600)
        {
            CityFacts city = CityFacts.Empty;
            city.RoadMetres = 5000;
            city.Buildings = 120;
            city.Residents = residents;
            city.TransitLines = 1;
            city.Districts = 1;
            city.HasPower = city.HasWater = true;
            city.HasFire = city.HasPolice = city.HasHealth = city.HasParks = true;
            return city;
        }

        [Test]
        public void ABareMapIsToldToDrawARoad()
        {
            List<NextGoal> goals = NextGoals.Suggest(CityFacts.Empty);
            Assert.That(goals.Select(g => g.Id), Is.EqualTo(new[] { "roads" }));
        }

        [Test]
        public void AContentTownIsOnlyAskedToGrow()
        {
            List<NextGoal> goals = NextGoals.Suggest(Town(300));
            Assert.That(goals.Select(g => g.Id), Is.EqualTo(new[] { "population.500" }));
            Assert.That(goals[0].Text, Is.EqualTo("Reach 500 residents"));
        }

        [Test]
        public void ThreeAtMostTheMostPressingFirstAndOneToGrowTowards()
        {
            CityFacts city = Town();
            city.NoWater = new CityBlock { Count = 4, X = 100, Z = 900, East = 20, North = 600 };
            city.PowerSupplied = 0.5;
            city.HasFire = false;
            city.HasParks = false;
            List<NextGoal> goals = NextGoals.Suggest(city);
            Assert.That(goals.Select(g => g.Id), Is.EqualTo(new[] { "water", "power.more", "population.1000" }));
            Assert.That(goals[0].Text, Is.EqualTo("Connect water to the north block"));
            Assert.That(goals[0].Place?.Z, Is.EqualTo(900f));
            Assert.That(goals[1].Text, Is.EqualTo("Make more electricity: 50% of demand is met"));
        }

        [Test]
        public void ADismissedSuggestionIsNotOfferedAgain()
        {
            CityFacts city = Town();
            city.HasFire = false;
            city.HasParks = false;
            var dismissed = new HashSet<string> { "fire", "population.1000" };
            Assert.That(NextGoals.Suggest(city, dismissed).Select(g => g.Id), Is.EqualTo(new[] { "parks" }),
                "dismissing the target does not offer the one after it until the city gets there");

            city.Residents = 1200;
            Assert.That(NextGoals.Suggest(city, dismissed).Select(g => g.Id), Does.Contain("population.2500"));
        }

        [Test]
        public void BlocksAreNamedByTheirSideOfTheCity()
        {
            string Side(float east, float north) => NextGoals.Where(new CityBlock { Count = 1, East = east, North = north });
            Assert.That(Side(0, 500), Is.EqualTo("the north block"));
            Assert.That(Side(500, 500), Is.EqualTo("the north-east block"));
            Assert.That(Side(500, 0), Is.EqualTo("the east block"));
            Assert.That(Side(0, -500), Is.EqualTo("the south block"));
            Assert.That(Side(-500, 10), Is.EqualTo("the west block"));
            Assert.That(Side(-500, 500), Is.EqualTo("the north-west block"));
            Assert.That(Side(40, 40), Is.EqualTo("the central block"));
        }
    }
}
