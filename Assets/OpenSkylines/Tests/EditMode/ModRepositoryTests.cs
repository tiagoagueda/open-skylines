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
    /// Package repositories (#362): the index format, the registry, planning
    /// with the resolver, installing with dependencies, the download checks
    /// (size, checksum, manifest, signature), updates and removal. Downloads
    /// are faked from a local folder, so no network is used.
    /// </summary>
    public class ModRepositoryTests
    {
        const string Base = "https://example.org/repo/";
        const string IndexUrl = Base + "index.json";

        string m_Root;
        string m_Mods;
        string m_Server;
        FakeTransport m_Transport;
        RepositoryClient m_Client;

        /// <summary>The versions published on the fake server, written into its index.</summary>
        readonly List<string> m_Entries = new List<string>();

        [SetUp]
        public void SetUp()
        {
            m_Root = Path.Combine(Path.GetTempPath(), "os-repo-tests-" + Guid.NewGuid().ToString("N"));
            m_Mods = Path.Combine(m_Root, "Mods");
            m_Server = Path.Combine(m_Root, "server");
            Directory.CreateDirectory(m_Server);
            m_Transport = new FakeTransport(m_Server);
            m_Entries.Clear();
            m_Client = NewClient();
        }

        RepositoryClient NewClient(ModTrust trust = null)
        {
            var client = new RepositoryClient(m_Mods, m_Transport, trust);
            client.Registry.Repositories.Clear();
            client.Registry.Repositories.Add(IndexUrl);
            return client;
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(m_Root)) Directory.Delete(m_Root, true);
        }

        // --- Building the fake server ---------------------------------------

        /// <summary>Packs a package into the server folder and returns its file name.</summary>
        string Publish(string id, string version, string manifestExtra = "", ModSigningKey key = null, Action<string> beforePack = null)
        {
            string folder = Path.Combine(m_Root, "src", id + "-" + version);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, ModManifest.FileName), $"id = \"{id}\"\nversion = \"{version}\"\n{manifestExtra}\n");
            File.WriteAllText(Path.Combine(folder, "readme.txt"), $"{id} {version}");
            string name = $"{id}-{version}.osmod";
            string output = Path.Combine(m_Server, name);
            if (key != null) ModSigning.SignFolder(folder, key);
            beforePack?.Invoke(folder);
            ModPackage.Pack(folder, output);
            return name;
        }

        /// <summary>An index entry for a published file; <paramref name="json"/> adds fields (dependencies, game...).</summary>
        void List(string id, string version, string file, string json = "", string sha = null, long? size = null)
        {
            string path = Path.Combine(m_Server, file);
            m_Entries.Add($"{{\"id\":\"{id}\",\"name\":\"{id} name\",\"category\":\"props\",\"versions\":[{{\"version\":\"{version}\",\"url\":\"{file}\"," +
                          $"\"sha256\":\"{sha ?? RepositoryClient.Sha256Of(path)}\",\"size\":{size ?? new FileInfo(path).Length}{json}}}]}}");
        }

        /// <summary>Writes index.json from the entries; one package id may appear in several entries (merged here by id).</summary>
        void WriteIndex()
        {
            // Merge entries with the same id into one package with several versions.
            var packages = new Dictionary<string, List<string>>();
            var heads = new Dictionary<string, string>();
            foreach (string e in m_Entries)
            {
                string id = e.Substring(7, e.IndexOf('"', 7) - 7);
                int v = e.IndexOf("\"versions\":[", StringComparison.Ordinal);
                heads[id] = e.Substring(0, v);
                string version = e.Substring(v + "\"versions\":[".Length);
                version = version.Substring(0, version.Length - 2);
                if (!packages.TryGetValue(id, out List<string> list)) packages[id] = list = new List<string>();
                list.Add(version);
            }

            string body = string.Join(",", packages.Select(p => heads[p.Key] + "\"versions\":[" + string.Join(",", p.Value) + "]}"));
            File.WriteAllText(Path.Combine(m_Server, "index.json"), "{\"format\":1,\"name\":\"Test repository\",\"packages\":[" + body + "]}");
        }

        List<ModPackage> Installed() => ModPackage.OpenFolder(m_Mods);

        static void DisposeAll(List<ModPackage> packages)
        {
            foreach (ModPackage p in packages) p.Dispose();
        }

        // --- Addresses and the index ----------------------------------------

        [TestCase("https://example.org/index.json")]
        [TestCase("https://codeberg.org/someone/content/raw/branch/main/index.json")]
        public void AcceptsHttpsIndexes(string url)
        {
            Assert.That(RepositoryAddress.IsValid(url, out string error), Is.True, error);
        }

        [TestCase("")]
        [TestCase("http://example.org/index.json")]
        [TestCase("file:///C:/index.json")]
        [TestCase("C:\\index.json")]
        [TestCase("https://user:secret@example.org/index.json")]
        [TestCase("https://example.org/a b.json")]
        [TestCase("ftp://example.org/index.json")]
        public void RefusesOtherAddresses(string url)
        {
            Assert.That(RepositoryAddress.IsValid(url, out string error), Is.False);
            Assert.That(error, Is.Not.Empty);
        }

        [Test]
        public void ResolvesDownloadsAgainstTheIndex()
        {
            Assert.That(RepositoryAddress.Resolve(IndexUrl, "a-1.0.0.osmod"), Is.EqualTo(Base + "a-1.0.0.osmod"));
            Assert.That(RepositoryAddress.Resolve(IndexUrl, "https://cdn.example.net/a.osmod"), Is.EqualTo("https://cdn.example.net/a.osmod"));
            Assert.That(RepositoryAddress.Resolve(IndexUrl, "http://cdn.example.net/a.osmod"), Is.Null);
            Assert.That(RepositoryAddress.Resolve(IndexUrl, "file:///etc/passwd"), Is.Null);
        }

        [Test]
        public void ParsesAnIndexIntoStandInPackages()
        {
            string sha = new string('a', 64);
            string json = "{\"format\":1,\"name\":\"Community\",\"packages\":[{\"id\":\"someone.station-props\",\"name\":\"Station props\",\"author\":\"Someone\"," +
                          "\"description\":\"Benches and clocks\",\"category\":[\"props\",\"transport\"],\"versions\":[" +
                          $"{{\"version\":\"1.0.0\",\"url\":\"someone.station-props-1.0.0.osmod\",\"sha256\":\"{sha}\",\"size\":10}}," +
                          $"{{\"version\":\"1.2.0\",\"url\":\"https://cdn.example.net/p.osmod\",\"sha256\":\"{sha}\",\"size\":20,\"game\":\">=0.1\",\"api\":\"1\",\"kind\":[\"assets\",\"lua\"]," +
                          "\"dependencies\":{\"core.rail\":\">=1.0\"},\"conflicts\":{\"other.props\":\"*\"}}]}]}";
            var errors = new List<string>();
            RepositoryIndex index = RepositoryIndex.Parse(json, IndexUrl, errors);
            Assert.That(errors, Is.Empty);
            Assert.That(index.Name, Is.EqualTo("Community"));
            RepositoryPackage p = index.Find("someone.station-props");
            Assert.That(p.Versions.Count, Is.EqualTo(2));
            Assert.That(p.Author, Is.EqualTo("Someone"));
            RepositoryVersion newest = p.Newest;
            Assert.That(newest.Version, Is.EqualTo(new SemVersion(1, 2, 0)));
            Assert.That(newest.Url, Is.EqualTo("https://cdn.example.net/p.osmod"));
            Assert.That(p.Versions[0].Url, Is.EqualTo(Base + "someone.station-props-1.0.0.osmod"));
            Assert.That(newest.FileName, Is.EqualTo("someone.station-props-1.2.0.osmod"));
            ModManifest m = newest.Manifest;
            Assert.That(m.Name, Is.EqualTo("Station props"));
            Assert.That(m.Kind, Is.EqualTo(ModKind.Assets | ModKind.Lua));
            Assert.That(m.Dependencies.ContainsKey("core.rail"), Is.True);
            Assert.That(m.Conflicts.ContainsKey("other.props"), Is.True);
            Assert.That(m.Categories, Is.EqualTo(new[] { ModCategory.Props, ModCategory.Transport }));
        }

        [Test]
        public void SkipsEntriesThatAreNotValid()
        {
            string sha = new string('b', 64);
            string V(string version, string url = "x.osmod", string s = null, string size = "5", string extra = "") =>
                $"{{\"version\":\"{version}\",\"url\":\"{url}\",\"sha256\":\"{s ?? sha}\",\"size\":{size}{extra}}}";
            string json = "{\"format\":1,\"packages\":[" +
                          $"{{\"id\":\"core.rail\",\"versions\":[{V("1.0.0")}]}}," + // the game's own packages never come from a repository
                          $"{{\"id\":\"Not Valid\",\"versions\":[{V("1.0.0")}]}}," +
                          "{\"id\":\"someone.ok\",\"versions\":[" +
                          V("nope") + "," +
                          V("1.0.1", url: "http://example.org/x.osmod") + "," +
                          V("1.0.2", s: "1234") + "," +
                          V("1.0.3", size: "0") + "," +
                          V("1.0.4", extra: ",\"game\":\"not a range\"") + "," +
                          V("1.0.5", extra: ",\"key\":\"short\"") + "," +
                          V("1.0.6", extra: ",\"kind\":[\"native\"]") + "," +
                          V("2.0.0") + "," + V("2.0.0") + "]}]}";
            var errors = new List<string>();
            RepositoryIndex index = RepositoryIndex.Parse(json, IndexUrl, errors);
            Assert.That(index.Packages.Select(p => p.Id), Is.EqualTo(new[] { "someone.ok" }));
            Assert.That(index.Packages[0].Versions.Select(v => v.Version.ToString()), Is.EqualTo(new[] { "2.0.0" }));
            Assert.That(errors.Count, Is.EqualTo(10));
        }

        [Test]
        public void HugeIndexesAreCappedAndStayQuick()
        {
            // #516: duplicate checks were quadratic and nothing bounded versions per package or packages per index.
            string sha = new string('b', 64);
            var versions = string.Join(",", Enumerable.Range(0, RepositoryIndex.MaxVersionsPerPackage + 50)
                .Select(i => $"{{\"version\":\"1.0.{i}\",\"url\":\"x.osmod\",\"sha256\":\"{sha}\",\"size\":5}}"));
            var packages = string.Join(",", Enumerable.Range(0, RepositoryIndex.MaxPackages + 10)
                .Select(i => $"{{\"id\":\"many.p{i}\",\"versions\":[{{\"version\":\"1.0.0\",\"url\":\"x.osmod\",\"sha256\":\"{sha}\",\"size\":5}}]}}"));
            string json = "{\"format\":1,\"packages\":[" + $"{{\"id\":\"many.versions\",\"versions\":[{versions}]}}," + packages + "]}";
            var errors = new List<string>();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            RepositoryIndex index = RepositoryIndex.Parse(json, IndexUrl, errors);
            Assert.That(index.Packages.Count, Is.EqualTo(RepositoryIndex.MaxPackages));
            Assert.That(index.Find("many.versions").Versions.Count, Is.EqualTo(RepositoryIndex.MaxVersionsPerPackage));
            Assert.That(errors.Count, Is.EqualTo(2), string.Join("; ", errors.Take(5)));
            Assert.That(watch.Elapsed.TotalSeconds, Is.LessThan(60));
        }

        [Test]
        public void RefusesAnIndexOfAnotherFormat()
        {
            var errors = new List<string>();
            RepositoryIndex index = RepositoryIndex.Parse("{\"format\":2,\"packages\":[]}", IndexUrl, errors);
            Assert.That(index.Packages, Is.Empty);
            Assert.That(errors.Single(), Does.Contain("format 2"));
            Assert.That(RepositoryIndex.Parse("not json", IndexUrl, errors).Packages, Is.Empty);
        }

        // --- The registry ----------------------------------------------------

        [Test]
        public void RegistryRoundTripsAndDropsBadEntries()
        {
            var registry = new RepositoryRegistry { CheckOnStart = false };
            registry.Repositories.Add(IndexUrl);
            registry.Installed.Add(new RepositoryInstall
            {
                File = "someone.a-1.0.0.osmod", Id = "someone.a", Version = new SemVersion(1, 0, 0), Repository = IndexUrl,
                Sha256 = new string('c', 64), Signature = ModSignatureStatus.UnknownKey, Signer = "Someone", Key = new string('d', 64),
            });
            RepositoryRegistry back = RepositoryRegistry.Parse(registry.ToToml());
            Assert.That(back.CheckOnStart, Is.False);
            Assert.That(back.Repositories, Is.EqualTo(new[] { IndexUrl }));
            RepositoryInstall i = back.Installed.Single();
            Assert.That(i.Id, Is.EqualTo("someone.a"));
            Assert.That(i.Signature, Is.EqualTo(ModSignatureStatus.UnknownKey));
            Assert.That(i.Key, Is.EqualTo(new string('d', 64)));

            string bad = "repositories = [\"http://example.org/index.json\"]\n" +
                         "[\"../../evil-1.0.0.osmod\"]\nid = \"someone.evil\"\nversion = \"1.0.0\"\nrepository = \"" + IndexUrl + "\"\n" +
                         "[\"someone.b-1.0.0.osmod\"]\nid = \"someone.other\"\nversion = \"1.0.0\"\nrepository = \"" + IndexUrl + "\"\n";
            var errors = new List<string>();
            RepositoryRegistry parsed = RepositoryRegistry.Parse(bad, errors);
            Assert.That(parsed.Repositories, Is.Empty);
            Assert.That(parsed.Installed, Is.Empty);
            Assert.That(errors.Count, Is.EqualTo(3));
        }

        [Test]
        public void NewRegistryListsTheGamesRepository()
        {
            Assert.That(RepositoryRegistry.Load(m_Mods).Repositories, Is.EqualTo(new[] { RepositoryRegistry.DefaultRepository }));
            Assert.That(RepositoryAddress.IsValid(RepositoryRegistry.DefaultRepository, out _), Is.True);
        }

        // --- Installing ------------------------------------------------------

        [Test]
        public void InstallsAPackageWithItsDependency()
        {
            List("someone.base", "1.0.0", Publish("someone.base", "1.0.0"));
            List("someone.props", "2.0.0", Publish("someone.props", "2.0.0", "[dependencies]\n\"someone.base\" = \"^1.0\""),
                ",\"dependencies\":{\"someone.base\":\"^1.0\"}");
            WriteIndex();
            m_Client.Refresh();
            Assert.That(m_Client.IndexErrors, Is.Empty);

            RepositoryPlan plan = m_Client.Plan("someone.props", new List<ModPackage>());
            Assert.That(plan.Success, Is.True, string.Join(" ", plan.Errors));
            Assert.That(plan.Downloads.Select(d => d.ToString()), Is.EqualTo(new[] { "someone.base 1.0.0", "someone.props 2.0.0" }));

            RepositoryInstallResult result = m_Client.Install("someone.props", new List<ModPackage>());
            Assert.That(result.Success, Is.True, result.Error);
            Assert.That(File.Exists(Path.Combine(m_Mods, "someone.props-2.0.0.osmod")), Is.True);
            Assert.That(File.Exists(Path.Combine(m_Mods, "someone.base-1.0.0.osmod")), Is.True);
            Assert.That(Directory.Exists(Path.Combine(m_Mods, RepositoryClient.StagingFolder)), Is.False);

            RepositoryRegistry saved = RepositoryRegistry.Load(m_Mods);
            Assert.That(saved.Installed.Select(i => i.File).OrderBy(f => f), Is.EqualTo(new[] { "someone.base-1.0.0.osmod", "someone.props-2.0.0.osmod" }));
            Assert.That(saved.Installed.All(i => i.Signature == ModSignatureStatus.Unsigned), Is.True);

            List<ModPackage> installed = Installed();
            try
            {
                Assert.That(ModResolver.Resolve(installed, new[] { new ModRequest("someone.props") }).Success, Is.True);
                Assert.That(m_Client.SourceOf(installed.First(p => p.Id == "someone.props").Location).Repository, Is.EqualTo(IndexUrl));
                Assert.That(m_Client.Install("someone.props", installed).Error, Does.Contain("already installed"));
            }
            finally
            {
                DisposeAll(installed);
            }
        }

        [Test]
        public void DoesNotDownloadADependencyAlreadyInstalled()
        {
            List("someone.base", "1.0.0", Publish("someone.base", "1.0.0"));
            List("someone.props", "2.0.0", Publish("someone.props", "2.0.0", "[dependencies]\n\"someone.base\" = \"^1.0\""),
                ",\"dependencies\":{\"someone.base\":\"^1.0\"}");
            WriteIndex();
            m_Client.Refresh();
            var installed = new List<ModPackage> { ModPackage.FromMemory("id = \"someone.base\"\nversion = \"1.0.0\"\n") };
            RepositoryPlan plan = m_Client.Plan("someone.props", installed);
            Assert.That(plan.Downloads.Select(d => d.Id), Is.EqualTo(new[] { "someone.props" }));
        }

        [Test]
        public void ExplainsWhatCannotBeInstalled()
        {
            List("someone.props", "2.0.0", Publish("someone.props", "2.0.0", "[dependencies]\n\"someone.missing\" = \"^1.0\""),
                ",\"dependencies\":{\"someone.missing\":\"^1.0\"}");
            List("someone.future", "1.0.0", Publish("someone.future", "1.0.0", "game = \">=99.0\""), ",\"game\":\">=99.0\"");
            WriteIndex();
            m_Client.Refresh();
            RepositoryInstallResult missing = m_Client.Install("someone.props", new List<ModPackage>());
            Assert.That(missing.Success, Is.False);
            Assert.That(missing.Error, Does.Contain("someone.missing"));
            Assert.That(m_Client.Install("someone.future", new List<ModPackage>()).Success, Is.False);
            Assert.That(m_Client.Plan("someone.nowhere", new List<ModPackage>()).Errors.Single(), Does.Contain("someone.nowhere"));
            Assert.That(Directory.Exists(m_Mods) ? Directory.GetFiles(m_Mods, "*.osmod") : new string[0], Is.Empty);
        }

        [Test]
        public void RefusesAFileWhoseChecksumDiffersAndRollsBack()
        {
            List("someone.base", "1.0.0", Publish("someone.base", "1.0.0"));
            string file = Publish("someone.props", "2.0.0", "[dependencies]\n\"someone.base\" = \"^1.0\"");
            List("someone.props", "2.0.0", file, ",\"dependencies\":{\"someone.base\":\"^1.0\"}", sha: new string('0', 64));
            WriteIndex();
            m_Client.Refresh();
            RepositoryInstallResult result = m_Client.Install("someone.props", new List<ModPackage>());
            Assert.That(result.Success, Is.False);
            Assert.That(result.Error, Does.Contain("checksum"));
            Assert.That(Directory.GetFiles(m_Mods, "*.osmod"), Is.Empty, "the dependency moved in first is removed again");
            Assert.That(RepositoryRegistry.Load(m_Mods).Installed, Is.Empty);
        }

        [Test]
        public void RefusesAFileOfAnotherSize()
        {
            string file = Publish("someone.props", "1.0.0");
            List("someone.props", "1.0.0", file, size: new FileInfo(Path.Combine(m_Server, file)).Length + 1);
            WriteIndex();
            m_Client.Refresh();
            Assert.That(m_Client.Install("someone.props", new List<ModPackage>()).Error, Does.Contain("size"));
        }

        [Test]
        public void RefusesAFileThatHoldsAnotherPackage()
        {
            // The index says 1.0.0 and the checksum matches, but the file is version 1.0.1.
            string real = Publish("someone.props", "1.0.1");
            File.Move(Path.Combine(m_Server, real), Path.Combine(m_Server, "someone.props-1.0.0.osmod"));
            List("someone.props", "1.0.0", "someone.props-1.0.0.osmod");
            WriteIndex();
            m_Client.Refresh();
            RepositoryInstallResult result = m_Client.Install("someone.props", new List<ModPackage>());
            Assert.That(result.Error, Does.Contain("someone.props 1.0.1"));
            Assert.That(Directory.GetFiles(m_Mods, "*.osmod"), Is.Empty);
        }

        [Test]
        public void ReportsADownloadThatFails()
        {
            List("someone.props", "1.0.0", Publish("someone.props", "1.0.0"));
            WriteIndex();
            m_Client.Refresh();
            m_Transport.Offline = true;
            RepositoryInstallResult result = m_Client.Install("someone.props", new List<ModPackage>());
            Assert.That(result.Error, Does.Contain("could not be downloaded"));
        }

        // --- Signatures (#361) ----------------------------------------------

        static ModSigningKey s_Key;
        static ModSigningKey s_OtherKey;

        static ModSigningKey Key => s_Key ??= ModSigningKey.Generate("Tester", 2048);
        static ModSigningKey OtherKey => s_OtherKey ??= ModSigningKey.Generate("Someone else", 2048);

        [Test]
        public void RecordsTheSignatureOfWhatItInstalls()
        {
            List("someone.props", "1.0.0", Publish("someone.props", "1.0.0", key: Key));
            WriteIndex();
            ModTrust trust = ModTrust.GameOnly();
            trust.Trust(Key.PublicKey.Fingerprint, "Tester");
            m_Client = NewClient(trust);
            m_Client.Refresh();
            RepositoryInstallResult result = m_Client.Install("someone.props", new List<ModPackage>());
            Assert.That(result.Success, Is.True, result.Error);
            RepositoryInstall i = result.Installed.Single();
            Assert.That(i.Signature, Is.EqualTo(ModSignatureStatus.Trusted));
            Assert.That(i.Signer, Is.EqualTo("Tester"));
            Assert.That(i.Key, Is.EqualTo(Key.PublicKey.Fingerprint));
        }

        [Test]
        public void RefusesAPackageChangedAfterSigning()
        {
            string file = Publish("someone.props", "1.0.0", key: Key, beforePack: folder => File.WriteAllText(Path.Combine(folder, "readme.txt"), "changed"));
            List("someone.props", "1.0.0", file);
            WriteIndex();
            m_Client.Refresh();
            RepositoryInstallResult result = m_Client.Install("someone.props", new List<ModPackage>());
            Assert.That(result.Success, Is.False);
            Assert.That(result.Error, Does.Contain("signature"));
            Assert.That(Directory.GetFiles(m_Mods, "*.osmod"), Is.Empty);
        }

        [Test]
        public void RefusesAPackageNotSignedWithTheIndexKey()
        {
            List("someone.signed", "1.0.0", Publish("someone.signed", "1.0.0", key: OtherKey), $",\"key\":\"{Key.PublicKey.Fingerprint}\"");
            List("someone.unsigned", "1.0.0", Publish("someone.unsigned", "1.0.0"), $",\"key\":\"{Key.PublicKey.Fingerprint}\"");
            List("someone.good", "1.0.0", Publish("someone.good", "1.0.0", key: Key), $",\"key\":\"{Key.PublicKey.Fingerprint}\"");
            WriteIndex();
            m_Client.Refresh();
            Assert.That(m_Client.Install("someone.signed", new List<ModPackage>()).Error, Does.Contain("is signed with"));
            Assert.That(m_Client.Install("someone.unsigned", new List<ModPackage>()).Error, Does.Contain("not signed"));
            Assert.That(m_Client.Install("someone.good", new List<ModPackage>()).Success, Is.True);
        }

        [Test]
        public void AnUpdateMustKeepTheSigningKey()
        {
            List("someone.props", "1.0.0", Publish("someone.props", "1.0.0", key: Key));
            WriteIndex();
            m_Client.Refresh();
            Assert.That(m_Client.Install("someone.props", new List<ModPackage>()).Success, Is.True);

            List("someone.props", "1.1.0", Publish("someone.props", "1.1.0"));
            WriteIndex();
            m_Client.Refresh();
            List<ModPackage> installed = Installed();
            try
            {
                RepositoryInstallResult update = m_Client.Update("someone.props", installed);
                Assert.That(update.Success, Is.False);
                Assert.That(update.Error, Does.Contain("not signed"));
                Assert.That(File.Exists(Path.Combine(m_Mods, "someone.props-1.0.0.osmod")), Is.True);
            }
            finally
            {
                DisposeAll(installed);
            }
        }

        // --- Updates ---------------------------------------------------------

        [Test]
        public void FindsAndInstallsUpdatesAndRemovesTheOldFile()
        {
            List("someone.props", "1.0.0", Publish("someone.props", "1.0.0"));
            WriteIndex();
            m_Client.Refresh();
            Assert.That(m_Client.Install("someone.props", new List<ModPackage>()).Success, Is.True);

            List<ModPackage> installed = Installed();
            Assert.That(m_Client.Updates(installed), Is.Empty);
            DisposeAll(installed);

            List("someone.props", "1.1.0", Publish("someone.props", "1.1.0", "kind = [\"assets\", \"csharp\"]"), ",\"kind\":[\"assets\",\"csharp\"]");
            List("someone.props", "3.0.0", Publish("someone.props", "3.0.0", "game = \">=99.0\""), ",\"game\":\">=99.0\"");
            WriteIndex();
            m_Client.Refresh();
            installed = Installed();
            try
            {
                RepositoryUpdate update = m_Client.Updates(installed).Single();
                Assert.That(update.Installed, Is.EqualTo(new SemVersion(1, 0, 0)));
                Assert.That(update.Available.Version, Is.EqualTo(new SemVersion(1, 1, 0)), "the newest that loads on this game");
                Assert.That(update.AddsCode, Is.True);
            }
            finally
            {
                DisposeAll(installed);
            }

            installed = Installed();
            RepositoryInstallResult result;
            try
            {
                result = m_Client.Update("someone.props", installed);
            }
            finally
            {
                DisposeAll(installed);
            }

            Assert.That(result.Success, Is.True, result.Error);
            Assert.That(result.Removed, Is.EqualTo(new[] { "someone.props-1.0.0.osmod" }));
            Assert.That(Directory.GetFiles(m_Mods, "*.osmod").Select(Path.GetFileName), Is.EqualTo(new[] { "someone.props-1.1.0.osmod" }));
            Assert.That(RepositoryRegistry.Load(m_Mods).Installed.Single().Version, Is.EqualTo(new SemVersion(1, 1, 0)));
        }

        [Test]
        public void KeepsAnOldVersionAnotherPackageNeeds()
        {
            List("someone.props", "1.0.0", Publish("someone.props", "1.0.0"));
            List("someone.props", "2.0.0", Publish("someone.props", "2.0.0"));
            WriteIndex();
            m_Client.Refresh();
            Assert.That(m_Client.Install("someone.props", new List<ModPackage>(), new SemVersion(1, 0, 0)).Success, Is.True);
            var installed = Installed();
            installed.Add(ModPackage.FromMemory("id = \"someone.station\"\nversion = \"1.0.0\"\n[dependencies]\n\"someone.props\" = \"^1.0\"\n"));
            try
            {
                RepositoryInstallResult result = m_Client.Update("someone.props", installed);
                Assert.That(result.Success, Is.True, result.Error);
                Assert.That(result.Removed, Is.Empty);
                Assert.That(Directory.GetFiles(m_Mods, "*.osmod").Length, Is.EqualTo(2));
            }
            finally
            {
                DisposeAll(installed);
            }
        }

        [Test]
        public void BrowsesTheCachedIndexOffline()
        {
            List("someone.props", "1.0.0", Publish("someone.props", "1.0.0"));
            WriteIndex();
            m_Client.Refresh();
            Assert.That(m_Client.Indexes.Single().FromCache, Is.False);

            m_Transport.Offline = true;
            RepositoryClient later = NewClient();
            IReadOnlyList<RepositoryIndex> indexes = later.Refresh();
            Assert.That(indexes.Single().FromCache, Is.True);
            Assert.That(later.Catalog().Single().Id, Is.EqualTo("someone.props"));
            Assert.That(later.IndexErrors.Single(), Does.Contain("could not be reached"));
        }

        [Test]
        public void TheFirstRepositoryWinsASharedVersion()
        {
            string sha = new string('e', 64);
            string Index(string url) => "{\"format\":1,\"packages\":[{\"id\":\"someone.props\",\"versions\":[" +
                                        $"{{\"version\":\"1.0.0\",\"url\":\"{url}\",\"sha256\":\"{sha}\",\"size\":1}}]}}]}}";
            File.WriteAllText(Path.Combine(m_Server, "index.json"), Index("first.osmod"));
            File.WriteAllText(Path.Combine(m_Server, "second.json"), Index("second.osmod"));
            m_Client.Registry.Repositories.Add(Base + "second.json");
            m_Client.Refresh();
            List<RepositoryVersion> versions = m_Client.Catalog().Single().Versions;
            Assert.That(versions.Single().Url, Is.EqualTo(Base + "first.osmod"));
        }

        [Test]
        public void AddsAndRemovesRepositories()
        {
            Assert.That(m_Client.AddRepository("http://example.org/index.json", out string error), Is.False);
            Assert.That(error, Is.Not.Empty);
            Assert.That(m_Client.AddRepository(Base + "other.json", out error), Is.True, error);
            Assert.That(m_Client.AddRepository(Base + "OTHER.json/", out _), Is.False, "the same index, spelt differently");
            m_Client.RemoveRepository(Base + "other.json");
            Assert.That(RepositoryRegistry.Load(m_Mods).Repositories, Is.EqualTo(new[] { IndexUrl }));
        }

        [Test]
        public void RemovesOnlyWhatItInstalled()
        {
            List("someone.props", "1.0.0", Publish("someone.props", "1.0.0"));
            WriteIndex();
            m_Client.Refresh();
            Assert.That(m_Client.Install("someone.props", new List<ModPackage>()).Success, Is.True);
            File.WriteAllText(Path.Combine(m_Mods, "someone.mine-1.0.0.osmod"), "hand copied");
            Assert.That(m_Client.Remove("someone.mine-1.0.0.osmod", out string error), Is.False);
            Assert.That(error, Is.Not.Empty);
            Assert.That(m_Client.Remove("someone.props-1.0.0.osmod", out error), Is.True, error);
            Assert.That(Directory.GetFiles(m_Mods, "*.osmod").Select(Path.GetFileName), Is.EqualTo(new[] { "someone.mine-1.0.0.osmod" }));
            Assert.That(RepositoryRegistry.Load(m_Mods).Installed, Is.Empty);
        }

        /// <summary>Serves files from a local folder for https://example.org/repo/ addresses.</summary>
        sealed class FakeTransport : IRepositoryTransport
        {
            readonly string m_Folder;
            public bool Offline;
            public readonly List<string> Requests = new List<string>();

            public FakeTransport(string folder) => m_Folder = folder;

            public bool Download(string url, string destination, long maxBytes, out string error)
            {
                Requests.Add(url);
                error = null;
                if (Offline)
                {
                    error = "offline";
                    return false;
                }

                if (!url.StartsWith(Base, StringComparison.Ordinal) || !File.Exists(Path.Combine(m_Folder, url.Substring(Base.Length))))
                {
                    error = "404 Not Found";
                    return false;
                }

                byte[] bytes = File.ReadAllBytes(Path.Combine(m_Folder, url.Substring(Base.Length)));
                if (bytes.Length > maxBytes)
                {
                    error = "too large";
                    return false;
                }

                File.WriteAllBytes(destination, bytes);
                return true;
            }
        }
    }
}
