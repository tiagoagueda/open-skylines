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
    /// The content pre-flight dialog (#410): shown by <see cref="GameFlow"/>
    /// before a new game, a saved game or a scenario loads when its content
    /// has problems (<see cref="ModPreflight"/>). It lists them grouped by
    /// package, the recommended fix first, then offers "Fix and continue",
    /// "Continue anyway" when the set loads as it is, the Content page for
    /// the full troubleshooter, and Cancel. It has its own UI document, so it
    /// works over the menu and over a running city alike.
    /// </summary>
    public static class PreflightDialog
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Install()
        {
            GameFlow.ShowPreflight = Show;
            GameFlow.ShowLateErrors = ShowErrors;
            // Missing packages and versions that fit come from the repositories (#362) or, for a package installed from git, its repository (#405).
            GameFlow.CanGetPackage = (id, range) => RepositoryPanel.CanGet(id, range) || GitContentPanel.CanUpdate(id);
            GameFlow.GitCommitOf = GitContentPanel.CommitOf; // #586: the commit a save was made with
            // The same getting, for the join screen's missing packages (#587).
            GameFlow.GetPackage = (id, range) => RepositoryPanel.CanGet(id, range) ? RepositoryPanel.GetForPreflight(id, range) : GitContentPanel.UpdateForPreflight(id);
        }

        public static void Show(ModPreflightResult result, GameFlow.PreflightActions actions)
        {
            actions ??= new GameFlow.PreflightActions();
            Action fix = actions.Fix;
            Action anyway = actions.Anyway;
            Action cancelled = actions.Cancelled;
            (GameObject host, VisualElement root) = Host("Content pre-flight"); // i18n-ignore: object name
            var backdrop = Ui.Box("os-modal-backdrop");
            var panel = Ui.Box("os-panel", "os-modal", "os-col");
            panel.AddToClassList("os-modal-wide");
            bool save = result.Kind == ModPreflightKind.SavedGame;
            panel.Add(Ui.Raw(save ? Translations.T("Before this save opens") : Translations.T("Before this game starts"), "os-h2"));
            panel.Add(Ui.Raw(save
                ? Translations.T("The content this city was made with is not all installed as it was.")
                : Translations.T("Some of the enabled content has problems."), "os-note"));

            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.style.flexGrow = 1;
            panel.Add(scroll);

            // The recommended fix, first.
            var recommended = Ui.Box("os-col", "os-card");
            recommended.Add(Ui.Text("Recommended", "os-h3"));
            var progress = Ui.Raw(string.Empty, "os-note");
            // A background job (getting a package, checking out a commit); when it ends well, check again and go on.
            void AddJob(string reason, string label, string working, Func<Task<string>> start)
            {
                var row = Ui.Box("os-row");
                Label line = Ui.Raw(reason, "os-note", "os-grow");
                line.style.whiteSpace = WhiteSpace.Normal;
                row.Add(line);
                Button button = null;
                button = new Button(() =>
                {
                    button.SetEnabled(false);
                    progress.RemoveFromClassList("os-error");
                    progress.text = working;
                    Task<string> job = start();
                    IVisualElementScheduledItem poll = null;
                    poll = root.schedule.Execute(() =>
                    {
                        if (!job.IsCompleted) return;
                        poll.Pause();
                        string error = job.IsFaulted ? job.Exception?.GetBaseException().Message : job.Result;
                        if (error != null)
                        {
                            progress.text = error;
                            progress.AddToClassList("os-error");
                            button.SetEnabled(true);
                            return;
                        }

                        UnityEngine.Object.Destroy(host);
                        if (actions.Recheck != null) actions.Recheck();
                        else cancelled?.Invoke();
                    }).Every(250);
                }) { text = label };
                row.Add(button);
                recommended.Add(row);
            }

            foreach (string id in result.CanGet)
            {
                string get = id;
                VersionRange range = result.GetRanges.TryGetValue(id, out VersionRange r) ? r : VersionRange.Any;
                AddJob(result.GetReason(id), Translations.T("Get {0}", id), Translations.T("Getting {0}...", id),
                    () => RepositoryPanel.CanGet(get, range) ? RepositoryPanel.GetForPreflight(get, range) : GitContentPanel.UpdateForPreflight(get));
            }

            // Git packages that moved on since the city was saved (#586): back to the commit it was made with.
            foreach ((string id, string commit, string _) in result.CheckOuts)
            {
                string package = id;
                string at = commit;
                AddJob(Translations.T("Check out commit {0} of {1}, the one this city was made with; it stays pinned there until you update it.", GitAddress.Short(commit), id),
                    Translations.T("Check out {0}", GitAddress.Short(commit)), Translations.T("Checking out {0}...", GitAddress.Short(commit)),
                    () => GitContentPanel.CheckOutForPreflight(package, at));
            }

            if (save)
            {
                foreach (ModSaveChange change in result.SaveChanges)
                {
                    recommended.Add(Wrapped("• " + change.Meaning));
                }

                if (result.RecommendedRequests == null)
                {
                    recommended.Add(Wrapped(Translations.T("No fix was found with the content installed now: install what is missing, then try again.")));
                }
            }
            else if (result.RecommendedEnabled != null)
            {
                recommended.Add(Wrapped(result.TurnsOff.Count == 0
                    ? Translations.T("Nothing needs to be turned off.")
                    : Translations.T("Turn off {0}. Everything else stays on.", string.Join(", ", result.TurnsOff))));
            }
            else
            {
                recommended.Add(Wrapped(Translations.T("No fix was found by turning packages off: get what is missing, or open the Content page.")));
            }

            recommended.Add(progress);
            scroll.Add(recommended);

            if (result.SaveDifferences.Count > 0)
            {
                scroll.Add(Ui.Text("How this city's content differs", "os-h3"));
                foreach (string difference in result.SaveDifferences) scroll.Add(Wrapped("• " + difference));
            }

            foreach ((string package, List<ModProblem> problems) in result.ByPackage())
            {
                scroll.Add(Ui.Raw(package.Length == 0 ? Translations.T("The set as a whole") : package, "os-h3"));
                foreach (ModProblem problem in problems)
                {
                    scroll.Add(Wrapped("• " + problem.Message));
                    if (problem.Kind == ModProblemKind.Overlap && actions.ChooseWinner != null)
                    {
                        // Which one wins, kept in the load order (#410): nothing is turned off.
                        var choices = Ui.Box("os-row");
                        foreach (ModFix keep in problem.Fixes.Where(f => f.Kind == ModFixKind.ChooseWinner))
                        {
                            string winner = keep.PackageId;
                            choices.Add(new Button(() =>
                            {
                                UnityEngine.Object.Destroy(host);
                                actions.ChooseWinner(winner);
                            }) { text = Translations.T("{0} wins", winner) });
                        }

                        scroll.Add(choices);
                        continue;
                    }

                    List<ModFix> alternatives = problem.Fixes.Where(f => f.Kind != ModFixKind.GetDependency || !result.CanGet.Contains(f.PackageId)).ToList();
                    if (alternatives.Count > 0)
                    {
                        Label other = Ui.Raw(Translations.T("Other fixes: {0}", string.Join("; ", alternatives.Select(f => f.Text))), "os-tiny", "os-faint");
                        other.style.whiteSpace = WhiteSpace.Normal;
                        scroll.Add(other);
                    }
                }
            }

            void Close()
            {
                UnityEngine.Object.Destroy(host);
            }

            var footer = Ui.Box("os-footer");
            MainMenu menu = UnityEngine.Object.FindAnyObjectByType<MainMenu>();
            if (menu != null)
            {
                footer.Add(Ui.Button("Open the Content page", () =>
                {
                    Close();
                    cancelled?.Invoke();
                    menu.Show(MainMenu.Page.Mods);
                }));
            }

            footer.Add(Ui.Button("Cancel", () =>
            {
                Close();
                cancelled?.Invoke();
            }));
            if (anyway != null)
            {
                Button go = Ui.Button("Continue anyway", () =>
                {
                    Close();
                    anyway();
                });
                Ui.LocaliseTooltip(go, "Load the content as it is. What has problems may be left out or not work.");
                footer.Add(go);
            }

            if (fix != null)
            {
                footer.Add(Ui.Button("Fix and continue", () =>
                {
                    Close();
                    fix();
                }, "os-primary"));
            }

            panel.Add(footer);
            backdrop.Add(panel);
            root.Add(backdrop);
        }

        /// <summary>Errors of a start or load that failed after the dialog was answered.</summary>
        public static void ShowErrors(List<string> errors)
        {
            (GameObject host, VisualElement root) = Host("Content errors"); // i18n-ignore: object name
            var backdrop = Ui.Box("os-modal-backdrop");
            var panel = Ui.Box("os-panel", "os-modal", "os-col");
            panel.Add(Ui.Text("Could not start", "os-h2"));
            foreach (string e in errors.Take(50)) panel.Add(Wrapped("• " + e));
            var footer = Ui.Box("os-footer");
            footer.Add(Ui.Button("Close", () => UnityEngine.Object.Destroy(host), "os-primary"));
            panel.Add(footer);
            backdrop.Add(panel);
            root.Add(backdrop);
        }

        static (GameObject, VisualElement) Host(string name)
        {
            var host = new GameObject(name);
            UnityEngine.Object.DontDestroyOnLoad(host);
            VisualElement root = Ui.CreateDocument(host, 95);
            return (host, root);
        }

        static Label Wrapped(string text)
        {
            Label label = Ui.Raw(text, "os-note");
            label.style.whiteSpace = WhiteSpace.Normal;
            return label;
        }
    }
}
