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
        public static VisualElement Build()
        {
            var page = Ui.Box("os-col", "os-grow");
            page.Add(Ui.Text("Content", "os-h2"));
            page.Add(Ui.Text("Packages add maps, buildings, vehicles, rules and plugins. The game's own content is a package too, always on. Community packages go in the content folder (named Mods on disk).", "os-note"));

            var status = Ui.Raw(string.Empty, "os-note");
            var list = Ui.Box("os-col", "os-grow", "os-mt-m");

            var toolbar = Ui.Box("os-row").With(
                Ui.Button("Open the content folder", () =>
                {
                    Directory.CreateDirectory(ModPaths.UserModsFolder);
                    Application.OpenURL("file:///" + ModPaths.UserModsFolder.Replace('\\', '/'));
                }),
                Ui.Button("Refresh", () => Fill(list, status)));
            page.Add(toolbar);
            page.Add(RepositoryPanel.Build(() => Fill(list, status))); // #362: browse, install and update from repositories
            page.Add(GitContentPanel.Build(() => Fill(list, status))); // #405: install from a git repository
            page.Add(list);
            page.Add(status);
            Fill(list, status);
            return page;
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

            // Content troubleshooting (#406): problems, fixes, safe mode, culprit search, report.
            var health = new ContentHealthView(installed, errors.ToList(), () => enabled, ids =>
            {
                settings.LastSetup.EnabledMods = ids.Distinct().ToArray();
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
                ModResolution resolution = ModResolver.Resolve(installed, requests);
                if (resolution.Success)
                {
                    status.RemoveFromClassList("os-error");
                    status.text = Translations.T("{0} packages will load, in this order: {1}.",
                        resolution.LoadOrder.Count, string.Join(", ", resolution.LoadOrder.Select(p => p.ToString())));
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
            if (packages.Count > 0)
            {
                var tabs = new List<(ModCategory?, string)> { (null, Translations.Mark("All")) };
                tabs.AddRange(counts.Select(c => ((ModCategory?)c.Category, ModCategories.EnglishName(c.Category))));
                if (s_LastTab.HasValue && !counts.Any(c => c.Category == s_LastTab.Value))
                {
                    s_LastTab = null;
                }

                TabView view = Ui.TabView(tabs, s_LastTab, (category, body) =>
                    {
                        var scroll = new ScrollView(ScrollViewMode.Vertical);
                        scroll.AddToClassList("os-grow");
                        foreach (var entry in packages.Where(e => category == null || e.categories.Contains(category.Value)))
                        {
                            scroll.Add(Item(entry.versions, entry.categories));
                        }

                        body.Add(scroll);
                    },
                    category => s_LastTab = category);
                view.AddToClassList("os-grow");

                // A count on every tab: "Buildings (12)".
                foreach (Tab tab in view.Query<Tab>().ToList())
                {
                    var shown = (ModCategory?)tab.userData;
                    int n = shown == null ? packages.Count : counts.First(c => c.Category == shown.Value).Count;
                    tab.label = $"{tab.label} ({n})";
                }

                list.Add(view);
            }

            VisualElement Item(IGrouping<string, ModPackage> group, IReadOnlyList<ModCategory> categories)
            {
                // Each item shows its thumbnail and its compatibility with this game version (#404).
                if (!badges.TryGetValue(group.Key, out ModCompatibilityReport badge))
                {
                    badges[group.Key] = badge = ModCompatibility.Best(group, installed);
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
                GitContentPanel.Decorate(item, group, () => Fill(list, status));
                RepositoryPanel.Decorate(item, group, () => Fill(list, status)); // #362
                AddTrustButton(item, () => Fill(list, status));
                TrustedPluginPanel.Decorate(item, () => Fill(list, status)); // #368: permission for C# code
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
