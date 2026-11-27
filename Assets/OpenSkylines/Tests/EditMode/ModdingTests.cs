using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    public class ModdingTests
    {
        static ModPackage Package(string id, string version, string extra = "", string deps = "", string conflicts = "")
        {
            string toml = $"id = \"{id}\"\nversion = \"{version}\"\n{extra}\n";
            if (deps.Length > 0) toml += "[dependencies]\n" + deps + "\n";
            if (conflicts.Length > 0) toml += "[conflicts]\n" + conflicts + "\n";
            return ModPackage.FromMemory(toml);
        }

        static ModRequest Req(string id, string range = "*") => new ModRequest(id, VersionRange.Parse(range));

        [Test]
        public void TomlReadsTheManifestSubset()
        {
            var t = TomlLite.Parse(
                "# comment\nid = \"a.b\" # trailing\nn = 1_000\nf = -2.5\nok = true\nlit = 'C:\\x'\n" +
                "list = [\n  \"x\",\n  \"y\", # c\n]\n\n[deps]\n\"core.rail\" = \">=1.0\"\n");
            Assert.That(t["id"], Is.EqualTo("a.b"));
            Assert.That(t["n"], Is.EqualTo(1000L));
            Assert.That(t["f"], Is.EqualTo(-2.5));
            Assert.That(t["ok"], Is.EqualTo(true));
            Assert.That(t["lit"], Is.EqualTo("C:\\x"));
            Assert.That(t["list"], Is.EqualTo(new List<object> { "x", "y" }));
            Assert.That(((Dictionary<string, object>)t["deps"])["core.rail"], Is.EqualTo(">=1.0"));
            Assert.Throws<TomlLite.ParseException>(() => TomlLite.Parse("a = 1\na = 2"));
            Assert.Throws<TomlLite.ParseException>(() => TomlLite.Parse("a = \"open"));
        }

        [Test]
        public void VersionsCompareAndRangesMatch()
        {
            Assert.That(SemVersion.Parse("1.2.0-beta") < SemVersion.Parse("1.2.0"));
            Assert.That(SemVersion.Parse("1.10.0") > SemVersion.Parse("1.9.3"));
            Assert.That(SemVersion.Parse("0.4"), Is.EqualTo(new SemVersion(0, 4, 0)));

            var r = VersionRange.Parse(">=0.4, <0.6");
            Assert.That(r.Matches(SemVersion.Parse("0.5.9")));
            Assert.That(r.Matches(SemVersion.Parse("0.6.0")), Is.False);

            var caret = VersionRange.Parse("^2.1");
            Assert.That(caret.Matches(SemVersion.Parse("2.9.0")));
            Assert.That(caret.Matches(SemVersion.Parse("3.0.0")), Is.False);
            Assert.That(caret.Matches(SemVersion.Parse("2.0.5")), Is.False);
            Assert.That(VersionRange.Parse("^0.3").Matches(SemVersion.Parse("0.4.0")), Is.False);
            Assert.That(VersionRange.Parse("~1.2").Matches(SemVersion.Parse("1.2.7")));
            Assert.That(VersionRange.Parse("~1.2").Matches(SemVersion.Parse("1.3.0")), Is.False);
            Assert.That(VersionRange.Parse("=1.2.3").Matches(SemVersion.Parse("1.2.4")), Is.False);
            Assert.That(VersionRange.Parse(">=1.0").Matches(SemVersion.Parse("2.0.0-rc.1")), Is.False);
            Assert.That(VersionRange.Any.Matches(SemVersion.Parse("9.9.9")));
        }

        [Test]
        public void ManifestReadsEveryField()
        {
            ModPackage p = Package("tiago.lisbon-metro-stations", "1.2.0",
                "name = \"Lisbon metro stations\"\ngame = \">=0.1, <0.6\"\napi = \"1\"\nkind = [\"assets\", \"lua\"]\nrulesets = [\"rulesets/pt.lua\"]",
                "\"core.rail\" = \">=1.0\"", "\"other.metro-overhaul\" = \"*\"");
            ModManifest m = p.Manifest;
            Assert.That(m.Name, Is.EqualTo("Lisbon metro stations"));
            Assert.That(m.Version, Is.EqualTo(new SemVersion(1, 2, 0)));
            Assert.That(m.Kind, Is.EqualTo(ModKind.Assets | ModKind.Lua));
            Assert.That(m.Dependencies.Keys, Is.EquivalentTo(new[] { "core.rail" }));
            Assert.That(m.Conflicts.Keys, Is.EquivalentTo(new[] { "other.metro-overhaul" }));
            Assert.That(m.Rulesets, Is.EqualTo(new[] { "rulesets/pt.lua" }));
        }

        [Test]
        public void ManifestListsPluginsInOrder()
        {
            ModManifest m = ModManifest.Parse("id = \"a.b\"\nversion = \"1.0.0\"\nkind = [\"lua\"]\nplugins = [\"plugins/z.lua\", \"./plugins/a.lua\"]");
            Assert.That(m.Plugins, Is.EqualTo(new[] { "plugins/z.lua", "plugins/a.lua" }));
            Assert.That(ModManifest.Parse("id = \"a.b\"\nversion = \"1.0.0\"").Plugins, Is.Empty);
            Assert.That(ModManifest.Parse("id = \"a.b\"\nversion = \"1.0.0\"\nplugins = \"plugins/one.lua\"").Plugins, Is.EqualTo(new[] { "plugins/one.lua" }));
            Assert.Throws<ModException>(() => ModManifest.Parse("id = \"a.b\"\nversion = \"1.0.0\"\nplugins = [\"../escape.lua\"]"));
            Assert.Throws<ModException>(() => ModManifest.Parse("id = \"a.b\"\nversion = \"1.0.0\"\nplugins = [1]"));
        }

        [Test]
        public void ResolutionReportsWhichModdedKindsAreLoaded()
        {
            var available = new[] { Package("core.rules", "1.0.0", "kind = [\"lua\"]"), Package("a.houses", "1.0.0"), Package("a.rules", "1.0.0", "kind = [\"lua\"]") };
            Assert.That(ModResolver.Resolve(available, new[] { Req("core.rules") }).ModdedKinds, Is.EqualTo(ModKind.None));
            Assert.That(ModResolver.Resolve(available, new[] { Req("core.rules"), Req("a.houses") }).ModdedKinds, Is.EqualTo(ModKind.Assets));
            Assert.That(ModResolver.Resolve(available, new[] { Req("a.houses"), Req("a.rules") }).ModdedKinds, Is.EqualTo(ModKind.Assets | ModKind.Lua));
        }

        [Test]
        public void BadManifestsAreRejectedWithReasons()
        {
            Assert.Throws<ModException>(() => ModManifest.Parse("version = \"1.0.0\""));
            Assert.Throws<ModException>(() => ModManifest.Parse("id = \"NoDots\"\nversion = \"1.0.0\""));
            Assert.Throws<ModException>(() => ModManifest.Parse("id = \"a.b\"\nversion = \"one\""));
            Assert.Throws<ModException>(() => ModManifest.Parse("id = \"a.b\"\nversion = \"1.0.0\"\nrulesets = [\"../evil.lua\"]"));
            Assert.Throws<ModException>(() => ModManifest.Parse("id = \"a.b\"\nversion = \"1.0.0\"\nkind = [\"exe\"]"));
        }

        [Test]
        public void ResolverPicksNewestCompatibleVersionsInDependencyOrder()
        {
            var available = new[]
            {
                Package("someone.props", "2.0.0"),
                Package("someone.props", "2.3.0"),
                Package("someone.props", "3.0.0"),
                Package("core.rail", "1.0.0"),
                Package("me.metro", "1.0.0", "", "\"core.rail\" = \">=1.0\"\n\"someone.props\" = \"^2.1\""),
            };

            ModResolution r = ModResolver.Resolve(available, new[] { Req("me.metro") });
            Assert.That(r.Success, Is.True, string.Join("; ", r.Errors));
            Assert.That(r.LoadOrder.Select(p => p.ToString()), Is.EqualTo(new[] { "core.rail 1.0.0", "someone.props 2.3.0", "me.metro 1.0.0" }));
        }

        [Test]
        public void ResolverBacktracksPastAnIncompatibleNewestVersion()
        {
            var available = new[]
            {
                Package("a.lib", "1.0.0"),
                Package("a.lib", "2.0.0"),
                Package("b.mod", "1.0.0", "", "\"a.lib\" = \"*\""),
                Package("c.mod", "1.0.0", "", "\"a.lib\" = \"^1.0\""),
            };

            ModResolution r = ModResolver.Resolve(available, new[] { Req("b.mod"), Req("c.mod") });
            Assert.That(r.Success, Is.True, string.Join("; ", r.Errors));
            Assert.That(r.LoadOrder.Single(p => p.Id == "a.lib").Version, Is.EqualTo(new SemVersion(1)));
        }

        [Test]
        public void ResolverRefusesConflictsMissingPackagesAndWrongGameVersions()
        {
            var available = new[]
            {
                Package("a.one", "1.0.0", "", "", "\"a.two\" = \"*\""),
                Package("a.two", "1.0.0"),
                Package("a.old", "1.0.0", "game = \"<0.1\""),
                Package("a.needy", "1.0.0", "", "\"a.ghost\" = \"*\""),
            };

            ModResolution conflict = ModResolver.Resolve(available, new[] { Req("a.one"), Req("a.two") });
            Assert.That(conflict.Success, Is.False);
            Assert.That(conflict.Errors[0], Does.Contain("conflicts"));

            ModResolution old = ModResolver.Resolve(available, new[] { Req("a.old") }, new SemVersion(0, 1, 0));
            Assert.That(old.Success, Is.False);
            Assert.That(old.Errors[0], Does.Contain("game versions"));

            ModResolution missing = ModResolver.Resolve(available, new[] { Req("a.needy") });
            Assert.That(missing.Success, Is.False);
            Assert.That(missing.Errors[0], Does.Contain("a.ghost"));
        }

        [Test]
        public void ResolutionIsTheSameWhateverOrderPackagesWereFound()
        {
            var available = new List<ModPackage>
            {
                Package("z.mod", "1.0.0"), Package("core.base", "1.0.0"), Package("a.mod", "1.0.0"), Package("m.mod", "1.0.0"),
            };
            var requests = available.Select(p => Req(p.Id)).ToList();
            string first = string.Join(",", ModResolver.Resolve(available, requests).LoadOrder);
            available.Reverse();
            requests.Reverse();
            string second = string.Join(",", ModResolver.Resolve(available, requests).LoadOrder);
            Assert.That(second, Is.EqualTo(first));
            Assert.That(first, Is.EqualTo("core.base 1.0.0,a.mod 1.0.0,m.mod 1.0.0,z.mod 1.0.0"));
        }

        [Test]
        public void SavesRecordExactVersionsAndReportWhatIsMissing()
        {
            var available = new[] { Package("core.rules", "1.0.0"), Package("a.mod", "1.1.0") };
            ModResolution r = ModResolver.Resolve(available, new[] { Req("core.rules"), Req("a.mod") });
            string saved = r.ToRecord().Serialise();
            Assert.That(saved, Is.EqualTo("core.rules 1.0.0\na.mod 1.1.0\n"));

            ModSetRecord record = ModSetRecord.Deserialise(saved);
            var upgraded = new[] { Package("core.rules", "1.0.0"), Package("a.mod", "1.2.0") };
            Assert.That(record.Missing(upgraded), Is.EqualTo(new[] { "a.mod 1.1.0" }));
            Assert.That(ModResolver.Resolve(upgraded, record.ToRequests()).Success, Is.False);
            Assert.That(ModResolver.Resolve(available, record.ToRequests()).Success, Is.True);
        }

        [Test]
        public void PackedArchiveOpensWithTheSameFiles()
        {
            string dir = Path.Combine(Path.GetTempPath(), "osmod-test-" + System.Guid.NewGuid().ToString("N"));
            try
            {
                string src = Path.Combine(dir, "src");
                Directory.CreateDirectory(Path.Combine(src, "rulesets"));
                File.WriteAllText(Path.Combine(src, "manifest.toml"), "id = \"test.pack\"\nversion = \"0.1.0\"\nkind = [\"lua\"]\nrulesets = [\"rulesets/r.lua\"]\n");
                File.WriteAllText(Path.Combine(src, "rulesets", "r.lua"), "return {}");
                string file = Path.Combine(dir, "test.pack-0.1.0.osmod");
                ModPackage.Pack(src, file);
                byte[] first = File.ReadAllBytes(file);
                ModPackage.Pack(src, file);
                Assert.That(File.ReadAllBytes(file), Is.EqualTo(first), "packing is reproducible");

                using ModPackage folder = ModPackage.Open(src);
                using ModPackage packed = ModPackage.Open(file);
                Assert.That(packed.Manifest.Id, Is.EqualTo("test.pack"));
                Assert.That(packed.ListFiles(), Is.EqualTo(folder.ListFiles()));
                Assert.That(packed.ReadText("rulesets/r.lua"), Is.EqualTo("return {}"));
                Assert.Throws<ModException>(() => packed.ReadText("../manifest.toml"));

                List<ModPackage> found = ModPackage.OpenFolder(dir);
                Assert.That(found.Count, Is.EqualTo(2), "the .osmod file and the source folder");
                found.ForEach(p => p.Dispose());
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }
}
