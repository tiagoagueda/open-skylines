using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Achievements;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Achievements (docs/ACHIEVEMENTS.md): the condition language, the TOML
    /// format in packages, which games they count in, the tracker that unlocks
    /// them and the player profile that keeps them. Unity-free.
    /// </summary>
    public class AchievementTests
    {
        const string Manifest = "id = \"tiago.goals\"\nversion = \"1.0.0\"\nachievements = [\"achievements/a.toml\"]\n";

        const string TwoAchievements =
            "[town]\nname = \"Town\"\ndescription = \"A thousand people.\"\nicon = \"users\"\ncondition = \"population >= 1_000\"\n\n" +
            "[veteran]\nname = \"Veteran\"\ncondition = \"years_played >= 10 or objectives_met >= 3 and money > 0\"\n";

        static Func<string, double?> Stats(params (string name, double value)[] values)
        {
            var d = values.ToDictionary(v => v.name, v => v.value);
            return name => d.TryGetValue(name, out double v) ? v : (double?)null;
        }

        static AchievementCatalog Catalog(string file = TwoAchievements, List<string> errors = null)
        {
            using ModPackage package = ModPackage.FromMemory(Manifest, new Dictionary<string, string> { ["achievements/a.toml"] = file });
            return AchievementCatalog.Build(new[] { package }, errors ?? new List<string>());
        }

        [Test]
        public void ConditionsCompareStatisticsWithAndBindingTighterThanOr()
        {
            AchievementCondition c = AchievementCondition.Parse("years_played >= 10 or objectives_met >= 3 and money > 0");
            Assert.That(c.AnyOf.Count, Is.EqualTo(2));
            Assert.That(c.Stats, Is.EquivalentTo(new[] { "years_played", "objectives_met", "money" }));
            Assert.That(c.Holds(Stats(("years_played", 10))), Is.True);
            Assert.That(c.Holds(Stats(("objectives_met", 3), ("money", 0.01))), Is.True);
            Assert.That(c.Holds(Stats(("objectives_met", 3), ("money", 0))), Is.False);
            Assert.That(c.Holds(Stats(("objectives_met", 3))), Is.False, "a statistic nothing provides never holds");

            Assert.That(AchievementCondition.Parse("population >= 10_000").Holds(Stats(("population", 10_000))), Is.True);
            Assert.That(AchievementCondition.Parse("debt == 0").Holds(Stats(("debt", 0))), Is.True);
            Assert.That(AchievementCondition.Parse("approval > 0.5").Holds(Stats(("approval", 0.5))), Is.False);
            Assert.That(AchievementCondition.Parse("approval != 0.5").Holds(Stats(("approval", 0.6))), Is.True);
            Assert.That(AchievementCondition.Parse("money < -1.5").Holds(Stats(("money", -2))), Is.True);
            Assert.That(AchievementCondition.Parse("money <= 3").ToString(), Is.EqualTo("money <= 3"));
        }

        [TestCase("")]
        [TestCase("population")]
        [TestCase("population >= many")]
        [TestCase("Population >= 1")]
        [TestCase("population => 1")]
        [TestCase("population >= 1 and")]
        [TestCase("(population >= 1)")]
        public void BadConditionsAreRejected(string text)
        {
            Assert.Throws<FormatException>(() => AchievementCondition.Parse(text));
        }

        [Test]
        public void EachTableOfAFileIsOneAchievement()
        {
            var errors = new List<string>();
            AchievementCatalog catalog = Catalog(TwoAchievements, errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Assert.That(catalog.All.Select(a => a.FullId), Is.EqualTo(new[] { "tiago.goals/town", "tiago.goals/veteran" }));
            Achievement town = catalog.Find("tiago.goals/town");
            Assert.That(town.Name, Is.EqualTo("Town"));
            Assert.That(town.Description, Is.EqualTo("A thousand people."));
            Assert.That(town.Icon, Is.EqualTo("users"));
            Assert.That(catalog.Find("tiago.goals/veteran").Icon, Is.EqualTo(Achievement.DefaultIcon));
            Assert.That(catalog.Find("tiago.goals/missing"), Is.Null);
        }

        [TestCase("name = \"x\"\n", "outside a table")]
        [TestCase("[a]\ncondition = \"population >= 1\"\n", "needs a \"name\"")]
        [TestCase("[a]\nname = \"A\"\n", "needs a \"condition\"")]
        [TestCase("[a]\nname = \"A\"\ncondition = \"lots of people\"\n", "condition")]
        [TestCase("[Big_One]\nname = \"A\"\ncondition = \"population >= 1\"\n", "lower-case")]
        [TestCase("[a]\nname = 3\ncondition = \"population >= 1\"\n", "must be a string")]
        [TestCase("[a\n", "a.toml")]
        public void BrokenFilesAreReportedAndLeftOut(string file, string expected)
        {
            var errors = new List<string>();
            AchievementCatalog catalog = Catalog(file, errors);
            Assert.That(catalog.Count, Is.Zero);
            Assert.That(errors, Has.Count.EqualTo(1));
            Assert.That(errors[0], Does.Contain(expected).And.Contain("tiago.goals"));
        }

        [Test]
        public void AFileListedButMissingIsReported()
        {
            var errors = new List<string>();
            using ModPackage package = ModPackage.FromMemory(Manifest);
            Assert.That(AchievementCatalog.Build(new[] { package }, errors).Count, Is.Zero);
            Assert.That(errors.Single(), Does.Contain("achievements/a.toml"));
        }

        [Test]
        public void UnknownKeysAreKeptForLaterVersions()
        {
            var errors = new List<string>();
            AchievementCatalog catalog = Catalog("[a]\nname = \"A\"\ncondition = \"population >= 1\"\nallows = [\"assets\"]\n", errors);
            Assert.That(errors, Is.Empty);
            Assert.That(catalog.All.Single().Raw.ContainsKey("allows"), Is.True);
        }

        [Test]
        public void CheatsAndCommunityPackagesTurnAchievementsOff()
        {
            Assert.That(AchievementTracker.BlockedBy(Cheats.None, ModKind.None), Is.EqualTo(AchievementBlock.None));
            Assert.That(AchievementTracker.BlockedBy(Cheats.UnlimitedMoney, ModKind.None), Is.EqualTo(AchievementBlock.Cheats));
            Assert.That(AchievementTracker.BlockedBy(Cheats.None, ModKind.Assets), Is.EqualTo(AchievementBlock.Mods));
            Assert.That(AchievementTracker.BlockedBy(Cheats.InstantConstruction, ModKind.Lua | ModKind.CSharp), Is.EqualTo(AchievementBlock.Cheats | AchievementBlock.Mods));

            Achievement town = Catalog().Find("tiago.goals/town");
            Assert.That(town.CountsWith(Cheats.None, ModKind.None), Is.True);
            Assert.That(town.CountsWith(Cheats.GodModeDisasters, ModKind.None), Is.False);
            Assert.That(town.CountsWith(Cheats.None, ModKind.Assets), Is.False);
            Assert.That(town.AllowedCheats, Is.EqualTo(Cheats.None));
            Assert.That(town.AllowedModKinds, Is.EqualTo(ModKind.None));
        }

        [Test]
        public void EachAchievementDeclaresTheCheatsAndPackagesItAllows()
        {
            var errors = new List<string>();
            AchievementCatalog catalog = Catalog(
                "[builder]\nname = \"Builder\"\ncondition = \"population >= 1\"\nallows_mods = [\"assets\"]\nallows_cheats = [\"god_mode\", \"instant_construction\"]\n\n" +
                "[purist]\nname = \"Purist\"\ncondition = \"population >= 1\"\n\n" +
                "[anything]\nname = \"Anything\"\ncondition = \"population >= 1\"\nallows_mods = \"all\"\nallows_cheats = \"all\"\n", errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));

            Achievement builder = catalog.Find("tiago.goals/builder");
            Assert.That(builder.AllowedModKinds, Is.EqualTo(ModKind.Assets));
            Assert.That(builder.AllowedCheats, Is.EqualTo(Cheats.GodModeDisasters | Cheats.GodModeGovernment | Cheats.InstantConstruction));
            Assert.That(builder.CountsWith(Cheats.GodModeGovernment | Cheats.InstantConstruction, ModKind.Assets), Is.True);
            Assert.That(builder.BlockedBy(Cheats.UnlimitedMoney, ModKind.Assets), Is.EqualTo(AchievementBlock.Cheats));
            Assert.That(builder.BlockedBy(Cheats.GodModeDisasters, ModKind.Assets | ModKind.Lua), Is.EqualTo(AchievementBlock.Mods));

            Achievement purist = catalog.Find("tiago.goals/purist");
            Assert.That(purist.BlockedBy(Cheats.GodModeDisasters, ModKind.Assets), Is.EqualTo(AchievementBlock.Cheats | AchievementBlock.Mods));

            Achievement anything = catalog.Find("tiago.goals/anything");
            Assert.That(anything.CountsWith((Cheats)0b111111, ModKind.Assets | ModKind.Lua | ModKind.CSharp), Is.True);

            // In a game with god mode and asset packages, only the achievements that allow both can be earned.
            var profile = new AchievementProfile();
            var tracker = new AchievementTracker(catalog, profile, Cheats.GodModeGovernment, ModKind.Assets);
            Assert.That(tracker.AnyCounts, Is.True);
            Assert.That(tracker.CountTurnedOff, Is.EqualTo(1));
            Assert.That(tracker.Check(Stats(("population", 5)), 0, new DateTime(2026, 11, 28, 0, 0, 0, DateTimeKind.Utc)).Select(a => a.Id),
                Is.EqualTo(new[] { "builder", "anything" }));
            Assert.That(profile.IsUnlocked("tiago.goals/purist"), Is.False);
        }

        [TestCase("allows_cheats = [\"wallhack\"]", "unknown 'wallhack'")]
        [TestCase("allows_mods = [\"maps\"]", "unknown 'maps'")]
        [TestCase("allows_mods = 3", "must be a list")]
        [TestCase("allows_cheats = [1]", "allows_cheats")]
        public void UnknownAllowancesAreReported(string line, string expected)
        {
            var errors = new List<string>();
            AchievementCatalog catalog = Catalog("[a]\nname = \"A\"\ncondition = \"population >= 1\"\n" + line + "\n", errors);
            Assert.That(catalog.Count, Is.Zero);
            Assert.That(errors.Single(), Does.Contain(expected).And.Contain("[a]"));
        }

        [Test]
        public void TheTrackerUnlocksOnceAndOnlyInGamesWhereTheyCount()
        {
            AchievementCatalog catalog = Catalog();
            var profile = new AchievementProfile();
            var unlocks = new List<AchievementUnlock>();
            profile.Unlocked += unlocks.Add;
            var now = new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc);
            long month = GameCalendar.ToMilliseconds(2027, 2, 1);

            var cheating = new AchievementTracker(catalog, profile, Cheats.UnlimitedMoney, ModKind.None);
            Assert.That(cheating.AnyCounts, Is.False);
            Assert.That(cheating.Check(Stats(("population", 5000)), month, now), Is.Empty);
            var modded = new AchievementTracker(catalog, profile, Cheats.None, ModKind.Assets);
            Assert.That(modded.Check(Stats(("population", 5000)), month, now), Is.Empty);
            Assert.That(profile.Count, Is.Zero);

            var tracker = new AchievementTracker(catalog, profile, Cheats.None, ModKind.None);
            Assert.That(tracker.AnyCounts, Is.True);
            Assert.That(tracker.Check(Stats(("population", 999)), month, now), Is.Empty);
            Assert.That(tracker.Check(Stats(("population", 1000)), month, now).Select(a => a.Id), Is.EqualTo(new[] { "town" }));
            Assert.That(tracker.Check(Stats(("population", 2000)), month, now), Is.Empty, "unlocked once");
            Assert.That(tracker.Check(Stats(("population", 2000), ("years_played", 10)), month, now).Select(a => a.Id), Is.EqualTo(new[] { "veteran" }));

            Assert.That(unlocks.Select(u => u.FullId), Is.EqualTo(new[] { "tiago.goals/town", "tiago.goals/veteran" }));
            Assert.That(profile.TryGet("tiago.goals/town", out AchievementUnlock town), Is.True);
            Assert.That(town.CalendarMs, Is.EqualTo(month));
            Assert.That(town.UnlockedUtc, Is.EqualTo(now));
        }

        [Test]
        public void TheProfileRoundTripsThroughToml()
        {
            var profile = new AchievementProfile();
            Assert.That(profile.Unlock("core.achievements/first-thousand", new DateTime(2026, 11, 27, 10, 15, 0, DateTimeKind.Utc), 1_767_247_200_000L), Is.True);
            Assert.That(profile.Unlock("tiago.goals/town", new DateTime(2026, 11, 28, 8, 0, 0, DateTimeKind.Utc), 42), Is.True);
            Assert.That(profile.Unlock("tiago.goals/town", DateTime.UtcNow, 43), Is.False);

            string toml = profile.ToToml();
            Assert.That(toml, Does.Contain("[\"core.achievements/first-thousand\"]"));
            Assert.That(toml, Does.Contain("unlocked = \"2026-11-27T10:15:00Z\""));

            var errors = new List<string>();
            AchievementProfile back = AchievementProfile.Parse(toml, null, errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Assert.That(back.All.Select(u => (u.FullId, u.UnlockedUtc, u.CalendarMs)),
                Is.EqualTo(profile.All.Select(u => (u.FullId, u.UnlockedUtc, u.CalendarMs))));
        }

        [Test]
        public void TheProfileIsSavedAndAnUnreadableOneIsKeptAside()
        {
            string folder = Path.Combine(Path.GetTempPath(), "OpenSkylines.Tests", "achievements-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(folder, AchievementProfile.FileName);
            try
            {
                Assert.That(AchievementProfile.Load(path).Count, Is.Zero, "a missing file is an empty profile");

                var profile = new AchievementProfile(path);
                profile.Unlock("tiago.goals/town", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), 7);
                profile.Save();
                profile.Unlock("tiago.goals/veteran", new DateTime(2026, 1, 3, 3, 4, 5, DateTimeKind.Utc), 8);
                profile.Save();
                Assert.That(AchievementProfile.Load(path).All.Select(u => u.FullId), Is.EqualTo(new[] { "tiago.goals/town", "tiago.goals/veteran" }));

                File.WriteAllText(path, "[unclosed\n");
                var errors = new List<string>();
                Assert.That(AchievementProfile.Load(path, errors).Count, Is.Zero);
                Assert.That(errors, Is.Not.Empty);
                Assert.That(File.ReadAllText(path + ".bad"), Is.EqualTo("[unclosed\n"));
            }
            finally
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, true);
                }
            }
        }

        [Test]
        public void YearsPlayedCountOnTheAnniversary()
        {
            long start = GameCalendar.ToMilliseconds(2026, 1, 1, 6);
            Assert.That(AchievementStats.WholeYears(start, start), Is.Zero);
            Assert.That(AchievementStats.WholeYears(start, GameCalendar.ToMilliseconds(2026, 12, 31, 23)), Is.Zero);
            Assert.That(AchievementStats.WholeYears(start, GameCalendar.ToMilliseconds(2027, 1, 1, 5)), Is.Zero);
            Assert.That(AchievementStats.WholeYears(start, GameCalendar.ToMilliseconds(2027, 1, 1, 6)), Is.EqualTo(1));
            Assert.That(AchievementStats.WholeYears(start, GameCalendar.ToMilliseconds(2031, 6, 1)), Is.EqualTo(5));
            Assert.That(AchievementStats.WholeYears(start, start - 1), Is.Zero);

            long leap = GameCalendar.ToMilliseconds(2028, 2, 29);
            Assert.That(AchievementStats.WholeYears(leap, GameCalendar.ToMilliseconds(2029, 2, 28)), Is.Zero);
            Assert.That(AchievementStats.WholeYears(leap, GameCalendar.ToMilliseconds(2029, 3, 1)), Is.EqualTo(1));
            Assert.That(AchievementStats.WholeYears(leap, GameCalendar.ToMilliseconds(2032, 2, 29)), Is.EqualTo(4));

            Assert.That(AchievementStats.WholeDays(start, GameCalendar.ToMilliseconds(2026, 1, 31)), Is.EqualTo(30));
        }

        [Test]
        public void TheGamesAchievementsRead()
        {
            string folder = null;
            foreach (string begin in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(begin); d != null && folder == null; d = Path.GetDirectoryName(d))
                {
                    string candidate = Path.Combine(d, "Assets", "StreamingAssets", "Packages", "core.achievements");
                    if (Directory.Exists(candidate))
                    {
                        folder = candidate;
                    }
                }
            }

            Assert.That(folder, Is.Not.Null, "core.achievements not found");
            using ModPackage package = ModPackage.Open(folder);
            Assert.That(package.Manifest.IsCore, Is.True);
            var errors = new List<string>();
            AchievementCatalog catalog = AchievementCatalog.Build(new[] { package }, errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Assert.That(catalog.Count, Is.InRange(25, 45), "the first list (issue #101)");
            Assert.That(catalog.All.All(a => !string.IsNullOrEmpty(a.Description)), Is.True);
            Assert.That(catalog.All.Select(a => a.Name).Distinct().Count(), Is.EqualTo(catalog.Count), "every name differs");
            Assert.That(catalog.Find("core.achievements/first-thousand").AllowedModKinds, Is.EqualTo(ModKind.Assets));
            // Ids players' profiles already hold stay.
            foreach (string id in new[] { "first-thousand", "five-years-solvent", "scenario-won" })
            {
                Assert.That(catalog.Find("core.achievements/" + id), Is.Not.Null, id);
            }

            // Every statistic is one the game measures (rule statistics are listed in Scripting/RuleStats.cs).
            var known = new HashSet<string>(AchievementStats.Names)
            {
                "population", "households", "jobs", "buildings", "homes", "unemployment_rate", "money", "debt",
                "monthly_income", "approval", "power_supplied", "water_supplied", "sewage_collected", "sewage_treated",
                "road_length_m", "transit_lines", "bus_lines", "tram_lines", "metro_lines", "rail_lines", "ferry_lines",
                "districts", "player_is_mayor", "mayor_terms", "promises_kept",
            };
            Assert.That(catalog.All.SelectMany(a => a.Condition.Stats).Where(s => !known.Contains(s)), Is.Empty);

            // Challenges count only in plain games; first steps count in any.
            Assert.That(catalog.Find("core.achievements/centenary").CountsWith(Cheats.None, ModKind.None), Is.True);
            Assert.That(catalog.Find("core.achievements/centenary").CountsWith(Cheats.None, ModKind.Assets), Is.False);
            Assert.That(catalog.Find("core.achievements/first-hundred").CountsWith(Cheats.UnlimitedMoney, ModKind.Lua), Is.True);
            Assert.That(catalog.All.Where(a => (a.AllowedCheats & Cheats.UnlimitedMoney) != 0).Select(a => a.Id),
                Is.EquivalentTo(new[] { "first-hundred", "all-aboard", "neighbourhoods" }), "money makes the rest easy");

            // A few unlock content: landmarks and a vehicle of the game's own packages.
            var unlocks = catalog.All.SelectMany(a => a.Unlocks).ToList();
            Assert.That(unlocks.Count, Is.InRange(3, 8));
            Assert.That(unlocks.All(u => u.Kind == UnlockKind.Asset && u.Id.StartsWith("core.")), Is.True);
            string packages = Path.GetDirectoryName(folder);
            foreach (ContentUnlock u in unlocks)
            {
                string[] parts = u.Id.Split('/');
                Assert.That(File.Exists(Path.Combine(packages, parts[0], "assets", parts[1], "asset.toml")), Is.True, u.Id + " exists");
            }
        }
    }
}
