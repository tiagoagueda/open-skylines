using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Modding;
using OpenSkylines.UI;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The catalog the game builds from its packages: the base game's two
    /// asset packs read into it with no errors, keys are stable and unique,
    /// lookups by full and short id work, vehicles have the roles traffic
    /// asks for, and props name pictograms the game has.
    /// </summary>
    public class AssetCatalogTests
    {
        static string PackagesFolder()
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    string candidate = Path.Combine(d, "Assets", "StreamingAssets", "Packages");
                    if (Directory.Exists(Path.Combine(candidate, "core.europe-starter"))) return candidate;
                }
            }

            Assert.Fail("Assets/StreamingAssets/Packages not found");
            return null;
        }

        static AssetCatalog BasePacks(out List<string> errors, out List<ModPackage> packages)
        {
            string folder = PackagesFolder();
            packages = new List<ModPackage>
            {
                ModPackage.Open(Path.Combine(folder, "core.europe-starter")),
                ModPackage.Open(Path.Combine(folder, "core.europe-vehicles")),
            };
            errors = new List<string>();
            return AssetCatalog.Build(packages, errors);
        }

        [Test]
        public void BasePacksLoadWholly()
        {
            AssetCatalog c = BasePacks(out List<string> errors, out List<ModPackage> packages);
            try
            {
                Assert.That(errors, Is.Empty, string.Join("\n", errors));
                Assert.That(c.Growables.Count, Is.GreaterThanOrEqualTo(12));
                Assert.That(c.Props.Count, Is.GreaterThanOrEqualTo(15));
                Assert.That(c.Vehicles.Count, Is.EqualTo(66), "61 vehicles (the articulated trolleybus, #429, the double-deck coach, #431, and the BRT, autonomous, tanker and air taxi models of #421, #423, #425 and #428 among them) and the left-hand traffic versions of 5 buses");
                CatalogAsset bus = c.Find("core.europe-vehicles/city-bus"), busLh = c.Find("core.europe-vehicles/city-bus-lh");
                Assert.That(c.ForSide(bus, Core.Setup.TrafficSide.Left), Is.SameAs(busLh), "doors on the kerb side where traffic keeps left");
                Assert.That(c.ForSide(busLh, Core.Setup.TrafficSide.Right), Is.SameAs(bus));
                Assert.That(c.ForSide(bus, Core.Setup.TrafficSide.Right), Is.SameAs(bus));
                CatalogAsset car = c.Find("core.europe-vehicles/hatchback");
                Assert.That(c.ForSide(car, Core.Setup.TrafficSide.Left), Is.SameAs(car), "the same on either side");
                Assert.That(AssetCatalog.FitsSide(busLh, Core.Setup.TrafficSide.Right), Is.False);
                Assert.That(c.All.Select(a => a.Key).Distinct().Count(), Is.EqualTo(c.All.Count));
                Assert.That(c.All.All(a => a.Key != 0));
                CatalogAsset plane = c.Find("core.europe-starter/tree-plane");
                Assert.That(plane, Is.Not.Null);
                Assert.That(c.Find(plane.Key), Is.SameAs(plane));
                Assert.That(c.FindLoose("tree-plane"), Is.SameAs(plane));
                Assert.That(c.FindLoose("no-such-thing"), Is.Null);
                Assert.That(plane.Package.Exists(plane.ModelPath), Is.True);
            }
            finally
            {
                packages.ForEach(p => p.Dispose());
            }
        }

        [Test]
        public void KeysAreFnv1aOfTheFullId()
        {
            // Saves keep these numbers: they must never change.
            Assert.That(AssetCatalog.KeyOf(""), Is.EqualTo(2166136261u));
            Assert.That(AssetCatalog.KeyOf("a"), Is.EqualTo(0xE40C292Cu));
            Assert.That(AssetCatalog.KeyOf("core.europe-starter/tree-plane"), Is.EqualTo(AssetCatalog.KeyOf("core.europe-starter/tree-plane")));
            Assert.That(AssetCatalog.KeyOf("core.europe-starter/tree-plane"), Is.Not.EqualTo(AssetCatalog.KeyOf("core.europe-starter/tree-birch")));
        }

        [Test]
        public void TrafficFindsEveryRoleItDraws()
        {
            AssetCatalog c = BasePacks(out _, out List<ModPackage> packages);
            try
            {
                foreach (string role in new[] { "car", "van", "lorry", "bus", "bicycle" })
                {
                    Assert.That(c.VehiclesFor(role), Is.Not.Empty, role);
                }

                // Household cars are short; the hearse (role car, 5.9 m) is drawn by the deathcare
                // service by its exact id, and traffic's length filter leaves it out of household trips.
                Assert.That(c.VehiclesFor("car").Where(v => v.Definition.Id != "hearse").All(v => v.Definition.DepthMetres < 5.5), Is.True);
                Assert.That(c.VehiclesFor("car").Count(v => v.Definition.DepthMetres < 5.5), Is.GreaterThanOrEqualTo(3), "household cars");
                Assert.That(c.VehiclesFor("tram", VehicleMode.Rail), Is.Not.Empty);
            }
            finally
            {
                packages.ForEach(p => p.Dispose());
            }
        }

        [Test]
        public void GuessedRolesMatchTheDeclaredOnes()
        {
            // A community vehicle without a role is guessed sensibly: check the guess against the base game's own.
            AssetCatalog c = BasePacks(out _, out List<ModPackage> packages);
            try
            {
                string[] plain = { "hatchback", "saloon", "estate", "panel-van", "rigid-lorry", "articulated-lorry", "city-bus", "articulated-bus", "bicycle", "motorcycle", "tram", "ro-pax-ferry", "helicopter" };
                foreach (string id in plain)
                {
                    AssetDefinition d = c.FindLoose(id).Definition;
                    string declared = d.Role == "tram" ? "train" : d.Role;
                    Assert.That(AssetDefinition.GuessRole(d), Is.EqualTo(declared), id);
                }
            }
            finally
            {
                packages.ForEach(p => p.Dispose());
            }
        }

        [Test]
        public void PropsNamePictogramsTheGameHas()
        {
            AssetCatalog c = BasePacks(out _, out List<ModPackage> packages);
            try
            {
                foreach (CatalogAsset p in c.Props)
                {
                    Assert.That(p.Definition.Icon, Is.Not.Empty, p.FullId);
                    Assert.That(LucideIcons.Shapes.ContainsKey(p.Definition.Icon), Is.True, $"{p.FullId}: {p.Definition.Icon}");
                }
            }
            finally
            {
                packages.ForEach(p => p.Dispose());
            }
        }

        [Test]
        public void RoleAndIconRoundTrip()
        {
            AssetDefinition a = AssetDefinition.Parse("id = \"van\"\ntype = \"vehicle\"\nmodel = \"model.glb\"\nicon = \"truck\"\n[vehicle]\nmode = \"road\"\nmax_speed_kmh = 100\nrole = \"van\"\n");
            Assert.That(a.Role, Is.EqualTo("van"));
            Assert.That(a.Icon, Is.EqualTo("truck"));
            AssetDefinition b = AssetDefinition.Parse(a.ToToml());
            Assert.That(b.Role, Is.EqualTo("van"));
            Assert.That(b.Icon, Is.EqualTo("truck"));
            Assert.Throws<ModException>(() => AssetDefinition.Parse("id = \"x\"\ntype = \"vehicle\"\nmodel = \"m.glb\"\n[vehicle]\nmode = \"road\"\nrole = \"spaceship\"\n"));
            Assert.Throws<ModException>(() => AssetDefinition.Parse("id = \"x\"\nmodel = \"m.glb\"\nicon = \"Not An Icon\"\n"));
        }

        [Test]
        public void MissingModelsAreLeftOutAndReported()
        {
            var files = new Dictionary<string, string>
            {
                ["assets/a/asset.toml"] = "id = \"a\"\ntype = \"prop\"\nmodel = \"model.glb\"\nwidth_m = 1\ndepth_m = 1\nheight_m = 1\n",
                ["assets/a/model.glb"] = "x",
                ["assets/b/asset.toml"] = "id = \"b\"\ntype = \"prop\"\nmodel = \"model.glb\"\n",
            };
            using ModPackage p = ModPackage.FromMemory("id = \"test.props\"\nname = \"t\"\nversion = \"1.0.0\"\n", files);
            var errors = new List<string>();
            AssetCatalog c = AssetCatalog.Build(new[] { p }, errors);
            Assert.That(c.Props.Select(x => x.FullId), Is.EqualTo(new[] { "test.props/a" }));
            Assert.That(errors.Single(), Does.Contain("test.props/b"));
        }

        static string Prop(string id, string dates) =>
            $"id = \"{id}\"\ntype = \"prop\"\nmodel = \"model.glb\"\nwidth_m = 1\ndepth_m = 1\nheight_m = 1\n{dates}";

        /// <summary>A package of props with dates: always, from 1966, from August 1966, until 1990, and 1950 to 1980.</summary>
        static AssetCatalog DatedProps(out ModPackage package)
        {
            var files = new Dictionary<string, string>
            {
                ["assets/always/asset.toml"] = Prop("always", ""),
                ["assets/from1966/asset.toml"] = Prop("from1966", "available = \"1966\"\n"),
                ["assets/from1966-08/asset.toml"] = Prop("from1966-08", "available = \"1966-08\"\n"),
                ["assets/until1990/asset.toml"] = Prop("until1990", "discontinued = \"1990\"\n"),
                ["assets/fifties/asset.toml"] = Prop("fifties", "available = \"1950-03-15\"\ndiscontinued = \"1980\"\n"),
            };
            foreach (string id in new[] { "always", "from1966", "from1966-08", "until1990", "fifties" }) files[$"assets/{id}/model.glb"] = "x";
            package = ModPackage.FromMemory("id = \"test.dated\"\nname = \"t\"\nversion = \"1.0.0\"\n", files);
            return AssetCatalog.Build(new[] { package }, new List<string>());
        }

        static string[] OfferedOn(AssetCatalog c, int year, int month, int day) =>
            AssetAvailability.Filter(c.Props, Core.Calendar.GameCalendar.ToMilliseconds(year, month, day)).Select(a => a.Definition.Id).OrderBy(x => x, System.StringComparer.Ordinal).ToArray();

        [Test]
        public void TheCalendarOffersOnlyAssetsAvailableAndNotDiscontinued()
        {
            AssetAvailability.ClearRules();
            AssetCatalog c = DatedProps(out ModPackage p);
            using (p)
            {
                Assert.That(OfferedOn(c, 1950, 3, 14), Is.EqualTo(new[] { "always", "until1990" }));
                Assert.That(OfferedOn(c, 1950, 3, 15), Is.EqualTo(new[] { "always", "fifties", "until1990" }));
                // A bare year counts from its first day; a month from its first day.
                Assert.That(OfferedOn(c, 1966, 1, 1), Is.EqualTo(new[] { "always", "fifties", "from1966", "until1990" }));
                Assert.That(OfferedOn(c, 1966, 7, 31), Has.No.Member("from1966-08"));
                Assert.That(OfferedOn(c, 1966, 8, 1), Has.Member("from1966-08"));
                // Discontinued in a year: gone from its first day.
                Assert.That(OfferedOn(c, 1979, 12, 31), Has.Member("fifties"));
                Assert.That(OfferedOn(c, 1980, 1, 1), Has.No.Member("fifties"));
                Assert.That(OfferedOn(c, 1989, 12, 31), Has.Member("until1990"));
                Assert.That(OfferedOn(c, 2026, 1, 1), Is.EqualTo(new[] { "always", "from1966", "from1966-08" }));

                long early = Core.Calendar.GameCalendar.ToMilliseconds(1960, 1, 1);
                Assert.That(AssetAvailability.WhyNot(c.FindLoose("from1966"), early), Is.EqualTo(new AssetDateBlock(AssetDateBlockKind.NotYet, new AssetDate(1966))));
                long late = Core.Calendar.GameCalendar.ToMilliseconds(1995, 6, 1);
                Assert.That(AssetAvailability.WhyNot(c.FindLoose("until1990"), late), Is.EqualTo(new AssetDateBlock(AssetDateBlockKind.Discontinued, new AssetDate(1990))));
                Assert.That(AssetAvailability.WhyNot(c.FindLoose("always"), late), Is.Null);
            }
        }

        sealed class AllowOne : IAssetDateRule
        {
            public string Id;
            public AssetDateVerdict Verdict = AssetDateVerdict.Allow;
            public AssetDateVerdict Judge(CatalogAsset asset, Core.Calendar.CalendarDate today) => asset.Definition.Id == Id ? Verdict : AssetDateVerdict.Calendar;
        }

        [Test]
        public void DateRulesOverrideTheCalendarAndRefreshCachedLists()
        {
            AssetAvailability.ClearRules();
            AssetCatalog c = DatedProps(out ModPackage p);
            using (p)
            {
                long ms = Core.Calendar.GameCalendar.ToMilliseconds(1960, 6, 1);
                IReadOnlyList<CatalogAsset> before = AssetAvailability.FilterCached(c.Props, ms);
                Assert.That(before.Select(a => a.Definition.Id), Has.No.Member("from1966"));
                Assert.That(AssetAvailability.FilterCached(c.Props, ms + 1000), Is.SameAs(before), "the same day reuses the list");

                var allow = new AllowOne { Id = "from1966" };
                var deny = new AllowOne { Id = "always", Verdict = AssetDateVerdict.Deny };
                try
                {
                    AssetAvailability.AddRule(allow);
                    AssetAvailability.AddRule(deny);
                    IReadOnlyList<CatalogAsset> after = AssetAvailability.FilterCached(c.Props, ms);
                    Assert.That(after.Select(a => a.Definition.Id), Has.Member("from1966"));
                    Assert.That(after.Select(a => a.Definition.Id), Has.No.Member("always"));
                    Assert.That(AssetAvailability.WhyNot(c.FindLoose("always"), ms)?.Kind, Is.EqualTo(AssetDateBlockKind.Rule));
                    // A rule's word is final: the calendar is not asked.
                    Assert.That(AssetAvailability.ByDates(c.FindLoose("from1966").Definition, Core.Calendar.GameCalendar.ToDate(ms)), Is.False);
                }
                finally
                {
                    AssetAvailability.ClearRules();
                }

                Assert.That(AssetAvailability.FilterCached(c.Props, ms).Select(a => a.Definition.Id), Has.Member("always"));
            }
        }

        [Test]
        public void LinesOrderOnlyVehiclesTheCalendarOffers()
        {
            AssetAvailability.ClearRules();
            var files = new Dictionary<string, string>
            {
                ["assets/city-bus/asset.toml"] = "id = \"city-bus\"\ntype = \"vehicle\"\nmodel = \"model.glb\"\navailable = \"2030\"\n[vehicle]\nmode = \"road\"\nrole = \"bus\"\n",
                ["assets/city-bus/model.glb"] = "x",
            };
            using ModPackage p = ModPackage.FromMemory($"id = \"{Core.Transit.TransitVehicleCatalog.VehiclesPack}\"\nname = \"t\"\nversion = \"1.0.0\"\n", files);
            AssetCatalog c = AssetCatalog.Build(new[] { p }, new List<string>());
            Core.Transit.TransitVehicleType city = Core.Transit.TransitVehicleCatalog.BaseTypes.First(t => t.Id == "bus.city");
            long y2026 = Core.Calendar.GameCalendar.ToMilliseconds(2026, 1, 1), y2030 = Core.Calendar.GameCalendar.ToMilliseconds(2030, 1, 1);
            Assert.That(Core.Transit.TransitVehicleCatalog.Offered(city, y2026, c), Is.False);
            Assert.That(Core.Transit.TransitVehicleCatalog.Offered(city, y2030, c), Is.True);
            // A model the catalog lacks has no dates: offered.
            Assert.That(Core.Transit.TransitVehicleCatalog.Offered(Core.Transit.TransitVehicleCatalog.BaseTypes.First(t => t.Id == "bus.midi"), y2026, c), Is.True);
            Assert.That(Core.Transit.TransitVehicleCatalog.DefaultFor(Core.Transit.TransitMode.Bus, y2026, c).Id, Is.Not.EqualTo("bus.city"));
        }
    }
}
