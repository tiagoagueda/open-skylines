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
    /// The base game's railway infrastructure (core.europe-railways, generated
    /// by Tools/assets/europe_railways.py): every model reads and passes the
    /// asset checks with no errors or warnings, structures over the track
    /// clear electrified lines, the level crossing has its barriers, and the
    /// package packs into an .osmod that reads back.
    /// </summary>
    public class EuropeRailwaysPackTests
    {
        const string Railways = "core.europe-railways";

        static string PackageFolder(string id = Railways)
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

            Assert.Fail($"{id} not found; run python3 Tools/assets/europe_railways.py");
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
                Assert.That(package.Id, Is.EqualTo(Railways));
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
        public void StructuresClearTheTracksAndTheWires()
        {
            Dictionary<string, AssetDefinition> a = Assets();
            foreach (string id in new[] { "train-depot", "goods-shed", "signal-box", "freight-sidings", "buffer-stop", "level-crossing", "rail-signal", "shunting-signal", "signal-gantry", "footbridge" })
            {
                Assert.That(a.ContainsKey(id), Is.True, id);
            }

            // Rail head 0.5 m up, 6.5 m clear under anything over an electrified track.
            Assert.That(a["footbridge"].HeightMetres, Is.GreaterThan(0.5 + 6.5 + 1.0), "deck, sides and roof above the clearance");
            Assert.That(a["signal-gantry"].HeightMetres, Is.GreaterThan(0.5 + 6.5), "the gantry over the wires");
            Assert.That(a["signal-gantry"].DepthMetres, Is.GreaterThan(4.5 + 3.0), "spans two tracks 4.5 m apart");
            Assert.That(a["train-depot"].WidthMetres, Is.GreaterThanOrEqualTo(120.0), "a four-car unit under cover");
            Assert.That(a["freight-sidings"].WidthMetres, Is.GreaterThanOrEqualTo(100.0), "holds a few wagons on each road");
            Assert.That(a["rail-signal"].HeightMetres, Is.InRange(4.0, 7.0));
            Assert.That(a["shunting-signal"].HeightMetres, Is.LessThan(1.2), "a dwarf signal");
        }

        [Test]
        public void TheLevelCrossingHasTwoHalfBarriers()
        {
            Assert.That(Nodes("level-crossing").Count(n => n == "barrier"), Is.EqualTo(2));
            // Each barrier sits in its post's node, both declared, so the game's level crossings can draw a post and move its arm on their own roads.
            Assert.That(Nodes("level-crossing").Count(n => n == "crossing-post"), Is.EqualTo(2));
            AssetAnimation animation = Assets()["level-crossing"].Animation;
            Assert.That(animation, Is.Not.Null);
            Assert.That(animation.TryGetPart("crossing-post", out _), Is.True);
            Assert.That(animation.TryGetPart("barrier", out _), Is.True);
            Assert.That(Nodes("train-depot").Count, Is.EqualTo(1), "a shed does not move");
        }

        [Test]
        public void ThePackageGoesIntoAnOsmodThatReadsBack()
        {
            string temp = Path.Combine(Path.GetTempPath(), "osmod-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                string output = Path.Combine(temp, $"{Railways}-1.0.0.osmod");
                ModPackage.Pack(PackageFolder(), output);
                using ModPackage packed = ModPackage.Open(output);
                Assert.That(packed.Id, Is.EqualTo(Railways));
                Assert.That(ReadAssets(packed).Count, Is.EqualTo(10));
            }
            finally
            {
                Directory.Delete(temp, true);
            }
        }
    }
}
