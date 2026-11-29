using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Naming;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Territory;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// City names (issue #626, docs/MAPS.md "City names"): the base packages'
    /// styles, the generator, the cleaning of a player's text and the names of
    /// an invented map's neighbours. Pure: runs in .NET too.
    /// </summary>
    public class CityNamesTests
    {
        static readonly string[] Files =
        {
            "core.rules/city-names/neutral.toml",
            "core.rules-portugal/city-names/portugal.toml",
            "core.rules-france/city-names/france.toml",
        };

        static string Packages()
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    string packages = Path.Combine(d, "Assets", "StreamingAssets", "Packages");
                    if (Directory.Exists(packages)) return packages;
                }
            }

            Assert.Fail("the repository's packages were not found");
            return null;
        }

        static List<CityNameStyle> Shipped()
        {
            var styles = new List<CityNameStyle>();
            var errors = new List<string>();
            foreach (string file in Files)
            {
                styles.Add(CityNameStyle.Parse(file, File.ReadAllText(Path.Combine(Packages(), file)), errors));
            }

            Assert.That(errors, Is.Empty);
            return styles;
        }

        static CityNameCatalog Catalog()
        {
            var catalog = new CityNameCatalog();
            foreach (CityNameStyle s in Shipped()) catalog.Add(s);
            return catalog;
        }

        [TestCase("")]
        [TestCase("PT")]
        [TestCase("FR")]
        public void ASeedGivesTheSameNamesAndNeverAnEmptyOne(string country)
        {
            CityNameCatalog a = Catalog(), b = Catalog();
            var all = new HashSet<string>();
            for (uint seed = 0; seed < 1000; seed++)
            {
                string name = a.Generate(country, seed);
                Assert.That(name, Is.Not.Empty);
                Assert.That(b.Generate(country, seed), Is.EqualTo(name), "the same on every machine");
                Assert.That(name.Length, Is.LessThanOrEqualTo(CityNameCatalog.MaxChars));
                Assert.That(CityNameCatalog.Clean(name), Is.EqualTo(name));
                all.Add(name);
            }

            Assert.That(all.Count, Is.GreaterThan(300), "many names across seeds");
            var dice = Enumerable.Range(0, 100).Select(i => a.Generate(country, 48213, i)).ToList();
            Assert.That(dice.Distinct().Count(), Is.EqualTo(dice.Count), "the dice does not repeat itself");
        }

        [Test]
        public void ACountryWithoutItsOwnStyleGetsTheNeutralOne()
        {
            CityNameCatalog c = Catalog();
            Assert.That(c.Count, Is.EqualTo(3));
            Assert.That(c.StyleFor("ES").Country, Is.Empty);
            Assert.That(c.StyleFor("pt").Country, Is.EqualTo("PT"));
            Assert.That(new CityNameCatalog().Generate("PT", 1), Is.Empty, "no styles, no name");
        }

        [Test]
        public void NoNameOfTheShippedStylesIsARealMunicipalitys()
        {
            string[] real =
            {
                "Vila Nova de Gaia", "Vila Nova de Famalicão", "Santa Maria da Feira", "São João da Madeira", "Vale de Cambra",
                "São Pedro do Sul", "Oliveira do Hospital", "Castro Verde", "Figueira da Foz", "Vila Verde",
            };
            var realKeys = new HashSet<string>(real.Concat(CensusCatalog.MunicipalityNames).Select(CensusCatalog.Normalise));
            foreach (CityNameStyle style in Shipped())
            {
                Assert.That(style.Combinations, Is.LessThan(100_000));
                for (long i = 0; i < style.Combinations; i++)
                {
                    string name = style.At(i);
                    if (!style.IsTaken(name)) Assert.That(realKeys.Contains(CensusCatalog.Normalise(name)), Is.False, name);
                }
            }
        }

        static HashSet<string> Taken(string file) =>
            new HashSet<string>(((List<object>)Core.Modding.TomlLite.Parse(File.ReadAllText(Path.Combine(Packages(), file)))["taken"])
                .Select(n => CensusCatalog.Normalise((string)n)));

        [Test]
        public void NoNameGeneratedOverManySeedsIsInTheTakenListOfItsFile()
        {
            // The lists as the files ship them, read apart from the generator.
            CityNameCatalog catalog = Catalog();
            foreach ((string country, string file) in new[] { ("", Files[0]), ("PT", Files[1]), ("FR", Files[2]) })
            {
                HashSet<string> taken = Taken(file);
                for (uint seed = 0; seed < 5000; seed++)
                {
                    // The city's own name, and those its dice and neighbours get.
                    string name = catalog.Generate(country, seed, (int)(seed % 7));
                    Assert.That(taken.Contains(CensusCatalog.Normalise(name)), Is.False, name);
                }
            }

            HashSet<string> portugal = Taken(Files[1]);
            foreach (string name in CensusCatalog.MunicipalityNames)
            {
                Assert.That(portugal.Contains(CensusCatalog.Normalise(name)), Is.True, name + ": a municipality with census figures is in Portugal's list");
            }
        }

        [Test]
        public void ATakenNameIsNeverGiven()
        {
            var errors = new List<string>();
            CityNameStyle style = CityNameStyle.Parse("t", "patterns = [\"{a}\"]\ntaken = [\"Porto\"]\n[parts]\na = [\"Porto\", \"Faro\", \"Alva\", \"Brisa\"]\n", errors);
            Assert.That(errors, Is.Empty);
            var c = new CityNameCatalog();
            c.Add(style);
            for (uint seed = 0; seed < 50; seed++)
            {
                for (int i = 0; i < 4; i++) Assert.That(new[] { "Alva", "Brisa" }, Has.Member(c.Generate("", seed, i)));
                Assert.That(c.Generate("", seed, 0, new[] { "Alva" }), Is.EqualTo("Brisa"));
            }
        }

        [Test]
        public void ABrokenFileIsRefusedWithItsReason()
        {
            foreach (string text in new[] { "patterns = 3", "patterns = [\"{x}\"]", "patterns = [\"{x\"]\n[parts]\nx = [\"a\"]", "country = 3\npatterns = [\"a\"]", "[" })
            {
                var errors = new List<string>();
                Assert.That(CityNameStyle.Parse("bad", text, errors), Is.Null, text);
                Assert.That(errors, Is.Not.Empty, text);
            }
        }

        [Test]
        public void HostileTextIsCleaned()
        {
            Assert.That(CityNameCatalog.Clean("  Vila\u0000\n\t  Nova‮ ​"), Is.EqualTo("Vila Nova"));
            Assert.That(CityNameCatalog.Clean("\u0007‮"), Is.Empty);
            Assert.That(CityNameCatalog.Clean(null), Is.Empty);
            Assert.That(CityNameCatalog.Clean(new string('a', 500)).Length, Is.EqualTo(CityNameCatalog.MaxChars));
            string pairs = CityNameCatalog.Clean("a" + string.Concat(Enumerable.Repeat("🌳", 40)));
            Assert.That(char.IsHighSurrogate(pairs[pairs.Length - 1]), Is.False, "no half a character at the cut");
        }

        [Test]
        public void AnInventedMapsNeighboursAreNamedInTheRulesStyle()
        {
            CityNameCatalog before = CityNameCatalog.Current;
            string country = CityNameCatalog.RulesetCountry;
            try
            {
                CityNameCatalog.Current = Catalog();
                CityNameCatalog.RulesetCountry = "PT";
                TerritorySet territory = TerritorySet.Default(8000, 8000);
                for (uint seed = 1; seed < 40; seed++)
                {
                    NeighbourSet set = NeighbourSet.Seed(territory, seed);
                    var names = Enumerable.Range(2, 4).Select(n => set.Find((byte)n).Name).ToList();
                    Assert.That(names, Has.All.Not.Empty);
                    Assert.That(names.Distinct().Count(), Is.EqualTo(4));
                    Assert.That(names, Has.No.Member(CityNameCatalog.Current.Generate("PT", seed)), "not the city's own");
                    Assert.That(NeighbourSet.Seed(territory, seed).Find(3).Name, Is.EqualTo(names[1]));
                }
            }
            finally
            {
                CityNameCatalog.Current = before;
                CityNameCatalog.RulesetCountry = country;
            }
        }
    }
}
