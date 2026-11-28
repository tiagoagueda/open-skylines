using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Road and railway presets as package data (#77): the preset file format,
    /// the manifest's <c>roads</c> key and the base game's <c>core.roads</c>
    /// package. That the package matches the built-in presets exactly is
    /// checked in Unity (RoadPresetPackageTests).
    /// </summary>
    public class RoadPresetFileTests
    {
        static readonly string[] s_BaseIds =
        {
            "core.local-street", "core.local-street-parking", "core.one-way-street", "core.collector", "core.avenue",
            "core.rural-road", "core.country-lane", "core.motorway", "core.pedestrian-street", "core.narrow-street",
            "core.serviced-street", "core.wide-street", "core.tram-street", "core.trolleybus-avenue", "core.brt-avenue", "core.tram-track",
            "core.tram-track-ballast", "core.trunk-road", "core.expressway", "core.gravel-road", "core.dirt-track",
            "core.cycle-track", "core.footpath",
        };

        [TearDown]
        public void TearDown()
        {
            RailRules.Current = null;
            RailPresets.ResetToBuiltIn();
        }

        static (List<RoadPresetData> roads, List<RailCrossSection> rails, List<string> errors) Parse(string text)
        {
            var roads = new List<RoadPresetData>();
            var rails = new List<RailCrossSection>();
            var errors = new List<string>();
            RoadPresetFile.Parse("test.pack: roads.toml", text, roads, rails, errors);
            return (roads, rails, errors);
        }

        [Test]
        public void ReadsARoadPreset()
        {
            var (roads, rails, errors) = Parse(@"
[""test.boulevard""]
name = ""Boulevard""
class = ""arterial""
speed = 50
gauge = 1000
lanes = [
  ""sidewalk both 4 calcada"",
  ""driving backward 3.5"",
  ""shared-left-turn both 3"",
  ""light-rail forward 3.2 grass"",
]
supplements = [""water"", ""trees""]
overhead = [""tram""]
");
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Assert.That(rails, Is.Empty);
            RoadPresetData road = roads.Single();
            Assert.That(road.Id, Is.EqualTo("test.boulevard"));
            Assert.That(road.Name, Is.EqualTo("Boulevard"));
            Assert.That(road.Class, Is.EqualTo(RoadClass.Arterial));
            Assert.That(road.SpeedLimit, Is.EqualTo(50f * (1f / 3.6f)));
            Assert.That(road.TrackGaugeMm, Is.EqualTo(1000));
            Assert.That(road.Lanes.Select(l => l.Type), Is.EqualTo(new[] { LaneType.Sidewalk, LaneType.Driving, LaneType.SharedLeftTurn, LaneType.LightRail }));
            Assert.That(road.Lanes.Select(l => l.Direction), Is.EqualTo(new[] { LaneDirection.Both, LaneDirection.Backward, LaneDirection.Both, LaneDirection.Forward }));
            Assert.That(road.Lanes.Select(l => l.Width), Is.EqualTo(new[] { 4f, 3.5f, 3f, 3.2f }));
            Assert.That(road.Lanes.Select(l => l.Surface), Is.EqualTo(new Surface?[] { Surface.Calcada, null, null, Surface.Grass }));
            Assert.That(road.Supplements, Is.EqualTo(new[] { "water", "trees" }));
            Assert.That(road.Overhead, Is.EqualTo(new[] { "tram" }));
        }

        [Test]
        public void ReadsARailwayPreset()
        {
            var (roads, rails, errors) = Parse(@"
[""test.rail.heritage""]
network = ""rail""
name = ""Heritage line""
kind = ""heavy""
electrification = ""none""
speed = 60
clearance = 4.8
strips = [""cess 3"", ""track backward main 4 1000"", ""interspace 1.5"", ""track forward slow 4 1668+1435"", ""cess 3""]

[""test.rail.wired""]
network = ""rail""
kind = ""commuter""
electrification = ""overhead""
power = ""1.5kV DC""
speed = 100
strips = [""cess 4"", ""track both main 4.5 1435"", ""cess 4""]
");
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Assert.That(roads, Is.Empty);
            RailCrossSection heritage = rails[0];
            Assert.That(heritage.Id, Is.EqualTo("test.rail.heritage"));
            Assert.That(heritage.Kind, Is.EqualTo(RailKind.Heavy));
            Assert.That(heritage.Electrification, Is.EqualTo(Electrification.None));
            Assert.That(heritage.Power.IsNone, Is.True);
            Assert.That(heritage.Clearance, Is.EqualTo(4.8f));
            Assert.That(heritage.SpeedLimit, Is.EqualTo(60f * (1f / 3.6f)));
            Assert.That(heritage.Strips.Select(s => s.Type), Is.EqualTo(new[]
                { RailStripType.Cess, RailStripType.Track, RailStripType.Interspace, RailStripType.Track, RailStripType.Cess }));
            Assert.That(heritage.Strips[1], Is.EqualTo(new RailStrip(RailStripType.Track, 4f, TrackDirection.Backward, TrackRole.Main, 1000)));
            Assert.That(heritage.Strips[3], Is.EqualTo(new RailStrip(RailStripType.Track, 4f, TrackDirection.Forward, TrackRole.Slow, 1668, 1435)));

            RailCrossSection wired = rails[1];
            Assert.That(wired.Name, Is.EqualTo("test.rail.wired"), "the id stands in for a missing name");
            Assert.That(wired.Power, Is.EqualTo(PowerSystem.Dc1500V));

            // Registered like any railway preset, after the composed ones, until the next game.
            Assert.That(RailPresets.Register(heritage), Is.Empty);
            Assert.That(RailPresets.Ids.Last(), Is.EqualTo("test.rail.heritage"));
            Assert.That(RailPresets.Get("test.rail.heritage").GaugeMm, Is.EqualTo(1000));
            RailPresets.ResetToBuiltIn();
            Assert.That(RailPresets.Get("test.rail.heritage"), Is.Null);
        }

        [Test]
        public void ABrokenPresetIsLeftOutAndTheOthersKept()
        {
            var (roads, rails, errors) = Parse(@"
[""test.good""]
class = ""local""
speed = 30
lanes = [""driving backward 3"", ""driving forward 3""]

[""test.no-speed""]
class = ""local""
lanes = [""driving forward 3""]

[""test.bad-lane""]
class = ""local""
speed = 30
lanes = [""hovercraft forward 3""]

[""test.bad-width""]
class = ""local""
speed = 30
lanes = [""driving forward wide""]

[""test.bad-class""]
class = ""spaceway""
speed = 30
lanes = [""driving forward 3""]

[""test.bad-wire""]
class = ""local""
speed = 30
lanes = [""driving forward 3""]
overhead = [""laser""]

[""test.bad-network""]
network = ""canal""

[""test.rail.bad-track""]
network = ""rail""
kind = ""heavy""
speed = 80
strips = [""track forward 4 1435""]

[""Not An Id""]
class = ""local""
speed = 30
lanes = [""driving forward 3""]
");
            Assert.That(roads.Select(r => r.Id), Is.EqualTo(new[] { "test.good" }));
            Assert.That(rails, Is.Empty);
            Assert.That(errors.Count, Is.EqualTo(8), string.Join("\n", errors));
            Assert.That(errors.All(e => e.StartsWith("test.pack: roads.toml: ")), Is.True);
            StringAssert.Contains("\"speed\" is missing", errors[0]);
            StringAssert.Contains("lane type 'hovercraft' is not one of driving, parking, sidewalk", errors[1]);
            StringAssert.Contains("width 'wide'", errors[2]);
            StringAssert.Contains("class 'spaceway'", errors[3]);
            StringAssert.Contains("overhead 'laser'", errors[4]);
            StringAssert.Contains("network 'canal'", errors[5]);
            StringAssert.Contains("track <direction> <role> <width> <gauge mm>", errors[6]);
            StringAssert.Contains("Not An Id", errors[7]);

            var (_, _, broken) = Parse("[\"test.x\"\nspeed = 3\n");
            Assert.That(broken.Count, Is.EqualTo(1));
            var (_, _, loose) = Parse("speed = 3\n");
            StringAssert.Contains("give each preset its own", loose.Single());
        }

        [Test]
        public void ManifestListsPresetFilesAndTheyMakeATransportPackage()
        {
            ModManifest m = ModManifest.Parse("id = \"test.roads\"\nversion = \"1.0.0\"\nroads = [\"roads/a.toml\", \"roads/b.toml\"]\n");
            Assert.That(m.Roads, Is.EqualTo(new[] { "roads/a.toml", "roads/b.toml" }));
            Assert.That(ModCategories.Infer(m, new[] { "roads/a.toml" }, _ => null), Is.EqualTo(new[] { ModCategory.Transport }));
            Assert.That(ModManifest.Parse("id = \"test.roads\"\nversion = \"1.0.0\"\n").Roads, Is.Empty);
        }

        [Test]
        public void TheBasePackageHasEveryRoadPreset()
        {
            string folder = Path.Combine(PackagesFolder(), "core.roads");
            using ModPackage package = ModPackage.Open(folder);
            Assert.That(package.Manifest.Categories, Is.EqualTo(new[] { ModCategory.Transport }));
            Assert.That(package.Manifest.Roads, Is.EqualTo(new[] { "roads/presets.toml" }));

            var (roads, rails, errors) = Parse(package.ReadText("roads/presets.toml"));
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Assert.That(rails, Is.Empty, "railway presets are composed from the ruleset");
            Assert.That(roads.Select(r => r.Id), Is.EqualTo(s_BaseIds), "same ids, in the built-in order");

            RoadPresetData local = roads[0];
            Assert.That(local.Name, Is.EqualTo("Local street"));
            Assert.That(local.SpeedLimit, Is.EqualTo(50f * (1f / 3.6f)));
            Assert.That(local.Lanes.Sum(l => l.Width), Is.EqualTo(12f));
            Assert.That(roads.Single(r => r.Id == "core.avenue").Lanes.Count, Is.EqualTo(13));
            Assert.That(roads.Single(r => r.Id == "core.motorway").Class, Is.EqualTo(RoadClass.Motorway));
            Assert.That(roads.Single(r => r.Id == "core.serviced-street").Supplements, Is.EqualTo(new[] { "water", "sewer", "storm", "low-voltage", "fibre" }));
            Assert.That(roads.Single(r => r.Id == "core.tram-street").Supplements, Is.EqualTo(new[] { "tram" }));
            Assert.That(roads.Single(r => r.Id == "core.trolleybus-avenue").Supplements, Is.EqualTo(new[] { "trolleybus" }));
            Assert.That(roads.Single(r => r.Id == "core.tram-track").Overhead, Is.EqualTo(new[] { "tram" }));
            Assert.That(roads.Single(r => r.Id == "core.footpath").Lanes.All(l => l.Surface == Surface.Gravel), Is.True);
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
    }
}
