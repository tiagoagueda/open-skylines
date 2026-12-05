using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Modding;
using OpenSquare.Scripting;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// Content installed from git (#405), on the Content page: the "Add from
    /// git" form, the switch for updating when the game starts, and on each
    /// git package's <see cref="PackageListItem"/> its source, commit, a pin
    /// and "Update now" / "Remove". Git work runs off the main thread, one job
    /// at a time; the page polls its progress. The logic is
    /// <see cref="GitInstaller"/> (Core, tested without git).
    /// </summary>
    public static class GitContentPanel
    {
        static GitInstaller s_Installer;
        static Task s_Job;
        static string s_Progress = string.Empty;
        static bool s_ProgressIsError;
        static bool s_UpdatedOnLoad;
        static readonly Dictionary<string, GitUpdateResult> s_LastResults = new Dictionary<string, GitUpdateResult>(StringComparer.OrdinalIgnoreCase);
        static readonly object s_Lock = new object();

        public static GitInstaller Installer => s_Installer ??= CreateInstaller();

        static GitInstaller CreateInstaller()
        {
            var installer = new GitInstaller(ModPaths.UserModsFolder, new ProcessGitRunner(), CredentialStores.ForThisSystem());
            // Git LFS (#416): the game downloads LFS files itself, from the repository's own host only.
            var lfs = new GitLfs(new HttpLfsTransport());
            lfs.Progress = (done, total) => Report(Translations.T("Downloading Git LFS files: {0} of {1} MB...",
                (done / (1024.0 * 1024.0)).ToString("0.0"), (total / (1024.0 * 1024.0)).ToString("0.0")), false);
            // ssh addresses log in to LFS over the same ssh login; https LFS servers that want a login git did not ask the player's credential helpers.
            lfs.SshAuthenticate = GitLfsLogin.SshAuthenticate;
            if (installer.Git is ProcessGitRunner process)
            {
                lfs.CredentialHelper = endpoint => GitLfsLogin.FromCredentialHelper(process, endpoint);
                // Clone and fetch progress as a percentage (#586), from git's --progress lines.
                process.Progress = (phase, percent) => Report(Translations.T("git: {0} {1}%", PhaseName(phase), percent), false);
            }
            installer.Lfs = lfs;
            return installer;
        }

        /// <summary>git's own phase names, in the player's language where known.</summary>
        static string PhaseName(string phase) => phase switch
        {
            "Receiving objects" => Translations.T("receiving"),
            "Resolving deltas" => Translations.T("unpacking"),
            "Counting objects" => Translations.T("counting"),
            "Compressing objects" => Translations.T("compressing"),
            "Updating files" => Translations.T("writing files"),
            _ => phase,
        };

        // ---------- Approving a Git LFS download (#416): the size is shown before anything downloads ----------

        static GitLfsPlan? s_PendingPlan;
        static bool s_Approved;
        static readonly System.Threading.ManualResetEventSlim s_Answered = new System.Threading.ManualResetEventSlim(false);

        /// <summary>Asked on the job's thread: shows the plan in the panel and waits (at most ten minutes) for the player.</summary>
        static bool AskApproval(GitLfsPlan plan)
        {
            lock (s_Lock)
            {
                s_PendingPlan = plan;
                s_Approved = false;
                s_Answered.Reset();
            }

            Report(Translations.T("The repository keeps {0} files ({1} MB) in Git LFS; {2} MB to download. Download them?",
                plan.Files, (plan.Bytes / (1024.0 * 1024.0)).ToString("0.0"), (plan.DownloadBytes / (1024.0 * 1024.0)).ToString("0.0")), false);
            bool answered = s_Answered.Wait(TimeSpan.FromMinutes(10));
            lock (s_Lock)
            {
                s_PendingPlan = null;
                return answered && s_Approved;
            }
        }

        static void Answer(bool approved)
        {
            lock (s_Lock)
            {
                if (s_PendingPlan == null) return;
                s_Approved = approved;
            }

            s_Answered.Set();
        }

        /// <summary>Runs a manual job with the LFS download asked about first.</summary>
        static void RunAsking(Action job)
        {
            GitLfs lfs = Installer.Lfs;
            Run(() =>
            {
                if (lfs != null) lfs.Approve = AskApproval;
                try
                {
                    job();
                }
                finally
                {
                    if (lfs != null) lfs.Approve = null;
                }
            });
        }

        /// <summary>An updated package is verified on this game version when the Content page next fills (#409).</summary>
        static void QueueCheck(GitUpdateResult r)
        {
            if (r != null && r.Outcome == GitUpdateOutcome.Updated) ModsPage.VerifyWhenShown(System.IO.Path.Combine(Installer.ModsFolder, r.Source.Folder));
        }

        // ---------- For the content pre-flight (#410) ----------

        /// <summary>The git source of an installed package, by package id; null when it was not installed from git.</summary>
        static GitSource SourceOfPackage(string id)
        {
            List<ModPackage> installed = GameContent.FindInstalled(new List<string>());
            try
            {
                return installed.Where(p => p.Id == id).Select(p => Installer.SourceOf(p.Location)).FirstOrDefault(s => s != null);
            }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
            {
                return null;
            }
            finally
            {
                installed.ForEach(p => p.Dispose());
            }
        }

        /// <summary>The commit a git-installed package is at (#586), by package id; null when it was not installed from git.</summary>
        public static string CommitOf(string id) => SourceOfPackage(id)?.Commit;

        /// <summary>Checks out the commit a save was made with, and pins the package (#586); the task's result is null when it worked, else why not.</summary>
        public static Task<string> CheckOutForPreflight(string id, string commit)
        {
            GitSource source = SourceOfPackage(id);
            if (source == null || Busy) return Task.FromResult(Translations.T("{0} was not installed from git.", id));
            var job = Task.Run(() =>
            {
                GitUpdateResult r = Installer.CheckOut(source, commit);
                QueueCheck(r);
                return r.Outcome == GitUpdateOutcome.Updated ? null : r.Message;
            });
            s_Job = job;
            return job;
        }

        /// <summary>True when the package was installed from git, so an update from its repository may bring a version that fits.</summary>
        public static bool CanUpdate(string id) => !Busy && SourceOfPackage(id) != null;

        /// <summary>Updates the git package in the background (as "Update now"); the task's result is null when it worked, else why not.</summary>
        public static Task<string> UpdateForPreflight(string id)
        {
            GitSource source = SourceOfPackage(id);
            if (source == null || Busy) return Task.FromResult(Translations.T("{0} was not installed from git.", id));
            var job = Task.Run(() =>
            {
                GitUpdateResult r = Installer.Update(source, manual: true);
                QueueCheck(r);
                return r.Outcome == GitUpdateOutcome.Updated || r.Outcome == GitUpdateOutcome.UpToDate ? null : r.Message;
            });
            s_Job = job;
            return job;
        }

        /// <summary>A sentence about the Git LFS files of the last install or update, or empty when it had none.</summary>
        static string LfsSummary()
        {
            GitLfsResult r = Installer.Lfs?.LastResult;
            if (r == null || !r.Success || r.Files == 0) return string.Empty;
            string text = " " + Translations.T("{0} files ({1} MB) came from Git LFS.", r.Files, (r.Bytes / (1024.0 * 1024.0)).ToString("0.0"));
            if (r.OtherHosts.Count > 0) text += " " + Translations.T("Served by {0} for the repository's host.", string.Join(", ", r.OtherHosts));
            return text;
        }

        /// <summary>True while a clone or update runs.</summary>
        public static bool Busy => s_Job != null && !s_Job.IsCompleted;

        /// <summary>
        /// Once per run, when the main menu opens: fetches and fast-forwards
        /// every git package that is not pinned (if the player left updating
        /// on). Does nothing, and never starts git, when there are none.
        /// Offline, the installed versions stay and the Content page says so.
        /// </summary>
        public static void UpdateOnLoad()
        {
            if (s_UpdatedOnLoad) return;
            s_UpdatedOnLoad = true;
            GitSourceRegistry registry;
            try
            {
                registry = Installer.Registry;
            }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"Git content: {e.Message}");
                return;
            }

            if (!registry.AutoUpdate || registry.Sources.All(s => s.Pinned)) return;
            Run(() =>
            {
                List<GitUpdateResult> results = Installer.UpdateAll((i, n, source) =>
                    Report(Translations.T("Updating content from git: {0} ({1} of {2})...", source.Folder, i + 1, n), false));
                lock (s_Lock)
                {
                    foreach (GitUpdateResult r in results) s_LastResults[r.Source.Folder] = r;
                }

                results.ForEach(QueueCheck);

                int updated = results.Count(r => r.Outcome == GitUpdateOutcome.Updated);
                int failed = results.Count(r => r.Outcome == GitUpdateOutcome.Failed || r.Outcome == GitUpdateOutcome.Refused);
                foreach (GitUpdateResult r in results.Where(r => r.Message != null && r.Outcome != GitUpdateOutcome.Updated))
                {
                    Debug.LogWarning($"Git content {r.Source.Folder}: {r.Message}");
                }

                Report(failed > 0
                    ? Translations.T("Content from git: {0} updated, {1} could not be updated (the installed versions stay).", updated, failed)
                    : Translations.T("Content from git: {0} updated, the rest up to date.", updated), failed > 0);
            });
        }

        /// <summary>The "Git" tab: the "Add from git" form and the auto-update switch. <paramref name="refresh"/>, when given, runs once a job ends.</summary>
        public static VisualElement Build(Action refresh)
        {
            var box = Ui.Box("os-col", "os-mt-m");
            box.Add(Ui.Text("Add from git", "os-h3"));
            box.Add(Ui.Text("Paste the address of a git repository that holds a package (manifest.toml at its root). The game downloads it into the content folder and, unless you pin it, updates it every time the game starts. Nothing in it runs until you switch it on, and only https and ssh addresses are accepted.", "os-note"));

            var url = new TextField { value = string.Empty, maxLength = 2048 };
            var reference = new TextField { value = string.Empty, maxLength = 200 };
            box.Add(Ui.Field("Repository address", url));
            box.Add(Ui.Field("Branch or tag (empty: the default branch)", reference));

            // Private repositories: ssh uses your keys or agent and https your git credential manager;
            // or a token here, which goes to the system's credential store, never to a file or a log.
            var username = new TextField { value = string.Empty, maxLength = 200 };
            var token = new TextField { value = string.Empty, maxLength = 4096, isPasswordField = true };
            box.Add(Ui.Field("User name (private repositories, optional)", username));
            box.Add(Ui.Field("Access token (private https repositories, optional)", token));
            box.Add(Installer.CredentialStore != null
                ? Ui.Raw(Translations.T("A token is saved in {0} and used only for its repository.", Installer.CredentialStore.Name), "os-tiny", "os-faint")
                : Ui.Text("This system has no credential store the game can use: a token is kept only until the game closes.", "os-tiny", "os-faint"));

            Button install = Ui.Button("Install", () =>
            {
                if (Busy) return;
                string u = url.value?.Trim();
                string r = reference.value?.Trim() ?? string.Empty;
                if (!GitAddress.IsValidUrl(u, out string error) || !GitAddress.IsValidRef(r, out error))
                {
                    Report(error, true);
                    return;
                }

                if (!Installer.Git.IsAvailable(out string detail))
                {
                    Report(Translations.T("Installing from git needs git on this computer: {0}", detail), true);
                    return;
                }

                var credential = string.IsNullOrEmpty(token.value) ? null : new GitCredential(username.value, token.value);
                token.value = string.Empty; // never shown again
                Report(Translations.T("Downloading {0}...", u), false);
                RunAsking(() =>
                {
                    GitInstallResult result = Installer.Install(u, r, credential, allowPrompts: true);
                    if (result.Success) ModsPage.VerifyWhenShown(System.IO.Path.Combine(Installer.ModsFolder, result.Source.Folder)); // #409
                    string text = result.Success
                        ? Translations.T("Installed {0} {1} into the folder {2}. Switch it on in the Installed tab to use it.", result.Manifest.Id, result.Manifest.Version, result.Source.Folder) + LfsSummary()
                        : result.Error;
                    if (result.CredentialPersisted == false) text += " " + Translations.T("The token is kept only until the game closes.");
                    Report(text, !result.Success);
                });
            });

            var auto = Ui.Checkbox(value: SafeAutoUpdate());
            auto.RegisterValueChangedCallback(e =>
            {
                try
                {
                    Installer.SetAutoUpdate(e.newValue);
                }
                catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
                {
                    Report(ex.Message, true);
                }
            });

            box.Add(Ui.Box("os-row").With(install));
            box.Add(Ui.Field("Update content from git when the game starts", auto));
            box.Add(Status(refresh));
            box.schedule.Execute(() => install.SetEnabled(!Busy)).Every(250);
            return box;
        }

        /// <summary>
        /// The git job's progress, "Stop the download" and the question before a
        /// Git LFS download. On the Git tab, and on the Installed tab, where
        /// "Update now" on an item starts a job that may ask it.
        /// <paramref name="refresh"/>, when given, runs once a job ends.
        /// </summary>
        public static VisualElement Status(Action refresh)
        {
            var box = Ui.Box("os-col");
            var status = Ui.Raw(string.Empty, "os-note");
            Button cancel = Ui.Button("Stop the download", () => Installer.Lfs?.Cancel());
            Ui.LocaliseTooltip(cancel, "Stops downloading Git LFS files; what was downloaded is kept, and the next try goes on from there.");
            Button approve = Ui.Button("Download", () => Answer(true), "os-primary");
            Button decline = Ui.Button("Do not download", () => Answer(false));
            VisualElement approval = Ui.Box("os-row").With(approve, decline);
            VisualElement stop = Ui.Box("os-row").With(cancel);
            box.Add(status);
            box.Add(approval);
            box.Add(stop);

            // Poll the background job.
            bool wasBusy = Busy;
            void Poll()
            {
                lock (s_Lock)
                {
                    status.text = s_Progress;
                    status.EnableInClassList("os-error", s_ProgressIsError);
                    approval.SetShown(s_PendingPlan != null);
                }

                status.SetShown(status.text.Length > 0);
                bool busy = Busy;
                stop.SetShown(busy);
                if (wasBusy && !busy) refresh?.Invoke();
                wasBusy = busy;
            }

            Poll();
            box.schedule.Execute(Poll).Every(250);
            return box;
        }

        /// <summary>
        /// Adds a git package's source to its listing item: a "git" badge, the
        /// address, branch and commit, the outcome of the last update, a pin
        /// and "Update now" / "Remove". Leaves other packages alone.
        /// </summary>
        public static void Decorate(PackageListItem item, IEnumerable<ModPackage> versions, Action refresh)
        {
            GitSource source = null;
            try
            {
                source = versions.Select(p => Installer.SourceOf(p.Location)).FirstOrDefault(s => s != null);
            }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"Git content: {e.Message}");
            }

            if (source == null) return;

            item.Badges.Add(Ui.Raw("git", "os-badge")); // i18n-ignore: a name
            string branch = string.IsNullOrEmpty(source.Ref) ? Translations.T("default branch") : source.Ref;
            item.Details.Add(Ui.Raw(Translations.T("From {0} ({1}), commit {2}", source.Url, branch, GitAddress.Short(source.Commit)), "os-tiny", "os-faint"));
            GitUpdateResult last;
            lock (s_Lock)
            {
                s_LastResults.TryGetValue(source.Folder, out last);
            }

            if (Installer.HasCredential(source))
            {
                item.Details.Add(Ui.Text("Signs in with a saved token.", "os-tiny", "os-faint"));
                item.Actions.Add(Ui.Button("Forget token", () =>
                {
                    Installer.SetCredential(source, null);
                    refresh?.Invoke();
                }));
            }

            if (last?.Message != null)
            {
                item.Details.Add(Ui.Raw(last.Message, "os-tiny", last.Outcome == GitUpdateOutcome.Updated ? "os-faint" : "os-package-reason"));
            }

            string pinned = Translations.Mark("Pinned: not updated when the game starts.");
            var pin = Ui.Checkbox("Pin", value: source.Pinned);
            pin.RegisterValueChangedCallback(e => Installer.SetPinned(source, e.newValue));
            Ui.LocaliseTooltip(pin, pinned);
            item.Actions.Add(pin);

            item.Actions.Add(Ui.Button("Update now", () =>
            {
                if (Busy) return;
                Report(Translations.T("Updating {0}...", source.Folder), false);
                RunAsking(() =>
                {
                    GitUpdateResult r = Installer.Update(source, manual: true); // manual: the credential manager may ask to sign in
                    QueueCheck(r);
                    lock (s_Lock)
                    {
                        s_LastResults[source.Folder] = r;
                    }

                    Report(r.Outcome == GitUpdateOutcome.UpToDate ? Translations.T("{0} is up to date.", source.Folder) : r.Message ?? string.Empty,
                        r.Outcome == GitUpdateOutcome.Failed || r.Outcome == GitUpdateOutcome.Refused);
                });
            }));

            // Two clicks to delete a folder.
            bool armed = false;
            Button remove = null;
            remove = Ui.Button("Remove", () =>
            {
                if (Busy) return;
                if (!armed)
                {
                    armed = true;
                    Ui.Localise(remove, "Click again to delete it");
                    return;
                }

                Report(Installer.Remove(source, out string error) ? Translations.T("Removed {0}.", source.Folder) : error, error != null);
                refresh?.Invoke();
            });
            item.Actions.Add(remove);
        }

        static bool SafeAutoUpdate()
        {
            try
            {
                return Installer.Registry.AutoUpdate;
            }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
            {
                return true;
            }
        }

        static void Report(string text, bool error)
        {
            lock (s_Lock)
            {
                s_Progress = text ?? string.Empty;
                s_ProgressIsError = error;
            }
        }

        static void Run(Action job)
        {
            s_Job = Task.Run(() =>
            {
                try
                {
                    job();
                }
                catch (Exception e)
                {
                    Report(Translations.T("Something went wrong with content from git: {0}", e.Message), true);
                    Debug.LogException(e);
                }
            });
        }
    }
}
