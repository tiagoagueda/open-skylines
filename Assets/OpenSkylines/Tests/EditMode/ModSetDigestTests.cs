using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Same content for everyone (#377, docs/MULTIPLAYER.md): the digest of a
    /// resolved package set, its bytes, and the comparison a join is refused on.
    /// </summary>
    public class ModSetDigestTests
    {
        static readonly SemVersion Game = new SemVersion(0, 4, 0);
        static readonly string[] Apis = { "1" };
        const string Repo = "https://example.org/content/index.json";
        const string GitUrl = "https://example.org/someone/metro.git";
        static readonly string Commit = new string('c', 40);

        static ModPackage Package(string id, string version, Dictionary<string, string> files = null, string extra = "") =>
            ModPackage.FromMemory($"id = \"{id}\"\nversion = \"{version}\"\n{extra}", files);

        static ModPackage Coded(string id, string body) =>
            ModPackage.FromMemoryBinary($"id = \"{id}\"\nversion = \"1.0.0\"\nassemblies = [\"bin/A.dll\"]\n",
                new Dictionary<string, byte[]> { ["bin/A.dll"] = Encoding.ASCII.GetBytes("MZ" + body) });

        static ModSetDigest Digest(params ModPackage[] packages) =>
            ModSetDigest.Build(packages, cache: new ModContentHashCache(), gameVersion: Game, apis: Apis);

        static ModSetDigest Standard() => Digest(
            Package("core.rules", "1.0.0", new Dictionary<string, string> { ["rules/init.lua"] = "return {}" }),
            Package("a.metro", "2.1.0", new Dictionary<string, string> { ["plugins/metro.lua"] = "print('x')" }));

        static byte[] Hash(string seed) => Enumerable.Range(0, 32).Select(i => (byte)(seed.GetHashCode() + i)).ToArray();

        [Test]
        public void SameSetsMatch()
        {
            ModSetComparison c = ModSetMatch.Compare(Standard(), Standard());
            Assert.That(c.IsMatch, Is.True, string.Join("\n", c.Lines));
            Assert.That(c.Lines, Is.Empty);
            Assert.That(c.Heading, Is.Empty);
        }

        [Test]
        public void OrderDoesNotMatter()
        {
            ModPackage a = Package("core.rules", "1.0.0");
            ModPackage b = Package("a.metro", "2.1.0");
            ModPackage c = Package("b.trams", "0.3.0");
            ModSetDigest one = Digest(a, b, c);
            ModSetDigest two = Digest(c, a, b);
            Assert.That(two.ToBytes(), Is.EqualTo(one.ToBytes()));
            Assert.That(one.Entries.Select(e => e.Id), Is.EqualTo(new[] { "a.metro", "b.trams", "core.rules" }));

            // Same files listed in another order give the same content hash.
            ModPackage x = Package("a.x", "1.0.0", new Dictionary<string, string> { ["b.txt"] = "2", ["a.txt"] = "1" });
            ModPackage y = Package("a.x", "1.0.0", new Dictionary<string, string> { ["a.txt"] = "1", ["b.txt"] = "2" });
            Assert.That(ModContentHash.Compute(x, new ModContentHashCache()), Is.EqualTo(ModContentHash.Compute(y, new ModContentHashCache())));
        }

        [Test]
        public void RoundTrip()
        {
            var entries = new[]
            {
                new ModSetEntry("core.rules", new SemVersion(1, 0, 0), Hash("core"), source: ModSetSource.Game, name: "Rules"),
                new ModSetEntry("a.metro", new SemVersion(2, 1, 0, "beta.1"), Hash("metro"), source: ModSetSource.Repository(Repo), name: "Métro ✓"),
                new ModSetEntry("b.heavy", new SemVersion(1, 0, 0), Hash("heavy"), "sha256:" + new string('e', 64), true, ModSetSource.Git(GitUrl, Commit)),
                new ModSetEntry("c.plain", new SemVersion(0, 0, 1), Hash("plain")),
            };
            var digest = new ModSetDigest(Game, new[] { "1", "2" }, entries);
            byte[] bytes = digest.ToBytes();
            Assert.That(ModSetDigest.TryRead(bytes, out ModSetDigest back, out string error), Is.True, error);
            Assert.That(back.ToBytes(), Is.EqualTo(bytes));
            Assert.That(back.GameVersion, Is.EqualTo(Game));
            Assert.That(back.Apis, Is.EqualTo(new[] { "1", "2" }));
            ModSetEntry metro = back.Find("a.metro");
            Assert.That(metro.Version.ToString(), Is.EqualTo("2.1.0-beta.1"));
            Assert.That(metro.Name, Is.EqualTo("Métro ✓"));
            Assert.That(metro.Source.Kind, Is.EqualTo(ModSourceKind.Repository));
            Assert.That(metro.Source.Address, Is.EqualTo(Repo));
            ModSetEntry heavy = back.Find("b.heavy");
            Assert.That(heavy.CodeHash, Is.EqualTo("sha256:" + new string('e', 64)));
            Assert.That(heavy.CodeLoads, Is.True);
            Assert.That(heavy.Source.Kind, Is.EqualTo(ModSourceKind.Git));
            Assert.That(heavy.Source.Commit, Is.EqualTo(Commit));
            Assert.That(back.Find("c.plain").HasCode, Is.False);
            Assert.That(back.Find("core.rules").Source.Kind, Is.EqualTo(ModSourceKind.Game));
            Assert.That(ModSetMatch.Compare(digest, back).IsMatch, Is.True);
        }

        [Test]
        public void MalformedBytesAreRefused()
        {
            byte[] good = Standard().ToBytes();
            Assert.That(ModSetDigest.TryRead(null, out _, out _), Is.False);
            Assert.That(ModSetDigest.TryRead(new byte[0], out _, out _), Is.False);
            Assert.That(ModSetDigest.TryRead(new byte[ModSetDigest.MaxBytes + 1], out _, out _), Is.False);

            // Every truncation, and a byte too many.
            for (int n = 0; n < good.Length; n++)
            {
                Assert.That(ModSetDigest.TryRead(good.Take(n).ToArray(), out _, out _), Is.False, $"cut at {n}");
            }

            Assert.That(ModSetDigest.TryRead(good.Concat(new byte[] { 0 }).ToArray(), out _, out string trailing), Is.False);
            Assert.That(trailing, Does.Contain("after the end"));

            // Wrong magic, unknown format.
            byte[] magic = (byte[])good.Clone();
            magic[0] = (byte)'X';
            Assert.That(ModSetDigest.TryRead(magic, out _, out _), Is.False);
            byte[] format = (byte[])good.Clone();
            format[4] = 99;
            Assert.That(ModSetDigest.TryRead(format, out _, out string formatError), Is.False);
            Assert.That(formatError, Does.Contain("format 99"));

            // Flipping any single byte never throws: it is read or refused.
            var random = new Random(377);
            for (int i = 0; i < 2000; i++)
            {
                byte[] b = (byte[])good.Clone();
                b[random.Next(b.Length)] = (byte)random.Next(256);
                Assert.DoesNotThrow(() => ModSetDigest.TryRead(b, out _, out _));
            }

            Assert.Throws<ModException>(() => ModSetDigest.Read(magic));
        }

        [Test]
        public void HugeCountsAndBadTextAreRefused()
        {
            // Header for game 0.4.0, no APIs, then a claimed 65535 packages with nothing after.
            var bytes = new List<byte> { (byte)'O', (byte)'S', (byte)'M', (byte)'S', ModSetDigest.FormatVersion };
            void Text(string s)
            {
                byte[] t = Encoding.UTF8.GetBytes(s);
                bytes.Add((byte)t.Length);
                bytes.Add((byte)(t.Length >> 8));
                bytes.AddRange(t);
            }

            Text("0.4.0");
            bytes.Add(0);
            Text(""); // no command schema
            var header = new List<byte>(bytes);
            bytes.Add(0xff);
            bytes.Add(0xff);
            Assert.That(ModSetDigest.TryRead(bytes.ToArray(), out _, out _), Is.False);

            // One package with an id that is not a package id.
            bytes = new List<byte>(header) { 1, 0 };
            Text("../../etc");
            Assert.That(ModSetDigest.TryRead(bytes.ToArray(), out _, out string idError), Is.False);
            Assert.That(idError, Does.Contain("id"));

            // A text length beyond its bound.
            bytes = new List<byte>(header) { 1, 0, 0xff, 0x7f };
            Assert.That(ModSetDigest.TryRead(bytes.ToArray(), out _, out _), Is.False);

            // Invalid UTF-8.
            bytes = new List<byte>(header) { 1, 0, 2, 0, 0xc3, 0x28 };
            Assert.That(ModSetDigest.TryRead(bytes.ToArray(), out _, out _), Is.False);
        }

        [Test]
        public void AnUnsafeSourceAddressIsDropped()
        {
            Assert.That(ModSetSource.Repository("http://plain.example/index.json").Kind, Is.EqualTo(ModSourceKind.Unknown));
            Assert.That(ModSetSource.Repository("https://user:pw@example.org/index.json").Kind, Is.EqualTo(ModSourceKind.Unknown));
            Assert.That(ModSetSource.Git("file:///c:/secret", "").Kind, Is.EqualTo(ModSourceKind.Unknown));
            Assert.That(ModSetSource.Git(GitUrl, "not-a-commit").Kind, Is.EqualTo(ModSourceKind.Unknown));
            Assert.That(ModSetSource.Git("git@example.org:someone/metro.git", "").Kind, Is.EqualTo(ModSourceKind.Git));
        }

        [Test]
        public void MissingOnTheJoiner()
        {
            ModSetDigest host = new ModSetDigest(Game, Apis, new[]
            {
                new ModSetEntry("a.metro", new SemVersion(2, 1, 0), Hash("m"), source: ModSetSource.Repository(Repo)),
                new ModSetEntry("b.trams", new SemVersion(1, 0, 0), Hash("t"), source: ModSetSource.Git(GitUrl, Commit)),
                new ModSetEntry("c.hand", new SemVersion(1, 0, 0), Hash("h")),
                new ModSetEntry("core.extra", new SemVersion(1, 0, 0), Hash("e"), source: ModSetSource.Game),
            });
            ModSetDigest joiner = new ModSetDigest(Game, Apis, Array.Empty<ModSetEntry>());
            ModSetComparison c = ModSetMatch.Compare(host, joiner);
            Assert.That(c.IsMatch, Is.False);
            Assert.That(c.Differences.Select(d => d.Kind), Is.All.EqualTo(ModSetDifferenceKind.Missing));
            Assert.That(c.Differences.Select(d => d.Id), Is.EqualTo(new[] { "a.metro", "b.trams", "c.hand", "core.extra" }));
            Assert.That(c.Lines[0], Does.Contain("a.metro 2.1.0").And.Contain(Repo));
            Assert.That(c.Lines[1], Does.Contain(GitUrl).And.Contain(GitAddress.Short(Commit)));
            Assert.That(c.Lines[2], Does.Contain("Ask the host"));
            Assert.That(c.Lines[3], Does.Contain("same version of the game"));
            Assert.That(c.Heading, Does.Contain("same game version"));
        }

        [Test]
        public void ExtraOnTheJoiner()
        {
            ModSetDigest host = Standard();
            ModSetDigest joiner = Digest(
                Package("core.rules", "1.0.0", new Dictionary<string, string> { ["rules/init.lua"] = "return {}" }),
                Package("a.metro", "2.1.0", new Dictionary<string, string> { ["plugins/metro.lua"] = "print('x')" }),
                Package("z.cheats", "1.0.0"));
            ModSetDifference d = ModSetMatch.Compare(host, joiner).Differences.Single();
            Assert.That(d.Kind, Is.EqualTo(ModSetDifferenceKind.Extra));
            Assert.That(d.Id, Is.EqualTo("z.cheats"));
            Assert.That(d.Host, Is.Null);
            Assert.That(d.Message, Does.Contain("Switch it off"));
        }

        [Test]
        public void OtherVersion()
        {
            ModSetDigest host = Digest(Package("a.metro", "2.1.0"));
            ModSetDigest joiner = Digest(Package("a.metro", "2.0.0"));
            ModSetDifference d = ModSetMatch.Compare(host, joiner).Differences.Single();
            Assert.That(d.Kind, Is.EqualTo(ModSetDifferenceKind.OtherVersion));
            Assert.That(d.Message, Does.Contain("2.0.0").And.Contain("Install version 2.1.0"));
        }

        [Test]
        public void SameVersionOtherContent()
        {
            ModSetDigest host = Standard();
            ModSetDigest joiner = Digest(
                Package("core.rules", "1.0.0", new Dictionary<string, string> { ["rules/init.lua"] = "return {}" }),
                Package("a.metro", "2.1.0", new Dictionary<string, string> { ["plugins/metro.lua"] = "print('edited')" }));
            ModSetDifference d = ModSetMatch.Compare(host, joiner).Differences.Single();
            Assert.That(d.Kind, Is.EqualTo(ModSetDifferenceKind.OtherContent));
            Assert.That(d.Id, Is.EqualTo("a.metro"));

            // An added file counts too, and so does a changed game package.
            ModSetDigest added = Digest(
                Package("core.rules", "1.0.0", new Dictionary<string, string> { ["rules/init.lua"] = "return {}", ["rules/more.lua"] = "" }),
                Package("a.metro", "2.1.0", new Dictionary<string, string> { ["plugins/metro.lua"] = "print('x')" }));
            ModSetDifference core = ModSetMatch.Compare(host, added).Differences.Single();
            Assert.That(core.Kind, Is.EqualTo(ModSetDifferenceKind.OtherContent));
            Assert.That(core.Message, Does.Contain("same version of the game"));
        }

        [Test]
        public void ASignatureFileDoesNotChangeTheContent()
        {
            var files = new Dictionary<string, string> { ["a.lua"] = "x" };
            ModPackage plain = Package("a.x", "1.0.0", files);
            ModPackage signed = Package("a.x", "1.0.0", new Dictionary<string, string>(files) { [ModSigning.FileName] = "format = 1\n" });
            Assert.That(ModContentHash.Compute(signed, new ModContentHashCache()), Is.EqualTo(ModContentHash.Compute(plain, new ModContentHashCache())));
        }

        [Test]
        public void CSharpDiffers()
        {
            ModSetDigest host = Digest(Coded("a.heavy", "one"));
            ModSetDigest joiner = Digest(Coded("a.heavy", "two"));
            Assert.That(host.Entries.Single().HasCode, Is.True);
            Assert.That(host.Entries.Single().CodeHash, Is.EqualTo(TrustedCode.Check(Coded("a.heavy", "one"), null, CodeSignature.None).CodeHash));
            ModSetDifference d = ModSetMatch.Compare(host, joiner).Differences.Single();
            Assert.That(d.Kind, Is.EqualTo(ModSetDifferenceKind.CodeDiffers));
            Assert.That(d.Message, Does.Contain("C# code"));
        }

        [Test]
        public void CSharpRunOnOneSideOnly()
        {
            string code = "sha256:" + new string('d', 64);
            ModSetDigest Side(bool loads) => new ModSetDigest(Game, Apis, new[] { new ModSetEntry("a.heavy", new SemVersion(1, 0, 0), Hash("h"), code, loads) });
            ModSetDifference hostRuns = ModSetMatch.Compare(Side(true), Side(false)).Differences.Single();
            Assert.That(hostRuns.Kind, Is.EqualTo(ModSetDifferenceKind.CodeAllowed));
            Assert.That(hostRuns.Message, Does.Contain("you have not allowed"));
            ModSetDifference joinerRuns = ModSetMatch.Compare(Side(false), Side(true)).Differences.Single();
            Assert.That(joinerRuns.Kind, Is.EqualTo(ModSetDifferenceKind.CodeAllowed));
            Assert.That(joinerRuns.Message, Does.Contain("the host does not"));
            Assert.That(ModSetMatch.Compare(Side(true), Side(true)).IsMatch, Is.True);
        }

        [Test]
        public void GameVersionAndApiDiffer()
        {
            var entries = new[] { new ModSetEntry("a.metro", new SemVersion(1, 0, 0), Hash("m")) };
            var host = new ModSetDigest(Game, Apis, entries);
            ModSetDifference version = ModSetMatch.Compare(host, new ModSetDigest(new SemVersion(0, 3, 9), Apis, entries)).Differences.Single();
            Assert.That(version.Kind, Is.EqualTo(ModSetDifferenceKind.GameVersion));
            Assert.That(version.Message, Does.Contain("0.4.0").And.Contain("0.3.9"));
            ModSetDifference api = ModSetMatch.Compare(host, new ModSetDigest(Game, new[] { "1", "2" }, entries)).Differences.Single();
            Assert.That(api.Kind, Is.EqualTo(ModSetDifferenceKind.PluginApi));
        }

        [Test]
        public void BuildUsesTheSourceLookup()
        {
            var repos = new RepositoryRegistry();
            repos.Installed.Add(new RepositoryInstall { File = "a.metro-2.1.0.osmod", Id = "a.metro", Version = new SemVersion(2, 1, 0), Repository = Repo });
            var git = new GitSourceRegistry();
            git.Sources.Add(new GitSource { Folder = "trams", Url = GitUrl, Commit = Commit });
            Func<ModPackage, ModSetSource> lookup = ModSetSources.Lookup(repos, git);
            Assert.That(lookup(Package("core.rules", "1.0.0")).Kind, Is.EqualTo(ModSourceKind.Game));
            Assert.That(lookup(Package("x.unknown", "1.0.0")).Kind, Is.EqualTo(ModSourceKind.Unknown));

            string root = Path.Combine(Path.GetTempPath(), "os-modset-" + Guid.NewGuid().ToString("N"));
            try
            {
                string trams = Path.Combine(root, "trams");
                Directory.CreateDirectory(trams);
                File.WriteAllText(Path.Combine(trams, ModManifest.FileName), "id = \"b.trams\"\nversion = \"1.0.0\"\n");
                using ModPackage folder = ModPackage.Open(trams);
                ModSetSource s = lookup(folder);
                Assert.That(s.Kind, Is.EqualTo(ModSourceKind.Git));
                Assert.That(s.Commit, Is.EqualTo(Commit));

                string packed = Path.Combine(root, "a.metro-2.1.0.osmod");
                string src = Path.Combine(root, "metro-src");
                Directory.CreateDirectory(src);
                File.WriteAllText(Path.Combine(src, ModManifest.FileName), "id = \"a.metro\"\nversion = \"2.1.0\"\n");
                ModPackage.Pack(src, packed);
                using ModPackage archive = ModPackage.Open(packed);
                Assert.That(lookup(archive).Address, Is.EqualTo(Repo));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Test]
        public void FolderAndPackedPackagesHashTheSameAndTheCacheNoticesEdits()
        {
            string root = Path.Combine(Path.GetTempPath(), "os-modset-" + Guid.NewGuid().ToString("N"));
            try
            {
                string src = Path.Combine(root, "metro");
                Directory.CreateDirectory(Path.Combine(src, "plugins"));
                File.WriteAllText(Path.Combine(src, ModManifest.FileName), "id = \"a.metro\"\nversion = \"2.1.0\"\n");
                File.WriteAllText(Path.Combine(src, "plugins", "metro.lua"), "print('x')");
                File.WriteAllText(Path.Combine(src, "plugins", "metro.lua.meta"), "unity noise");
                // A git clone's own .git/ folder is not part of the package, packed or not.
                Directory.CreateDirectory(Path.Combine(src, ".git"));
                File.WriteAllText(Path.Combine(src, ".git", "HEAD"), "ref: refs/heads/main");
                string packed = Path.Combine(root, "a.metro-2.1.0.osmod");
                ModPackage.Pack(src, packed);

                var cache = new ModContentHashCache();
                byte[] folderHash;
                using (ModPackage folder = ModPackage.Open(src)) folderHash = ModContentHash.Compute(folder, cache);
                using (ModPackage archive = ModPackage.Open(packed))
                {
                    Assert.That(archive.ListFiles(), Is.EqualTo(new[] { "manifest.toml", "plugins/metro.lua" }));
                    Assert.That(ModContentHash.Compute(archive, cache), Is.EqualTo(folderHash));
                }

                int misses = cache.Misses;

                // Again: nothing is hashed.
                using (ModPackage folder = ModPackage.Open(src)) Assert.That(ModContentHash.Compute(folder, cache), Is.EqualTo(folderHash));
                using (ModPackage archive = ModPackage.Open(packed)) ModContentHash.Compute(archive, cache);
                Assert.That(cache.Misses, Is.EqualTo(misses));
                Assert.That(cache.Hits, Is.GreaterThanOrEqualTo(3));

                // A local edit (another size) is noticed.
                File.WriteAllText(Path.Combine(src, "plugins", "metro.lua"), "print('edited')");
                using (ModPackage folder = ModPackage.Open(src)) Assert.That(ModContentHash.Compute(folder, cache), Is.Not.EqualTo(folderHash));
                Assert.That(cache.Misses, Is.EqualTo(misses + 1));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Test]
        public void PackLeavesOutTheGitFolder()
        {
            string root = Path.Combine(Path.GetTempPath(), "os-modset-" + Guid.NewGuid().ToString("N"));
            try
            {
                string src = Path.Combine(root, "pkg");
                Directory.CreateDirectory(Path.Combine(src, ".git", "objects"));
                File.WriteAllText(Path.Combine(src, ModManifest.FileName), "id = \"a.git\"\nversion = \"1.0.0\"\n");
                File.WriteAllText(Path.Combine(src, ".git", "objects", "ab"), "blob");
                File.WriteAllText(Path.Combine(src, ".gitignore"), "*.tmp");
                string packed = Path.Combine(root, "a.git-1.0.0.osmod");
                ModPackage.Pack(src, packed);
                using ModPackage archive = ModPackage.Open(packed);
                Assert.That(archive.ListFiles(), Is.EqualTo(new[] { ".gitignore", "manifest.toml" }));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Test]
        public void CommandSchemaIsCompared()
        {
            var entries = new[] { new ModSetEntry("a.metro", new SemVersion(1, 0, 0), Hash("m")) };
            var host = new ModSetDigest(Game, Apis, entries, "0123456789abcdef");
            ModSetDigest back = ModSetDigest.Read(host.ToBytes());
            Assert.That(back.CommandSchema, Is.EqualTo("0123456789abcdef"));
            Assert.That(ModSetMatch.Compare(host, back).IsMatch, Is.True);
            ModSetDifference d = ModSetMatch.Compare(host, new ModSetDigest(Game, Apis, entries, "fedcba9876543210")).Differences.Single();
            Assert.That(d.Kind, Is.EqualTo(ModSetDifferenceKind.CommandSchema));
            Assert.That(d.Message, Does.Contain("build"));
            Assert.Throws<ModException>(() => new ModSetDigest(Game, Apis, entries, "not hex!"));
        }

        [Test]
        public void HandshakeAcceptsTheSameSetAndRefusesOthers()
        {
            byte[] host = Standard().ToBytes();
            Assert.That(ModSetHandshake.Check(host, Standard().ToBytes()), Is.Null);
            string refusal = ModSetHandshake.Check(host, Digest(Package("core.rules", "1.0.0")).ToBytes());
            Assert.That(refusal, Is.Not.Null);
            Assert.That(ModSetRefusal.TryDecode("ModSetMismatch: " + refusal, out ModSetComparison c), Is.True);
            Assert.That(c.IsMatch, Is.False);
            Assert.That(c.Differences.Select(x => x.Kind), Is.EquivalentTo(new[] { ModSetDifferenceKind.Missing, ModSetDifferenceKind.OtherContent }));

            string garbage = ModSetHandshake.Check(host, new byte[] { 1, 2, 3 });
            Assert.That(ModSetRefusal.TryDecode(garbage, out ModSetComparison g), Is.True);
            Assert.That(g.Differences.Single().Kind, Is.EqualTo(ModSetDifferenceKind.Unreadable));
            Assert.That(ModSetHandshake.Check(host, null), Is.Not.Null);
        }

        [Test]
        public void RefusalTextRoundTripsEveryKindAndFitsTheProtocol()
        {
            var diffs = new List<ModSetDifference>
            {
                new ModSetDifference(ModSetDifferenceKind.GameVersion, hostVersion: Game, joinerVersion: new SemVersion(0, 3, 0)),
                new ModSetDifference(ModSetDifferenceKind.PluginApi, hostApis: "1,2", joinerApis: "1"),
                new ModSetDifference(ModSetDifferenceKind.CommandSchema),
                new ModSetDifference(ModSetDifferenceKind.Missing, "a.metro", new SemVersion(2, 1, 0), null, ModSetSource.Repository(Repo)),
                new ModSetDifference(ModSetDifferenceKind.Extra, "z.cheats", null, new SemVersion(1, 0, 0)),
                new ModSetDifference(ModSetDifferenceKind.OtherVersion, "b.trams", new SemVersion(1, 2, 0), new SemVersion(1, 1, 0), ModSetSource.Git(GitUrl, Commit)),
                new ModSetDifference(ModSetDifferenceKind.OtherContent, "c.edit", new SemVersion(1, 0, 0), new SemVersion(1, 0, 0)),
                new ModSetDifference(ModSetDifferenceKind.CodeDiffers, "d.heavy", new SemVersion(1, 0, 0), new SemVersion(1, 0, 0)),
                new ModSetDifference(ModSetDifferenceKind.CodeAllowed, "e.heavy", new SemVersion(1, 0, 0), new SemVersion(1, 0, 0), hostRunsCode: true),
            };
            string text = ModSetRefusal.Encode(new ModSetComparison(diffs));
            Assert.That(Encoding.UTF8.GetByteCount(text), Is.LessThanOrEqualTo(ModSetRefusal.MaxBytes));
            Assert.That(ModSetRefusal.TryDecode(text, out ModSetComparison back), Is.True);
            Assert.That(back.Differences.Select(d => d.Kind), Is.EqualTo(diffs.Select(d => d.Kind)));
            Assert.That(back.Lines.Take(diffs.Count), Is.EqualTo(diffs.Select(d => d.Message)), "the joiner's lines say what the host's would");
            Assert.That(back.Differences[5].Source.Commit, Is.EqualTo(Commit));
            Assert.That(back.Differences[8].HostRunsCode, Is.True);

            // Many differences: sources go first, then the rest is counted.
            var many = Enumerable.Range(0, 200).Select(i => new ModSetDifference(ModSetDifferenceKind.Missing, $"a.pkg{i:000}", new SemVersion(1, 0, 0), null, ModSetSource.Repository(Repo))).ToList();
            string big = ModSetRefusal.Encode(new ModSetComparison(many));
            Assert.That(Encoding.UTF8.GetByteCount(big), Is.LessThanOrEqualTo(ModSetRefusal.MaxBytes));
            Assert.That(ModSetRefusal.TryDecode(big, out ModSetComparison cut), Is.True);
            Assert.That(cut.Differences.Count + cut.NotListed, Is.EqualTo(200));
            Assert.That(cut.Lines.Last(), Does.Contain("more"));
        }

        [Test]
        public void RefusalTextFromTheNetworkIsChecked()
        {
            Assert.That(ModSetRefusal.TryDecode(null, out _), Is.False);
            Assert.That(ModSetRefusal.TryDecode("GameVersionMismatch: game version 0.3.0, not 0.4.0", out _), Is.False);
            Assert.That(ModSetRefusal.TryDecode("osmodset1\nM ../x 1.0.0\nM a.ok 1.0.0 r file:///c:/x\nV a.v nope 1.0.0\nQ what\nP a.p 1.0.0 7\nN -3\n", out ModSetComparison c), Is.True);
            ModSetDifference ok = c.Differences.Single();
            Assert.That(ok.Id, Is.EqualTo("a.ok"));
            Assert.That(ok.Source.Kind, Is.EqualTo(ModSourceKind.Unknown), "an unsafe address is never shown");
            Assert.That(c.NotListed, Is.EqualTo(0));
            Assert.That(ModSetRefusal.TryDecode("osmodset1", out ModSetComparison empty), Is.True);
            Assert.That(empty.IsMatch, Is.False, "a refusal is never a match");
            Assert.DoesNotThrow(() => ModSetRefusal.TryDecode("osmodset1\n" + new string('M', 100_000), out _));
        }

        [Test]
        public void TwoEntriesWithOneIdAreRefused()
        {
            Assert.Throws<ModException>(() => new ModSetDigest(Game, Apis, new[]
            {
                new ModSetEntry("a.x", new SemVersion(1, 0, 0), Hash("1")),
                new ModSetEntry("a.x", new SemVersion(1, 0, 1), Hash("2")),
            }));
        }
    }
}
