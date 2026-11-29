using System.Collections.Generic;
using OpenSkylines.Core.Chronicle;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Simulation.Chronicle;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The year in review (issue #655): when a year ends, one screen with the
    /// population, the budget, approval, the happiest and unhappiest district
    /// and the year's events, each figure with a grade. Closed by its button or
    /// Esc, and never opened by itself once switched off (here or in the
    /// settings); the statistics window opens the last one again. It does not
    /// pause the game. Read-only.
    /// </summary>
    public sealed class YearInReviewPanel : MonoBehaviour
    {
        /// <summary>The most events listed; the rest are counted (the statistics charts mark them all).</summary>
        const int MaxEventLines = 20;

        static YearInReviewPanel s_Instance;

        PanelFrame m_Frame;
        YearReview m_Shown;

        // A year that ended, waiting for the next frame of the interface (it is raised inside a simulation tick).
        YearReview m_Pending;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            InstallInActiveScene();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => InstallInActiveScene();

        static void InstallInActiveScene()
        {
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<YearInReviewPanel>() != null)
            {
                return;
            }

            new GameObject("Year in review").AddComponent<YearInReviewPanel>();
        }

        /// <summary>Opens the last year's review again, when there is one.</summary>
        public static void ShowLast()
        {
            if (s_Instance != null && ChronicleSession.Current.LastReview != null)
            {
                s_Instance.Open(ChronicleSession.Current.LastReview);
            }
        }

        void Start()
        {
            s_Instance = this;
            VisualElement root = Ui.CreateDocument(gameObject, HudLayers.Windows);
            m_Frame = new PanelFrame("year_review", HudSlot.Manage, IconKind.Calendar, pinnable: false); // its title names the year
            root.Add(m_Frame.Root);
            Tooltips.Enable(root);
            ChronicleSession.YearEnded += OnYearEnded;
            Translations.Changed += Redraw;
            root.schedule.Execute(ShowPending).Every(500);
        }

        void OnDestroy()
        {
            ChronicleSession.YearEnded -= OnYearEnded;
            Translations.Changed -= Redraw;
            m_Frame?.Dispose();
            if (s_Instance == this) s_Instance = null;
        }

        void OnYearEnded(YearReview review)
        {
            if (UserSettings.Current.YearInReview) m_Pending = review;
        }

        void ShowPending()
        {
            if (m_Pending == null) return;
            YearReview review = m_Pending;
            m_Pending = null;
            Open(review);
        }

        void Open(YearReview review)
        {
            m_Shown = review;
            Redraw();
            m_Frame.Open();
        }

        static string Letter(Grade grade) => grade == Grade.None ? "-" : ((char)('A' + (int)grade)).ToString();

        static void Graded(VisualElement body, Grade grade, IconKind icon, string line)
        {
            var row = Ui.Box("os-row", "os-econ-section");
            row.Add(Ui.Raw(Letter(grade), "os-year-grade"));
            row.Add(new Icon(icon).Classes("os-lead"));
            row.Add(Ui.Raw(line, "os-wrap", "os-grow"));
            body.Add(row);
        }

        static void Line(VisualElement body, string text) => body.Add(Ui.Raw(text, "os-wrap"));

        static string Change(long value) => (value > 0 ? "+" : string.Empty) + DisplayUnits.Count(value);

        static string CashText(long cents) => DisplayUnits.Money(cents / 100.0);

        void Redraw()
        {
            YearReview r = m_Shown;
            if (r == null) return;
            m_Frame.SetTitle(IconKind.Calendar, Translations.T("{0} in review", r.Year),
                r.Partial ? Translations.T("The record began part way through the year.") : null);
            m_Frame.ClearBody();
            VisualElement body = m_Frame.Body;

            Graded(body, r.OverallGrade, IconKind.Statistics, Translations.T("The year as a whole"));
            Graded(body, r.PopulationGrade, IconKind.Residents, Translations.T("Population: {0} residents ({1} over the year)",
                DisplayUnits.Count(r.EndResidents), Change(r.EndResidents - (long)r.StartResidents)));

            Graded(body, r.BudgetGrade, IconKind.Money, r.HasBudget
                ? Translations.T("Budget: took in {0}, spent {1}, leaving {2}", CashText(r.IncomeCents), CashText(r.SpendingCents), CashText(r.NetCents))
                : Translations.T("Budget: no month of the year was closed"));
            if (!r.UnlimitedMoney) Line(body, Translations.T("In the bank at the end of the year: {0}", CashText(r.BalanceCents)));

            string approval;
            if (r.EndApprovalBp < 0) approval = Translations.T("Approval: no politics in this game");
            else if (r.StartApprovalBp < 0) approval = Translations.T("Approval of the mayor: {0}", DisplayUnits.Permille(r.EndApprovalBp / 10));
            else
            {
                approval = Translations.T("Approval of the mayor: {0}, from {1}", DisplayUnits.Permille(r.EndApprovalBp / 10),
                    DisplayUnits.Permille(r.StartApprovalBp / 10));
            }

            Graded(body, r.ApprovalGrade, IconKind.Opinion, approval);

            if (r.HasBest)
            {
                Line(body, Translations.T("Happiest district: {0} (satisfaction {1} of 100)", r.Best.Name, r.Best.Satisfaction));
            }

            if (r.HasWorst)
            {
                Line(body, Translations.T("Unhappiest district: {0} (satisfaction {1} of 100)", r.Worst.Name, r.Worst.Satisfaction));
            }
            else if (!r.HasBest)
            {
                body.Add(Ui.Text("Draw districts to see which does best and worst.", "os-note", "os-wrap"));
            }

            body.Add(Ui.Text("The year's events", "os-h3"));
            List<ChronicleEvent> events = ChronicleSession.Current.EventsOf(r.Year);
            if (events.Count == 0) body.Add(Ui.Text("A quiet year: no elections, disasters, policy changes or big builds.", "os-note", "os-wrap"));
            for (int i = 0; i < events.Count && i < MaxEventLines; i++)
            {
                Line(body, Translations.T("{0}: {1}", GameDates.MonthName(Core.Calendar.GameCalendar.ToDate(events[i].CalendarMs).Month),
                    events[i].Describe()));
            }

            if (events.Count > MaxEventLines)
            {
                Line(body, Translations.N(events.Count - MaxEventLines, "and {0} more event", "and {0} more events"));
            }

            var buttons = Ui.Box("os-row", "os-wrap-items");
            buttons.Add(Ui.Button("Close", m_Frame.Close, "os-primary"));
            if (UserSettings.Current.YearInReview)
            {
                buttons.Add(Ui.Button("Do not show this each year", () =>
                {
                    UserSettings.Current.YearInReview = false;
                    UserSettings.Current.Save();
                    m_Frame.Close();
                }, "os-quiet"));
            }

            body.Add(buttons);
        }
    }
}
