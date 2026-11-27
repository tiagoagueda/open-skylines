using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Modding;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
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

        public static GitInstaller Installer => s_Installer ??= new GitInstaller(ModPaths.UserModsFolder, new ProcessGitRunner(), CredentialStores.ForThisSystem());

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

        /// <summary>The "Add from git" form and the auto-update switch. <paramref name="refresh"/> fills the list again once a job ends.</summary>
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

            var status = Ui.Raw(string.Empty, "os-note");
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
                Run(() =>
                {
                    GitInstallResult result = Installer.Install(u, r, credential, allowPrompts: true);
                    string text = result.Success
                        ? Translations.T("Installed {0} {1} into the folder {2}. Switch it on below to use it.", result.Manifest.Id, result.Manifest.Version, result.Source.Folder)
                        : result.Error;
                    if (result.CredentialPersisted == false) text += " " + Translations.T("The token is kept only until the game closes.");
                    Report(text, !result.Success);
                });
            });

            var auto = new Toggle { value = SafeAutoUpdate() };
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
            box.Add(status);

            // Poll the background job; refresh the list once when it ends.
            bool wasBusy = Busy;
            box.schedule.Execute(() =>
            {
                lock (s_Lock)
                {
                    status.text = s_Progress;
                    status.EnableInClassList("os-error", s_ProgressIsError);
                }

                install.SetEnabled(!Busy);
                bool busy = Busy;
                if (wasBusy && !busy) refresh?.Invoke();
                wasBusy = busy;
            }).Every(250);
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

            var pin = new Toggle { value = source.Pinned, tooltip = Translations.T("Pinned: not updated when the game starts.") };
            pin.RegisterValueChangedCallback(e => Installer.SetPinned(source, e.newValue));
            item.Actions.Add(Ui.Text("Pin", "os-dim"));
            item.Actions.Add(pin);

            item.Actions.Add(Ui.Button("Update now", () =>
            {
                if (Busy) return;
                Report(Translations.T("Updating {0}...", source.Folder), false);
                Run(() =>
                {
                    GitUpdateResult r = Installer.Update(source, manual: true); // manual: the credential manager may ask to sign in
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
