using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Saving;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Saves that remember the commit of each git package (#586), checking
    /// that commit out again, and refusing an update signed with another key.
    /// Git is faked.
    /// </summary>
    public class ModGitRecordTests
    {
        const string Url = "https://example.org/someone/station-props.git";

        string m_Root;
        string m_Mods;

        [SetUp]
        public void SetUp()
        {
            m_Root = Path.Combine(Path.GetTempPath(), "os-gitrecord-" + Guid.NewGuid().ToString("N"));
            m_Mods = Path.Combine(m_Root, "Mods");
            Directory.CreateDirectory(m_Mods);
        }

        [TearDown]
        public void TearDown()
        {
            if (!Directory.Exists(m_Root)) return;
            foreach (string f in Directory.GetFiles(m_Root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(m_Root, true);
        }

        static string Manifest(string version) => $"id = \"someone.station-props\"\nversion = \"{version}\"\n";

        [Test]
        public void ASaveRecordsTheCommitOfEachGitPackage()
        {
            var git = new CommitsGit();
            git.Push(new Dictionary<string, string> { [ModManifest.FileName] = Manifest("1.0.0") });
            var installer = new GitInstaller(m_Mods, git);
            GitInstallResult installed = installer.Install(Url, string.Empty);
            Assert.That(installed.Error, Is.Null);

            using (ModPackage package = ModPackage.Open(Path.Combine(m_Mods, installed.Source.Folder)))
            using (ModPackage other = ModPackage.FromMemory("id = \"a.other\"\nversion = \"1.0.0\"\n"))
            {
                ModGitRecord record = ModGitRecord.From(new[] { package, other }, GitSourceRegistry.Load(m_Mods), m_Mods);
                Assert.That(record.Entries.Single(), Is.EqualTo(("someone.station-props", Url, git.Commits[0])));

                var stream = new MemoryStream();
                record.Write(new BinaryWriter(stream));
                var file = new SaveFile();
                file.Chunks.Add(new SaveChunk(ModGitRecord.ChunkId, ModGitRecord.Version, stream.ToArray()));
                Assert.That(ModGitRecord.FromSave(file).CommitOf("someone.station-props"), Is.EqualTo(git.Commits[0]));
            }
        }

        [Test]
        public void AHostileRecordIsRefused()
        {
            var stream = new MemoryStream();
            var w = new BinaryWriter(stream);
            w.Write(1);
            w.Write("a.props");
            w.Write("ext::sh -c evil");
            w.Write(new string('a', 40));
            var file = new SaveFile();
            file.Chunks.Add(new SaveChunk(ModGitRecord.ChunkId, 1, stream.ToArray()));
            Assert.That(ModGitRecord.FromSave(file), Is.Null, "an address git would run something for");

            var huge = new SaveFile();
            huge.Chunks.Add(new SaveChunk(ModGitRecord.ChunkId, 1, BitConverter.GetBytes(int.MaxValue)));
            Assert.That(ModGitRecord.FromSave(huge), Is.Null);
        }

        [Test]
        public void ChecksOutTheCommitASaveWasMadeWithAndPinsIt()
        {
            var git = new CommitsGit();
            git.Push(new Dictionary<string, string> { [ModManifest.FileName] = Manifest("1.0.0") });
            var installer = new GitInstaller(m_Mods, git);
            GitSource source = installer.Install(Url, string.Empty).Source;
            string made = source.Commit;
            git.Push(new Dictionary<string, string> { [ModManifest.FileName] = Manifest("1.1.0") });
            Assert.That(installer.Update(source, manual: false).Outcome, Is.EqualTo(GitUpdateOutcome.Updated));

            GitUpdateResult back = installer.CheckOut(source, made);
            Assert.That(back.Outcome, Is.EqualTo(GitUpdateOutcome.Updated), back.Message);
            Assert.That(source.Commit, Is.EqualTo(made));
            Assert.That(source.Pinned, Is.True, "updating at game start leaves it there");
            StringAssert.Contains("1.0.0", File.ReadAllText(Path.Combine(m_Mods, source.Folder, ModManifest.FileName)));

            GitUpdateResult unknown = installer.CheckOut(source, new string('c', 40));
            Assert.That(unknown.Outcome, Is.EqualTo(GitUpdateOutcome.Failed));
            Assert.That(source.Commit, Is.EqualTo(made), "the installed version stays");
            Assert.That(installer.CheckOut(source, "--upload-pack=x").Outcome, Is.EqualTo(GitUpdateOutcome.Failed));
        }

        /// <summary>The files of a package signed with <paramref name="key"/>, as a commit of the fake git.</summary>
        Dictionary<string, string> Signed(string version, ModSigningKey key)
        {
            string folder = Path.Combine(m_Root, "sign-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, ModManifest.FileName), Manifest(version));
            ModSigning.SignFolder(folder, key);
            return Directory.GetFiles(folder).ToDictionary(Path.GetFileName, File.ReadAllText);
        }

        [Test]
        public void AnUpdateSignedWithAnotherKeyIsRefused()
        {
            ModSigningKey author = ModSigningKey.Generate("Author", 2048);
            ModSigningKey stranger = ModSigningKey.Generate("Stranger", 2048);
            var git = new CommitsGit();
            git.Push(Signed("1.0.0", author));
            var installer = new GitInstaller(m_Mods, git);
            GitSource source = installer.Install(Url, string.Empty).Source;

            git.Push(Signed("1.1.0", author));
            Assert.That(installer.Update(source, manual: false).Outcome, Is.EqualTo(GitUpdateOutcome.Updated), "the same key: fine");

            git.Push(Signed("1.2.0", stranger));
            GitUpdateResult r = installer.Update(source, manual: true);
            Assert.That(r.Outcome, Is.EqualTo(GitUpdateOutcome.Refused));
            StringAssert.Contains("1.1.0", File.ReadAllText(Path.Combine(m_Mods, source.Folder, ModManifest.FileName)), "undone");

            git.Push(new Dictionary<string, string> { [ModManifest.FileName] = Manifest("1.3.0") });
            Assert.That(installer.Update(source, manual: true).Outcome, Is.EqualTo(GitUpdateOutcome.Refused), "nor one that drops the signature");
        }

        [Test]
        public void GitNeverInheritsAStrayTokenOrPromptSetting()
        {
            // A game started from a shell that has these set: the child's environment is decided per command.
            string oldSecret = Environment.GetEnvironmentVariable(GitAuth.SecretVariable);
            string oldPrompt = Environment.GetEnvironmentVariable("GCM_INTERACTIVE");
            try
            {
                Environment.SetEnvironmentVariable(GitAuth.SecretVariable, "stray-token");
                Environment.SetEnvironmentVariable("GCM_INTERACTIVE", "never");
                var runner = new ProcessGitRunner();
                System.Diagnostics.ProcessStartInfo plain = runner.StartInfo(null, GitAuth.None, "clone", "--", Url, "dest");
                Assert.That(plain.EnvironmentVariables.ContainsKey(GitAuth.SecretVariable), Is.False);
                System.Diagnostics.ProcessStartInfo prompts = runner.StartInfo(null, new GitAuth(null, null, true));
                Assert.That(prompts.EnvironmentVariables.ContainsKey("GCM_INTERACTIVE"), Is.False, "a manual install may show the sign-in window");
            }
            finally
            {
                Environment.SetEnvironmentVariable(GitAuth.SecretVariable, oldSecret);
                Environment.SetEnvironmentVariable("GCM_INTERACTIVE", oldPrompt);
            }
        }

        [TestCase("Receiving objects:  45% (123/456), 1.20 MiB | 2.00 MiB/s", "Receiving objects", 45)]
        [TestCase("Resolving deltas: 100% (8/8), done.", "Resolving deltas", 100)]
        [TestCase("remote: Counting objects:   7% (1/14)", "Counting objects", 7)]
        [TestCase("Updating files:   0% (0/3)", "Updating files", 0)]
        public void ReadsGitsProgress(string line, string phase, int percent)
        {
            Assert.That(GitProgress.TryParse(line, out string p, out int n), Is.True);
            Assert.That(p, Is.EqualTo(phase));
            Assert.That(n, Is.EqualTo(percent));
        }

        [TestCase("fatal: repository 'x' not found")]
        [TestCase("Receiving objects: 450% (1/2)")]
        [TestCase("Cloning into 'station-props'...")]
        [TestCase("")]
        public void TheRestIsNotProgress(string line)
        {
            Assert.That(GitProgress.TryParse(line, out _, out _), Is.False);
        }

        [Test]
        public void ProgressLinesAreSplitAtCarriageReturnsAndBounded()
        {
            string stderr = "Cloning into 'x'...\nReceiving objects:  10% (1/10)\rReceiving objects:  60% (6/10)\rReceiving objects: 100% (10/10), done.\n"
                + new string('y', 10_000) + "\nfatal: something\n";
            var seen = new List<int>();
            string kept = ChildProcess.ReadLines(new StringReader(stderr), line =>
            {
                if (!GitProgress.TryParse(line, out _, out int percent)) return false;
                seen.Add(percent);
                return true;
            });
            Assert.That(seen, Is.EqualTo(new[] { 10, 60, 100 }));
            Assert.That(kept, Does.Contain("fatal: something"), "the errors stay for the message");
            Assert.That(kept, Does.Not.Contain("Receiving"));
            Assert.That(kept.Split('\n').Max(l => l.Length), Is.LessThanOrEqualTo(ChildProcess.MaxLine), "a long line is cut");

            string flood = ChildProcess.ReadLines(new StringReader(string.Concat(Enumerable.Repeat("error line\n", 20_000))), _ => false);
            Assert.That(flood.Length, Is.LessThanOrEqualTo(ChildProcess.MaxError + 1));
        }

        /// <summary>One branch of commits; clone and pull take the latest, reset any known commit.</summary>
        sealed class CommitsGit : IGitRunner
        {
            public readonly List<string> Commits = new List<string>();
            readonly List<Dictionary<string, string>> m_Files = new List<Dictionary<string, string>>();

            public void Push(Dictionary<string, string> files)
            {
                Commits.Add((Commits.Count + 1).ToString("x").PadLeft(40, '0'));
                m_Files.Add(files);
            }

            public bool IsAvailable(out string detail)
            {
                detail = "fake";
                return true;
            }

            void Checkout(string folder, int index)
            {
                foreach (string f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                    .Where(f => !f.Substring(folder.Length).TrimStart('/', '\\').StartsWith(".git", StringComparison.Ordinal)))
                {
                    File.Delete(f);
                }

                foreach (KeyValuePair<string, string> file in m_Files[index])
                {
                    File.WriteAllText(Path.Combine(folder, file.Key), file.Value);
                }

                File.WriteAllText(Path.Combine(folder, ".git", "HEAD"), Commits[index]);
            }

            public GitResult Clone(string url, string reference, string destination, GitAuth auth)
            {
                Directory.CreateDirectory(Path.Combine(destination, ".git"));
                Checkout(destination, Commits.Count - 1);
                return GitResult.Success();
            }

            public GitResult Pull(string folder, string reference, GitAuth auth)
            {
                Checkout(folder, Commits.Count - 1);
                return GitResult.Success();
            }

            public GitResult Head(string folder) => GitResult.Success(File.ReadAllText(Path.Combine(folder, ".git", "HEAD")));

            public GitResult ResetHard(string folder, string commit)
            {
                int i = Commits.IndexOf(commit);
                if (i < 0) return GitResult.Failure("unknown commit");
                Checkout(folder, i);
                return GitResult.Success();
            }
        }
    }
}
