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
        public void TomlRefusesArraysNestedTooDeep()
        {
            // #507: a manifest of ten thousand '[' overflowed the stack, which kills the game at every start.
            string hostile = "x = " + new string('[', 10_000) + new string(']', 10_000) + "\n";
            var e = Assert.Throws<TomlLite.ParseException>(() => TomlLite.Parse(hostile));
            Assert.That(e.Message, Does.Contain("nested"));
            Assert.Throws<ModException>(() => ModManifest.Parse("id = \"a.b\"\nversion = \"1.0.0\"\nkind = " + new string('[', 10_000) + "\n"));

            string deepest = "x = " + new string('[', TomlLite.MaxDepth) + new string(']', TomlLite.MaxDepth) + "\n";
            Assert.That(TomlLite.Parse(deepest).ContainsKey("x"), Is.True, "nesting up to the limit still reads");
            string over = "x = " + new string('[', TomlLite.MaxDepth + 1) + new string(']', TomlLite.MaxDepth + 1) + "\n";
            Assert.Throws<TomlLite.ParseException>(() => TomlLite.Parse(over));
            Assert.That(TomlLite.Parse("a = [[1, 2], [3]]\nb = 2\n")["b"], Is.EqualTo(2L), "depth is counted per value, not across the file");
        }

        [Test]
        public void ResolverWalksALongDependencyChainWithoutRecursing()
        {
            // #516: the solver recursed once per requirement, so a long chain (or a package with
            // tens of thousands of dependencies) overflowed the stack. 10 000 links, a few seconds at most.
            const int links = 10_000;
            var available = new List<ModPackage>();
            for (int i = 0; i < links; i++)
            {
                available.Add(Package($"chain.p{i}", "1.0.0", deps: i + 1 < links ? $"\"chain.p{i + 1}\" = \"*\"" : ""));
            }

            var watch = System.Diagnostics.Stopwatch.StartNew();
            ModResolution r = ModResolver.Resolve(available, new[] { Req("chain.p0") });
            Assert.That(r.Success, Is.True, string.Join("; ", r.Errors));
            Assert.That(r.LoadOrder.Count, Is.EqualTo(links));
            Assert.That(r.LoadOrder[0].Id, Is.EqualTo($"chain.p{links - 1}"), "dependencies first");
            Assert.That(r.LoadOrder[links - 1].Id, Is.EqualTo("chain.p0"));
            Assert.That(watch.Elapsed.TotalSeconds, Is.LessThan(30));
        }

        [Test]
        public void ResolverStillBacktracksAndReportsAfterTheRewrite()
        {
            var available = new[]
            {
                Package("a.mod", "2.0.0", deps: "\"b.mod\" = \">=2.0\""),
                Package("a.mod", "1.0.0", deps: "\"b.mod\" = \"*\""),
                Package("b.mod", "1.0.0"),
                Package("c.mod", "1.0.0", conflicts: "\"b.mod\" = \"*\""),
            };
            ModResolution r = ModResolver.Resolve(available, new[] { Req("a.mod") });
            Assert.That(r.Success, Is.True);
            Assert.That(r.LoadOrder.Select(p => p.ToString()), Is.EqualTo(new[] { "b.mod 1.0.0", "a.mod 1.0.0" }), "a 2.0 needs a b nobody has: a 1.0 instead");

            ModResolution clash = ModResolver.Resolve(available, new[] { Req("a.mod"), Req("c.mod") });
            Assert.That(clash.Success, Is.False);
            Assert.That(string.Join(" ", clash.Errors), Does.Contain("conflicts with"));
        }

        [Test]
        public void ManifestsNameAtMostSoManyDependencies()
        {
            string Deps(int n) => string.Join("\n", Enumerable.Range(0, n).Select(i => $"\"dep.p{i}\" = \"*\""));
            Assert.That(Package("many.deps", "1.0.0", deps: Deps(ModManifest.MaxRelations)).Manifest.Dependencies.Count, Is.EqualTo(ModManifest.MaxRelations));
            var e = Assert.Throws<ModException>(() => Package("many.deps", "1.0.0", deps: Deps(50_000)));
            Assert.That(e.Message, Does.Contain("at most"));
            Assert.Throws<ModException>(() => Package("many.deps", "1.0.0", conflicts: Deps(ModManifest.MaxRelations + 1)));
        }

        [Test]
        public void TheDefaultSetIsTheCorePackagesAndThoseSwitchedOn()
        {
            // #514: the game at boot loaded every installed package, so one just installed and still off already ran.
            var installed = new[] { Package("core.rules", "1.0.0"), Package("someone.props", "1.0.0"), Package("someone.off", "1.0.0"), Package("someone.props", "1.1.0") };
            List<ModRequest> requests = ModRequest.Enabled(installed, new[] { "someone.props", "not.installed" });
            Assert.That(requests.Select(q => q.Id), Is.EqualTo(new[] { "core.rules", "someone.props" }));
            Assert.That(ModRequest.Enabled(installed, null).Select(q => q.Id), Is.EqualTo(new[] { "core.rules" }));
        }

        static string NewTempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "osmod-test-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        static void WriteZip(string file, params (string Name, byte[] Bytes)[] entries)
        {
            using FileStream stream = File.Create(file);
            using var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create);
            foreach ((string name, byte[] bytes) in entries)
            {
                using Stream s = zip.CreateEntry(name, System.IO.Compression.CompressionLevel.Optimal).Open();
                s.Write(bytes, 0, bytes.Length);
            }
        }

        static readonly byte[] SmallManifest = System.Text.Encoding.UTF8.GetBytes("id = \"test.bomb\"\nversion = \"1.0.0\"\n");

        [Test]
        public void ArchivesThatInflateTooFarAreRefused()
        {
            // #508: every entry was inflated whole into memory, so a small archive could take gigabytes.
            string dir = NewTempDir();
            try
            {
                string bomb = Path.Combine(dir, "bomb.osmod");
                WriteZip(bomb, ("manifest.toml", SmallManifest), ("assets/zeros.bin", new byte[4 << 20]));
                Assert.That(new FileInfo(bomb).Length, Is.LessThan(64 * 1024), "4 MB of zeros packs small");
                var e = Assert.Throws<ModException>(() => ModPackage.Open(bomb, 1 << 20, ModPackage.MaxFiles));
                Assert.That(e.Message, Does.Contain("unpacks to more than"));

                string spread = Path.Combine(dir, "spread.osmod");
                WriteZip(spread, Enumerable.Range(0, 8).Select(i => ($"f{i}.bin", new byte[200 * 1024])).Prepend(("manifest.toml", SmallManifest)).ToArray());
                Assert.Throws<ModException>(() => ModPackage.Open(spread, 1 << 20, ModPackage.MaxFiles), "the total counts, not only each entry");

                string many = Path.Combine(dir, "many.osmod");
                WriteZip(many, Enumerable.Range(0, 50).Select(i => ($"f{i}.txt", new byte[1])).Prepend(("manifest.toml", SmallManifest)).ToArray());
                Assert.Throws<ModException>(() => ModPackage.Open(many, ModPackage.MaxUnpackedBytes, 20), "so many entries");

                using (ModPackage fine = ModPackage.Open(bomb))
                {
                    Assert.That(fine.ReadBytes("assets/zeros.bin").Length, Is.EqualTo(4 << 20), "within the real limits it opens");
                }
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Test]
        public void AnUnreadablePackageSkipsOnlyItself()
        {
            // #508: an IOException (a locked file) escaped OpenFolder and stopped every package from loading.
            string dir = NewTempDir();
            try
            {
                WriteZip(Path.Combine(dir, "good.osmod"), ("manifest.toml", SmallManifest));
                string locked = Path.Combine(dir, "locked.osmod");
                WriteZip(locked, ("manifest.toml", System.Text.Encoding.UTF8.GetBytes("id = \"test.locked\"\nversion = \"1.0.0\"\n")));
                File.WriteAllText(Path.Combine(dir, "garbage.osmod"), "not a zip at all");

                var errors = new List<string>();
                List<ModPackage> found;
                using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    found = ModPackage.OpenFolder(dir, errors);
                }

                Assert.That(found.Select(p => p.Id), Has.Member("test.bomb"));
                Assert.That(found.Select(p => p.Id), Has.No.Member("test.locked"));
                Assert.That(errors.Count, Is.GreaterThanOrEqualTo(2), "the locked file and the garbage one, each reported: " + string.Join("; ", errors));
                found.ForEach(p => p.Dispose());
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Test]
        public void FolderPackagesReadOnlyTheFilesTheyList()
        {
            // #517: a folder package could name a .meta file or anything under .git/ as a plugin;
            // the signature never covers those, so such a file ran although the package was "signed".
            string dir = NewTempDir();
            try
            {
                File.WriteAllText(Path.Combine(dir, "manifest.toml"), "id = \"test.folder\"\nversion = \"1.0.0\"\n");
                File.WriteAllText(Path.Combine(dir, "plugin.lua"), "return 1");
                File.WriteAllText(Path.Combine(dir, "plugin.lua.meta"), "return 'not signed'");
                Directory.CreateDirectory(Path.Combine(dir, ".git"));
                File.WriteAllText(Path.Combine(dir, ".git", "evil.lua"), "return 'not signed'");

                using ModPackage package = ModPackage.Open(dir);
                Assert.That(package.ListFiles(), Is.EqualTo(new[] { "manifest.toml", "plugin.lua" }));
                Assert.That(package.ReadText("plugin.lua"), Is.EqualTo("return 1"));
                foreach (string hidden in new[] { "plugin.lua.meta", "PLUGIN.LUA.META", ".git/evil.lua", ".GIT/evil.lua", "plugin.lua.meta." })
                {
                    Assert.That(package.Exists(hidden), Is.False, hidden);
                    Assert.Throws<ModException>(() => package.ReadBytes(hidden), hidden);
                }

                File.WriteAllText(Path.Combine(dir, "later.lua"), "return 2");
                Assert.That(package.ReadText("later.lua"), Is.EqualTo("return 2"), "a file added after opening is listed when asked for");
            }
            finally
            {
                Directory.Delete(dir, true);
            }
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
