using System;
using System.Collections.Generic;
using System.Linq;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Multiplayer;
using OpenSquare.Core.Politics;
using OpenSquare.Scripting;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace OpenSquare.UI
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
            m_Chat = null;
            if (m_Controller != null) m_Controller.RoleDefinition = Definition;   // names the seats in the chat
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

        /// <summary>The chat (#805), kept across rebuilds so what is being typed stays.</summary>
        ChatView Chat(LobbyController c) => m_Chat ?? (m_Chat = new ChatView(c));

        ChatView m_Chat;

        void Rebuild()
        {
            bool typing = m_Chat != null && m_Chat.panel != null && m_Chat.Typing;
            m_Body.Clear();
            if (typing) m_Chat.FocusField();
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

            // The city's name (issue #626), as shown as typed: names are not markup.
            if (s.CityLabel.Length > 0)
            {
                Label city = Ui.Raw(s.CityLabel, "os-h3");
                city.enableRichText = false;
                city.tooltip = Translations.T("The city's name, as the game was set up.");
                panel.Add(city);
            }

            panel.Add(Ui.Text("Players", "os-h3"));
            foreach (LobbyPlayer p in s.Players)
            {
                panel.Add(PlayerRow(c, s, p));
            }

            panel.Add(Ui.Text("Neighbouring municipalities", "os-h3"));
            panel.Add(NeighbourChoice(c, s));

            panel.Add(Ui.Text("You", "os-h3"));
            panel.Add(OwnRow(c, s));

            panel.Add(Ui.Text("Chat", "os-h3"));
            panel.Add(Chat(c));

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

            List<(byte municipality, string office, string label)> roles = Roles(s);
            LobbySeat seat = s.SeatOf(p.Number);
            int current = seat == null ? 0 : roles.FindIndex(r => r.office != null && seat.Municipality == r.municipality && r.office == seat.Office);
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
                        : c.Request(LobbyChange.Seat(c.LocalPlayer, p.Number, roles[index].municipality, office)));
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

        /// <summary>
        /// The roles a player can be given: watching, the head, then the
        /// hierarchy's playable offices (territorial ones are chosen in the
        /// game), then the head and roles of each neighbour the lobby lists (issue #442).
        /// </summary>
        List<(byte municipality, string office, string label)> Roles(LobbyState s)
        {
            GovernanceDefinition d = Definition;
            const byte home = LobbyState.GovernedMunicipality;
            string head = d.Office(d.HeadOffice)?.Name ?? Translations.T("Mayor");
            var list = new List<(byte, string, string)> { (home, null, Translations.T("Watching")), (home, string.Empty, head) };
            List<OfficeDefinition> roles = d.Offices
                .Where(o => o.Id != d.HeadOffice && o.Level == d.PlayerLevel && o.Playable == Playability.Yes && o.Filling != OfficeFilling.ExOfficio && !o.Territorial)
                .ToList();
            foreach (OfficeDefinition o in roles)
            {
                list.Add((home, o.Id, o.Name));
            }

            // Each listed neighbour: its head and its co-op roles (issue #442).
            foreach (LobbyMunicipality m in s.Municipalities)
            {
                if (m.IsGovernedOne) continue;
                string where = NeighbourName(m);
                list.Add((m.Number, string.Empty, Translations.T("{0}, {1}", head, where)));
                foreach (OfficeDefinition o in roles)
                {
                    list.Add((m.Number, o.Id, Translations.T("{0}, {1}", o.Name, where)));
                }
            }

            return list;
        }

        static string NeighbourName(LobbyMunicipality m) =>
            string.IsNullOrEmpty(m.Name) ? Translations.T("Neighbour {0}", m.Number - 1) : m.Name;

        /// <summary>The next neighbour to list: the loaded map's first one the lobby does not list yet, else the next number; 0 when none is left.</summary>
        static (byte number, string name) NextNeighbour(LobbyState s)
        {
            Core.Territory.TerritorySet territory = Core.Terrain.MapSession.Current?.Territory;
            if (territory != null)
            {
                foreach (Core.Territory.Municipality m in territory.All.OrderBy(x => x.Number))
                {
                    if (Core.Territory.TerritorySet.IsNeighbour(m.Number) && s.Municipality(m.Number) == null) return (m.Number, m.Name ?? string.Empty);
                }

                return (0, string.Empty);
            }

            for (int n = LobbyState.GovernedMunicipality + 1; n <= LobbyState.LastNeighbour; n++)
            {
                if (s.Municipality((byte)n) == null) return ((byte)n, string.Empty);
            }

            return (0, string.Empty);
        }

        VisualElement NeighbourChoice(LobbyController c, LobbyState s)
        {
            if (!c.IsCoordinator)
            {
                return Ui.Text(s.NeighbourFallback == MunicipalityRunner.AiMayor
                    ? "AI mayors govern the neighbours: simulated in full."
                    : "The neighbours are simulated as a whole, as in single player.", "os-note");
            }

            var col = Ui.Box("os-col");
            col.Add(Ui.Segmented(new List<(MunicipalityRunner, string)>
            {
                (MunicipalityRunner.Static, "Simulated as a whole"),
                (MunicipalityRunner.AiMayor, "AI mayors, in full detail"),
            }, () => s.NeighbourFallback, v => Report(c.Request(LobbyChange.SetFallback(c.LocalPlayer, 0, v)))));

            // The neighbours one by one (issue #442): each listed one can have its own runner, or players seated in it above.
            foreach (LobbyMunicipality m in s.Municipalities)
            {
                if (m.IsGovernedOne) continue;
                var row = Ui.Box("os-row", "os-list-item");
                row.Add(Ui.Raw(NeighbourName(m), "os-grow"));
                if (s.RunnerOf(m.Number) == MunicipalityRunner.Humans)
                {
                    row.Add(Ui.Text("players", "os-badge", "os-badge--compatible"));
                }
                else
                {
                    byte number = m.Number;
                    row.Add(Ui.Segmented(new List<(MunicipalityRunner, string)>
                    {
                        (MunicipalityRunner.Static, "As a whole"),
                        (MunicipalityRunner.AiMayor, "AI mayor"),
                    }, () => m.Fallback, v => Report(c.Request(LobbyChange.SetFallback(c.LocalPlayer, number, v)))));
                }

                col.Add(row);
            }

            (byte next, string name) = NextNeighbour(s);
            if (next != 0)
            {
                Button add = Ui.Button("List a neighbour", () => Report(c.Request(LobbyChange.ListMunicipality(c.LocalPlayer, next, name))), "os-quiet");
                add.tooltip = Translations.T("List one of the map's neighbours on its own, to seat players in it or give it an AI mayor.");
                col.Add(add);
            }

            return col;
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

            // The wait for the coordinator's game is when people talk (#805).
            layer.Add(Ui.Box("os-panel", "os-chat-frame").With(Chat(c)));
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
