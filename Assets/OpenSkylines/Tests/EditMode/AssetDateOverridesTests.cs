using System.Collections.Generic;
using System.IO;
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
    /// Overriding asset dates (#83): who may say what, which source decides,
    /// moved dates, the packages' [asset_dates], the cheat and achievements
    /// following the setup, what is saved, and the rules not outliving a game.
    /// </summary>
    public class AssetDateOverridesTests
    {
        const string Pack = "test.dated";

        static string Prop(string id, string dates) =>
            $"id = \"{id}\"\ntype = \"prop\"\nmodel = \"model.glb\"\nwidth_m = 1\ndepth_m = 1\nheight_m = 1\n{dates}";

        /// <summary>Props: always, from 1966, until 1990, and 1950 to 1980; and a second package with one prop from 2000.</summary>
        static AssetCatalog Catalog(out ModPackage[] packages, string extraManifest = "")
        {
            var files = new Dictionary<string, string>
            {
                ["assets/always/asset.toml"] = Prop("always", ""),
                ["assets/from1966/asset.toml"] = Prop("from1966", "available = \"1966\"\n"),
                ["assets/until1990/asset.toml"] = Prop("until1990", "discontinued = \"1990\"\n"),
                ["assets/fifties/asset.toml"] = Prop("fifties", "available = \"1950-03-15\"\ndiscontinued = \"1980\"\n"),
            };
            foreach (string id in new[] { "always", "from1966", "until1990", "fifties" }) files[$"assets/{id}/model.glb"] = "x";
            var other = new Dictionary<string, string>
            {
                ["assets/future/asset.toml"] = Prop("future", "available = \"2000\"\n"),
                ["assets/future/model.glb"] = "x",
            };
            packages = new[]
            {
                ModPackage.FromMemory($"id = \"{Pack}\"\nname = \"t\"\nversion = \"1.0.0\"\n", files),
                ModPackage.FromMemory("id = \"test.other\"\nname = \"o\"\nversion = \"1.0.0\"\n" + extraManifest, other),
            };
            var errors = new List<string>();
            AssetCatalog c = AssetCatalog.Build(packages, errors);
            Assert.That(errors, Is.Empty);
            return c;
        }

        static void Dispose(ModPackage[] packages)
        {
            foreach (ModPackage p in packages) p.Dispose();
        }

        static AssetDateOverride O(AssetDateSource source, string id, string pattern, string value) => AssetDateOverride.Parse(source, id, pattern, value);

        static CalendarDate On(int year, int month = 6, int day = 1) => new CalendarDate(year, month, day);

        [Test]
        public void OverridesReadAlwaysNeverAndDates()
        {
            AssetDateOverride d = O(AssetDateSource.Scenario, "s", "a/b", "1950-03..1990");
            Assert.That(d.Kind, Is.EqualTo(AssetDateOverrideKind.Dates));
            Assert.That(d.Available, Is.EqualTo(new AssetDate(1950, 3)));
            Assert.That(d.Discontinued, Is.EqualTo(new AssetDate(1990)));
            Assert.That(d.Value, Is.EqualTo("1950-03..1990"));
            Assert.That(O(AssetDateSource.Mod, "m", "a/b", "..2030").Available, Is.Null);
            Assert.That(O(AssetDateSource.Mod, "m", "a/*", " always ").Kind, Is.EqualTo(AssetDateOverrideKind.Always));
            Assert.That(O(AssetDateSource.Mod, "m", "a/*", "always").Specificity, Is.EqualTo(1));

            foreach ((string pattern, string value) in new[]
            {
                ("a/b", "sometimes"), ("a/b", ".."), ("a/b", "1990..1950"), ("a/b", "1950..1960..1970"), ("a/b", "1950-13.."),
                ("ab", "always"), ("a/b/c", "always"), ("*/b", "always"), ("a/b*", "always"), ("a /b", "always"), ("", "always"),
            })
            {
                Assert.That(AssetDateOverride.TryParse(AssetDateSource.Scenario, "s", pattern, value, out _, out string error), Is.False, pattern + " = " + value);
                Assert.That(error, Is.Not.Empty);
            }
        }

        [Test]
        public void EachSourceMaySayOnlyWhatItIsFor()
        {
            bool Ok(AssetDateSource s, string pattern, string value) => AssetDateOverride.TryParse(s, "x", pattern, value, out _, out _);

            Assert.That(Ok(AssetDateSource.Cheat, "*", "always"), Is.True);
            Assert.That(Ok(AssetDateSource.Cheat, "a/b", "always"), Is.False, "the cheat is all or nothing");
            Assert.That(Ok(AssetDateSource.Cheat, "*", "never"), Is.False);
            Assert.That(Ok(AssetDateSource.Policy, "a/b", "never"), Is.True);
            Assert.That(Ok(AssetDateSource.Policy, "a/*", "always"), Is.True);
            Assert.That(Ok(AssetDateSource.Policy, "a/b", "1950.."), Is.False, "a policy bans or keeps, it does not move dates");
            Assert.That(Ok(AssetDateSource.Policy, "*", "never"), Is.False);
            Assert.That(Ok(AssetDateSource.Achievement, "a/b", "1950.."), Is.True);
            Assert.That(Ok(AssetDateSource.Achievement, "a/b", "never"), Is.False, "an achievement grants");
            Assert.That(Ok(AssetDateSource.Scenario, "a/b", "never"), Is.True);
            Assert.That(Ok(AssetDateSource.Scenario, "*", "always"), Is.False, "only the cheat covers everything");
            Assert.That(Ok(AssetDateSource.Mod, "a/*", "..2030"), Is.True);
            Assert.That(Ok(AssetDateSource.Mod, "*", "never"), Is.False);
            Assert.That(AssetDateOverride.TryParse(AssetDateSource.Scenario, "", "a/b", "always", out _, out _), Is.False, "a source needs an id");
        }

        [Test]
        public void PolicyThenCheatThenScenarioThenModThenAchievementDecide()
        {
            AssetCatalog c = Catalog(out ModPackage[] packages);
            try
            {
                CatalogAsset from1966 = c.Find(Pack + "/from1966");
                var o = new AssetDateOverrides();
                Assert.That(o.Judge(from1966, On(1960)), Is.EqualTo(AssetDateVerdict.Calendar));

                o.Set(AssetDateSource.Achievement, "ach/early", new[] { O(AssetDateSource.Achievement, "ach/early", Pack + "/from1966", "1955..") });
                Assert.That(o.Judge(from1966, On(1960)), Is.EqualTo(AssetDateVerdict.Allow));
                Assert.That(o.Judge(from1966, On(1950)), Is.EqualTo(AssetDateVerdict.Calendar), "an achievement never withholds");

                o.Set(AssetDateSource.Mod, "mod.a", new[] { O(AssetDateSource.Mod, "mod.a", Pack + "/from1966", "never") });
                Assert.That(o.Judge(from1966, On(1960)), Is.EqualTo(AssetDateVerdict.Deny), "a mod before an achievement");

                o.Set(AssetDateSource.Scenario, "pkg/lisbon", new[] { O(AssetDateSource.Scenario, "pkg/lisbon", Pack + "/*", "always") });
                Assert.That(o.Judge(from1966, On(1960)), Is.EqualTo(AssetDateVerdict.Allow), "the scenario before a mod");

                o.Set(AssetDateSource.Policy, "ban", new[] { O(AssetDateSource.Policy, "ban", Pack + "/from1966", "never") });
                o.SetCheats(Cheats.AnyEraAssets);
                Assert.That(o.Judge(from1966, On(1960)), Is.EqualTo(AssetDateVerdict.Deny), "a policy's ban holds even with the cheat");
                Assert.That(o.Judge(c.Find("test.other/future"), On(1960)), Is.EqualTo(AssetDateVerdict.Allow), "the cheat offers everything else");

                Assert.That(o.Remove(AssetDateSource.Policy, "ban"), Is.True);
                Assert.That(o.Remove(AssetDateSource.Policy, "ban"), Is.False);
                o.SetCheats(Cheats.None);
                Assert.That(o.Entries.Select(e => e.Source), Is.EqualTo(new[] { AssetDateSource.Scenario, AssetDateSource.Mod, AssetDateSource.Achievement }));

                // Within a source, one asset before its package.
                o.Set(AssetDateSource.Scenario, "pkg/lisbon", new[]
                {
                    O(AssetDateSource.Scenario, "pkg/lisbon", Pack + "/*", "always"),
                    O(AssetDateSource.Scenario, "pkg/lisbon", Pack + "/from1966", "never"),
                });
                Assert.That(o.Judge(from1966, On(1970)), Is.EqualTo(AssetDateVerdict.Deny));
                Assert.That(o.Judge(c.Find(Pack + "/until1990"), On(1995)), Is.EqualTo(AssetDateVerdict.Allow));
                Assert.That(o.Judge(c.Find("test.other/future"), On(1995)), Is.EqualTo(AssetDateVerdict.Calendar), "another package");

                Assert.Throws<System.ArgumentException>(() => o.Set(AssetDateSource.Scenario, "pkg/lisbon", new[] { O(AssetDateSource.Mod, "x", "a/b", "never") }));
                Assert.That(o.Judge(from1966, On(1970)), Is.EqualTo(AssetDateVerdict.Deny), "a refused set changes nothing");
            }
            finally
            {
                Dispose(packages);
            }
        }

        [Test]
        public void MovedDatesKeepTheOtherSideAndExplainThemselves()
        {
            AssetCatalog c = Catalog(out ModPackage[] packages);
            AssetAvailability.ClearRules();
            try
            {
                var o = new AssetDateOverrides();
                o.Set(AssetDateSource.Scenario, "s", new[]
                {
                    O(AssetDateSource.Scenario, "s", Pack + "/until1990", "..1985"),
                    O(AssetDateSource.Scenario, "s", Pack + "/fifties", "1940.."),
                });
                AssetAvailability.AddRule(o);

                CatalogAsset until1990 = c.Find(Pack + "/until1990"), fifties = c.Find(Pack + "/fifties");
                Assert.That(AssetAvailability.IsAvailable(until1990, On(1984)), Is.True);
                Assert.That(AssetAvailability.IsAvailable(until1990, On(1987)), Is.False);
                Assert.That(AssetAvailability.WhyNot(until1990, GameCalendar.ToMilliseconds(1987, 1, 1)),
                    Is.EqualTo(new AssetDateBlock(AssetDateBlockKind.Discontinued, new AssetDate(1985))));
                Assert.That(AssetAvailability.IsAvailable(fifties, On(1945)), Is.True, "offered earlier");
                Assert.That(AssetAvailability.IsAvailable(fifties, On(1985)), Is.False, "its own discontinued date still holds");
                Assert.That(AssetAvailability.WhyNot(fifties, GameCalendar.ToMilliseconds(1935, 1, 1)),
                    Is.EqualTo(new AssetDateBlock(AssetDateBlockKind.NotYet, new AssetDate(1940))));

                int version = AssetAvailability.Version;
                o.Remove(AssetDateSource.Scenario, "s");
                Assert.That(AssetAvailability.Version, Is.Not.EqualTo(version), "cached lists refilter");
                Assert.That(AssetAvailability.IsAvailable(until1990, On(1987)), Is.True);
            }
            finally
            {
                AssetAvailability.ClearRules();
                Dispose(packages);
            }
        }

        [Test]
        public void PackagesListOverridesInTheirManifestAndAGameClearsThem()
        {
            string table = "[asset_dates]\n\"test.dated/from1966\" = \"1960..\"\n\"test.dated/until1990\" = \"never\"\n\"*\" = \"always\"\n\"test.dated/always\" = 3\n";
            AssetCatalog c = Catalog(out ModPackage[] packages, table);
            GameSetup before = GameSetup.Current;
            try
            {
                GameSetup.Current = new GameSetup();
                var errors = new List<string>();
                AssetDateOverrides.BeginGame(packages, errors);
                Assert.That(errors.Count, Is.EqualTo(2), string.Join("\n", errors));
                Assert.That(errors, Has.Some.Contains("only the cheat covers every asset"));
                Assert.That(AssetAvailability.Rules, Is.EqualTo(new IAssetDateRule[] { AssetDateOverrides.Game }));
                Assert.That(AssetDateOverrides.Game.SourceIds(AssetDateSource.Mod), Is.EqualTo(new[] { "test.other" }));
                Assert.That(AssetAvailability.IsAvailable(c.Find(Pack + "/from1966"), On(1962)), Is.True);
                Assert.That(AssetAvailability.IsAvailable(c.Find(Pack + "/until1990"), On(1962)), Is.False);

                // A second game starts afresh: the old game's scenario goes.
                AssetDateOverrides.Game.Set(AssetDateSource.Scenario, "s", new[] { O(AssetDateSource.Scenario, "s", Pack + "/always", "never") });
                AssetDateOverrides.BeginGame(new[] { packages[0] });
                Assert.That(AssetDateOverrides.Game.Entries, Is.Empty);
                Assert.That(AssetAvailability.IsAvailable(c.Find(Pack + "/always"), On(1962)), Is.True);

                AssetDateOverrides.EndGame();
                Assert.That(AssetAvailability.Rules, Is.Empty);
                Assert.That(AssetDateOverrides.Game.Entries, Is.Empty);
            }
            finally
            {
                AssetDateOverrides.EndGame();
                GameSetup.Current = before;
                Dispose(packages);
            }
        }

        [Test]
        public void TheCheatAndAchievementsFollowTheGameSetup()
        {
            AssetCatalog c = Catalog(out ModPackage[] packages);
            const string achievements =
                "[early]\nname = \"Early\"\ncondition = \"population >= 1\"\nasset_dates = [\"test.dated/from1966 = 1955..\", \"test.dated/always = never\"]\n" +
                "[plain]\nname = \"Plain\"\ncondition = \"population >= 2\"\n";
            using ModPackage goals = ModPackage.FromMemory("id = \"tiago.goals\"\nversion = \"1.0.0\"\nachievements = [\"achievements/a.toml\"]\n",
                new Dictionary<string, string> { ["achievements/a.toml"] = achievements });
            AchievementCatalog catalogBefore = AchievementCatalog.Current;
            GameSetup before = GameSetup.Current;
            try
            {
                var errors = new List<string>();
                AchievementCatalog.Current = AchievementCatalog.Build(new[] { goals }, errors);
                Assert.That(errors, Is.Empty);
                GameSetup.Current = new GameSetup();
                AssetDateOverrides.BeginGame(null);
                CatalogAsset from1966 = c.Find(Pack + "/from1966"), future = c.Find("test.other/future");
                Assert.That(AssetAvailability.IsAvailable(future, On(1960)), Is.False);
                Assert.That(AssetAvailability.IsAvailable(from1966, On(1960)), Is.False);

                GameSetup.Current.Cheats |= Cheats.AnyEraAssets;
                Assert.That(AssetAvailability.IsAvailable(future, On(1960)), Is.True, "the cheat, as soon as the setup has it");
                GameSetup.Current.Cheats = Cheats.None;
                Assert.That(AssetAvailability.IsAvailable(future, On(1960)), Is.False);

                GameSetup.Current.Achievements = new[] { "tiago.goals/early", "tiago.goals/plain", "nobody/unknown" };
                Assert.That(AssetAvailability.IsAvailable(from1966, On(1960)), Is.True, "the achievement's grant");
                Assert.That(AssetAvailability.IsAvailable(c.Find(Pack + "/always"), On(1960)), Is.True, "a grant cannot withhold ('never' is left out)");
                Assert.That(AssetDateOverrides.Game.SourceIds(AssetDateSource.Achievement), Is.EqualTo(new[] { "tiago.goals/early" }));

                GameSetup.Current.Achievements = new string[0];
                Assert.That(AssetAvailability.IsAvailable(from1966, On(1960)), Is.False);
            }
            finally
            {
                AssetDateOverrides.EndGame();
                AchievementCatalog.Current = catalogBefore;
                GameSetup.Current = before;
                Dispose(packages);
            }
        }

        static byte[] Saved(AssetDateOverrides o)
        {
            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream)) o.WriteSaved(w);
            return stream.ToArray();
        }

        [Test]
        public void TheScenarioAndPoliciesAreSavedTheRestIsDerived()
        {
            var a = new AssetDateOverrides();
            a.Set(AssetDateSource.Policy, "ban-diesel", new[] { O(AssetDateSource.Policy, "ban-diesel", "core.v/diesel-bus", "never"), O(AssetDateSource.Policy, "ban-diesel", "core.v/diesel-van", "never") });
            a.Set(AssetDateSource.Scenario, "pkg/lisbon", new[] { O(AssetDateSource.Scenario, "pkg/lisbon", "core.v/tram", "1901-08..1995") });
            a.Set(AssetDateSource.Mod, "mod.x", new[] { O(AssetDateSource.Mod, "mod.x", "core.v/bus", "always") });
            a.SetCheats(Cheats.AnyEraAssets);

            // The same overrides set in another order save to the same bytes.
            var b = new AssetDateOverrides();
            b.SetCheats(Cheats.AnyEraAssets);
            b.Set(AssetDateSource.Scenario, "pkg/lisbon", new[] { O(AssetDateSource.Scenario, "pkg/lisbon", "core.v/tram", "1901-08..1995") });
            b.Set(AssetDateSource.Policy, "ban-diesel", new[] { O(AssetDateSource.Policy, "ban-diesel", "core.v/diesel-van", "never"), O(AssetDateSource.Policy, "ban-diesel", "core.v/diesel-bus", "never") });
            Assert.That(Saved(b), Is.EqualTo(Saved(a)));

            // Loading keeps the loading game's derived overrides and replaces the saved ones.
            var loaded = new AssetDateOverrides();
            loaded.Set(AssetDateSource.Mod, "mod.y", new[] { O(AssetDateSource.Mod, "mod.y", "core.v/car", "never") });
            loaded.Set(AssetDateSource.Policy, "old", new[] { O(AssetDateSource.Policy, "old", "core.v/car", "always") });
            using (var r = new BinaryReader(new MemoryStream(Saved(a)))) loaded.ReadSaved(r, AssetDateOverrides.SaveVersion);
            Assert.That(loaded.Entries.Select(e => e.ToString()), Is.EqualTo(new[]
            {
                "Policy ban-diesel: core.v/diesel-bus = never",
                "Policy ban-diesel: core.v/diesel-van = never",
                "Scenario pkg/lisbon: core.v/tram = 1901-08..1995",
                "Mod mod.y: core.v/car = never",
            }));
            Assert.That(Saved(loaded), Is.EqualTo(Saved(a)));

            loaded.ClearSaved();
            Assert.That(loaded.Entries.Select(e => e.Source), Is.EqualTo(new[] { AssetDateSource.Mod }));
        }

        [Test]
        public void LinesReadAsPatternEqualsValue()
        {
            var errors = new List<string>();
            List<AssetDateOverride> read = AssetDateOverrides.ReadLines(AssetDateSource.Policy, "p", new[] { "b/z = never", "a/y=always", "no equals", "a/y = never" }, errors);
            Assert.That(read.Select(o => o.Pattern), Is.EqualTo(new[] { "a/y", "b/z" }));
            Assert.That(errors.Count, Is.EqualTo(2), string.Join("\n", errors));
        }
    }
}
