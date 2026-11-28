using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The base game's airport infrastructure (core.europe-airports, generated
    /// by Tools/assets/europe_airports.py): every model reads and passes the
    /// asset checks with no errors or warnings, terminals, the hangar and the
    /// ground pieces are sized for the aircraft of core.europe-vehicles, the
    /// moving parts are there, and the package packs into an .osmod that reads back.
    /// </summary>
    public class EuropeAirportsPackTests
    {
        const string Airports = "core.europe-airports";

        static string PackageFolder(string id = Airports)
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    string candidate = Path.Combine(d, "Assets", "StreamingAssets", "Packages", id);
                    if (Directory.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }

            Assert.Fail($"{id} not found; run python3 Tools/assets/europe_airports.py");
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

        static IReadOnlyList<string> Nodes(string id) =>
            GltfInfo.ReadFile(Path.Combine(PackageFolder(), "assets", id, "model.glb")).NodeNames;

        [Test]
        public void EveryModelPassesTheChecksWithoutWarnings()
        {
            var problems = new List<string>();
            using (ModPackage package = ModPackage.Open(PackageFolder()))
            {
                Assert.That(package.Id, Is.EqualTo(Airports));
                Assert.That(package.Manifest.Kind & ModKind.Assets, Is.EqualTo(ModKind.Assets));
                foreach (AssetDefinition asset in ReadAssets(package))
                {
                    string path = $"{AssetDefinition.Folder}/{asset.Id}/{asset.Model}";
                    Assert.That(package.Exists(path), Is.True, $"{asset.Id}: {path} is missing");
                    GltfInfo model = GltfInfo.Read(package.ReadBytes(path));
                    problems.AddRange(AssetChecks.Run(asset, model).Where(c => c.Severity != CheckSeverity.Info).Select(c => $"{asset.Id}: {c}"));
                    Assert.That(asset.Name, Is.Not.EqualTo(asset.Id), $"{asset.Id} needs an en-GB name");
                    Assert.That(asset.Description, Is.Not.Empty, $"{asset.Id} needs a description");
                    Assert.That(OpenSkylines.UI.LucideIcons.Shapes.ContainsKey(asset.Icon), Is.True, $"{asset.Id}: the game has no pictogram '{asset.Icon}'");
                }
            }

            Assert.That(problems, Is.Empty, string.Join("\n", problems));
        }

        [Test]
        public void TerminalsHangarAndPavementsFitTheAircraft()
        {
            Dictionary<string, AssetDefinition> a = Assets();
            foreach (string id in new[] { "terminal-small", "terminal-large", "hangar", "control-tower", "airport-fire-station", "jet-bridge", "windsock", "airship-mast", "airship-hangar", "aircraft-stand", "taxiway-section", "runway-section", "runway-threshold" })
            {
                Assert.That(a.ContainsKey(id), Is.True, id);
            }

            Assert.That(a["terminal-large"].WidthMetres, Is.GreaterThanOrEqualTo(6 * 40.0), "six code C gates 40 m apart");
            Assert.That(a["aircraft-stand"].WidthMetres, Is.GreaterThan(35.8 + 7.0), "a narrow-body's 35.8 m span and its wingtip clearance");
            Assert.That(a["aircraft-stand"].DepthMetres, Is.GreaterThan(38.6 + 7.0), "and its 38.6 m length");
            Assert.That(a["hangar"].HeightMetres, Is.GreaterThan(11.8 + 4.0), "a narrow-body's tail clears the door with room to spare");
            Assert.That(a["runway-section"].DepthMetres, Is.GreaterThanOrEqualTo(45.0), "a 45 m runway");
            Assert.That(a["taxiway-section"].DepthMetres, Is.GreaterThanOrEqualTo(23.0), "a 23 m taxiway");
            Assert.That(a["control-tower"].HeightMetres, Is.InRange(30, 60));
            Assert.That(a["terminal-large"].Jobs, Is.GreaterThan(a["terminal-small"].Jobs));

            // The tourist airship (core.europe-vehicles/airship: 76.7 m long, 21.8 m wide, 17.5 m tall) fits its hangar,
            // and the mast's head is where AirTourView moors its nose (12 m up).
            Assert.That(a["airship-hangar"].DepthMetres, Is.InRange(80, 100));
            Assert.That(a["airship-hangar"].WidthMetres, Is.GreaterThan(21.8 + 4.0));
            Assert.That(a["airship-hangar"].HeightMetres, Is.InRange(17.5 + 3.0, 30));
            Assert.That(a["airship-mast"].HeightMetres, Is.InRange(12, 15));
            Assert.That(a["airship-mast"].Type, Is.EqualTo(BuildingType.Prop));
        }

        [Test]
        public void TheHangarJetBridgeAndWindsockMove()
        {
            Assert.That(Nodes("hangar").Count(n => n == "door-x"), Is.EqualTo(2), "two leaves slide left");
            Assert.That(Nodes("hangar").Count(n => n == "door+x"), Is.EqualTo(2), "and two right");
            Assert.That(Nodes("jet-bridge"), Does.Contain("slew"));
            Assert.That(Nodes("windsock"), Does.Contain("vane"));
        }

        [Test]
        public void ThePackageGoesIntoAnOsmodThatReadsBack()
        {
            string temp = Path.Combine(Path.GetTempPath(), "osmod-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                string output = Path.Combine(temp, $"{Airports}-1.0.0.osmod");
                ModPackage.Pack(PackageFolder(), output);
                using ModPackage packed = ModPackage.Open(output);
                Assert.That(packed.Id, Is.EqualTo(Airports));
                Assert.That(ReadAssets(packed).Count, Is.EqualTo(14), "the passenger heliport (#425) among them");
            }
            finally
            {
                Directory.Delete(temp, true);
            }
        }
    }
}
