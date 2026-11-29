using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Modding;
using OpenSkylines.Scripting;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Installed packages (.osmod) with a switch each. The game's own core
    /// packages are always on. The set is checked with the same resolver a
    /// game start uses, so a set that cannot load says why before starting.
    /// Packages are grouped by category (<see cref="ModCategories.Of"/>), one
    /// tab each with its count, "All" first; a package with several
    /// categories shows under each. Each item (<see cref="PackageListItem"/>)
    /// shows the package's thumbnail and its compatibility with this game
    /// version (<see cref="ModCompatibility"/>).
    /// </summary>
    public static class ModsPage
    {
        /// <summary>The page's own tabs (#593).</summary>
        public enum Section
        {
            Installed,
            Repositories,
            Git,
        }

        public static VisualElement Build()
        {
            var page = Ui.Box("os-col", "os-grow");
            page.Add(Ui.Text("Content", "os-h2"));
            page.Add(Ui.Text("Packages add maps, buildings, vehicles, rules and plugins. The game's own content is a package too, always on. Community packages go in the content folder (named Mods on disk).", "os-note"));

            var sections = new List<(Section, string)>
            {
                (Section.Installed, Translations.Mark("Installed")),
                (Section.Repositories, Translations.Mark("Browse repositories")),
                (Section.Git, Translations.Mark("Git")),
            };
            TabView view = Ui.TabView(sections, Section.Installed, (section, body) =>
            {
                // A tab is built when it opens, so the installed list always shows what the other tabs installed.
                switch (section)
                {
                    case Section.Repositories:
                        body.Add(Scrolled(RepositoryPanel.Build(null))); // #362: browse, install and update from repositories
                        break;
                    case Section.Git:
                        body.Add(Scrolled(GitContentPanel.Build(null))); // #405: install from a git repository
                        break;
                    default:
                        body.Add(BuildInstalled());
                        break;
                }
            });
            page.Add(view);
            return page;
        }

        static VisualElement Scrolled(VisualElement content)
        {
            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.AddToClassList("os-grow");
            scroll.Add(content);
            return scroll;
        }

        /// <summary>The "Installed" tab: the folder's toolbar, the health check, the package list and whether the set loads.</summary>
        static VisualElement BuildInstalled()
        {
            var installedTab = Ui.Box("os-col", "os-grow");
            var status = Ui.Raw(string.Empty, "os-note");
            var list = Ui.Box("os-col", "os-grow", "os-mt-m");

            var toolbar = Ui.Box("os-row").With(
                Ui.Button("Open the content folder", () =>
                {
                    Directory.CreateDirectory(ModPaths.UserModsFolder);
                    Application.OpenURL("file:///" + ModPaths.UserModsFolder.Replace('\\', '/'));
                }),
                Ui.Button("Refresh", () => Fill(list, status)));
            installedTab.Add(toolbar);
            // Jobs started from an item here ("Update to", "Update now") or when the game started report here.
            installedTab.Add(RepositoryPanel.Status(() => Fill(list, status)));
            installedTab.Add(GitContentPanel.Status(() => Fill(list, status)));
            installedTab.Add(list);
            installedTab.Add(status);
            Fill(list, status);
            return installedTab;
        }

        /// <summary>
        /// "Trust this signer" on a package signed by an unknown key, "Stop
        /// trusting" on one signed by a key the player trusted (#361). Trust
        /// is per key, kept in trusted-keys.toml; the game's own keys cannot
        /// be dropped.
        /// </summary>
        static void AddTrustButton(PackageListItem item, Action refresh)
        {
            ModSignatureReport signature = item.Signature;
            if (signature == null || !signature.IsValid) return;
            string fingerprint = signature.Fingerprint;
            if (signature.Status == ModSignatureStatus.UnknownKey)
            {
                Button trust = Ui.Button("Trust this signer", () =>
                {
                    ModTrust t = ModTrust.Current;
                    t.Trust(fingerprint, signature.Signer);
                    t.SaveAsPlayer();
                    refresh();
                });
                trust.tooltip = Translations.T("Trust every package signed with key {0} ({1}). Check the key with its author first.", signature.Key, fingerprint);
                item.Actions.Add(trust);
            }
            else if (!ModTrust.Current.IsGameKey(fingerprint))
            {
                Button forget = Ui.Button("Stop trusting", () =>
                {
                    ModTrust t = ModTrust.Current;
                    t.Forget(fingerprint);
                    t.SaveAsPlayer();
                    refresh();
                });
                forget.tooltip = Translations.T("Stop trusting key {0}; its packages show as signed by an unknown key.", signature.Key);
                item.Actions.Add(forget);
            }
        }

        /// <summary>The tab open last, kept while the game runs; null is "All".</summary>
        static ModCategory? s_LastTab;

        /// <summary>Packages installed or updated since the page was last filled, by id or folder, to verify then (#409).</summary>
        static readonly System.Collections.Concurrent.ConcurrentQueue<string> s_ToVerify = new System.Collections.Concurrent.ConcurrentQueue<string>();

        /// <summary>The outcome of the last automatic checks, shown at the top of the page until the next fill.</summary>
        static string s_VerifiedNote = string.Empty;
        static bool s_VerifiedNoteBad;

        /// <summary>
        /// Verifies a package (by id, or by its folder for a git package) the
        /// next time the Content page fills, on the main thread (the Lua
        /// check needs it): the installers call this after an install or update.
        /// Thread safe.
        /// </summary>
        public static void VerifyWhenShown(string idOrLocation)
        {
            if (!string.IsNullOrEmpty(idOrLocation)) s_ToVerify.Enqueue(idOrLocation);
        }

        /// <summary>Runs the queued checks over what is installed now and keeps their results.</summary>
        static void VerifyQueued(List<ModPackage> installed, ModVerificationStore checks)
        {
            var done = new List<ModVerificationResult>();
            while (s_ToVerify.TryDequeue(out string key))
            {
                string full = null;
                try
                {
                    if (Path.IsPathRooted(key)) full = Path.GetFullPath(key).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                }
                catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
                {
                }

                ModPackage package = installed
                    .Where(p => p.Id == key || (full != null && !p.Location.StartsWith("memory:", StringComparison.Ordinal)
                        && string.Equals(Path.GetFullPath(p.Location).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), full, StringComparison.OrdinalIgnoreCase)))
                    .OrderByDescending(p => p.Version).FirstOrDefault();
                if (package == null || done.Any(d => d.Id == package.Id && d.Version == package.Version)) continue;
                ModVerificationResult result = ModVerification.Verify(package, installed);
                checks.Record(result);
                done.Add(result);
                Debug.Log($"OpenSkylines: checked {result}\n{string.Join("\n", result.Failures.Concat(result.Log))}");
            }

            if (done.Count == 0) return;
            try
            {
                checks.Save(ModPaths.UserModsFolder);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning("OpenSkylines: could not save the package checks: " + e.Message);
            }

            List<ModVerificationResult> failed = done.Where(d => !d.Passed).ToList();
            s_VerifiedNoteBad = failed.Count > 0;
            s_VerifiedNote = failed.Count == 0
                ? Translations.T("Checked on this game version: {0}.", string.Join(", ", done.Select(d => d.Id + " " + d.Version)))
                : Translations.T("Failed the check on this game version: {0}. See the package for why.", string.Join(", ", failed.Select(d => d.Id + " " + d.Version)));
        }

        /// <summary>The search and the origin filter (#408), kept while the game runs like the last tab.</summary>
        static string s_Search = string.Empty;
        static ModOriginFilter s_Origin = ModOriginFilter.All;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_LastTab = null;
            s_Search = string.Empty;
            s_Origin = ModOriginFilter.All;
            s_VerifiedNote = string.Empty;
            while (s_ToVerify.TryDequeue(out _))
            {
            }
        }

        /// <summary>Where a package came from: the game, git, a repository or the content folder by hand (#408).</summary>
        static ModOrigin OriginOf(ModPackage package)
        {
            try
            {
                return ModListFilter.OriginOf(package,
                    location => GitContentPanel.Installer.SourceOf(location) != null,
                    location => RepositoryPanel.Client.SourceOf(location) != null);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return package.Manifest.IsCore ? ModOrigin.Core : ModOrigin.Folder;
            }
        }

        static void Fill(VisualElement list, Label status)
        {
            list.Clear();
            PackageListItem.ForgetThumbnails();
            ModTrust.Reload(); // trusted-keys.toml may have been edited (#361)
            var errors = new List<string>();
            List<ModPackage> installed = GameContent.FindInstalled(errors);
            UserSettings settings = UserSettings.Current;
            var enabled = new HashSet<string>(settings.LastSetup.EnabledMods ?? new string[0]);
            var badges = new Dictionary<string, ModCompatibilityReport>();
            ModVerificationStore checks = ModVerificationStore.Load(ModPaths.UserModsFolder); // #409: verified compatibility
            VerifyQueued(installed, checks); // what was installed or updated since: checked by itself (#409)
            if (s_VerifiedNote.Length > 0)
            {
                list.Add(Ui.Raw(s_VerifiedNote, "os-note", s_VerifiedNoteBad ? "os-error" : "os-faint"));
                s_VerifiedNote = string.Empty;
            }

            // Content troubleshooting (#406): problems, fixes, safe mode, culprit search, report.
            var health = new ContentHealthView(installed, errors.ToList(), () => enabled, ids =>
            {
                settings.LastSetup.EnabledMods = ids.Distinct().ToArray();
                settings.Save();
                Fill(list, status);
            }, () => settings.LastSetup.LoadLast ?? new string[0], winner =>
            {
                // An overlap's winner, kept in the load order (#410).
                settings.LastSetup.LoadLast = GameFlow.KeepLast(settings.LastSetup.LoadLast, winner);
                settings.Save();
                Fill(list, status);
            });
            list.Add(health);

            void Check()
            {
                health.Refresh();
                var requests = installed
                    .Where(p => p.Manifest.IsCore || enabled.Contains(p.Id))
                    .Select(p => p.Id).Distinct().Select(id => new ModRequest(id)).ToList();
                ModResolution resolution = ModResolver.Resolve(installed, ModRequest.WithLoadLast(requests, settings.LastSetup.LoadLast));
                if (resolution.Success)
                {
                    // Only the outcome on screen (#408); the order goes to the log.
                    status.RemoveFromClassList("os-error");
                    status.text = Translations.N(resolution.LoadOrder.Count, "{0} package will load.", "{0} packages will load.", resolution.LoadOrder.Count);
                    Debug.Log("OpenSkylines: the enabled content loads in this order: " + string.Join(", ", resolution.LoadOrder.Select(p => p.ToString())));
                }
                else
                {
                    status.AddToClassList("os-error");
                    status.text = Translations.T("This set cannot load: {0}", string.Join(" ", resolution.Errors));
                }
            }

            if (installed.Count == 0)
            {
                list.Add(Ui.Box("os-empty").With(Ui.Text("No packages found.")));
            }

            // One entry per package id (its versions together), with the categories of its newest version.
            var packages = installed.GroupBy(p => p.Id).OrderBy(g => g.First().Manifest.IsCore ? 0 : 1).ThenBy(g => g.Key)
                .Select(g => (versions: g, categories: ModCategories.Of(g.OrderByDescending(p => p.Version).First())))
                .ToList();
            List<(ModCategory Category, int Count)> counts = ModCategories.Count(packages, p => p.categories);
            var origins = packages.ToDictionary(p => p.versions.Key, p => OriginOf(p.versions.OrderByDescending(v => v.Version).First()));
            if (packages.Count > 0)
            {
                // Search and origin filter (#408): they combine with the tabs, and the tab counts follow them.
                var filterRow = Ui.Box("os-row", "os-mt-s");
                var search = new TextField { value = s_Search };
                search.AddToClassList("os-grow");
                search.textEdition.placeholder = Translations.T("Search by name, id, author or description");
                var originChoices = new[] { ModOriginFilter.All, ModOriginFilter.Core, ModOriginFilter.Custom };
                var origin = new DropdownField(originChoices.Select(o => Translations.T(ModListFilter.EnglishName(o))).ToList(), Array.IndexOf(originChoices, s_Origin));
                Ui.LocaliseTooltip(origin, "Core: the game's own packages. Custom: community packages, whether put in the content folder, installed from a repository or from git.");
                filterRow.Add(search);
                filterRow.Add(origin);
                list.Add(filterRow);

                var tabsHost = Ui.Box("os-col", "os-grow");
                list.Add(tabsHost);

                var tabs = new List<(ModCategory?, string)> { (null, Translations.Mark("All")) };
                tabs.AddRange(counts.Select(c => ((ModCategory?)c.Category, ModCategories.EnglishName(c.Category))));
                if (s_LastTab.HasValue && !counts.Any(c => c.Category == s_LastTab.Value))
                {
                    s_LastTab = null;
                }

                void ShowTabs()
                {
                    tabsHost.Clear();
                    var shownPackages = ModListFilter.Apply(packages, e => e.versions.OrderByDescending(p => p.Version).First().Manifest,
                        e => origins[e.versions.Key], s_Search, s_Origin);
                    List<(ModCategory Category, int Count)> shownCounts = ModCategories.Count(shownPackages, p => p.categories);
                    TabView view = Ui.TabView(tabs, s_LastTab, (category, body) =>
                        {
                            var scroll = new ScrollView(ScrollViewMode.Vertical);
                            scroll.AddToClassList("os-grow");
                            int added = 0;
                            foreach (var entry in shownPackages.Where(e => category == null || e.categories.Contains(category.Value)))
                            {
                                scroll.Add(Item(entry.versions, entry.categories, origins[entry.versions.Key]));
                                added++;
                            }

                            if (added == 0)
                            {
                                scroll.Add(Ui.Box("os-empty").With(Ui.Text("No packages match the search and filter.")));
                            }

                            body.Add(scroll);
                        },
                        category => s_LastTab = category);
                    view.AddToClassList("os-grow");

                    // A count on every tab, after the filter: "Buildings (12)".
                    foreach (Tab tab in view.Query<Tab>().ToList())
                    {
                        var shown = (ModCategory?)tab.userData;
                        int n = shown == null ? shownPackages.Count : shownCounts.FirstOrDefault(c => c.Category == shown.Value).Count;
                        tab.label = $"{tab.label} ({n})";
                    }

                    tabsHost.Add(view);
                }

                search.RegisterValueChangedCallback(e =>
                {
                    s_Search = e.newValue ?? string.Empty;
                    ShowTabs();
                });
                origin.RegisterValueChangedCallback(_ =>
                {
                    s_Origin = originChoices[Math.Max(0, origin.index)];
                    ShowTabs();
                });
                ShowTabs();
            }

            VisualElement Item(IGrouping<string, ModPackage> group, IReadOnlyList<ModCategory> categories, ModOrigin itemOrigin)
            {
                // Each item shows its thumbnail and its compatibility with this game version (#404).
                if (!badges.TryGetValue(group.Key, out ModCompatibilityReport badge))
                {
                    badges[group.Key] = badge = ModCompatibility.Best(group, installed);
                    badge.Verification = checks.Find(badge.Package);
                }

                var item = new PackageListItem(group.ToList(), categories, badge);
                ModManifest m = item.Newest.Manifest;
                var toggle = new Toggle { value = m.IsCore || enabled.Contains(m.Id) };
                toggle.SetEnabled(!m.IsCore);
                string id = m.Id;
                toggle.RegisterValueChangedCallback(e =>
                {
                    if (e.newValue) enabled.Add(id);
                    else enabled.Remove(id);
                    settings.LastSetup.EnabledMods = enabled.ToArray();
                    settings.Save();
                    item.SetSelected(e.newValue);
                    Check();
                });
                item.SetSelected(toggle.value);
                if (itemOrigin == ModOrigin.Folder) item.Badges.Add(Ui.Text("content folder", "os-badge")); // git and repository add their own badges
                GitContentPanel.Decorate(item, group, () => Fill(list, status));
                RepositoryPanel.Decorate(item, group, () => Fill(list, status)); // #362
                AddTrustButton(item, () => Fill(list, status));
                TrustedPluginPanel.Decorate(item, () => Fill(list, status)); // #368: permission for C# code
                LuaPluginPermissionsPanel.Decorate(item); // #587: what its Lua plugins may ask to do
                ModPackage checkedPackage = badge.Package;
                Button check = Ui.Button("Check", () =>
                {
                    // #409: load its content against this build and keep the result for these files and this game version.
                    ModVerificationResult result = ModVerification.Verify(checkedPackage, installed);
                    checks.Record(result);
                    try
                    {
                        checks.Save(ModPaths.UserModsFolder);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        Debug.LogWarning("OpenSkylines: could not save the package checks: " + e.Message);
                    }

                    Debug.Log($"OpenSkylines: checked {result}\n{string.Join("\n", result.Failures.Concat(result.Log))}");
                    Fill(list, status);
                });
                Ui.LocaliseTooltip(check, "Load this package's content against this game version to make sure it works, not only that its manifest says so.");
                item.Actions.Add(check);
                item.Actions.Add(toggle);
                health.Attach(item);
                return item;
            }

            foreach (string error in errors)
            {
                list.Add(Ui.Raw(error, "os-error"));
            }

            Check();
        }
    }
}
