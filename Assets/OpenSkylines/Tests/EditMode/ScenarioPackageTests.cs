using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Saving;

namespace OpenSkylines.Tests
{
    /// <summary>Issue #73: the scenario editor's export package, scenarios' map references and the rebased starting city.</summary>
    public class ScenarioPackageTests
    {
        [Test]
        public void SlugIsLowerCaseWordsJoinedByHyphens()
        {
            Assert.That(ScenarioPackage.Slug("River Valley 2"), Is.EqualTo("river-valley-2"));
            Assert.That(ScenarioPackage.Slug("  Vale do Côa — 1990! "), Is.EqualTo("vale-do-coa-1990"));
            Assert.That(ScenarioPackage.Slug("!!!"), Is.EqualTo(string.Empty));
            Assert.That(ScenarioPackage.Slug(new string('a', 100)).Length, Is.EqualTo(64));
        }

        [Test]
        public void MapReferencesAreOwnPackagePathsOrPackageColonPath()
        {
            Assert.That(ScenarioPackage.TryParseReference("me.pack", "maps/valley/", out string package, out string path, out _), Is.True);
            Assert.That(package, Is.EqualTo("me.pack"));
            Assert.That(path, Is.EqualTo("maps/valley"));

            Assert.That(ScenarioPackage.TryParseReference("me.pack", "other.maps:maps/lisbon", out package, out path, out _), Is.True);
            Assert.That(package, Is.EqualTo("other.maps"));
            Assert.That(path, Is.EqualTo("maps/lisbon"));

            Assert.That(ScenarioPackage.TryParseReference("me.pack", "../outside", out _, out _, out string error), Is.False);
            Assert.That(error, Is.Not.Null);
            Assert.That(ScenarioPackage.TryParseReference("me.pack", "Not An Id:maps/x", out _, out _, out _), Is.False);
            Assert.That(ScenarioPackage.TryParseReference("me.pack", " ", out _, out _, out _), Is.False);
            Assert.That(ScenarioPackage.MapFileOf("maps/valley"), Is.EqualTo("maps/valley/map.json"));
        }

        static ScenarioExport Export() => new ScenarioExport
        {
            PackageId = "me.river-valley",
            Name = "River \"Valley\"",
            Description = "Two lines\nof text",
            RulesetId = "core.rules/default",
            StartYear = 2031, StartMonth = 4, StartDay = 9,
            StartMoneyCents = 123456,
            HasCity = true,
            Dependencies = { new KeyValuePair<string, string>("someone.trams", ">=1.2.0"), new KeyValuePair<string, string>("me.river-valley", "*") },
        };

        [Test]
        public void ManifestListsTheScenarioAndReadsBack()
        {
            ScenarioExport e = Export();
            Assert.That(e.Validate(), Is.Empty);
            ModManifest m = ModManifest.Parse(e.ManifestToml());
            Assert.That(m.Id, Is.EqualTo("me.river-valley"));
            Assert.That(m.Scenarios, Has.Member("scenarios/river-valley.lua"));
            Assert.That(m.Categories, Has.Member(ModCategory.Scenarios));
            Assert.That(m.Categories, Has.Member(ModCategory.Maps));
            Assert.That(m.Dependencies.ContainsKey("someone.trams"), Is.True);
            Assert.That(m.Dependencies.ContainsKey("me.river-valley"), Is.False, "a package never depends on itself");
        }

        [Test]
        public void PathsFollowTheScenarioId()
        {
            ScenarioExport e = Export();
            Assert.That(e.Id, Is.EqualTo("river-valley"));
            Assert.That(e.MapPath, Is.EqualTo("maps/river-valley"));
            Assert.That(e.CityPath, Is.EqualTo("cities/river-valley.ossave"));
            e.ScenarioId = "spring";
            Assert.That(e.ScenarioPath, Is.EqualTo("scenarios/spring.lua"));
        }

        [Test]
        public void ValidateRejectsBadIdsAndCorePackages()
        {
            ScenarioExport e = Export();
            e.PackageId = "nodot";
            Assert.That(e.Validate(), Is.Not.Empty);
            e.PackageId = "core.mine";
            Assert.That(e.Validate(), Is.Not.Empty);
            e = Export();
            e.Name = "???";
            Assert.That(e.Validate(), Is.Not.Empty);
            e = Export();
            e.Version = "one";
            Assert.That(e.Validate(), Is.Not.Empty);
        }

        [Test]
        public void NewScenarioLuaNamesTheMapCityAndStart()
        {
            string lua = Export().ScenarioLua();
            StringAssert.Contains("id = \"river-valley\"", lua);
            StringAssert.Contains("name = \"River \\\"Valley\\\"\"", lua);
            StringAssert.Contains("description = \"Two lines\\nof text\"", lua);
            StringAssert.Contains("map = \"maps/river-valley\"", lua);
            StringAssert.Contains("city = \"cities/river-valley.ossave\"", lua);
            StringAssert.Contains("start = { year = 2031, month = 4, day = 9, money = 1234.56 }", lua);
            StringAssert.Contains("ruleset = \"core.rules/default\"", lua);
        }

        [Test]
        public void WithoutCityTheLuaHasNoCity()
        {
            ScenarioExport e = Export();
            e.HasCity = false;
            StringAssert.DoesNotContain("city =", e.ScenarioLua());
        }

        [Test]
        public void BaseScenarioRunsUnchangedThenGetsTheEditorsPart()
        {
            ScenarioExport e = Export();
            e.SetsStartDate = false;
            e.StartMoneyCents = null;
            e.BaseScenarioSource = "local t = { id = \"old\", objectives = { { id = \"a\", at_least = { population = 10 } } } }\nreturn t\n";
            string lua = e.ScenarioLua();
            StringAssert.Contains("local scenario = (function(...)\nlocal t = { id = \"old\"", lua);
            StringAssert.Contains("return t\nend)(...)", lua);
            StringAssert.Contains("scenario.id = \"river-valley\"", lua);
            StringAssert.Contains("scenario.map = \"maps/river-valley\"", lua);
            StringAssert.Contains("scenario.city = \"cities/river-valley.ossave\"", lua);
            StringAssert.DoesNotContain("scenario.start", lua);
            Assert.That(lua.TrimEnd(), Does.EndWith("return scenario"));

            e.SetsStartDate = true;
            e.StartMoneyCents = -5;
            lua = e.ScenarioLua();
            StringAssert.Contains("scenario.start = scenario.start or {}", lua);
            StringAssert.Contains("scenario.start.year = 2031", lua);
            StringAssert.Contains("scenario.start.money = -0.05", lua);
        }

        [Test]
        public void LuaStringsEscapeWhatLuaNeeds()
        {
            Assert.That(ScenarioPackage.LuaString("a\\b\"c\r\t\u0001é"), Is.EqualTo("\"a\\\\b\\\"c\\r\\t\\001é\""));
        }

        [Test]
        public void PackageFolderExtractsAndReadsBack()
        {
            using ModPackage package = ModPackage.FromMemory("id = \"me.maps\"\nversion = \"1.0.0\"\n", new Dictionary<string, string>
            {
                ["maps/valley/map.json"] = "{}",
                ["maps/valley/layers/zoning/L0/0_0.bin"] = "z",
                ["maps/valleys/map.json"] = "not this one",
                ["scenarios/s.lua"] = "return {}",
            });
            Assert.That(package.FolderOnDisk("maps/valley"), Is.Null, "an in-memory package has no folder");
            string dir = Path.Combine(Path.GetTempPath(), "os-scenario-package-" + Guid.NewGuid().ToString("N"));
            try
            {
                Assert.That(package.ExtractFolder("maps/valley/", dir), Is.EqualTo(2));
                Assert.That(File.ReadAllText(Path.Combine(dir, "map.json")), Is.EqualTo("{}"));
                Assert.That(File.Exists(Path.Combine(dir, "layers", "zoning", "L0", "0_0.bin")), Is.True);

                // A folder package gives its own folder.
                string root = Path.Combine(dir, "pkg");
                Directory.CreateDirectory(Path.Combine(root, "maps", "v"));
                File.WriteAllText(Path.Combine(root, "manifest.toml"), "id = \"me.folder\"\nversion = \"1.0.0\"\n");
                File.WriteAllText(Path.Combine(root, "maps", "v", "map.json"), "{}");
                using ModPackage folder = ModPackage.Open(root);
                Assert.That(folder.FolderOnDisk("maps/v"), Is.EqualTo(Path.Combine(Path.GetFullPath(root), "maps", "v")));
                Assert.That(folder.FolderOnDisk("maps/missing"), Is.Null);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        // ---------- the starting city's map chunk ----------

        static byte[] MapChunkBytes(int layer1Tiles, byte[] rest)
        {
            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
            {
                w.Write(true);
                w.Write("Old map");
                w.Write(true);
                w.Write("C:/maps/old");
                w.Write("{\"Source\": \"procedural\"}");
                w.Write(MapChunk.Fingerprint("{\"Source\": \"procedural\"}"));
                w.Write(0x314C534Fu);
                w.Write(1);
                w.Write(layer1Tiles);
                for (int t = 0; t < layer1Tiles; t++)
                {
                    w.Write(t);
                    w.Write(-t);
                    for (int i = 0; i < 256 * 256; i++) w.Write(1.5f);
                }

                w.Write(rest);
            }

            return stream.ToArray();
        }

        [Test]
        public void RebaseEmptiesLayer1AndKeepsTheRest()
        {
            byte[] rest = { 1, 0, 0, 0, 9, 8, 7, 6, 5 }; // layer changes, detail... whatever follows
            byte[] data = MapChunkBytes(2, rest);
            Assert.That(MapChunk.Layer1TileCount(data), Is.EqualTo(2));

            const string description = "{\r\n  \"Source\": \"tiles\"\r\n}";
            byte[] rebased = MapChunk.Rebase(data, "Valley", null, description);
            Assert.That(MapChunk.Layer1TileCount(rebased), Is.EqualTo(0));
            Assert.That(MapChunk.TryReadReference(rebased, out string name, out string folder, out string text), Is.True);
            Assert.That(name, Is.EqualTo("Valley"));
            Assert.That(folder, Is.Null);
            Assert.That(text, Is.EqualTo(description));

            using var r = new BinaryReader(new MemoryStream(rebased), Encoding.UTF8);
            r.ReadBoolean();
            r.ReadString();
            Assert.That(r.ReadBoolean(), Is.False);
            r.ReadString();
            Assert.That(r.ReadUInt64(), Is.EqualTo(MapChunk.Fingerprint("{\n  \"Source\": \"tiles\"\n}")), "line endings do not count");
            Assert.That(r.ReadUInt32(), Is.EqualTo(0x314C534Fu));
            Assert.That(r.ReadInt32(), Is.EqualTo(1));
            Assert.That(r.ReadInt32(), Is.EqualTo(0));
            Assert.That(r.ReadBytes(100), Is.EqualTo(rest));
        }

        [Test]
        public void RebaseKeepsAGivenFolderAndRefusesAChunkWithoutMap()
        {
            byte[] rebased = MapChunk.Rebase(MapChunkBytes(0, new byte[] { 0, 0, 0, 0 }), "Valley", "C:/x", "{}");
            Assert.That(MapChunk.TryReadReference(rebased, out _, out string folder, out _), Is.True);
            Assert.That(folder, Is.EqualTo("C:/x"));
            Assert.That(MapChunk.Layer1TileCount(rebased), Is.EqualTo(0));
            Assert.That(MapChunk.Layer1TileCount(new byte[] { 0 }), Is.EqualTo(-1));
            Assert.That(MapChunk.TryReadReference(new byte[] { 0 }, out _, out _, out _), Is.False);
            Assert.Throws<InvalidDataException>(() => MapChunk.Rebase(new byte[] { 0 }, "Valley", null, "{}"));
        }
    }
}
