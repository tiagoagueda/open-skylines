using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Packages installed from a git repository (#405): address checks, the
    /// folder chosen, the registry, install, update on game start, pinning,
    /// undoing a bad update and removing. Git is faked, so no git is needed.
    /// </summary>
    public class GitSourcesTests
    {
        const string Url = "https://example.org/someone/station-props.git";

        static string Manifest(string version, string extra = "") =>
            $"id = \"someone.station-props\"\nversion = \"{version}\"\n{extra}\n";

        string m_Mods;
        FakeGit m_Git;
        GitInstaller m_Installer;

        [SetUp]
        public void SetUp()
        {
            m_Mods = Path.Combine(Path.GetTempPath(), "os-git-tests-" + Guid.NewGuid().ToString("N"), "Mods");
            m_Git = new FakeGit();
            m_Installer = new GitInstaller(m_Mods, m_Git);
        }

        [TearDown]
        public void TearDown()
        {
            string root = Path.GetDirectoryName(m_Mods);
            if (Directory.Exists(root))
            {
                foreach (string f in Directory.GetFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(root, true);
            }
        }

        [TestCase("https://example.org/someone/props.git")]
        [TestCase("https://codeberg.org/someone/props")]
        [TestCase("ssh://git@example.org/someone/props.git")]
        [TestCase("ssh://example.org:2222/someone/props.git")]
        [TestCase("ssh://first.last_1@example.org/someone/props.git")]
        [TestCase("git@example.org:someone/props.git")]
        public void AcceptsHttpsAndSshAddresses(string url)
        {
            Assert.That(GitAddress.IsValidUrl(url, out string error), Is.True, error);
        }

        [TestCase("")]
        [TestCase("http://example.org/someone/props.git")] // not encrypted
        [TestCase("file:///C:/Users/me/props")]
        [TestCase("C:\\Users\\me\\props")]
        [TestCase("../props")]
        [TestCase("ext::sh -c touch% /tmp/pwned")]
        [TestCase("--upload-pack=touch /tmp/pwned")]
        [TestCase("-oProxyCommand=calc@host:repo")]
        [TestCase("https://user:secret@example.org/someone/props.git")]
        [TestCase("https://example.org/")]
        [TestCase("https://example.org/a b")]
        [TestCase("https://example.org/a;rm")]
        [TestCase("git://example.org/props.git")]
        [TestCase("ssh://-oProxyCommand=calc@example.org/someone/props.git")] // #520: the user name is an ssh argument
        [TestCase("ssh://-oProxyCommand@example.org/someone/props.git")]
        [TestCase("ssh://user=x@example.org/someone/props.git")]
        [TestCase("ssh://%2DoProxyCommand@example.org/someone/props.git")] // git decodes it back into "-o..."
        [TestCase("ssh://git:secret@example.org/someone/props.git")]
        [TestCase("ssh://%2Dhost/someone/props.git")]
        public void RefusesEverythingElse(string url)
        {
            Assert.That(GitAddress.IsValidUrl(url, out string error), Is.False);
            Assert.That(error, Is.Not.Empty);
        }

        [TestCase("", true)]
        [TestCase("main", true)]
        [TestCase("release/1.2", true)]
        [TestCase("v1.2.0", true)]
        [TestCase("-delete", false)]
        [TestCase("a..b", false)]
        [TestCase("a b", false)]
        [TestCase("main.lock", false)]
        [TestCase("feature/", false)]
        [TestCase(".hidden", false)]
        [TestCase("a@{1}", false)]
        public void ChecksBranchAndTagNames(string reference, bool valid)
        {
            Assert.That(GitAddress.IsValidRef(reference, out _), Is.EqualTo(valid));
        }

        [Test]
        public void PicksAFolderFromTheAddress()
        {
            Assert.That(GitAddress.FolderNameFor(Url, new string[0]), Is.EqualTo("station-props"));
            Assert.That(GitAddress.FolderNameFor("git@example.org:Someone/My Props!.git", new string[0]), Is.EqualTo("my-props"));
            Assert.That(GitAddress.FolderNameFor(Url, new[] { "Station-Props", "station-props-2" }), Is.EqualTo("station-props-3"));
            Assert.That(GitAddress.FolderNameFor("https://example.org/a/...git", new string[0]), Is.EqualTo("package"));
            Assert.That(GitAddress.IsValidFolder(GitAddress.FolderNameFor("https://example.org/a/..", new string[0])), Is.True);
        }

        [Test]
        public void RegistryRoundTripsAndDropsUnsafeEntries()
        {
            var registry = new GitSourceRegistry { AutoUpdate = false };
            registry.Sources.Add(new GitSource { Folder = "props", Url = Url, Ref = "main", Pinned = true, Commit = new string('a', 40) });
            GitSourceRegistry back = GitSourceRegistry.Parse(registry.ToToml());
            Assert.That(back.AutoUpdate, Is.False);
            Assert.That(back.Sources.Count, Is.EqualTo(1));
            Assert.That(back.Sources[0].Url, Is.EqualTo(Url));
            Assert.That(back.Sources[0].Ref, Is.EqualTo("main"));
            Assert.That(back.Sources[0].Pinned, Is.True);
            Assert.That(back.Sources[0].Commit, Is.EqualTo(new string('a', 40)));

            var errors = new List<string>();
            GitSourceRegistry hostile = GitSourceRegistry.Parse(
                "[\"../../outside\"]\nurl = \"" + Url + "\"\n\n[local]\nurl = \"file:///etc\"\n\n[ok]\nurl = \"" + Url + "\"\n", errors);
            Assert.That(hostile.Sources.Select(s => s.Folder), Is.EqualTo(new[] { "ok" }));
            Assert.That(hostile.AutoUpdate, Is.True);
            Assert.That(errors.Count, Is.EqualTo(2));
        }

        [Test]
        public void InstallsAPackageIntoTheContentFolder()
        {
            m_Git.Push(Url, "", Manifest("1.0.0"), ("models/bench.txt", "bench"));
            GitInstallResult result = m_Installer.Install(Url, "");
            Assert.That(result.Success, Is.True, result.Error);
            Assert.That(result.Source.Folder, Is.EqualTo("station-props"));
            Assert.That(result.Manifest.Id, Is.EqualTo("someone.station-props"));
            Assert.That(result.Source.Commit, Is.EqualTo(m_Git.Latest(Url, "")));
            Assert.That(Directory.Exists(Path.Combine(m_Mods, GitInstaller.StagingFolder)), Is.False);

            List<ModPackage> found = ModPackage.OpenFolder(m_Mods);
            Assert.That(found.Count, Is.EqualTo(1));
            Assert.That(found[0].ListFiles(), Has.No.Member(".git/HEAD"));
            Assert.That(found[0].ListFiles(), Has.Member("models/bench.txt"));
            Assert.That(m_Installer.SourceOf(found[0].Location), Is.SameAs(result.Source));
            found.ForEach(p => p.Dispose());

            var reread = new GitInstaller(m_Mods, m_Git);
            Assert.That(reread.Registry.Sources.Single().Url, Is.EqualTo(Url));
            Assert.That(reread.Install(Url.Replace(".git", "/"), "").Success, Is.False, "the same repository twice");
        }

        [Test]
        public void RefusesWhatIsNotAPackage()
        {
            m_Git.Push("https://example.org/a/empty", "", null, ("readme.md", "hello"));
            m_Git.Push("https://example.org/a/broken", "", "id = \"Not An Id\"\nversion = \"1\"\n");
            m_Git.Push("https://example.org/a/lfs", "", Manifest("1.0.0"), ("big.png", "version https://git-lfs.github.com/spec/v1\noid sha256:abc\nsize 9\n"));

            Assert.That(m_Installer.Install("https://example.org/a/empty", "").Error, Does.Contain(ModManifest.FileName));
            Assert.That(m_Installer.Install("https://example.org/a/broken", "").Error, Is.Not.Null);
            Assert.That(m_Installer.Install("https://example.org/a/lfs", "").Error, Does.Contain("LFS"));
            Assert.That(m_Installer.Install("https://example.org/a/missing", "").Error, Is.Not.Null);
            Assert.That(m_Installer.Install("file:///etc", "").Error, Is.Not.Null);
            Assert.That(m_Git.Clones, Is.EqualTo(4), "the file address never reaches git");
            Assert.That(Directory.GetDirectories(m_Mods), Is.Empty);
            Assert.That(m_Installer.Registry.Sources, Is.Empty);
        }

        [Test]
        public void UpdatesOnGameStartUnlessPinned()
        {
            m_Git.Push(Url, "", Manifest("1.0.0"));
            GitSource source = m_Installer.Install(Url, "").Source;
            m_Git.Push(Url, "", Manifest("1.1.0"));

            List<GitUpdateResult> results = m_Installer.UpdateAll();
            Assert.That(results.Single().Outcome, Is.EqualTo(GitUpdateOutcome.Updated));
            Assert.That(InstalledVersion(), Is.EqualTo("1.1.0"));
            Assert.That(new GitInstaller(m_Mods, m_Git).Registry.Sources.Single().Commit, Is.EqualTo(m_Git.Latest(Url, "")));
            Assert.That(m_Installer.UpdateAll().Single().Outcome, Is.EqualTo(GitUpdateOutcome.UpToDate));

            source = m_Installer.Registry.Sources.Single();
            m_Installer.SetPinned(source, true);
            m_Git.Push(Url, "", Manifest("1.2.0"));
            Assert.That(m_Installer.UpdateAll().Single().Outcome, Is.EqualTo(GitUpdateOutcome.Pinned));
            Assert.That(InstalledVersion(), Is.EqualTo("1.1.0"));
            Assert.That(m_Installer.Update(m_Installer.Registry.Sources.Single(), manual: true).Outcome, Is.EqualTo(GitUpdateOutcome.Updated));
            Assert.That(InstalledVersion(), Is.EqualTo("1.2.0"));

            m_Installer.SetAutoUpdate(false);
            m_Git.Push(Url, "", Manifest("1.3.0"));
            Assert.That(m_Installer.UpdateAll(), Is.Empty);
            Assert.That(InstalledVersion(), Is.EqualTo("1.2.0"));
        }

        [Test]
        public void KeepsTheInstalledVersionWhenOffline()
        {
            m_Git.Push(Url, "", Manifest("1.0.0"));
            m_Installer.Install(Url, "");
            m_Git.Push(Url, "", Manifest("1.1.0"));
            m_Git.Offline = true;
            GitUpdateResult result = m_Installer.UpdateAll().Single();
            Assert.That(result.Outcome, Is.EqualTo(GitUpdateOutcome.Failed));
            Assert.That(result.Message, Is.Not.Empty);
            Assert.That(InstalledVersion(), Is.EqualTo("1.0.0"));
        }

        [Test]
        public void UndoesAnUpdateThatBreaksThePackage()
        {
            m_Git.Push(Url, "", Manifest("1.0.0"));
            m_Installer.Install(Url, "");
            string good = m_Git.Latest(Url, "");
            m_Git.Push(Url, "", "this is not toml [");
            GitUpdateResult result = m_Installer.UpdateAll().Single();
            Assert.That(result.Outcome, Is.EqualTo(GitUpdateOutcome.Refused));
            Assert.That(InstalledVersion(), Is.EqualTo("1.0.0"));
            Assert.That(m_Installer.Registry.Sources.Single().Commit, Is.EqualTo(good));
        }

        [Test]
        public void AutomaticUpdatesNeverAddCode()
        {
            m_Git.Push(Url, "", Manifest("1.0.0"));
            m_Installer.Install(Url, "");
            m_Git.Push(Url, "", Manifest("1.1.0", "kind = [\"assets\", \"csharp\"]\napi = \"1\""));
            Assert.That(m_Installer.UpdateAll().Single().Outcome, Is.EqualTo(GitUpdateOutcome.Refused));
            Assert.That(InstalledVersion(), Is.EqualTo("1.0.0"));
            Assert.That(m_Installer.Update(m_Installer.Registry.Sources.Single(), manual: true).Outcome, Is.EqualTo(GitUpdateOutcome.Updated));
            Assert.That(InstalledVersion(), Is.EqualTo("1.1.0"));
        }

        [Test]
        public void FollowsTheChosenBranch()
        {
            m_Git.Push(Url, "", Manifest("1.0.0"));
            m_Git.Push(Url, "beta", Manifest("2.0.0-beta.1"));
            GitInstallResult result = m_Installer.Install(Url, "beta");
            Assert.That(result.Success, Is.True, result.Error);
            Assert.That(result.Manifest.Version.ToString(), Is.EqualTo("2.0.0-beta.1"));
            m_Git.Push(Url, "", Manifest("1.1.0"));
            Assert.That(m_Installer.UpdateAll().Single().Outcome, Is.EqualTo(GitUpdateOutcome.UpToDate));
            Assert.That(m_Installer.Install(Url, "").Success, Is.True, "another branch of the same repository is another package folder");
        }

        [Test]
        public void RemovesOnlyItsOwnFoldersAndForgetsMissingOnes()
        {
            m_Git.Push(Url, "", Manifest("1.0.0"));
            GitSource source = m_Installer.Install(Url, "").Source;
            Assert.That(m_Installer.Remove(new GitSource { Folder = "..", Url = Url }, out _), Is.False);
            Assert.That(m_Installer.Remove(source, out string error), Is.True, error);
            Assert.That(Directory.Exists(Path.Combine(m_Mods, "station-props")), Is.False);
            Assert.That(Directory.Exists(m_Mods), Is.True);
            Assert.That(m_Installer.Registry.Sources, Is.Empty);

            source = m_Installer.Install(Url, "").Source;
            m_Git.Delete(Path.Combine(m_Mods, source.Folder));
            Assert.That(m_Installer.UpdateAll().Single().Outcome, Is.EqualTo(GitUpdateOutcome.Missing));
            Assert.That(m_Installer.Registry.Sources, Is.Empty);
        }

        [TestCase("plain", "plain")]
        [TestCase("with space", "\"with space\"")]
        [TestCase("C:\\a b\\", "\"C:\\a b\\\\\"")]
        [TestCase("say \"hi\"", "\"say \\\"hi\\\"\"")]
        [TestCase("", "\"\"")]
        public void QuotesCommandLineArguments(string arg, string quoted)
        {
            Assert.That(ProcessGitRunner.QuoteArgument(arg), Is.EqualTo(quoted));
        }

        const string Token = "fj_s3cr3t-TOKEN";
        const string PrivateUrl = "https://forge.example.org/team/private-props.git";

        [Test]
        public void InstallsAPrivateRepositoryWithATokenKeptOutOfEverything()
        {
            var store = new MemoryCredentialStore(pretendPersistent: true);
            m_Installer = new GitInstaller(m_Mods, m_Git, store);
            m_Git.Push(PrivateUrl, "", Manifest("1.0.0"));
            m_Git.MakePrivate(PrivateUrl, Token);

            GitInstallResult refused = m_Installer.Install(PrivateUrl, "");
            Assert.That(refused.Success, Is.False);
            Assert.That(refused.Error, Does.Contain("token"), "says a login is needed");

            GitInstallResult wrong = m_Installer.Install(PrivateUrl, "", new GitCredential("me", "wrong-" + Token));
            Assert.That(wrong.Success, Is.False);
            Assert.That(wrong.Error, Does.Not.Contain(Token));
            Assert.That(wrong.Error, Does.Not.Contain("me:"));
            Assert.That(store.Count, Is.EqualTo(0), "a token that did not work is not kept");

            GitInstallResult result = m_Installer.Install(PrivateUrl, "", new GitCredential("me", Token));
            Assert.That(result.Success, Is.True, result.Error);
            Assert.That(result.CredentialPersisted, Is.True);
            GitAuth used = m_Git.Logins.Last();
            Assert.That(used.Origin, Is.EqualTo("https://forge.example.org"));
            Assert.That(used.Credential.Secret, Is.EqualTo(Token));
            Assert.That(used.AllowPrompts, Is.False);
            Assert.That(m_Git.Arguments.Any(a => a != null && a.Contains(Token)), Is.False, "never an argument");
            Assert.That(File.ReadAllText(Path.Combine(m_Mods, GitSourceRegistry.FileName)), Does.Not.Contain(Token));
            Assert.That(result.Source.Url, Does.Not.Contain(Token));
            Assert.That(store.Get(GitAuth.StoreKey(PrivateUrl)).Secret, Is.EqualTo(Token));

            // A later run reads the token from the system's store.
            var later = new GitInstaller(m_Mods, m_Git, store);
            m_Git.Push(PrivateUrl, "", Manifest("1.1.0"));
            GitUpdateResult update = later.UpdateAll().Single();
            Assert.That(update.Outcome, Is.EqualTo(GitUpdateOutcome.Updated), update.Message);
            Assert.That(later.HasCredential(later.Registry.Sources.Single()), Is.True);

            // Removing the package forgets its token.
            Assert.That(later.Remove(later.Registry.Sources.Single(), out string error), Is.True, error);
            Assert.That(store.Count, Is.EqualTo(0));
        }

        [Test]
        public void WithoutASystemStoreTokensLastTheSession()
        {
            m_Git.Push(PrivateUrl, "", Manifest("1.0.0"));
            m_Git.MakePrivate(PrivateUrl, Token);
            GitInstallResult result = m_Installer.Install(PrivateUrl, "", new GitCredential("", Token));
            Assert.That(result.Success, Is.True, result.Error);
            Assert.That(result.CredentialPersisted, Is.False);
            Assert.That(m_Git.Logins.Last().Credential.Username, Is.EqualTo(GitCredential.DefaultUsername));

            m_Git.Push(PrivateUrl, "", Manifest("1.1.0"));
            Assert.That(m_Installer.UpdateAll().Single().Outcome, Is.EqualTo(GitUpdateOutcome.Updated), "same session");

            m_Git.Push(PrivateUrl, "", Manifest("1.2.0"));
            GitUpdateResult next = new GitInstaller(m_Mods, m_Git).UpdateAll().Single();
            Assert.That(next.Outcome, Is.EqualTo(GitUpdateOutcome.Failed));
            Assert.That(next.Message, Does.Not.Contain(Token));
            Assert.That(InstalledVersion("private-props"), Is.EqualTo("1.1.0"));
        }

        [Test]
        public void TokensAreForHttpsOnly()
        {
            GitInstallResult r = m_Installer.Install("git@example.org:team/props.git", "", new GitCredential("me", Token));
            Assert.That(r.Success, Is.False);
            Assert.That(r.Error, Does.Not.Contain(Token));
            Assert.That(m_Git.Clones, Is.EqualTo(0));
            Assert.That(GitAuth.OriginOf("git@example.org:team/props.git"), Is.Null);
            Assert.That(new GitAuth(null, new GitCredential("me", Token), false).Credential, Is.Null);
        }

        [Test]
        public void RedactsSecretsFromText()
        {
            var c = new GitCredential("me", "a/b+c");
            Assert.That(GitRedact.Clean("fatal: https://me:a%2Fb%2Bc@host/x and a/b+c", c), Is.EqualTo("fatal: https://***@host/x and ***"));
            Assert.That(GitRedact.Clean("https://user:pw@host/repo"), Is.EqualTo("https://***@host/repo"));
            Assert.That(c.ToString(), Does.Not.Contain("a/b+c"));
        }

        [Test]
        public void TheRealRunnerPassesTheTokenOnlyInItsEnvironment()
        {
            var runner = new ProcessGitRunner();
            var auth = new GitAuth("https://forge.example.org", new GitCredential("me", Token), false);
            System.Diagnostics.ProcessStartInfo info = runner.StartInfo(null, auth, "clone", "--", PrivateUrl, "dest");
            Assert.That(info.Arguments, Does.Not.Contain(Token));
            Assert.That(info.Arguments, Does.Contain("credential.https://forge.example.org.helper="));
            Assert.That(info.Arguments, Does.Contain(GitAuth.SecretVariable));
            Assert.That(info.EnvironmentVariables[GitAuth.SecretVariable], Is.EqualTo(Token));
            Assert.That(info.EnvironmentVariables[GitAuth.UsernameVariable], Is.EqualTo("me"));
            Assert.That(info.EnvironmentVariables["GCM_INTERACTIVE"], Is.EqualTo("never"));
            Assert.That(info.EnvironmentVariables["GIT_TERMINAL_PROMPT"], Is.EqualTo("0"));

            System.Diagnostics.ProcessStartInfo plain = runner.StartInfo(null, GitAuth.None, "clone", "--", Url, "dest");
            Assert.That(plain.Arguments, Does.Not.Contain("credential."), "no token: the player's own helpers and ssh keys");
            Assert.That(plain.EnvironmentVariables.ContainsKey(GitAuth.SecretVariable), Is.False);
            Assert.That(runner.StartInfo(null, new GitAuth(null, null, true)).EnvironmentVariables.ContainsKey("GCM_INTERACTIVE")
                && runner.StartInfo(null, new GitAuth(null, null, true)).EnvironmentVariables["GCM_INTERACTIVE"] == "never", Is.False);
        }

        string InstalledVersion(string folder = "station-props")
        {
            using (ModPackage p = ModPackage.Open(Path.Combine(m_Mods, folder)))
            {
                return p.Version.ToString();
            }
        }

        /// <summary>
        /// Remote repositories in memory: each branch a list of commits, each
        /// commit a set of files. A clone is a folder with those files and a
        /// ".git" folder recording the origin, branch and commit.
        /// </summary>
        /// <summary>A git whose clone leaves a file open in the staging folder, as a helper still running would.</summary>
        sealed class HoldingGit : IGitRunner
        {
            readonly FakeGit m_Inner;
            public readonly List<FileStream> Held = new List<FileStream>();
            public bool BusyDuringClone;
            public bool Fail;

            public HoldingGit(FakeGit inner) => m_Inner = inner;

            public bool IsAvailable(out string detail) => m_Inner.IsAvailable(out detail);

            public GitResult Clone(string url, string reference, string destination, GitAuth auth)
            {
                BusyDuringClone = GitInstaller.AnyJobRunning;
                if (!Fail) return m_Inner.Clone(url, reference, destination, auth);
                Directory.CreateDirectory(destination);
                Held.Add(new FileStream(Path.Combine(destination, "held.tmp"), FileMode.Create, FileAccess.ReadWrite, FileShare.None));
                return GitResult.Failure("helper hung");
            }

            public GitResult Pull(string folder, string reference, GitAuth auth) => m_Inner.Pull(folder, reference, auth);
            public GitResult Head(string folder) => m_Inner.Head(folder);
            public GitResult ResetHard(string folder, string commit) => m_Inner.ResetHard(folder, commit);
        }

        [Test]
        public void AStagingFolderThatCannotBeDeletedIsNotFatal()
        {
            // #518: after a time-out a helper may still hold files in the staging folder; deleting it
            // threw from a finally block and the install crashed instead of saying what went wrong.
            var git = new HoldingGit(m_Git) { Fail = true };
            var installer = new GitInstaller(m_Mods, git);
            try
            {
                Assert.That(GitInstaller.AnyJobRunning, Is.False);
                GitInstallResult failed = null;
                Assert.DoesNotThrow(() => failed = installer.Install(Url, ""));
                Assert.That(failed.Success, Is.False);
                Assert.That(failed.Error, Does.Contain("helper hung"));
                Assert.That(git.BusyDuringClone, Is.True, "a game does not start while git runs (#517)");
                Assert.That(GitInstaller.AnyJobRunning, Is.False);

                // The next install works around what is still there.
                git.Fail = false;
                m_Git.Push(Url, "", Manifest("1.0.0"));
                GitInstallResult ok = null;
                Assert.DoesNotThrow(() => ok = installer.Install(Url, ""));
                Assert.That(ok.Success, Is.True, ok.Error);
                Assert.That(Directory.Exists(Path.Combine(m_Mods, ok.Source.Folder)), Is.True);
            }
            finally
            {
                git.Held.ForEach(s => s.Dispose());
            }
        }

        static System.Diagnostics.ProcessStartInfo Hanging(int seconds)
        {
            // A shell that starts a child which keeps the output pipe open: what secret-tool waiting for a
            // keyring unlock, or git's https helper, looks like to the game.
            bool windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
            var info = new System.Diagnostics.ProcessStartInfo(
                windows ? "cmd.exe" : "/bin/sh",
                windows ? $"/c ping -n {seconds} 127.0.0.1" : $"-c \"sleep {seconds}; true\"")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            return info;
        }

        /// <summary>
        /// A stopped process nobody has reaped yet. In a container whose first process does not
        /// reap orphans (the CI runner), a killed grandchild stays a zombie: it runs nothing.
        /// </summary>
        static bool IsZombie(int pid)
        {
            if (Environment.OSVersion.Platform == PlatformID.Win32NT) return false;
            try
            {
                string stat = System.IO.File.ReadAllText($"/proc/{pid}/stat");
                int close = stat.LastIndexOf(')');
                return close >= 0 && close + 2 < stat.Length && stat[close + 2] == 'Z';
            }
            catch (Exception)
            {
                return false;
            }
        }

        [Test]
        public void AHelperThatHangsIsStoppedWithEverythingItStarted()
        {
            // #518: secret-tool's output was read to the end before the time limit was checked (a locked
            // keyring hung the game), and a git time-out killed git only, leaving its helpers running.
            var watch = System.Diagnostics.Stopwatch.StartNew();
            ChildProcess.Outcome run = ChildProcess.Run(Hanging(120), TimeSpan.FromSeconds(1), "input nobody reads\n");
            Assert.That(run.Started, Is.True);
            Assert.That(run.TimedOut, Is.True);
            Assert.That(watch.Elapsed.TotalSeconds, Is.LessThan(30), "the limit holds while it waits");

            using (var shell = System.Diagnostics.Process.Start(Hanging(120)))
            {
                List<int> children = new List<int>();
                for (int i = 0; i < 100 && children.Count == 0; i++)
                {
                    System.Threading.Thread.Sleep(50);
                    children = ChildProcess.Descendants(shell.Id);
                }

                Assert.That(children, Is.Not.Empty, "the shell started its child");
                ChildProcess.KillTree(shell);
                Assert.That(shell.WaitForExit(10000), Is.True);
                foreach (int pid in children)
                {
                    bool gone = false;
                    for (int i = 0; i < 100 && !gone; i++)
                    {
                        try
                        {
                            using (var p = System.Diagnostics.Process.GetProcessById(pid)) gone = p.HasExited || IsZombie(pid);
                        }
                        catch (ArgumentException)
                        {
                            gone = true;
                        }

                        if (!gone) System.Threading.Thread.Sleep(50);
                    }

                    Assert.That(gone, Is.True, $"child {pid} was stopped too");
                }
            }

            ChildProcess.Outcome quick = ChildProcess.Run(new System.Diagnostics.ProcessStartInfo(
                Environment.OSVersion.Platform == PlatformID.Win32NT ? "cmd.exe" : "/bin/sh",
                Environment.OSVersion.Platform == PlatformID.Win32NT ? "/c echo hello" : "-c \"echo hello\"")
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            }, TimeSpan.FromSeconds(30));
            Assert.That(quick.TimedOut, Is.False);
            Assert.That(quick.ExitCode, Is.EqualTo(0));
            Assert.That(quick.Output.Trim(), Is.EqualTo("hello"));
        }

        sealed class FakeGit : IGitRunner
        {
            readonly Dictionary<string, List<(string Hash, Dictionary<string, string> Files)>> m_Branches =
                new Dictionary<string, List<(string, Dictionary<string, string>)>>(StringComparer.Ordinal);
            readonly Dictionary<string, Dictionary<string, string>> m_Commits = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

            public bool Offline;
            public int Clones;

            static string Key(string url, string reference) => GitAddress.Canonical(url) + "#" + (string.IsNullOrEmpty(reference) ? "main" : reference);

            public void Push(string url, string reference, string manifest, params (string Path, string Text)[] files)
            {
                var content = files.ToDictionary(f => f.Path, f => f.Text);
                if (manifest != null) content[ModManifest.FileName] = manifest;
                string key = Key(url, reference);
                if (!m_Branches.TryGetValue(key, out var commits)) m_Branches[key] = commits = new List<(string, Dictionary<string, string>)>();
                string hash;
                using (SHA1 sha = SHA1.Create())
                {
                    hash = string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(key + commits.Count + string.Join("|", content.Select(kv => kv.Key + "=" + kv.Value))))
                        .Select(b => b.ToString("x2")));
                }

                commits.Add((hash, content));
                m_Commits[hash] = content;
            }

            public string Latest(string url, string reference) => m_Branches[Key(url, reference)].Last().Hash;

            public bool IsAvailable(out string detail)
            {
                detail = "fake git";
                return true;
            }

            /// <summary>Private repositories (canonical address) and the token each needs.</summary>
            readonly Dictionary<string, string> m_Tokens = new Dictionary<string, string>(StringComparer.Ordinal);

            /// <summary>Everything git was given as arguments, to check no secret is among them.</summary>
            public readonly List<string> Arguments = new List<string>();

            public readonly List<GitAuth> Logins = new List<GitAuth>();

            public void MakePrivate(string url, string token) => m_Tokens[GitAddress.Canonical(url)] = token;

            /// <summary>Like git, a refused login echoes the address it tried, credentials included, in its error.</summary>
            GitResult Login(string key, GitAuth auth)
            {
                Logins.Add(auth);
                string repo = key.Substring(0, key.IndexOf('#'));
                if (!m_Tokens.TryGetValue(repo, out string token)) return GitResult.Success();
                if (auth?.Credential != null && auth.Origin == GitAuth.OriginOf(repo) && auth.Credential.Secret == token) return GitResult.Success();
                string tried = auth?.Credential == null ? repo : repo.Replace("https://", "https://" + auth.Credential.Username + ":" + auth.Credential.Secret + "@");
                return GitResult.Failure($"fatal: Authentication failed for '{tried}' (token {auth?.Credential?.Secret})");
            }

            public GitResult Clone(string url, string reference, string destination, GitAuth auth)
            {
                Clones++;
                Arguments.AddRange(new[] { url, reference, destination });
                if (Offline || !m_Branches.TryGetValue(Key(url, reference), out var commits)) return GitResult.Failure("repository not found");
                GitResult login = Login(Key(url, reference), auth);
                if (!login.Ok) return login;
                Directory.CreateDirectory(Path.Combine(destination, ".git"));
                File.WriteAllText(Path.Combine(destination, ".git", "origin"), Key(url, reference));
                Checkout(destination, commits.Last().Hash);
                return GitResult.Success();
            }

            public GitResult Pull(string folder, string reference, GitAuth auth)
            {
                Arguments.AddRange(new[] { folder, reference });
                if (Offline) return GitResult.Failure("could not resolve host");
                string key = File.ReadAllText(Path.Combine(folder, ".git", "origin"));
                GitResult login = Login(key, auth);
                if (!login.Ok) return login;
                Checkout(folder, m_Branches[key].Last().Hash);
                return GitResult.Success();
            }

            public GitResult Head(string folder) => GitResult.Success(File.ReadAllText(Path.Combine(folder, ".git", "HEAD")));

            public GitResult ResetHard(string folder, string commit)
            {
                if (!m_Commits.ContainsKey(commit)) return GitResult.Failure("unknown commit");
                Checkout(folder, commit);
                return GitResult.Success();
            }

            void Checkout(string folder, string hash)
            {
                foreach (string f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                    .Where(f => !f.Substring(folder.Length).TrimStart('/', '\\').StartsWith(".git", StringComparison.Ordinal)))
                {
                    File.Delete(f);
                }

                foreach (KeyValuePair<string, string> file in m_Commits[hash])
                {
                    string path = Path.Combine(folder, file.Key.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path, file.Value);
                }

                // Like git, objects are read-only: removing a clone must cope.
                string head = Path.Combine(folder, ".git", "HEAD");
                if (File.Exists(head)) File.SetAttributes(head, FileAttributes.Normal);
                File.WriteAllText(head, hash);
                File.SetAttributes(head, FileAttributes.ReadOnly);
            }

            public void Delete(string folder)
            {
                foreach (string f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(folder, true);
            }
        }
    }
}
