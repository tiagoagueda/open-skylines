using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Multiplayer;
using OpenSkylines.Core.Politics;
using OpenSkylines.Scripting;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The multiplayer lobby (issues #374, #338): who is here, who runs the
    /// municipality and in which role, what the neighbours are, who is
    /// ready, and the coordinator's start button. It opens by itself over
    /// the menu when the runtime opens a lobby (<see cref="LobbySession.Open"/>)
    /// and follows <see cref="LobbySession.Controller"/>; every edit is a
    /// <see cref="LobbyChange"/> the controller sends. When the game starts
    /// the coordinator chooses it on the menu's New game or Load page (a
    /// banner says so); the others wait until its save arrives.
    /// </summary>
    public sealed class LobbyScreen : MonoBehaviour
    {
        /// <summary>What "Leave" does: the runtime sets it to leave the session; by default it only closes the lobby.</summary>
        public static Action LeaveSession;

        static LobbyScreen s_Instance;

        VisualElement m_Root;
        VisualElement m_Body;
        LobbyController m_Controller;
        bool m_Dirty = true;
        string m_Error;
        GovernanceDefinition m_Definition;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            LobbySession.Opened -= OnOpened;
            LobbySession.Opened += OnOpened;
            OnOpened();
        }

        static void OnOpened()
        {
            if (LobbySession.Controller != null && s_Instance == null)
            {
                var go = new GameObject("Lobby");
                DontDestroyOnLoad(go);
                s_Instance = go.AddComponent<LobbyScreen>();
            }
        }

        void Awake()
        {
            m_Root = Ui.CreateDocument(gameObject, 50);
            m_Body = Ui.Box("os-fill");
            m_Body.pickingMode = PickingMode.Ignore;
            m_Root.Add(m_Body);
            Tooltips.Enable(m_Root);
            SceneManager.activeSceneChanged += OnSceneChanged;
        }

        void OnDestroy()
        {
            SceneManager.activeSceneChanged -= OnSceneChanged;
            Attach(null);
            if (s_Instance == this) s_Instance = null;
        }

        void OnSceneChanged(Scene from, Scene to) => m_Dirty = true;

        void Attach(LobbyController c)
        {
            if (m_Controller == c) return;
            if (m_Controller != null) m_Controller.Changed -= MarkDirty;
            m_Controller = c;
            if (m_Controller != null) m_Controller.Changed += MarkDirty;
            m_Dirty = true;
        }

        void MarkDirty() => m_Dirty = true;

        void Update()
        {
            LobbyController c = LobbySession.Controller;
            if (c == null)
            {
                Destroy(gameObject);
                return;
            }

            Attach(c);
            c.Poll();
            if (m_Dirty)
            {
                m_Dirty = false;
                Rebuild();
            }
        }

        GovernanceDefinition Definition =>
            m_Definition ?? (m_Definition = GovernanceCatalog.Find(GovernanceDefaults.GenericId) ?? GovernanceDefaults.Minimal());

        static string Name(LobbyState s, int player) =>
            player == LobbyState.DedicatedServer ? Translations.T("the server") : s.Player(player)?.Name ?? Translations.T("Player {0}", player + 1);

        // ---- drawing ----------------------------------------------------------------

        void Rebuild()
        {
            m_Body.Clear();
            LobbyController c = m_Controller;
            bool inGame = !GameFlow.InMenu;
            if (c == null || inGame)
            {
                return;   // in the city: the game's own panels show the players
            }

            LobbyState s = c.State;
            if (s != null && c.Started)
            {
                m_Body.Add(StartedBanner(c, s));
                return;
            }

            var backdrop = Ui.Box("os-modal-backdrop");
            var panel = Ui.Box("os-panel", "os-modal", "os-col");
            panel.AddToClassList("os-modal-wide");
            backdrop.Add(panel);
            m_Body.Add(backdrop);

            panel.Add(Ui.Text("Multiplayer lobby", "os-h2"));
            if (s == null)
            {
                panel.Add(Ui.Text("Waiting for the lobby from the coordinator...", "os-note"));
                panel.Add(Ui.Box("os-row").With(Ui.Button("Leave", Leave)));
                return;
            }

            panel.Add(Ui.Raw(s.Kind == LobbySessionKind.Server
                ? (s.DedicatedCoordinator ? Translations.T("Server game, on a dedicated server.") : Translations.T("Server game, hosted by {0}.", Name(s, s.Coordinator)))
                : Translations.T("Serverless game. {0} coordinates: the lowest-numbered player connected.", Name(s, s.Coordinator)), "os-tiny", "os-faint"));

            panel.Add(Ui.Text("Players", "os-h3"));
            foreach (LobbyPlayer p in s.Players)
            {
                panel.Add(PlayerRow(c, s, p));
            }

            panel.Add(Ui.Text("Neighbouring municipalities", "os-h3"));
            panel.Add(NeighbourChoice(c, s));

            panel.Add(Ui.Text("You", "os-h3"));
            panel.Add(OwnRow(c, s));

            List<string> problems = s.StartProblems(Definition);
            var footer = Ui.Box("os-col");
            if (!string.IsNullOrEmpty(m_Error))
            {
                footer.Add(Ui.Raw(Translations.T(m_Error), "os-error"));
            }

            if (c.IsCoordinator)
            {
                foreach (string problem in problems)
                {
                    footer.Add(Ui.Raw(Translations.T(problem), "os-tiny", "os-package-reason"));
                }
            }

            var buttons = Ui.Box("os-row");
            buttons.Add(Ui.Button("Leave", Leave, "os-quiet"));
            buttons.Add(Ui.Box("os-grow"));
            if (c.IsCoordinator)
            {
                Button start = Ui.Button("Choose the game and start", () => Report(c.StartGame(Definition)));
                start.SetEnabled(problems.Count == 0);
                start.tooltip = Translations.T("Then choose a new game or a saved one on the menu. The others join from your game once it starts.");
                buttons.Add(start);
            }
            else
            {
                bool ready = s.Player(c.LocalPlayer)?.Ready ?? false;
                buttons.Add(Ui.Button(ready ? "Not ready" : "Ready", () => Report(c.Request(LobbyChange.SetReady(c.LocalPlayer, !ready)))));
            }

            footer.Add(buttons);
            panel.Add(footer);
        }

        VisualElement PlayerRow(LobbyController c, LobbyState s, LobbyPlayer p)
        {
            var row = Ui.Box("os-row", "os-list-item");
            string who = p.Name;
            if (p.Number == c.LocalPlayer) who = Translations.T("{0} (you)", who);
            row.Add(Ui.Raw(who, "os-grow"));
            if (p.Number == s.Coordinator) row.Add(Ui.Text("coordinator", "os-badge", "os-badge--core"));
            if (!p.Connected) row.Add(Ui.Text("away", "os-badge", "os-badge--missing"));
            else if (p.Ready) row.Add(Ui.Text("ready", "os-badge", "os-badge--compatible"));
            else if (p.Number != s.Coordinator) row.Add(Ui.Text("not ready", "os-badge", "os-badge--untested"));

            List<(string office, string label)> roles = Roles(s);
            LobbySeat seat = s.SeatOf(p.Number);
            int current = seat == null ? 0 : roles.FindIndex(r => seat.Municipality == LobbyState.GovernedMunicipality && r.office == seat.Office);
            if (c.IsCoordinator)
            {
                var choices = roles.Select(r => r.label).ToList();
                var dropdown = new DropdownField(choices, Math.Max(0, current));
                dropdown.tooltip = Translations.T("What {0} does in the game. Offices nobody takes are run by the game.", p.Name);
                dropdown.RegisterValueChangedCallback(e =>
                {
                    int index = choices.IndexOf(e.newValue);
                    if (index < 0) return;
                    string office = roles[index].office;
                    Report(office == null
                        ? c.Request(LobbyChange.Unseat(c.LocalPlayer, p.Number))
                        : c.Request(LobbyChange.Seat(c.LocalPlayer, p.Number, LobbyState.GovernedMunicipality, office)));
                });
                row.Add(dropdown);
                if (p.Number != c.LocalPlayer)
                {
                    row.Add(Ui.Button("Remove", () => Report(c.Request(LobbyChange.Remove(c.LocalPlayer, p.Number))), "os-quiet"));
                }
            }
            else
            {
                row.Add(Ui.Raw(current >= 0 ? roles[current].label : Translations.T("elsewhere"), "os-tiny"));
            }

            return row;
        }

        /// <summary>The roles a player can be given: watching, the head, then the hierarchy's playable offices (territorial ones are chosen in the game).</summary>
        List<(string office, string label)> Roles(LobbyState s)
        {
            GovernanceDefinition d = Definition;
            var list = new List<(string, string)> { (null, Translations.T("Watching")), (string.Empty, d.Office(d.HeadOffice)?.Name ?? Translations.T("Mayor")) };
            foreach (OfficeDefinition o in d.Offices)
            {
                if (o.Id == d.HeadOffice || o.Level != d.PlayerLevel || o.Playable != Playability.Yes || o.Filling == OfficeFilling.ExOfficio || o.Territorial)
                {
                    continue;
                }

                list.Add((o.Id, o.Name));
            }

            return list;
        }

        VisualElement NeighbourChoice(LobbyController c, LobbyState s)
        {
            if (!c.IsCoordinator)
            {
                return Ui.Text(s.NeighbourFallback == MunicipalityRunner.AiMayor
                    ? "AI mayors govern the neighbours: simulated in full."
                    : "The neighbours are simulated as a whole, as in single player.", "os-note");
            }

            return Ui.Segmented(new List<(MunicipalityRunner, string)>
            {
                (MunicipalityRunner.Static, "Simulated as a whole"),
                (MunicipalityRunner.AiMayor, "AI mayors, in full detail"),
            }, () => s.NeighbourFallback, v => Report(c.Request(LobbyChange.SetFallback(c.LocalPlayer, 0, v))));
        }

        VisualElement OwnRow(LobbyController c, LobbyState s)
        {
            var row = Ui.Box("os-row");
            var name = new TextField { value = s.Player(c.LocalPlayer)?.Name ?? string.Empty, maxLength = LobbyState.MaxNameChars };
            name.AddToClassList("os-grow");
            row.Add(name);
            row.Add(Ui.Button("Rename", () => Report(c.Request(LobbyChange.Rename(c.LocalPlayer, c.LocalPlayer, name.value)))));
            if (s.SeatOf(c.LocalPlayer) != null && !c.IsCoordinator)
            {
                row.Add(Ui.Button("Give up my role", () => Report(c.Request(LobbyChange.Unseat(c.LocalPlayer, c.LocalPlayer))), "os-quiet"));
            }

            row.SetShown(s.Player(c.LocalPlayer) != null);
            return row;
        }

        VisualElement StartedBanner(LobbyController c, LobbyState s)
        {
            var layer = Ui.Box("os-toast-layer");
            layer.pickingMode = PickingMode.Ignore;
            var panel = Ui.Box("os-panel", "os-row");
            if (c.IsCoordinator)
            {
                panel.Add(Ui.Text("Choose the game on the menu: a new game or a saved one. The other players join once it starts.", "os-note", "os-grow"));
                panel.Add(Ui.Button("Back to the lobby", c.Reopen, "os-quiet"));
            }
            else
            {
                panel.Add(Ui.Raw(Translations.T("Waiting for {0} to start the game...", Name(s, s.Coordinator)), "os-note", "os-grow"));
                panel.Add(Ui.Button("Leave", Leave, "os-quiet"));
            }

            layer.Add(panel);
            return layer;
        }

        void Report(string error)
        {
            m_Error = error;
            m_Dirty = true;
        }

        void Leave()
        {
            if (LeaveSession != null)
            {
                LeaveSession();
            }
            else
            {
                LobbySession.End();
            }
        }
    }
}
