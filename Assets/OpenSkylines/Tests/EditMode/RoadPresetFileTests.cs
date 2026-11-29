using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Transport;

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

        const string MarkedStreet = @"
[""test.marked""]
name = ""Marked \""high\"" street""
class = ""collector""
speed = 40
lanes = [
  ""sidewalk both 3 calcada"",
  ""parking backward 4.8"",
  ""driving backward 3.25"",
  ""driving forward 3.25 setts turns=u-turn+left"",
  ""bus forward 3.5 turns=straight+right"",
  ""biking forward 1.75 turns=slight-right"",
  ""parking forward 5"",
  ""sidewalk both 3"",
]
parking = ""angled""
bays = [""disabled 2"", ""ev-charging 3"", ""loading 1""]
charger = ""dc-fast""
";

        [Test]
        public void ReadsTurnMarkingsAndKerbParking()
        {
            var (roads, _, errors) = Parse(MarkedStreet);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            RoadPresetData road = roads.Single();
            Assert.That(road.Name, Is.EqualTo("Marked \"high\" street"));
            Assert.That(road.Lanes.Select(l => l.Turns), Is.EqualTo(new[]
            {
                TurnMask.None, TurnMask.None, TurnMask.None, TurnMask.UTurn | TurnMask.Left,
                TurnMask.Straight | TurnMask.Right, TurnMask.SlightRight, TurnMask.None, TurnMask.None,
            }));
            Assert.That(road.Lanes[3].Surface, Is.EqualTo(Surface.Setts), "a surface and markings together");
            Assert.That(road.Kerb.Layout, Is.EqualTo(ParkingLayout.Angled));
            Assert.That(road.Kerb.Disabled, Is.EqualTo(2));
            Assert.That(road.Kerb.EvCharging, Is.EqualTo(3));
            Assert.That(road.Kerb.Loading, Is.EqualTo(1));
            Assert.That(road.Kerb.Taxi + road.Kerb.Police + road.Kerb.Ambulance, Is.EqualTo(0));
            Assert.That(road.Kerb.Charger, Is.EqualTo(ChargerKind.DcFast));

            // Without the keys: no markings, parallel bays and none reserved.
            var (plain, _, plainErrors) = Parse("[\"test.plain\"]\nclass = \"local\"\nspeed = 30\nlanes = [\"parking forward 2.2\", \"driving forward 3\"]\n");
            Assert.That(plainErrors, Is.Empty);
            Assert.That(plain.Single().Kerb, Is.EqualTo(default(KerbParking)));
            Assert.That(plain.Single().Lanes.All(l => l.Turns == TurnMask.None), Is.True);

            // Kerb parking on strips the "parking" supplement adds.
            var (supplied, _, suppliedErrors) = Parse(
                "[\"test.supplied\"]\nclass = \"local\"\nspeed = 30\nlanes = [\"driving forward 3\"]\nsupplements = [\"parking\"]\nparking = \"perpendicular\"\n");
            Assert.That(suppliedErrors, Is.Empty, string.Join("\n", suppliedErrors));
            Assert.That(supplied.Single().Kerb.Layout, Is.EqualTo(ParkingLayout.Perpendicular));
        }

        [Test]
        public void BadTurnMarkingsAndKerbParkingAreRefused()
        {
            string Road(string id, string lanes, string extra = "") =>
                $"[\"test.{id}\"]\nclass = \"local\"\nspeed = 30\nlanes = [{lanes}]\n{extra}\n";

            var (roads, _, errors) = Parse(
                Road("good", "\"driving forward 3 turns=left\"") +
                Road("bad-turn", "\"driving forward 3 turns=sideways\"") +
                Road("twice", "\"driving forward 3 turns=left+left\"") +
                Road("empty", "\"driving forward 3 turns=\"") +
                Road("none", "\"driving forward 3 turns=none\"") +
                Road("on-sidewalk", "\"sidewalk both 3 turns=left\"") +
                Road("both-ways", "\"biking both 2 turns=left\"") +
                Road("turns-twice", "\"driving forward 3 turns=left turns=right\"") +
                Road("surface-after", "\"driving forward 3 turns=left setts\"") +
                Road("too-many", "\"driving forward 3 setts turns=left extra\"") +
                Road("no-strip", "\"driving forward 3\"", "parking = \"angled\"") +
                Road("shallow", "\"parking forward 2.2\", \"driving forward 3\"", "parking = \"angled\"") +
                Road("bad-layout", "\"parking forward 5\"", "parking = \"diagonal\"") +
                Road("bad-use", "\"parking forward 2.2\"", "bays = [\"valet 1\"]") +
                Road("general", "\"parking forward 2.2\"", "bays = [\"general 4\"]") +
                Road("use-twice", "\"parking forward 2.2\"", "bays = [\"taxi 1\", \"taxi 2\"]") +
                Road("zero", "\"parking forward 2.2\"", "bays = [\"taxi 0\"]") +
                Road("over", "\"parking forward 2.2\"", "bays = [\"taxi 21\"]") +
                Road("huge", "\"parking forward 2.2\"", "bays = [\"taxi 99999999999\"]") +
                Road("bays-shape", "\"parking forward 2.2\"", "bays = [\"taxi\"]") +
                Road("charger-alone", "\"parking forward 2.2\"", "charger = \"dc-fast\"") +
                Road("bad-charger", "\"parking forward 2.2\"", "bays = [\"ev-charging 1\"]\ncharger = \"nuclear\"") +
                Road("many-bays", "\"parking forward 2.2\"",
                    "bays = [\"taxi 1\", \"police 1\", \"loading 1\", \"disabled 1\", \"ambulance 1\", \"ev-charging 1\", \"taxi 1\"]"));
            Assert.That(roads.Select(r => r.Id), Is.EqualTo(new[] { "test.good" }));
            string[] expected =
            {
                "turn 'sideways'", "turn 'left' in", "turn '' in", "turn 'none' in", "only driving, bus and biking lanes",
                "need a lane that runs one way", "gives turns twice", "should read", "should read",
                "needs a parking strip", "too shallow for angled bays (4.8 m)", "parking 'diagonal'", "bay use 'valet'",
                "general bays", "listed twice", "1 to 20 bays", "1 to 20 bays", "1 to 20 bays", "<use> <bays per 100 m>",
                "\"charger\" needs ev-charging bays", "charger 'nuclear'", "at most 6 uses",
            };
            Assert.That(errors.Count, Is.EqualTo(expected.Length), string.Join("\n", errors));
            for (int i = 0; i < expected.Length; i++)
            {
                StringAssert.Contains(expected[i], errors[i]);
            }
        }

        static void AssertSameRoads(List<RoadPresetData> actual, List<RoadPresetData> expected)
        {
            Assert.That(actual.Select(r => r.Id), Is.EqualTo(expected.Select(r => r.Id)));
            for (int i = 0; i < expected.Count; i++)
            {
                RoadPresetData a = actual[i], e = expected[i];
                Assert.That(a.Name, Is.EqualTo(e.Name), e.Id);
                Assert.That(a.Class, Is.EqualTo(e.Class), e.Id);
                Assert.That(a.SpeedLimit, Is.EqualTo(e.SpeedLimit), e.Id);
                Assert.That(a.TrackGaugeMm, Is.EqualTo(e.TrackGaugeMm), e.Id);
                Assert.That(a.Lanes, Is.EqualTo(e.Lanes), e.Id);
                Assert.That(a.Supplements, Is.EqualTo(e.Supplements), e.Id);
                Assert.That(a.Overhead, Is.EqualTo(e.Overhead), e.Id);
                Assert.That(a.Starter, Is.EqualTo(e.Starter), e.Id);
                Assert.That(a.Kerb, Is.EqualTo(e.Kerb), e.Id);
            }
        }

        [Test]
        public void WritesWhatItReads()
        {
            const string rails = @"
[""test.rail.dual""]
network = ""rail""
name = ""Dual gauge""
kind = ""commuter""
electrification = ""overhead""
power = ""1.5kV DC""
speed = 100
clearance = 4.8
strips = [""cess 3"", ""track backward main 4 1000"", ""interspace 1.5"", ""track forward slow 4.25 1668+1435"", ""cess 3""]
";
            var (roads, railPresets, errors) = Parse(MarkedStreet + @"
[""test.tram""]
class = ""local""
speed = 47.5
gauge = 1000
lanes = [""light-rail forward 3.2 grass"", ""light-rail backward 3.2 grass""]
overhead = [""tram""]
" + rails);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            string written = RoadPresetFile.Write(roads, railPresets);
            StringAssert.Contains("\"driving forward 3.25 setts turns=u-turn+left\"", written);
            StringAssert.Contains("parking = \"angled\"", written);
            StringAssert.Contains("\"ev-charging 3\"", written);
            StringAssert.Contains("charger = \"dc-fast\"", written);

            var (again, railsAgain, againErrors) = Parse(written);
            Assert.That(againErrors, Is.Empty, written + "\n" + string.Join("\n", againErrors));
            AssertSameRoads(again, roads);
            Assert.That(railsAgain.Count, Is.EqualTo(1));
            Assert.That(railsAgain[0].Name, Is.EqualTo("Dual gauge"));
            Assert.That(railsAgain[0].Kind, Is.EqualTo(railPresets[0].Kind));
            Assert.That(railsAgain[0].Electrification, Is.EqualTo(railPresets[0].Electrification));
            Assert.That(railsAgain[0].Power, Is.EqualTo(PowerSystem.Dc1500V));
            Assert.That(railsAgain[0].SpeedLimit, Is.EqualTo(railPresets[0].SpeedLimit));
            Assert.That(railsAgain[0].Clearance, Is.EqualTo(4.8f));
            Assert.That(railsAgain[0].Strips, Is.EqualTo(railPresets[0].Strips));
            Assert.That(RoadPresetFile.Write(again, railsAgain), Is.EqualTo(written), "writing is stable");

            // Every base preset survives the trip too.
            using ModPackage package = ModPackage.Open(Path.Combine(PackagesFolder(), "core.roads"));
            var (core, _, coreErrors) = Parse(package.ReadText("roads/presets.toml"));
            Assert.That(coreErrors, Is.Empty);
            var (coreAgain, _, coreAgainErrors) = Parse(RoadPresetFile.Write(core));
            Assert.That(coreAgainErrors, Is.Empty, string.Join("\n", coreAgainErrors));
            AssertSameRoads(coreAgain, core);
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
            Assert.That(roads.Where(r => r.Starter.Count > 0).Select(r => r.Id),
                Is.EqualTo(new[] { "core.local-street", "core.local-street-parking", "core.one-way-street", "core.narrow-street" }),
                "the plain town streets carry power and water when picked (#638)");
            Assert.That(roads.Where(r => r.Starter.Count > 0).All(r => r.Starter.SequenceEqual(new[] { "water", "low-voltage" }) && r.Supplements.Count == 0),
                Is.True, "and the presets themselves stay bare");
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
