using OpenSkylines.Core.Chronicle;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Simulation.Chronicle;
using Unity.Entities;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// "Since you last played" (issue #804): when the player opens a saved
    /// city, a short summary of its last session of play: how long it ran,
    /// residents, money, approval and the latest events. Closed by its button
    /// or Esc, and not shown once switched off (here or in the settings). It
    /// also notes where each session begins (<see cref="PlaySession"/>).
    /// Read-only; it does not pause the game.
    /// </summary>
    public sealed class SinceLastPlayedPanel : MonoBehaviour
    {
        /// <summary>The most events listed, the latest ones; the rest are counted.</summary>
        const int MaxEventLines = 8;

        // What the load that opened this city asked for, until the city's first look.
        static bool s_Show, s_Resume;

        PanelFrame m_Frame;
        SessionRecap m_Shown;

        /// <summary>The player opened a saved city: show its summary once it is on screen.</summary>
        public static void ShowOnOpen() => s_Show = true;

        /// <summary>The game put its own city back: the same session goes on.</summary>
        public static void ResumeOnOpen() => s_Resume = true;

        public static void Forget()
        {
            s_Show = false;
            s_Resume = false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Forget();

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
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<SinceLastPlayedPanel>() != null)
            {
                return;
            }

            new GameObject("Since you last played").AddComponent<SinceLastPlayedPanel>();
        }

        void Start()
        {
            VisualElement root = Ui.CreateDocument(gameObject, HudLayers.Windows);
            m_Frame = new PanelFrame("since_last_played", HudSlot.Manage, IconKind.Calendar, "Since you last played", pinnable: false);
            root.Add(m_Frame.Root);
            Tooltips.Enable(root);
            Translations.Changed += Redraw;
            root.schedule.Execute(Look).Every(200);
        }

        void OnDestroy()
        {
            Translations.Changed -= Redraw;
            m_Frame?.Dispose();
        }

        // Once, as soon as the city has its figures: notes where this session begins and shows the last one's summary.
        void Look()
        {
            if (PlaySession.Current.Start.Set) return;
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return;
            SessionMark now = PlaySession.MarkNow(world.EntityManager);
            if (!now.Set) return;

            if (s_Resume && PlaySession.Current.Loaded.Set)
            {
                PlaySession.Current.Resume();
                Forget();
                return;
            }

            PlaySession.Current.Begin(now);
            bool show = s_Show && UserSettings.Current.SinceLastPlayed;
            Forget();
            if (!show) return;
            m_Shown = SessionRecap.Build(PlaySession.Current.Loaded, now, ChronicleSession.Current.Events);
            if (m_Shown == null) return;
            Redraw();
            m_Frame.Open();
        }

        static void Line(VisualElement body, string text) => body.Add(Ui.Raw(text, "os-wrap"));

        static string Signed(long value) => (value > 0 ? "+" : string.Empty) + DisplayUnits.Count(value);

        static string CashText(long cents) => DisplayUnits.Money(cents / 100.0);

        static string SignedCash(long cents) => (cents > 0 ? "+" : string.Empty) + CashText(cents);

        void Redraw()
        {
            SessionRecap r = m_Shown;
            if (r == null) return;
            m_Frame.ClearBody();
            VisualElement body = m_Frame.Body;

            Line(body, Translations.T("Last time you played from {0} to {1}.", GameDates.Day(r.From.CalendarMs), GameDates.Day(r.To.CalendarMs)));
            Line(body, Translations.T("Residents: {0} ({1})", DisplayUnits.Count(r.To.Residents), Signed(r.ResidentsChange)));
            if (r.HasMoney) Line(body, Translations.T("In the bank: {0} ({1})", CashText(r.To.BalanceCents), SignedCash(r.BalanceChangeCents)));
            if (r.HasApproval)
            {
                Line(body, Translations.T("Approval of the mayor: {0}, from {1}", DisplayUnits.Permille(r.To.ApprovalBp / 10),
                    DisplayUnits.Permille(r.From.ApprovalBp / 10)));
            }

            body.Add(Ui.Text("What happened", "os-h3"));
            if (r.Events.Count == 0) body.Add(Ui.Text("No elections, disasters, policy changes or big builds.", "os-note", "os-wrap"));
            int first = Mathf.Max(0, r.Events.Count - MaxEventLines);
            if (first > 0) Line(body, Translations.N(first, "{0} earlier event", "{0} earlier events"));
            for (int i = first; i < r.Events.Count; i++)
            {
                Line(body, Translations.T("{0}: {1}", GameDates.Day(r.Events[i].CalendarMs), r.Events[i].Describe()));
            }

            var buttons = Ui.Box("os-row", "os-wrap-items");
            buttons.Add(Ui.Button("Close", m_Frame.Close, "os-primary"));
            buttons.Add(Ui.Button("Do not show this on loading", () =>
            {
                UserSettings.Current.SinceLastPlayed = false;
                UserSettings.Current.Save();
                m_Frame.Close();
            }, "os-quiet"));
            body.Add(buttons);
        }
    }
}
