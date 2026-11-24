using System;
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
    /// The base game's waste facilities and bins (core.europe-waste, generated
    /// by Tools/assets/europe_waste.py): every model reads, passes the asset
    /// checks with no errors or warnings, the facilities are services with
    /// staff on plots of a believable size, the bins have the size of the real
    /// thing, and the package packs into an .osmod that reads back.
    /// </summary>
    public class EuropeWastePackTests
    {
        const string Waste = "core.europe-waste";

        static readonly string[] Facilities =
        {
            "landfill", "recycling-centre", "materials-recovery-facility", "transfer-station", "composting-site", "refuse-depot",
        };

        static readonly string[] Bins =
        {
            "recycling-point", "underground-containers", "wheelie-bin", "communal-bin", "litter-bin-dual", "clothes-bank", "hooklift-container",
        };

        static string PackageFolder()
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    string candidate = Path.Combine(d, "Assets", "StreamingAssets", "Packages", Waste);
                    if (Directory.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }

            Assert.Fail($"{Waste} not found; run python3 Tools/assets/europe_waste.py");
            return null;
        }

        static List<AssetDefinition> ReadAssets(ModPackage package)
        {
            var errors = new List<string>();
            List<AssetDefinition> assets = AssetDefinition.ReadAll(package, errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            return assets;
        }

        static Dictionary<string, AssetDefinition> Assets()
        {
            using ModPackage package = ModPackage.Open(PackageFolder());
            return ReadAssets(package).ToDictionary(a => a.Id);
        }

        [Test]
        public void EveryModelPassesTheChecksWithoutWarnings()
        {
            var problems = new List<string>();
            using (ModPackage package = ModPackage.Open(PackageFolder()))
            {
                Assert.That(package.Id, Is.EqualTo(Waste));
                Assert.That(package.Manifest.Kind & ModKind.Assets, Is.EqualTo(ModKind.Assets));
                foreach (AssetDefinition asset in ReadAssets(package))
                {
                    string path = $"{AssetDefinition.Folder}/{asset.Id}/{asset.Model}";
                    Assert.That(package.Exists(path), Is.True, $"{asset.Id}: {path} is missing");
                    GltfInfo model = GltfInfo.Read(package.ReadBytes(path));
                    problems.AddRange(AssetChecks.Run(asset, model).Where(c => c.Severity != CheckSeverity.Info).Select(c => $"{asset.Id}: {c}"));
                    Assert.That(asset.Name, Is.Not.EqualTo(asset.Id), $"{asset.Id} needs an en-GB name");
                    Assert.That(asset.Description, Is.Not.Empty, $"{asset.Id} needs a description");
                    Assert.That(asset.Zones, Is.Empty, $"{asset.Id} is built by the waste service, not grown in a zone");
                    Assert.That(LucideIcons.Shapes.ContainsKey(asset.Icon), Is.True, $"{asset.Id}: the game has no pictogram '{asset.Icon}'");
                }
            }

            Assert.That(problems, Is.Empty, string.Join("\n", problems));
        }

        [Test]
        public void ThePackHasTheFacilitiesAndTheBins()
        {
            Dictionary<string, AssetDefinition> a = Assets();
            Assert.That(a.Keys, Is.EquivalentTo(Facilities.Concat(Bins)));
            foreach (string id in Facilities)
            {
                Assert.That(a[id].Type, Is.EqualTo(BuildingType.Service), $"{id} is run by the waste service");
                Assert.That(a[id].Jobs, Is.GreaterThan(0), $"{id} has staff");
            }

            foreach (string id in Bins)
            {
                Assert.That(a[id].Type, Is.EqualTo(BuildingType.Prop), $"{id} stands in the street");
            }
        }

        [Test]
        public void FacilitiesAndBinsAreTrueToSize()
        {
            Dictionary<string, AssetDefinition> a = Assets();

            // Sites, in metres across their plot.
            Assert.That(a["landfill"].WidthMetres * a["landfill"].DepthMetres, Is.GreaterThan(Facilities.Where(f => f != "landfill").Max(f => a[f].WidthMetres * a[f].DepthMetres)), "the landfill is the largest site");
            Assert.That(a["materials-recovery-facility"].HeightMetres, Is.InRange(10.0, 16.0), "a sorting shed lorries tip inside");
            Assert.That(a["transfer-station"].HeightMetres, Is.InRange(10.0, 16.0), "a tipping hall a lorry can raise its body in");
            Assert.That(a["refuse-depot"].Jobs, Is.GreaterThan(a["recycling-centre"].Jobs), "the depot holds the collection crews");
            Assert.That(a["landfill"].UndergroundDepthMetres, Is.GreaterThanOrEqualTo(8.0), "its cells are dug into the ground");

            // Bins, from European standards (EN 840 for wheeled bins).
            Assert.That(a["wheelie-bin"].WidthMetres, Is.InRange(0.55, 0.65), "240 l: 0.58 m wide");
            Assert.That(a["wheelie-bin"].DepthMetres, Is.InRange(0.70, 0.85), "and 0.74 m deep");
            Assert.That(a["wheelie-bin"].HeightMetres, Is.InRange(1.0, 1.12), "and 1.07 m high");
            Assert.That(a["communal-bin"].WidthMetres, Is.InRange(1.2, 1.4), "1100 l: 1.37 m wide");
            Assert.That(a["communal-bin"].HeightMetres, Is.InRange(1.3, 1.5));
            Assert.That(a["recycling-point"].WidthMetres, Is.InRange(6.5, 8.0), "four containers side by side");
            Assert.That(a["hooklift-container"].DepthMetres, Is.InRange(6.0, 7.5), "a 30 m³ hooklift container");
            Assert.That(a["underground-containers"].UndergroundDepthMetres, Is.GreaterThanOrEqualTo(2.5), "the containers sit in pits below the street");
            Assert.That(a["underground-containers"].HeightMetres, Is.LessThan(1.3), "only the inlet columns show");
        }

        [Test]
        public void ThePackageGoesIntoAnOsmodThatReadsBack()
        {
            string temp = Path.Combine(Path.GetTempPath(), "osmod-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                string output = Path.Combine(temp, $"{Waste}-1.0.0.osmod");
                ModPackage.Pack(PackageFolder(), output);
                using ModPackage packed = ModPackage.Open(output);
                Assert.That(packed.Id, Is.EqualTo(Waste));
                Assert.That(ReadAssets(packed).Count, Is.EqualTo(Facilities.Length + Bins.Length));
            }
            finally
            {
                Directory.Delete(temp, true);
            }
        }
    }
}
