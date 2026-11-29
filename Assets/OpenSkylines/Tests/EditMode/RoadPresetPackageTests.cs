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
    /// Road presets loaded from packages (#77): the base game's core.roads
    /// package gives exactly the built-in presets, and a mod adds or replaces
    /// road and railway presets until the next game. The file format itself is
    /// tested in .NET (RoadPresetFileTests).
    /// </summary>
    public class RoadPresetPackageTests
    {
        [TearDown]
        public void TearDown()
        {
            RoadPresets.ResetToBuiltIn();
            RailPresets.ResetToBuiltIn();
        }

        static ModPackage CoreRoads() => ModPackage.Open(Path.Combine(ModPaths.BasePackagesFolder, "core.roads"));

        static void AssertSame(CrossSection actual, CrossSection expected)
        {
            Assert.That(actual.Id, Is.EqualTo(expected.Id));
            Assert.That(actual.Name, Is.EqualTo(expected.Name), expected.Id);
            Assert.That(actual.Class, Is.EqualTo(expected.Class), expected.Id);
            Assert.That(actual.SpeedLimit, Is.EqualTo(expected.SpeedLimit).Within(1e-5f), expected.Id);
            Assert.That(actual.Lanes, Is.EqualTo(expected.Lanes), expected.Id);
            Assert.That(actual.Modules, Is.EqualTo(expected.Modules), expected.Id);
            Assert.That(actual.Overhead, Is.EqualTo(expected.Overhead), expected.Id);
            Assert.That(actual.Kerb, Is.EqualTo(expected.Kerb), expected.Id);
            Assert.That(actual.TrackGaugeMm, Is.EqualTo(expected.TrackGaugeMm), expected.Id);
            Assert.That(actual.ToString(), Is.EqualTo(expected.ToString()), expected.Id);
        }

        [Test]
        public void TheBasePackageGivesExactlyTheBuiltInPresets()
        {
            List<CrossSection> builtIn = RoadPresets.BuiltIn().ToList();
            using ModPackage package = CoreRoads();
            var roads = new List<RoadPresetData>();
            var rails = new List<RailCrossSection>();
            var errors = new List<string>();
            RoadPresetFile.Parse("core.roads", package.ReadText("roads/presets.toml"), roads, rails, errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Assert.That(roads.Select(r => r.Id), Is.EqualTo(builtIn.Select(b => b.Id)));
            for (int i = 0; i < roads.Count; i++)
            {
                var problems = new List<string>();
                CrossSection section = RoadPresetLoader.ToCrossSection(roads[i], problems);
                Assert.That(problems, Is.Empty, roads[i].Id);
                AssertSame(section, builtIn[i]);
            }
        }

        [Test]
        public void LoadingTheBasePackageKeepsEveryPresetIdInOrder()
        {
            List<string> before = RoadPresets.Ids.ToList();
            int railCount = RailPresets.Ids.Count;
            using ModPackage package = CoreRoads();
            var errors = new List<string>();
            Assert.That(RoadPresetLoader.Load(new[] { package }, errors), Is.EqualTo(before.Count));
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Assert.That(RoadPresets.Ids, Is.EqualTo(before));
            Assert.That(RailPresets.Ids.Count, Is.EqualTo(railCount));
            foreach (CrossSection expected in RoadPresets.BuiltIn())
            {
                CrossSection loaded = RoadPresets.Get(expected.Id);
                Assert.That(loaded.ToString(), Is.EqualTo(expected.ToString()), expected.Id);
                Assert.That(loaded.Modules, Is.EqualTo(expected.Modules), expected.Id);
            }
        }

        [Test]
        public void TownStreetsCarryWaterAndPowerOnlyWhenPicked()
        {
            using ModPackage package = CoreRoads();
            var errors = new List<string>();
            RoadPresetLoader.Load(new[] { package }, errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            foreach (string id in RoadPresets.Ids)
            {
                Assert.That(RoadPresets.StarterLines(id), Is.EqualTo(RoadPresets.BuiltInStarter(id)), id);
            }

            CrossSection bare = RoadPresets.Get(RoadPresets.LocalStreet);
            Assert.That(bare.Modules, Is.Empty, "older saves, imports and test cities read the bare preset");
            CrossSection picked = RoadPresets.WithStarterLines(bare);
            Assert.That(RoadSupplements.Has(picked, RoadSupplement.WaterMain), Is.True);
            Assert.That(RoadSupplements.Has(picked, RoadSupplement.LowVoltage), Is.True);
            Assert.That(picked.Modules.Count, Is.EqualTo(2));
            Assert.That(bare.Modules, Is.Empty, "a copy");
            Assert.That(RoadPresets.WithoutStarterLines(picked).Modules, Is.Empty);

            CrossSection waterOnly = RoadPresets.WithStarterLines(bare, line => line == RoadSupplement.WaterMain);
            Assert.That(waterOnly.Modules.Count, Is.EqualTo(1), "a locked or state-owned utility is left out");
            Assert.That(RoadPresets.WithStarterLines(RoadPresets.Get(RoadPresets.Motorway)).Modules, Is.Empty);

            // A package that replaces a preset without the key gets bare streets.
            Assert.That(RoadPresetLoader.Register("test.roads", "[\"core.local-street\"]\nclass = \"local\"\nspeed = 50\nlanes = [\"driving backward 3\", \"driving forward 3\"]\n", errors),
                Is.EqualTo(1), string.Join("\n", errors));
            Assert.That(RoadPresets.StarterLines(RoadPresets.LocalStreet), Is.Empty);
            Assert.That(RoadPresetLoader.Register("test.roads", "[\"test.odd\"]\nclass = \"local\"\nspeed = 50\nlanes = [\"driving backward 3\", \"driving forward 3\"]\nstarter = [\"trees\"]\n", errors),
                Is.EqualTo(0), "starter names utility lines only");
        }

        [Test]
        public void AModAddsAndReplacesPresetsUntilTheNextGame()
        {
            using ModPackage core = CoreRoads();
            using ModPackage mod = ModPackage.FromMemory("id = \"test.roads\"\nversion = \"1.0.0\"\nroads = [\"roads.toml\"]\n",
                new Dictionary<string, string>
                {
                    ["roads.toml"] = @"
[""test.boulevard""]
name = ""Boulevard""
class = ""arterial""
speed = 50
lanes = [""sidewalk both 4 calcada"", ""driving backward 3.5"", ""median both 2"", ""driving forward 3.5"", ""sidewalk both 4 calcada""]
supplements = [""water"", ""trolleybus""]

[""core.footpath""]
name = ""Footpath""
class = ""footway""
speed = 6
lanes = [""sidewalk both 1.5 pavers"", ""sidewalk both 1.5 pavers""]

[""test.rail.heritage""]
network = ""rail""
kind = ""heavy""
speed = 60
strips = [""cess 3"", ""track both main 4 1000"", ""cess 3""]

[""test.broken""]
class = ""local""
speed = 30
lanes = [""driving both 3""]
",
                });

            var errors = new List<string>();
            Assert.That(RoadPresetLoader.Load(new[] { core, mod }, errors), Is.EqualTo(23 + 3)); // 23 base presets with the median-busway avenue (#421)
            Assert.That(errors.Single(), Does.StartWith("test.roads: roads.toml: test.broken: "));
            Assert.That(RoadPresets.Ids.Last(), Is.EqualTo("test.boulevard"));
            Assert.That(RoadPresets.Get("test.broken"), Is.Null);

            CrossSection boulevard = RoadPresets.Get("test.boulevard");
            Assert.That(boulevard.TotalWidth, Is.EqualTo(17f));
            Assert.That(RoadSupplements.Has(boulevard, RoadSupplement.WaterMain), Is.True);
            Assert.That(boulevard.Overhead, Is.EqualTo(OverheadWires.Trolleybus));
            Assert.That(RoadPresets.Get(RoadPresets.Footpath).TotalWidth, Is.EqualTo(3f), "the later package wins");
            Assert.That(RoadPresets.Get("test.rail.heritage").TrackGaugeMm, Is.EqualTo(1000), "railway presets are found as cross-sections too");
            Assert.That(RoadPresets.Get("test.rail.heritage").Network, Is.EqualTo(TrackNetwork.Rail));

            // The next game without the mod forgets it.
            Assert.That(RoadPresetLoader.Load(new[] { core }, errors), Is.EqualTo(23));
            Assert.That(RoadPresets.Get("test.boulevard"), Is.Null);
            Assert.That(RailPresets.Get("test.rail.heritage"), Is.Null);
            Assert.That(RoadPresets.Get(RoadPresets.Footpath).TotalWidth, Is.EqualTo(2.4f).Within(1e-5f));
        }

        [Test]
        public void TurnMarkingsAndKerbParkingReachTheCrossSection()
        {
            var errors = new List<string>();
            Assert.That(RoadPresetLoader.Register("test.roads: roads.toml", @"
[""test.marked""]
class = ""collector""
speed = 40
lanes = [""sidewalk both 3"", ""driving backward 3.25"", ""driving forward 3.25 turns=left"", ""driving forward 3.25 turns=straight+right"", ""parking forward 4.8"", ""sidewalk both 3""]
parking = ""angled""
bays = [""taxi 2"", ""ev-charging 1""]
charger = ""dc-high""

[""test.supplied""]
class = ""local""
speed = 30
lanes = [""sidewalk both 2.5"", ""driving backward 3.25"", ""driving forward 3.25"", ""sidewalk both 2.5""]
supplements = [""parking""]
parking = ""perpendicular""
", errors), Is.EqualTo(2), string.Join("\n", errors));

            CrossSection marked = RoadPresets.Get("test.marked");
            Assert.That(marked.Lanes.Select(l => l.Turns), Is.EqualTo(new[]
                { TurnMask.None, TurnMask.None, TurnMask.Left, TurnMask.Straight | TurnMask.Right, TurnMask.None, TurnMask.None }));
            Assert.That(marked.Kerb.Layout, Is.EqualTo(OpenSkylines.Core.Transport.ParkingLayout.Angled));
            Assert.That(marked.Kerb.Taxi, Is.EqualTo(2));
            Assert.That(marked.Kerb.EvCharging, Is.EqualTo(1));
            Assert.That(marked.Kerb.Charger, Is.EqualTo(OpenSkylines.Core.Transport.ChargerKind.DcHigh));
            Assert.That(marked.Mirrored().Lanes.Select(l => l.Turns), Has.Member(TurnMask.Straight | TurnMask.Left),
                "left-hand traffic mirrors the markings");

            CrossSection supplied = RoadPresets.Get("test.supplied");
            Assert.That(supplied.Kerb.Layout, Is.EqualTo(OpenSkylines.Core.Transport.ParkingLayout.Perpendicular));
            List<LaneSpec> parking = supplied.Lanes.Where(l => l.Type == LaneType.Parking).ToList();
            Assert.That(parking.Count, Is.EqualTo(2), "the supplement adds a strip on each side");
            Assert.That(parking.All(l => l.Width == OpenSkylines.Core.Transport.KerbParking.StripWidth(OpenSkylines.Core.Transport.ParkingLayout.Perpendicular)),
                Is.True, "as deep as the layout needs");
        }

        [Test]
        public void AMissingFileIsReported()
        {
            using ModPackage mod = ModPackage.FromMemory("id = \"test.roads\"\nversion = \"1.0.0\"\nroads = [\"nowhere.toml\"]\n");
            var errors = new List<string>();
            Assert.That(RoadPresetLoader.Load(new[] { mod }, errors), Is.EqualTo(0));
            StringAssert.Contains("nowhere.toml is listed under roads but is not in the package", errors.Single());
            Assert.That(RoadPresets.Get(RoadPresets.LocalStreet), Is.Not.Null, "the built-in presets stay");
        }
    }
}
