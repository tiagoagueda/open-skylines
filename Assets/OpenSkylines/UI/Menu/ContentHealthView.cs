using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Modding;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Content troubleshooting on the Content page (#406): the health of the
    /// enabled set (<see cref="ModDiagnostics"/>), its problems with one-click
    /// fixes, the content several packages provide and which one wins, safe
    /// mode and the search for a culprit by halves (<see cref="ModBisect"/>),
    /// and a report to copy into a bug report. Each listed package
    /// (<see cref="Attach"/>) gets a health badge and its dependency tree.
    /// </summary>
    public sealed class ContentHealthView : VisualElement
    {
        /// <summary>
        /// Installs or updates a dependency by id; set by whatever can (a
        /// repository or git source, #405, #362). Null: the "Get" fix opens
        /// the content folder.
        /// </summary>
        public static Action<string> GetDependency;

        /// <summary>The enabled set before safe mode, to put back; kept while the game runs.</summary>
        static string[] s_BeforeSafeMode;

        /// <summary>The search for a culprit in progress, if any; kept while the game runs.</summary>
        static ModBisect s_Bisect;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_BeforeSafeMode = null;
            s_Bisect = null;
            ModRuntimeErrors.Clear();
        }

        readonly IReadOnlyCollection<ModPackage> m_Installed;
        readonly IReadOnlyList<string> m_InstallErrors;
        readonly Func<IReadOnlyCollection<string>> m_Enabled;
        readonly Action<IEnumerable<string>> m_SetEnabled;
        readonly Func<IReadOnlyList<string>> m_LoadLast;
        readonly Action<string> m_KeepWinner;
        readonly List<(PackageListItem Item, VisualElement Badge, VisualElement Tree)> m_Items = new List<(PackageListItem, VisualElement, VisualElement)>();

        public ModDiagnosis Diagnosis { get; private set; }

        /// <param name="installed">Every installed package.</param>
        /// <param name="installErrors">Packages that could not be opened.</param>
        /// <param name="enabled">The enabled package ids now.</param>
        /// <param name="setEnabled">Replaces the enabled set, saves it and redraws the page.</param>
        /// <param name="loadLast">The player's overlap winners (#410, <c>GameSetup.LoadLast</c>).</param>
        /// <param name="keepWinner">Makes a package an overlap's winner, saves it and redraws the page; null: "Keep" turns the others off.</param>
        public ContentHealthView(IReadOnlyCollection<ModPackage> installed, IReadOnlyList<string> installErrors,
            Func<IReadOnlyCollection<string>> enabled, Action<IEnumerable<string>> setEnabled,
            Func<IReadOnlyList<string>> loadLast = null, Action<string> keepWinner = null)
        {
            m_LoadLast = loadLast;
            m_KeepWinner = keepWinner;
            m_Installed = installed;
            m_InstallErrors = installErrors;
            m_Enabled = enabled;
            m_SetEnabled = setEnabled;
            AddToClassList("os-col");
            AddToClassList("os-mt-m");
        }

        /// <summary>Diagnoses the enabled set again and redraws the panel and the attached items.</summary>
        public void Refresh()
        {
            Diagnosis = ModDiagnostics.Diagnose(m_Installed, m_Enabled(), m_InstallErrors, ModRuntimeErrors.All, loadLast: m_LoadLast?.Invoke());
            Clear();
            Add(Header());
            if (s_Bisect != null) Add(BisectBox());
            if (Diagnosis.Problems.Count > 0) Add(ProblemList());
            if (Diagnosis.Overlaps.Count > 0) Add(OverlapList());

            // Items of tabs no longer shown stay listed (the page builds a new view on every fill); decorating them is harmless.
            foreach ((PackageListItem item, VisualElement badge, VisualElement tree) in m_Items)
            {
                Decorate(item, badge, tree);
            }
        }

        /// <summary>Adds a health badge and a dependency tree to a listed package; both follow <see cref="Refresh"/>.</summary>
        public void Attach(PackageListItem item)
        {
            var badge = Ui.Box("os-row");
            var tree = Ui.Box("os-col");
            item.Badges.Add(badge);
            item.Details.Add(tree);
            m_Items.Add((item, badge, tree));
            if (Diagnosis != null) Decorate(item, badge, tree);
        }

        void Decorate(PackageListItem item, VisualElement badge, VisualElement tree)
        {
            string id = item.Newest.Id;
            badge.Clear();
            tree.Clear();
            if (Diagnosis.IsActive(id))
            {
                ModHealth health = Diagnosis.HealthOf(id);
                if (health != ModHealth.Ok)
                {
                    Label label = HealthBadge(health);
                    label.tooltip = string.Join("\n", Diagnosis.ProblemsOf(id).Select(p => p.Message));
                    badge.Add(label);
                }
            }

            ModDependencyTree deps = Diagnosis.TreeOf(id);
            if (deps.Needs.Count == 0 && deps.NeededBy.Count == 0) return;

            var foldout = new Foldout { text = Translations.T("Dependencies"), value = false };
            foldout.AddToClassList("os-tiny");
            foreach ((string depId, VersionRange range, SemVersion? used, string installed) in deps.Needs)
            {
                string line = used.HasValue
                    ? Translations.T("Needs {0} {1}: uses {2}", depId, range.Text, used.Value)
                    : installed.Length == 0
                        ? Translations.T("Needs {0} {1}: not installed", depId, range.Text)
                        : Translations.T("Needs {0} {1}: installed {2}, none in range", depId, range.Text, installed);
                foldout.Add(Ui.Raw(line, "os-tiny", used.HasValue ? "os-faint" : "os-package-reason"));
            }

            if (deps.NeededBy.Count > 0)
            {
                foldout.Add(Ui.Raw(Translations.T("Needed by: {0}", string.Join(", ", deps.NeededBy)), "os-tiny"));
                foldout.Add(Ui.Raw(Translations.T("Without it these stop working: {0}. It loads while any of them is enabled.", string.Join(", ", deps.BreaksWithout)), "os-tiny", "os-faint"));
            }

            tree.Add(foldout);
        }

        static Label HealthBadge(ModHealth health)
        {
            switch (health)
            {
                case ModHealth.Error: return Ui.Text("Error", "os-badge", "os-badge--incompatible");
                case ModHealth.Warning: return Ui.Text("Warning", "os-badge", "os-badge--untested");
                default: return Ui.Text("OK", "os-badge", "os-badge--compatible");
            }
        }

        VisualElement Header()
        {
            var row = Ui.Box("os-row");
            row.Add(Ui.Text("Content health", "os-h3"));
            Label overall = HealthBadge(Diagnosis.Overall);
            overall.tooltip = Diagnosis.Problems.Count == 0
                ? Translations.T("No problems found in the enabled content.")
                : Translations.N(Diagnosis.Problems.Count, "{0} problem found.", "{0} problems found.", Diagnosis.Problems.Count);
            row.Add(overall);

            if (s_BeforeSafeMode == null)
            {
                Button safe = Ui.Button("Safe mode", EnterSafeMode);
                Ui.LocaliseTooltip(safe, "Turn off every package but the game's own, to see whether a problem comes from content. You can put them back.");
                row.Add(safe);
            }
            else
            {
                row.Add(Ui.Button("Restore my packages", LeaveSafeMode));
            }

            if (s_Bisect == null && Suspects().Count > 1)
            {
                Button find = Ui.Button("Find the culprit", StartBisect);
                Ui.LocaliseTooltip(find, "Turn on half of your packages at a time; after each try, say whether the problem is still there.");
                row.Add(find);
            }

            Button copy = Ui.Button("Copy a troubleshooting report", CopyReport);
            Ui.LocaliseTooltip(copy, "Game version, packages, problems and the end of the log, for a bug report. Also saved as content-report.txt.");
            row.Add(copy);
            return row;
        }

        VisualElement ProblemList()
        {
            var box = Ui.Box("os-col");
            foreach (ModProblem problem in Diagnosis.Problems.OrderByDescending(p => p.Severity))
            {
                var row = Ui.Box("os-row");
                row.Add(HealthBadge(problem.Severity));
                Label text = Ui.Raw(problem.Message, "os-tiny", "os-grow");
                text.style.whiteSpace = WhiteSpace.Normal;
                row.Add(text);
                foreach (ModFix fix in problem.Fixes)
                {
                    row.Add(new Button(() => Apply(fix)) { text = fix.Text });
                }

                box.Add(row);
            }

            return box;
        }

        VisualElement OverlapList()
        {
            var foldout = new Foldout { text = Translations.T("Content provided by more than one package ({0})", Diagnosis.Overlaps.Count), value = false };
            foreach (ModOverlap o in Diagnosis.Overlaps)
            {
                foldout.Add(Ui.Raw(Translations.T("{0} {1}: {2}; {3} wins (loads last).", Translations.T(o.What), o.Id, string.Join(", ", o.Providers), o.Winner), "os-tiny"));
            }

            return foldout;
        }

        void Apply(ModFix fix)
        {
            if (fix.Kind == ModFixKind.GetDependency)
            {
                if (GetDependency != null)
                {
                    GetDependency(fix.PackageId);
                }
                else
                {
                    Directory.CreateDirectory(ModPaths.UserModsFolder);
                    Application.OpenURL("file:///" + ModPaths.UserModsFolder.Replace('\\', '/'));
                }

                return;
            }

            if (fix.Kind == ModFixKind.ChooseWinner && m_KeepWinner != null)
            {
                m_KeepWinner(fix.PackageId); // kept in the load order, nothing turned off (#410)
                return;
            }

            var off = new HashSet<string>(fix.Disable, StringComparer.Ordinal);
            m_SetEnabled(m_Enabled().Where(id => !off.Contains(id)));
        }

        /// <summary>Enabled community packages (those before safe mode, in it): what safe mode turns off and the search looks among.</summary>
        List<string> Suspects()
        {
            IReadOnlyCollection<string> enabled = (IReadOnlyCollection<string>)s_BeforeSafeMode ?? m_Enabled();
            return m_Installed.Where(p => !p.Manifest.IsCore && enabled.Contains(p.Id)).Select(p => p.Id).Distinct()
                .OrderBy(id => id, StringComparer.Ordinal).ToList();
        }

        void EnterSafeMode()
        {
            s_BeforeSafeMode = m_Enabled().ToArray();
            m_SetEnabled(Array.Empty<string>());
        }

        void LeaveSafeMode()
        {
            string[] before = s_BeforeSafeMode ?? Array.Empty<string>();
            s_BeforeSafeMode = null;
            s_Bisect = null;
            m_SetEnabled(before);
        }

        void StartBisect()
        {
            s_BeforeSafeMode ??= m_Enabled().ToArray();
            s_Bisect = new ModBisect(Suspects());
            m_SetEnabled(s_Bisect.Testing);
        }

        VisualElement BisectBox()
        {
            var box = Ui.Box("os-col", "os-mt-s");
            if (s_Bisect.Done)
            {
                string culprit = s_Bisect.Culprit;
                box.Add(Ui.Raw(culprit == null
                    ? Translations.T("The problem is not in these packages.")
                    : Translations.T("Found it: {0}. Leave it off, look for an update, or tell its author (with a troubleshooting report).", culprit), "os-note"));
                var row = Ui.Box("os-row");
                if (culprit != null)
                {
                    row.Add(Ui.Button("Restore the others", () =>
                    {
                        string[] before = (s_BeforeSafeMode ?? Array.Empty<string>()).Where(id => id != culprit).ToArray();
                        s_BeforeSafeMode = null;
                        s_Bisect = null;
                        m_SetEnabled(before);
                    }));
                }

                row.Add(Ui.Button("Restore my packages", LeaveSafeMode));
                box.Add(row);
                return box;
            }

            box.Add(Ui.Raw(Translations.T("Finding the culprit, round {0}: {1} of {2} suspects are on ({3}). Start a game and try what went wrong, then come back: is the problem still there?",
                s_Bisect.Round, s_Bisect.Testing.Count, s_Bisect.Suspects.Count, string.Join(", ", s_Bisect.Testing)), "os-note"));
            box.Add(Ui.Box("os-row").With(
                Ui.Button("Still there", () => Answer(true)),
                Ui.Button("Gone", () => Answer(false)),
                Ui.Button("Stop", LeaveSafeMode)));
            return box;
        }

        void Answer(bool problemPresent)
        {
            s_Bisect.Report(problemPresent);
            m_SetEnabled(s_Bisect.Done ? Array.Empty<string>() : s_Bisect.Testing);
        }

        void CopyReport()
        {
            string report = ModDiagnostics.Report(Diagnosis, m_Installed, m_Enabled(), RecentLog(120));
            GUIUtility.systemCopyBuffer = report;
            try
            {
                File.WriteAllText(Path.Combine(Application.persistentDataPath, "content-report.txt"), report);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning("OpenSkylines: could not save the content report: " + e.Message);
            }
        }

        /// <summary>The last lines of the player log; empty when there is none to read.</summary>
        static List<string> RecentLog(int lines)
        {
            string path = Application.consoleLogPath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return new List<string>();
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                var tail = new Queue<string>();
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    tail.Enqueue(line);
                    if (tail.Count > lines) tail.Dequeue();
                }

                return tail.ToList();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return new List<string>();
            }
        }
    }
}
