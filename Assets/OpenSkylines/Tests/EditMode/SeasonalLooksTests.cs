using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Seasonal looks (#387): the season and variant_of keys read and write,
    /// the checks point out half a declaration, the catalog maps each base to
    /// its looks and keeps the variants out of the menus, the look follows the
    /// day of the year, the climate and the tree, and the base game's park
    /// trees are wired up.
    /// </summary>
    public class SeasonalLooksTests
    {
        static string Prop(string id, string extra = "") =>
            $"id = \"{id}\"\ntype = \"prop\"\nmodel = \"model.glb\"\nwidth_m = 4\ndepth_m = 4\nheight_m = 10\n{extra}";

        static ModPackage Package(string id, params (string id, string extra)[] assets)
        {
            var files = new Dictionary<string, string>();
            foreach ((string a, string extra) in assets)
            {
                files[$"assets/{a}/asset.toml"] = Prop(a, extra);
                files[$"assets/{a}/model.glb"] = "x";
            }

            return ModPackage.FromMemory($"id = \"{id}\"\nname = \"t\"\nversion = \"1.0.0\"\n", files);
        }

        [Test]
        public void SeasonKeysRoundTrip()
        {
            AssetDefinition a = AssetDefinition.Parse(Prop("oak-winter", "season = \"winter\"\nvariant_of = \"oak\"\n"));
            Assert.That(a.Season, Is.EqualTo("winter"));
            Assert.That(a.VariantOf, Is.EqualTo("oak"));
            AssetDefinition b = AssetDefinition.Parse(a.ToToml());
            Assert.That(b.Season, Is.EqualTo("winter"));
            Assert.That(b.VariantOf, Is.EqualTo("oak"));

            AssetDefinition plain = AssetDefinition.Parse(Prop("oak"));
            Assert.That(plain.Season, Is.Empty);
            Assert.That(plain.ToToml(), Does.Not.Contain("season"));

            // A season from a newer game still loads and is written back.
            AssetDefinition monsoon = AssetDefinition.Parse(Prop("oak-wet", "season = \"monsoon\"\nvariant_of = \"oak\"\n"));
            Assert.That(AssetDefinition.Parse(monsoon.ToToml()).Season, Is.EqualTo("monsoon"));
        }

        [Test]
        public void ChecksPointOutHalfADeclaration()
        {
            List<string> Codes(string extra) =>
                AssetChecks.Run(AssetDefinition.Parse(Prop("oak-x", extra)), null).Where(r => r.Code == "season").Select(r => r.Message).ToList();

            Assert.That(Codes("season = \"autumn\"\nvariant_of = \"oak\"\n"), Is.Empty);
            Assert.That(Codes("season = \"autumn\"\n"), Has.Count.EqualTo(1), "a season with no base");
            Assert.That(Codes("variant_of = \"oak\"\n"), Has.Count.EqualTo(1), "a base with no season");
            Assert.That(Codes("season = \"monsoon\"\nvariant_of = \"oak\"\n"), Has.Count.EqualTo(1), "an unknown season");
            Assert.That(AssetChecks.Run(AssetDefinition.Parse(Prop("oak", "season = \"winter\"\nvariant_of = \"oak\"\n")), null)
                .Any(r => r.Code == "season" && r.Severity == CheckSeverity.Error), Is.True, "a look of itself");
        }

        [Test]
        public void TheCatalogMapsEachBaseToItsLooks()
        {
            using ModPackage trees = Package("test.trees",
                ("oak", ""),
                ("oak-autumn", "season = \"autumn\"\nvariant_of = \"oak\"\n"),
                ("oak-winter", "season = \"winter\"\nvariant_of = \"oak\"\n"),
                ("oak-spring", "season = \"spring\"\nvariant_of = \"test.trees/oak\"\n"),
                ("pine", ""),
                ("lost-winter", "season = \"winter\"\nvariant_of = \"nowhere\"\n"),
                ("odd", "season = \"monsoon\"\nvariant_of = \"oak\"\n"));
            using ModPackage more = Package("test.more", ("elm-winter", "season = \"winter\"\nvariant_of = \"test.trees/pine\"\n"));
            AssetCatalog c = AssetCatalog.Build(new[] { trees, more }, new List<string>());
            uint Key(string id) => AssetCatalog.KeyOf(id);
            uint oak = Key("test.trees/oak"), oakAutumn = Key("test.trees/oak-autumn"), oakWinter = Key("test.trees/oak-winter"), oakSpring = Key("test.trees/oak-spring");
            SeasonalVariants s = c.Seasons;

            Assert.That(s.Pick(oak, Season.Summer), Is.EqualTo(oak));
            Assert.That(s.Pick(oak, Season.Autumn), Is.EqualTo(oakAutumn));
            Assert.That(s.Pick(oak, Season.Winter), Is.EqualTo(oakWinter));
            Assert.That(s.Pick(oak, Season.Spring), Is.EqualTo(oakSpring), "a full id names the base too");
            Assert.That(s.Pick(oakWinter, Season.Summer), Is.EqualTo(oak), "a placed variant follows the seasons as well");

            // Another package's tree can be the base; a season with no look keeps the base.
            Assert.That(s.Pick(Key("test.trees/pine"), Season.Winter), Is.EqualTo(Key("test.more/elm-winter")));
            Assert.That(s.Pick(Key("test.trees/pine"), Season.Autumn), Is.EqualTo(Key("test.trees/pine")));

            // A variant with no base, or a season the game does not know, is an asset like any other.
            Assert.That(s.HasLooks(Key("test.trees/lost-winter")), Is.False);
            Assert.That(s.HasLooks(Key("test.trees/odd")), Is.False);

            List<string> offered = c.Props.Select(a => a.FullId).ToList();
            Assert.That(offered, Has.Member("test.trees/oak"));
            Assert.That(offered, Has.Member("test.trees/lost-winter"));
            Assert.That(offered, Has.Member("test.trees/odd"));
            Assert.That(offered, Has.No.Member("test.trees/oak-winter"));
            Assert.That(offered, Has.No.Member("test.more/elm-winter"));
            Assert.That(c.Find(oakWinter), Is.Not.Null, "still found, for saves that placed it");
            Assert.That(AssetCatalog.Current.Seasons, Is.Not.Null);
        }

        static float Day(int month, int day) => AnimationInputs.YearFraction(GameCalendar.ToMilliseconds(2026, month, day));

        [Test]
        public void TheLookFollowsTheYear()
        {
            Assert.That(SeasonalLooks.LookOn(Day(1, 15)), Is.EqualTo(Season.Winter));
            Assert.That(SeasonalLooks.LookOn(Day(3, 20)), Is.EqualTo(Season.Winter), "still bare in March");
            Assert.That(SeasonalLooks.LookOn(Day(4, 15)), Is.EqualTo(Season.Spring), "blossom in April");
            Assert.That(SeasonalLooks.LookOn(Day(7, 1)), Is.EqualTo(Season.Summer));
            Assert.That(SeasonalLooks.LookOn(Day(10, 20)), Is.EqualTo(Season.Autumn));
            Assert.That(SeasonalLooks.LookOn(Day(12, 10)), Is.EqualTo(Season.Winter));

            // South of the equator the year is half a year on: July is winter.
            float julySouth = AnimationInputs.YearFraction(GameCalendar.ToMilliseconds(2026, 7, 15), southernHemisphere: true);
            Assert.That(SeasonalLooks.LookOn(julySouth), Is.EqualTo(Season.Winter));
        }

        [Test]
        public void TheClimateMovesTheSeasons()
        {
            int lisbon = SeasonalLooks.ClimateShiftDays(11.5f), oslo = SeasonalLooks.ClimateShiftDays(-4.3f);
            Assert.That(SeasonalLooks.ClimateShiftDays(3f), Is.EqualTo(0));
            Assert.That(lisbon, Is.GreaterThan(15));
            Assert.That(oslo, Is.LessThan(-10));
            Assert.That(SeasonalLooks.ClimateShiftDays(40f), Is.EqualTo(SeasonalLooks.MaxMildShift));
            Assert.That(SeasonalLooks.ClimateShiftDays(-40f), Is.EqualTo(-SeasonalLooks.MaxColdShift));

            // 25 March: bare in London, in blossom in Lisbon; 1 May: in leaf in London, still in blossom in Oslo.
            Assert.That(SeasonalLooks.LookOn(Day(3, 25), 0), Is.EqualTo(Season.Winter));
            Assert.That(SeasonalLooks.LookOn(Day(3, 25), lisbon), Is.EqualTo(Season.Spring));
            Assert.That(SeasonalLooks.LookOn(Day(5, 5), 0), Is.EqualTo(Season.Summer));
            Assert.That(SeasonalLooks.LookOn(Day(5, 5), oslo), Is.EqualTo(Season.Spring));
            Assert.That(SeasonalLooks.LookOn(Day(1, 15), lisbon, 0, tropical: true), Is.EqualTo(Season.Summer), "the tropics keep their leaves");
        }

        [Test]
        public void EachTreeTurnsOnItsOwnDay()
        {
            var days = new HashSet<int>();
            for (int i = 0; i < 200; i++)
            {
                int d = SeasonalLooks.StaggerDays(i * 7.3f, i * -3.1f);
                Assert.That(d, Is.InRange(-SeasonalLooks.MaxStagger, SeasonalLooks.MaxStagger));
                days.Add(d);
            }

            Assert.That(days.Count, Is.GreaterThan(8), "spread over the days");
            Assert.That(SeasonalLooks.StaggerDays(12.3f, 45.6f), Is.EqualTo(SeasonalLooks.StaggerDays(12.3f, 45.6f)));

            // On the first day of autumn, some trees have turned and some not yet.
            float autumn = SeasonalLooks.AutumnStart / 365f;
            var looks = new HashSet<Season>();
            for (int i = 0; i < 50; i++) looks.Add(SeasonalLooks.LookOn(autumn, 0, SeasonalLooks.StaggerDays(i * 11f, 3f)));
            Assert.That(looks, Has.Member(Season.Summer));
            Assert.That(looks, Has.Member(Season.Autumn));
        }

        static string PackagesFolder()
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    string candidate = Path.Combine(d, "Assets", "StreamingAssets", "Packages");
                    if (Directory.Exists(Path.Combine(candidate, "core.europe-parks"))) return candidate;
                }
            }

            Assert.Fail("Assets/StreamingAssets/Packages not found");
            return null;
        }

        [Test]
        public void TheParkTreesChangeWithTheSeasons()
        {
            string folder = PackagesFolder();
            var packages = new List<ModPackage>
            {
                ModPackage.Open(Path.Combine(folder, "core.europe-starter")),
                ModPackage.Open(Path.Combine(folder, "core.europe-parks")),
            };
            try
            {
                AssetCatalog c = AssetCatalog.Build(packages, new List<string>());
                uint Key(string id) => AssetCatalog.KeyOf(id);
                foreach (string tree in new[] { "tree-lime", "tree-horse-chestnut", "tree-cherry" })
                {
                    uint summer = Key("core.europe-parks/" + tree);
                    Assert.That(c.Seasons.Pick(summer, Season.Autumn), Is.EqualTo(Key($"core.europe-parks/{tree}-autumn")), tree);
                    Assert.That(c.Seasons.Pick(summer, Season.Winter), Is.EqualTo(Key($"core.europe-parks/{tree}-winter")), tree);
                    Assert.That(c.Props.Select(a => a.Key), Has.No.Member(Key($"core.europe-parks/{tree}-winter")), tree);
                }

                Assert.That(c.Seasons.Pick(Key("core.europe-parks/tree-cherry"), Season.Spring), Is.EqualTo(Key("core.europe-parks/tree-cherry-blossom")));
                Assert.That(c.Seasons.Pick(Key("core.europe-parks/tree-lime"), Season.Spring), Is.EqualTo(Key("core.europe-parks/tree-lime")), "no blossom: in leaf");
                // The starter pack's birch turns gold and goes bare with the park pack's looks of it.
                Assert.That(c.Seasons.Pick(Key("core.europe-starter/tree-birch"), Season.Winter), Is.EqualTo(Key("core.europe-parks/tree-birch-winter")));

                foreach (CatalogAsset a in c.All.Where(a => a.Definition.Season.Length > 0))
                {
                    Assert.That(AssetChecks.Run(a.Definition, null).Where(r => r.Code == "season"), Is.Empty, a.FullId);
                }
            }
            finally
            {
                foreach (ModPackage p in packages) p.Dispose();
            }
        }
    }
}
