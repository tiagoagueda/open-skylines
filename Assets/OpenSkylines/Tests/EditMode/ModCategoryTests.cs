using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Package categories (#403): the manifest's <c>category</c>, inference
    /// for packages that do not declare one, counting per tab, and the
    /// categories of the game's own packages.
    /// </summary>
    public class ModCategoryTests
    {
        static ModPackage Package(string extra, IDictionary<string, string> files = null) =>
            ModPackage.FromMemory($"id = \"test.pack\"\nversion = \"1.0.0\"\n{extra}\n", files);

        static string Asset(string type) => $"id = \"x\"\ntype = \"{type}\"\n";

        [Test]
        public void ManifestDeclaresOneOrSeveral()
        {
            Assert.That(Package("category = \"vehicles\"").Manifest.Categories, Is.EqualTo(new[] { ModCategory.Vehicles }));
            Assert.That(Package("category = [\"buildings\", \"props\", \"buildings\"]").Manifest.Categories,
                Is.EqualTo(new[] { ModCategory.Buildings, ModCategory.Props }));
            Assert.That(Package(string.Empty).Manifest.Categories, Is.Empty);

            var e = Assert.Throws<ModException>(() => Package("category = \"spaceships\""));
            StringAssert.Contains("unknown category 'spaceships'", e.Message);
            Assert.Throws<ModException>(() => Package("category = 3"));
        }

        [Test]
        public void KeysAndNamesCoverEveryCategory()
        {
            foreach (ModCategory c in ModCategories.All)
            {
                Assert.That(ModCategories.TryParse(ModCategories.Key(c), out ModCategory back), Is.True);
                Assert.That(back, Is.EqualTo(c));
                Assert.That(ModCategories.EnglishName(c), Is.Not.Empty);
            }

            Assert.That(ModCategories.All.First(), Is.EqualTo(ModCategory.Maps));
            Assert.That(ModCategories.All.Last(), Is.EqualTo(ModCategory.Other));
        }

        [Test]
        public void DeclaredCategoriesWinOverInference()
        {
            ModPackage p = Package("category = \"props\"", new Dictionary<string, string> { ["assets/bus/asset.toml"] = Asset("vehicle") });
            Assert.That(ModCategories.Of(p), Is.EqualTo(new[] { ModCategory.Props }));
        }

        [Test]
        public void AssetsAreCountedByType()
        {
            var files = new Dictionary<string, string>
            {
                ["assets/a/asset.toml"] = Asset("residential"),
                ["assets/b/asset.toml"] = Asset("office"),
                ["assets/c/asset.toml"] = Asset("utility"),
                ["assets/d/asset.toml"] = Asset("prop"),
                ["assets/e/asset.toml"] = Asset("prop"),
                ["assets/f/asset.toml"] = Asset("vehicle"), // 1 of 6: below a quarter
                ["assets/a/model.glb"] = "not read",
            };
            Assert.That(ModCategories.Of(Package(string.Empty, files)), Is.EqualTo(new[] { ModCategory.Buildings, ModCategory.Props }));

            var vehicles = new Dictionary<string, string> { ["assets/bus/asset.toml"] = Asset("vehicle"), ["assets/tram/asset.toml"] = Asset("vehicle") };
            Assert.That(ModCategories.Of(Package(string.Empty, vehicles)), Is.EqualTo(new[] { ModCategory.Vehicles }));

            var station = new Dictionary<string, string> { ["assets/s/asset.toml"] = Asset("transport") };
            Assert.That(ModCategories.Of(Package(string.Empty, station)), Is.EqualTo(new[] { ModCategory.Transport }));
        }

        [Test]
        public void ScriptsMapsAndSoundsAreRecognised()
        {
            Assert.That(ModCategories.Of(Package("kind = [\"lua\"]\nscenarios = [\"s.lua\"]")), Is.EqualTo(new[] { ModCategory.Scenarios }));
            Assert.That(ModCategories.Of(Package("kind = [\"lua\"]\nrulesets = [\"r.lua\"]")), Is.EqualTo(new[] { ModCategory.Rules }));
            Assert.That(ModCategories.Of(Package("kind = [\"lua\"]\neconomy = [\"e.lua\"]")), Is.EqualTo(new[] { ModCategory.Rules }));
            Assert.That(ModCategories.Of(Package("kind = [\"lua\"]")), Is.EqualTo(new[] { ModCategory.Plugins }));
            Assert.That(ModCategories.Of(Package("kind = [\"csharp\"]")), Is.EqualTo(new[] { ModCategory.Plugins }));
            Assert.That(ModCategories.Of(Package(string.Empty, new Dictionary<string, string> { ["maps/lisbon/map.json"] = "{}" })),
                Is.EqualTo(new[] { ModCategory.Maps }));
            Assert.That(ModCategories.Of(Package(string.Empty, new Dictionary<string, string> { ["audio.toml"] = string.Empty })),
                Is.EqualTo(new[] { ModCategory.Sounds }));
            Assert.That(ModCategories.Of(Package(string.Empty)), Is.EqualTo(new[] { ModCategory.Other }));
            Assert.That(ModCategories.Of(Package(string.Empty, new Dictionary<string, string> { ["assets/x/asset.toml"] = "not = [toml" })),
                Is.EqualTo(new[] { ModCategory.Other }));
        }

        [Test]
        public void CountsPutAPackageUnderEachOfItsCategories()
        {
            var packages = new[]
            {
                new[] { ModCategory.Buildings, ModCategory.Props },
                new[] { ModCategory.Props },
                new[] { ModCategory.Rules },
            };
            List<(ModCategory Category, int Count)> counts = ModCategories.Count(packages, p => p);
            Assert.That(counts, Is.EqualTo(new List<(ModCategory, int)>
            {
                (ModCategory.Buildings, 1),
                (ModCategory.Props, 2),
                (ModCategory.Rules, 1),
            }));
        }

        [Test]
        public void DraftKeepsTheCategories()
        {
            ModManifestDraft draft = ModManifestDraft.From(Package("category = [\"transport\", \"props\"]").Manifest);
            Assert.That(ModManifest.Parse(draft.ToToml()).Categories, Is.EqualTo(new[] { ModCategory.Transport, ModCategory.Props }));
        }

        static string PackagesFolder()
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    string candidate = Path.Combine(d, "Assets", "StreamingAssets", "Packages");
                    if (Directory.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }

            Assert.Fail("StreamingAssets/Packages not found");
            return null;
        }

        [Test]
        public void TheGamesOwnPackagesHaveCategories()
        {
            var expected = new Dictionary<string, ModCategory>
            {
                ["core.audio"] = ModCategory.Sounds,
                ["core.economy"] = ModCategory.Rules,
                ["core.rules"] = ModCategory.Rules,
                ["core.scenarios"] = ModCategory.Scenarios,
                ["core.europe-vehicles"] = ModCategory.Vehicles,
                ["core.europe-signs"] = ModCategory.Props,
                ["core.europe-transit"] = ModCategory.Transport,
                ["core.europe-workplaces"] = ModCategory.Buildings,
                // Declares none: inferred from its landmark assets.
                ["core.landmarks-portugal"] = ModCategory.Buildings,
            };

            var errors = new List<string>();
            List<ModPackage> packages = ModPackage.OpenFolder(PackagesFolder(), errors);
            try
            {
                Assert.That(errors, Is.Empty);
                foreach (ModPackage p in packages)
                {
                    IReadOnlyList<ModCategory> categories = ModCategories.Of(p);
                    Assert.That(categories, Is.Not.Empty, p.Id);
                    if (p.Id.StartsWith("core.europe-", System.StringComparison.Ordinal) || p.Id.StartsWith("core.rules", System.StringComparison.Ordinal))
                    {
                        Assert.That(p.Manifest.Categories, Is.Not.Empty, $"{p.Id} should declare its category");
                        Assert.That(categories, Has.No.Member(ModCategory.Other), p.Id);
                    }

                    if (expected.TryGetValue(p.Id, out ModCategory main))
                    {
                        Assert.That(categories[0], Is.EqualTo(main), p.Id);
                    }
                }
            }
            finally
            {
                packages.ForEach(p => p.Dispose());
            }
        }
    }
}
