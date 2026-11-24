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
                Assert.That(c.Vehicles.Count, Is.EqualTo(42), "38 vehicles and the left-hand traffic versions of 4 buses");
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

                Assert.That(c.VehiclesFor("car").All(v => v.Definition.DepthMetres < 5.5), Is.True);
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
    }
}
