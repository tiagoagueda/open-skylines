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
    /// Package repositories (#362), on the Content page: the repositories
    /// used, a searchable list of what they offer (each a
    /// <see cref="PackageListItem"/> with its compatibility badge) with
    /// Install / Update, "Update all", and on each installed item that came
    /// from a repository its source and "Update to" / "Remove". Downloads
    /// run off the main thread, one job at a time; the page polls. The logic
    /// is <see cref="RepositoryClient"/> (Core, tested without network).
    /// </summary>
    public static class RepositoryPanel
    {
        const int MaxShown = 200;

        static RepositoryClient s_Client;
        static ModTrust s_Trust;
        static Task s_Job;
        static string s_Progress = string.Empty;
        static bool s_ProgressIsError;
        static bool s_CheckedOnLoad;
        static List<RepositoryUpdate> s_Updates = new List<RepositoryUpdate>();
        static readonly object s_Lock = new object();

        /// <summary>The client for the player's content folder. Signatures are checked against the trust read on the main thread before each job.</summary>
        public static RepositoryClient Client => s_Client ??= new RepositoryClient(ModPaths.UserModsFolder, new HttpRepositoryTransport(), () => s_Trust);

        public static bool Busy => s_Job != null && !s_Job.IsCompleted;

        /// <summary>
        /// Once per run, when the main menu opens: reads the repositories'
        /// indexes in the background (if the player left checking on) so the
        /// Content page can offer updates. Never installs anything by itself.
        /// </summary>
        public static void CheckOnLoad()
        {
            if (s_CheckedOnLoad) return;
            s_CheckedOnLoad = true;
            RepositoryRegistry registry;
            try
            {
                registry = Client.Registry;
            }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"Repositories: {e.Message}");
                return;
            }

            // With nothing installed from them, the indexes are still read: the content pre-flight (#410) gets missing packages from them.
            if (!registry.CheckOnStart || registry.Repositories.Count == 0) return;
            List<ModPackage> installed = Installed();
            Run(() =>
            {
                Client.Refresh();
                FindUpdates(installed);
                int n;
                lock (s_Lock) n = s_Updates.Count;
                Report(n > 0 ? Translations.T("{0} updates are available from the repositories.", n) : string.Empty, false);
            });
        }

        /// <summary>
        /// The repository job's progress line for the Installed tab, where
        /// "Update to" on an item starts one: shows what it says, and calls
        /// <paramref name="refresh"/> once an install or update has ended
        /// (also one that ended while this tab was closed).
        /// </summary>
        public static VisualElement Status(Action refresh)
        {
            var status = Ui.Raw(string.Empty, "os-note", "os-hidden");
            TakeRefresh(); // the list is about to be filled: only the updates need finding again
            status.schedule.Execute(() =>
            {
                ShowProgress(status);
                status.SetShown(status.text.Length > 0);
                if (TakeRefresh()) refresh?.Invoke();
            }).Every(250);
            return status;
        }

        static void ShowProgress(Label status)
        {
            lock (s_Lock)
            {
                status.text = s_Progress;
                status.EnableInClassList("os-error", s_ProgressIsError);
            }
        }

        /// <summary>True once after an install or update ended: what is installed changed, so the updates are found again (cheap: no download).</summary>
        static bool TakeRefresh()
        {
            if (Busy || !s_RefreshList) return false;
            s_RefreshList = false;
            FindUpdates(Installed());
            return true;
        }

        /// <summary>The "Browse repositories" tab. <paramref name="refresh"/>, when given, runs after an install.</summary>
        public static VisualElement Build(Action refresh)
        {
            var box = Ui.Box("os-col", "os-mt-m");
            box.Add(Ui.Text("Repositories", "os-h3"));
            box.Add(Ui.Text("Repositories list packages you can install with a click. Each download is checked against the repository's checksum and the package's signature before it goes into the content folder. Nothing installed is switched on until you do it.", "os-note"));

            var repositories = Ui.Box("os-col");
            box.Add(repositories);
            var address = new TextField { value = string.Empty, maxLength = 2048 };
            box.Add(Ui.Field("Add a repository (address of its index.json)", address));

            var status = Ui.Raw(string.Empty, "os-note");
            var search = new TextField { value = string.Empty, maxLength = 200 };
            var results = Ui.Box("os-col");
            Button updateAll = null;
            List<ModPackage> installedCache = null;
            ModVerificationStore checksCache = null;

            void ShowRepositories()
            {
                repositories.Clear();
                foreach (string url in Client.Registry.Repositories.ToList())
                {
                    RepositoryIndex index = Client.Indexes.FirstOrDefault(i => RepositoryAddress.Canonical(i.Url) == RepositoryAddress.Canonical(url));
                    string label = index == null ? url
                        : index.FromCache ? Translations.T("{0} ({1} packages, offline copy)", index.Name, index.Packages.Count)
                        : Translations.T("{0} ({1} packages)", index.Name, index.Packages.Count);
                    var row = Ui.Box("os-row");
                    var text = Ui.Raw(label, "os-grow", "os-wrap");
                    text.style.minWidth = 0;
                    text.style.flexShrink = 1;
                    text.tooltip = url;
                    row.Add(text);
                    row.Add(Ui.Button("Remove", () =>
                    {
                        if (Busy) return;
                        Client.RemoveRepository(url);
                        ShowRepositories();
                        ShowResults();
                    }));
                    repositories.Add(row);
                }

                if (Client.Registry.Repositories.Count == 0) repositories.Add(Ui.Text("No repositories: add one below.", "os-faint"));
            }

            void ShowResults()
            {
                results.Clear();
                if (!Client.HasRefreshed)
                {
                    results.Add(Ui.Text("Press \"Check repositories\" to see what they offer.", "os-faint"));
                    return;
                }

                foreach (string error in Client.IndexErrors.Take(10)) results.Add(Ui.Raw(error, "os-tiny", "os-package-reason"));
                List<ModPackage> installed = installedCache ??= Installed(); // read again after each job, not per keystroke
                List<(string Id, List<RepositoryVersion> Versions)> catalog = Client.Catalog();
                var everything = installed.Concat(catalog.SelectMany(c => c.Versions).Select(v => v.Stub)).ToList();
                string q = search.value?.Trim() ?? string.Empty;
                var matches = catalog.Where(c => q.Length == 0 || Matches(c.Versions[0], q)).ToList();
                List<RepositoryUpdate> updates;
                lock (s_Lock) updates = s_Updates.ToList();
                foreach ((string id, List<RepositoryVersion> versions) in matches.Take(MaxShown))
                {
                    RepositoryVersion newest = versions[0];
                    ModCompatibilityReport badge = ModCompatibility.Best(versions.Select(v => v.Stub), everything);
                    // The index's own translation of the name and description, when it has one (#821).
                    var item = new PackageListItem(versions.Select(v => v.Stub).ToList(), ModCategories.Of(newest.Stub), badge,
                        newest.Package.NameIn(Translations.Language), newest.Package.DescriptionIn(Translations.Language));

                    // A stand-in has no files, so the item's signature badge (added last) would always say
                    // "Unsigned": replace it with what the index promises. The file itself is checked once downloaded.
                    if (item.Badges.childCount > 0) item.Badges.RemoveAt(item.Badges.childCount - 1);
                    if (!string.IsNullOrEmpty(newest.Key))
                    {
                        Label signed = Ui.Raw(Translations.T("Signed: key {0}", ModPublicKey.ShortFingerprint(newest.Key)), "os-badge");
                        signed.tooltip = Translations.T("The repository says this package is signed with the key {0}; a download signed otherwise, or not at all, is refused.", newest.Key);
                        item.Badges.Add(signed);
                    }
                    item.Details.Add(Ui.Raw(Translations.T("From {0} · {1} MB", newest.Package.Index.Name, (newest.Size / (1024.0 * 1024.0)).ToString("0.0")), "os-tiny", "os-faint"));
                    ModPackage installedNewest = installed.FirstOrDefault(p => p.Id == id && p.Version == newest.Version);
                    ModVerificationResult localCheck = installedNewest == null ? null : (checksCache ??= ModVerificationStore.Load(ModPaths.UserModsFolder)).Find(installedNewest);
                    AddRepositoryCheck(item, newest, localCheck);
                    if (!string.IsNullOrEmpty(newest.Package.Homepage))
                    {
                        string page = newest.Package.Homepage;
                        item.Actions.Add(Ui.Button("Web page", () => Application.OpenURL(page)));
                    }

                    ModPackage have = installed.Where(p => p.Id == id).OrderByDescending(p => p.Version).FirstOrDefault();
                    RepositoryUpdate update = updates.FirstOrDefault(u => u.Id == id);
                    if (update != null)
                    {
                        if (update.AddsCode) item.Details.Add(Ui.Text("The new version adds C# code, which is not sandboxed.", "os-tiny", "os-package-reason"));
                        item.Actions.Add(Ui.Raw(Translations.T("Installed: {0}", have?.Version.ToString() ?? update.Installed.ToString()), "os-dim"));
                        item.Actions.Add(Ui.Button("Update", () => StartUpdate(id, refresh)));
                    }
                    else if (have != null)
                    {
                        item.Actions.Add(Ui.Raw(Translations.T("Installed: {0}", have.Version), "os-dim"));
                    }
                    else
                    {
                        item.Actions.Add(Ui.Button("Install", () => StartInstall(id, refresh)));
                    }

                    results.Add(item);
                }

                if (matches.Count > MaxShown) results.Add(Ui.Raw(Translations.T("Showing {0} of {1}; search to narrow the list.", MaxShown, matches.Count), "os-faint"));
                if (matches.Count == 0) results.Add(Ui.Text("No packages match.", "os-faint"));
                updateAll?.SetShown(updates.Count > 0);
                if (updateAll != null) updateAll.text = Translations.T("Update all ({0})", updates.Count);
            }

            Button add = Ui.Button("Add", () =>
            {
                if (Busy) return;
                if (!Client.AddRepository(address.value, out string error))
                {
                    Report(error, true);
                    return;
                }

                address.value = string.Empty;
                ShowRepositories();
                StartRefresh();
            });

            Button check = Ui.Button("Check repositories", StartRefresh);
            updateAll = new Button(() =>
            {
                if (Busy) return;
                List<string> ids;
                lock (s_Lock) ids = s_Updates.Select(u => u.Id).ToList();
                List<ModPackage> installed = Installed();
                CaptureTrust();
                Run(() =>
                {
                    var messages = new List<string>();
                    foreach (string id in ids)
                    {
                        Report(Translations.T("Updating {0}...", id), false);
                        RepositoryInstallResult r = Client.Update(id, installed);
                        QueueCheck(r);
                        if (!r.Success) messages.Add(r.Error);
                    }

                    Report(messages.Count == 0 ? Translations.T("Updated {0} packages.", ids.Count) : string.Join(" ", messages), messages.Count > 0);
                }, refreshList: true);
            });
            updateAll.SetShown(false);

            var auto = Ui.Checkbox(value: SafeCheckOnStart());
            auto.RegisterValueChangedCallback(e =>
            {
                try
                {
                    Client.SetCheckOnStart(e.newValue);
                }
                catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
                {
                    Report(ex.Message, true);
                }
            });

            box.Add(Ui.Box("os-row").With(add, check, updateAll));
            box.Add(Ui.Field("Check the repositories for updates when the game starts", auto));
            box.Add(Ui.Field("Search", search));
            search.RegisterValueChangedCallback(_ => ShowResults());
            box.Add(status);
            box.Add(results);
            TakeRefresh();
            ShowRepositories();
            ShowResults();

            // Poll the background job; when it ends, show what it found.
            bool wasBusy = Busy;
            box.schedule.Execute(() =>
            {
                ShowProgress(status);
                bool busy = Busy;
                add.SetEnabled(!busy);
                check.SetEnabled(!busy);
                updateAll.SetEnabled(!busy);
                if (wasBusy && !busy)
                {
                    installedCache = null;
                    checksCache = null;
                    if (TakeRefresh()) refresh?.Invoke();
                    ShowRepositories();
                    ShowResults();
                }

                wasBusy = busy;
            }).Every(250);
            return box;
        }

        static bool s_RefreshList;

        /// <summary>
        /// Adds a repository package's source to its item on the installed
        /// list: a badge, where it came from, "Update to" when a newer version
        /// was found, and "Remove". Leaves other packages alone.
        /// </summary>
        public static void Decorate(PackageListItem item, IEnumerable<ModPackage> versions, Action refresh)
        {
            RepositoryInstall source = null;
            try
            {
                source = versions.Select(p => Client.SourceOf(p.Location)).Where(s => s != null).OrderByDescending(s => s.Version).FirstOrDefault();
            }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"Repositories: {e.Message}");
            }

            if (source == null) return;
            item.Badges.Add(Ui.Text("repository", "os-badge"));
            item.Details.Add(Ui.Raw(Translations.T("Installed from {0}", source.Repository), "os-tiny", "os-faint"));
            RepositoryUpdate update;
            lock (s_Lock) update = s_Updates.FirstOrDefault(u => u.Id == source.Id);
            if (update != null)
            {
                item.Actions.Add(new Button(() => StartUpdate(source.Id, refresh)) { text = Translations.T("Update to {0}", update.Available.Version) });
            }

            // Two clicks to delete a file.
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

                bool ok = true;
                foreach (ModPackage p in versions)
                {
                    RepositoryInstall entry = Client.SourceOf(p.Location);
                    if (entry == null) continue;
                    if (!Client.Remove(entry.File, out string error))
                    {
                        ok = false;
                        Report(error, true);
                    }
                }

                if (ok) Report(Translations.T("Removed {0}.", source.Id), false);
                refresh?.Invoke();
            });
            item.Actions.Add(remove);
        }

        static void StartRefresh()
        {
            if (Busy) return;
            List<ModPackage> installed = Installed();
            Report(Translations.T("Checking the repositories..."), false);
            Run(() =>
            {
                Client.Refresh();
                FindUpdates(installed);
                Report(Client.IndexErrors.Count > 0 ? Translations.T("Some repositories could not be read; see the list below.") : string.Empty, Client.IndexErrors.Count > 0);
            });
        }

        static void StartInstall(string id, Action refresh)
        {
            if (Busy) return;
            List<ModPackage> installed = Installed();
            RepositoryPlan plan = Client.Plan(id, installed);
            CaptureTrust();
            Report(plan.Success
                ? Translations.T("Downloading {0} ({1} packages, {2} MB)...", id, plan.Downloads.Count, (plan.TotalBytes / (1024.0 * 1024.0)).ToString("0.0"))
                : Translations.T("Downloading {0}...", id), false);
            Run(() =>
            {
                RepositoryInstallResult r = Client.Install(id, installed);
                QueueCheck(r);
                Report(r.Success
                    ? Translations.T("Installed {0}. Switch it on in the Installed tab to use it.", string.Join(", ", r.Installed.Select(i => i.Id + " " + i.Version)))
                    : r.Error, !r.Success);
            }, refreshList: true);
        }

        static void StartUpdate(string id, Action refresh)
        {
            if (Busy) return;
            List<ModPackage> installed = Installed();
            CaptureTrust();
            Report(Translations.T("Updating {0}...", id), false);
            Run(() =>
            {
                RepositoryInstallResult r = Client.Update(id, installed);
                QueueCheck(r);
                Report(r.Success
                    ? Translations.T("Updated {0}.", string.Join(", ", r.Installed.Select(i => i.Id + " " + i.Version)))
                    : r.Error, !r.Success);
            }, refreshList: true);
        }

        static bool Matches(RepositoryVersion v, string q) =>
            v.Id.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
            || v.Package.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
            || v.Package.Author.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
            || v.Package.Description.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
            || v.Package.NameIn(Translations.Language).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>The installed packages, read on the main thread (the folders come from Unity).</summary>
        static List<ModPackage> Installed() => GameContent.FindInstalled(new List<string>());

        static void FindUpdates(List<ModPackage> installed)
        {
            List<RepositoryUpdate> updates = Client.Updates(installed);
            lock (s_Lock) s_Updates = updates;
        }

        /// <summary>The keys signatures are checked against, read on the main thread before a job.</summary>
        static void CaptureTrust() => s_Trust = ModTrust.Current;

        /// <summary>
        /// The repository's signed check of a version (#409): a "Verified by"
        /// or "Failed check by" badge when its key is one the player trusts and
        /// the player has not checked that version here (a local check wins);
        /// a faint note when the key is not trusted; nothing when the signature fails.
        /// </summary>
        static void AddRepositoryCheck(PackageListItem item, RepositoryVersion version, ModVerificationResult localCheck)
        {
            RepositoryVerification check = version.Verification;
            if (check == null) return;
            ModTrust trust = s_Trust ?? ModTrust.Current;
            RepositoryVerificationStatus status = check.Check(trust);
            if (status == RepositoryVerificationStatus.UnknownKey)
            {
                Label note = Ui.Raw(Translations.T("Checked by {0}, whose key you have not trusted.", check.Signer), "os-tiny", "os-faint");
                note.tooltip = Translations.T("Its key {0} is not one you trust, so its check does not count. Once you trust that key (\"Trust this signer\" on a package signed with it), its checks show here.", check.Fingerprint);
                item.Details.Add(note);
                return;
            }

            if (!RepositoryVerification.Shows(check, trust, localCheck)) return;
            string name = check.ShownName(trust);
            string date = check.CheckedUtc.ToString("yyyy-MM-dd");
            bool thisGame = check.Game == GameVersion.Current;
            Label badge = check.Passed
                ? Ui.Raw(Translations.T("Verified by {0} on {1}", name, check.Game), "os-badge", thisGame ? "os-badge--compatible" : "os-badge--untested")
                : Ui.Raw(Translations.T("Failed check by {0} on {1}", name, check.Game), "os-badge", "os-badge--incompatible");
            var lines = new List<string> { Translations.T("{0} checked this file on game version {1} on {2} and signed the result with the key {3}.", name, check.Game, date, ModPublicKey.ShortFingerprint(check.Fingerprint)) };
            if (!thisGame) lines.Add(Translations.T("This game is version {0}; \"Check\" after installing tests it here.", GameVersion.Current));
            lines.AddRange(check.Failures);
            badge.tooltip = string.Join("\n", lines);
            item.Badges.Add(badge);
        }

        /// <summary>What an install or update brought is verified on this game version when the Content page next fills (#409).</summary>
        static void QueueCheck(RepositoryInstallResult r)
        {
            if (r == null || !r.Success) return;
            foreach (RepositoryInstall i in r.Installed) ModsPage.VerifyWhenShown(i.Id);
        }

        // ---------- For the content pre-flight (#410) ----------

        /// <summary>The newest version of <paramref name="id"/> the repositories list in <paramref name="range"/> that works on this game; null when none.</summary>
        static RepositoryVersion Best(string id, VersionRange range)
        {
            try
            {
                return Client.Catalog().Where(c => c.Id == id).SelectMany(c => c.Versions)
                    .Where(v => (range ?? VersionRange.Any).Matches(v.Version) && v.Manifest.Game.Matches(GameVersion.Current))
                    .OrderByDescending(v => v.Version).FirstOrDefault();
            }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>True when a repository read this run lists a version of the package in range that works on this game.</summary>
        public static bool CanGet(string id, VersionRange range) => !Busy && Best(id, range) != null;

        /// <summary>
        /// Installs the best version of the package in range (and what it
        /// needs) in the background; the task's result is null when it worked,
        /// else why not. Call from the main thread.
        /// </summary>
        public static Task<string> GetForPreflight(string id, VersionRange range)
        {
            RepositoryVersion best = Best(id, range);
            if (best == null || Busy) return Task.FromResult(Translations.T("No repository lists a version of {0} that fits.", id));
            List<ModPackage> installed = Installed();
            CaptureTrust();
            var job = Task.Run(() =>
            {
                RepositoryInstallResult r = Client.Install(id, installed, best.Version);
                QueueCheck(r);
                return r.Success ? null : r.Error;
            });
            s_Job = job;
            return job;
        }

        static bool SafeCheckOnStart()
        {
            try
            {
                return Client.Registry.CheckOnStart;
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

        static void Run(Action job, bool refreshList = false)
        {
            s_Job = Task.Run(() =>
            {
                try
                {
                    job();
                }
                catch (Exception e)
                {
                    Report(Translations.T("Something went wrong with a repository: {0}", e.Message), true);
                    Debug.LogException(e);
                }
                finally
                {
                    if (refreshList) s_RefreshList = true;
                }
            });
        }
    }
}
