using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Achievements;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// What achievements unlock (docs/ACHIEVEMENTS.md "Unlocks"): the
    /// <c>unlocks</c> key, the content a game's achievements gate, the asset
    /// date rule that gates assets and the achievements a game earns for its
    /// own unlocks. Unity-free.
    /// </summary>
    public class AchievementUnlockTests
    {
        const string Manifest = "id = \"tiago.goals\"\nversion = \"1.0.0\"\nachievements = [\"achievements/a.toml\"]\n";

        const string Gating =
            "[town]\nname = \"Town\"\ncondition = \"population >= 1000\"\nunlocks = [\"asset:test.props/kiosk\", \"feature:transport.metro\", \"asset:test.props/kiosk\"]\n\n" +
            "[city]\nname = \"City\"\ncondition = \"population >= 100000\"\nunlocks = \"asset:test.props/kiosk\"\n\n" +
            "[plain]\nname = \"Plain\"\ncondition = \"population >= 10\"\n";

        static AchievementCatalog Catalog(string file, List<string> errors = null)
        {
            using ModPackage package = ModPackage.FromMemory(Manifest, new Dictionary<string, string> { ["achievements/a.toml"] = file });
            return AchievementCatalog.Build(new[] { package }, errors ?? new List<string>());
        }

        static Func<string, double?> Population(double value) => name => name == "population" ? value : (double?)null;

        [Test]
        public void UnlocksListAssetsAndFeaturesWithoutRepeats()
        {
            var errors = new List<string>();
            AchievementCatalog catalog = Catalog(Gating, errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Assert.That(catalog.Find("tiago.goals/town").Unlocks, Is.EqualTo(new[] { ContentUnlock.Asset("test.props/kiosk"), ContentUnlock.Feature("transport.metro") }));
            Assert.That(catalog.Find("tiago.goals/city").Unlocks, Is.EqualTo(new[] { ContentUnlock.Asset("test.props/kiosk") }), "one entry may be a plain string");
            Assert.That(catalog.Find("tiago.goals/plain").Unlocks, Is.Empty);
            Assert.That(ContentUnlock.Parse("feature:tool.terraform").ToString(), Is.EqualTo("feature:tool.terraform"));
        }

        [TestCase("\"kiosk\"")]
        [TestCase("\"asset:kiosk\"")]
        [TestCase("\"asset:Test/Kiosk\"")]
        [TestCase("\"feature:metro\"")]
        [TestCase("[1]")]
        [TestCase("1")]
        public void BadUnlocksLeaveTheAchievementOut(string unlocks)
        {
            var errors = new List<string>();
            AchievementCatalog catalog = Catalog($"[bad]\nname = \"Bad\"\ncondition = \"population >= 1\"\nunlocks = {unlocks}\n", errors);
            Assert.That(catalog.Count, Is.EqualTo(0));
            Assert.That(errors.Single(), Does.Contain("[bad]"));
        }

        [Test]
        public void GatedContentWaitsForAnyAchievementThatUnlocksIt()
        {
            AchievementCatalog catalog = Catalog(Gating);
            var none = new AchievementContent(catalog, Array.Empty<string>());
            Assert.That(none.IsAssetLocked("test.props/kiosk"), Is.True);
            Assert.That(none.IsFeatureLocked("transport.metro"), Is.True);
            Assert.That(none.IsAssetLocked("test.props/bench"), Is.False, "what no achievement names is not gated");
            Assert.That(none.IsFeatureLocked("transport.bus"), Is.False);
            Assert.That(none.UnlockedBy(ContentUnlock.Asset("test.props/kiosk")).Select(a => a.Id), Is.EqualTo(new[] { "town", "city" }));

            var city = new AchievementContent(catalog, new[] { "tiago.goals/city" });
            Assert.That(city.IsAssetLocked("test.props/kiosk"), Is.False, "either achievement unlocks the kiosk");
            Assert.That(city.IsFeatureLocked("transport.metro"), Is.True, "only the town unlocks the metro");

            var town = new AchievementContent(catalog, new[] { "tiago.goals/town" });
            Assert.That(town.IsAssetLocked("test.props/kiosk"), Is.False);
            Assert.That(town.IsFeatureLocked("transport.metro"), Is.False);
        }

        [Test]
        public void WithKeepsASortedSetAndTheSameArrayWhenNothingIsNew()
        {
            string[] have = AchievementContent.With(null, new[] { "b/x", "a/y", "b/x" });
            Assert.That(have, Is.EqualTo(new[] { "a/y", "b/x" }));
            Assert.That(AchievementContent.With(have, new[] { "a/y" }), Is.SameAs(have));
            Assert.That(AchievementContent.With(have, new[] { "a/a" }), Is.EqualTo(new[] { "a/a", "a/y", "b/x" }));

            var setup = new GameSetup { Achievements = have };
            GameSetup copy = setup.Clone();
            Assert.That(copy.Achievements, Is.EqualTo(have));
            Assert.That(copy.Achievements, Is.Not.SameAs(have));
        }

        [Test]
        public void AGameEarnsWhatCountsInItWhateverTheProfileSays()
        {
            AchievementCatalog catalog = Catalog(Gating);
            var profile = new AchievementProfile();
            profile.Unlock("tiago.goals/plain", DateTime.UtcNow, 0);
            var tracker = new AchievementTracker(catalog, profile, Cheats.None, ModKind.None);
            List<Achievement> earned = tracker.EarnedInGame(new[] { "tiago.goals/city" }, Population(5000));
            Assert.That(earned.Select(a => a.Id), Is.EqualTo(new[] { "town", "plain" }), "the profile's unlocks are not the game's");
            Assert.That(tracker.EarnedInGame(new[] { "tiago.goals/town", "tiago.goals/plain" }, Population(5000)), Is.Empty);

            var cheating = new AchievementTracker(catalog, profile, Cheats.UnlimitedMoney, ModKind.None);
            Assert.That(cheating.EarnedInGame(Array.Empty<string>(), Population(5000)), Is.Empty, "an achievement that does not count is not earned");
        }

        static string Prop(string id) => $"id = \"{id}\"\ntype = \"prop\"\nmodel = \"model.glb\"\nwidth_m = 1\ndepth_m = 1\nheight_m = 1\n";

        [Test]
        public void TheAssetRuleKeepsLockedAssetsOutUntilTheGameHasTheAchievement()
        {
            var files = new Dictionary<string, string>
            {
                ["assets/kiosk/asset.toml"] = Prop("kiosk"),
                ["assets/kiosk/model.glb"] = "x",
                ["assets/bench/asset.toml"] = Prop("bench"),
                ["assets/bench/model.glb"] = "x",
            };
            using ModPackage props = ModPackage.FromMemory("id = \"test.props\"\nname = \"t\"\nversion = \"1.0.0\"\n", files);
            AssetCatalog assets = AssetCatalog.Build(new[] { props }, new List<string>());

            AchievementCatalog oldCatalog = AchievementCatalog.Current;
            GameSetup oldSetup = GameSetup.Current;
            AssetAvailability.ClearRules();
            try
            {
                AchievementCatalog.Current = Catalog(Gating);
                GameSetup.Current = new GameSetup();
                AssetAvailability.AddRule(AchievementAssetRule.Instance);
                long ms = GameCalendar.ToMilliseconds(2000, 1, 1);

                IReadOnlyList<CatalogAsset> before = AssetAvailability.FilterCached(assets.Props, ms);
                Assert.That(before.Select(a => a.Definition.Id), Is.EquivalentTo(new[] { "bench" }));
                Assert.That(AssetAvailability.WhyNot(assets.FindLoose("kiosk"), ms)?.Kind, Is.EqualTo(AssetDateBlockKind.Rule));

                // Earned in the game: a new array, and the cached lists told to refilter.
                GameSetup.Current.Achievements = AchievementContent.With(GameSetup.Current.Achievements, new[] { "tiago.goals/city" });
                AssetAvailability.RulesChanged();
                Assert.That(AssetAvailability.FilterCached(assets.Props, ms).Select(a => a.Definition.Id), Is.EquivalentTo(new[] { "kiosk", "bench" }));
                Assert.That(AchievementContent.Current.IsFeatureLocked("transport.metro"), Is.True);
            }
            finally
            {
                AssetAvailability.ClearRules();
                AchievementCatalog.Current = oldCatalog;
                GameSetup.Current = oldSetup;
            }
        }
    }
}
