using System;
using System.Collections.Generic;
using OpenSquare.Core.Net;
using OpenSquare.Core.Politics;

namespace OpenSquare.Core.Multiplayer
{
    /// <summary>
    /// The lobby over a <see cref="LockstepSession"/>: its kind, numbers,
    /// coordinator, roster and lobby messages, with the session's "no player"
    /// (a dedicated server) mapped to <see cref="LobbyState.DedicatedServer"/>.
    /// </summary>
    public sealed class LockstepLobbyLink : ILobbyLink, IDisposable
    {
        readonly LockstepSession m_Session;

        public LockstepLobbyLink(LockstepSession session)
        {
            m_Session = session ?? throw new ArgumentNullException(nameof(session));
            m_Session.LobbyReceived += OnLobby;
        }

        public LockstepSession Session => m_Session;

        public LobbySessionKind Kind => m_Session.Kind == Net.SessionKind.Star ? LobbySessionKind.Server : LobbySessionKind.Mesh;

        /// <summary>True on a dedicated server (a star server with no player of its own).</summary>
        public bool Dedicated => m_Session.IsServer && m_Session.LocalPlayer == LockstepSession.NoPlayer;

        public int LocalPlayer => Dedicated ? LobbyState.DedicatedServer : m_Session.LocalPlayer;

        public int Coordinator
        {
            get
            {
                if (Dedicated) return LobbyState.DedicatedServer;
                int c = m_Session.Coordinator;
                if (c != LockstepSession.NoPlayer) return c;
                // A star client of a dedicated server, once welcomed.
                return m_Session.Kind == Net.SessionKind.Star && m_Session.LocalPlayer != LockstepSession.NoPlayer ? LobbyState.DedicatedServer : LobbyState.NoCoordinator;
            }
        }

        public IReadOnlyList<LobbyMember> Members
        {
            get
            {
                var list = new List<LobbyMember>();
                foreach (NetPeerInfo p in m_Session.Players)
                {
                    if (p.Player < 0) continue;
                    list.Add(new LobbyMember { Number = p.Player, Name = p.Name ?? string.Empty, Connected = p.Connected });
                }

                return list;
            }
        }

        public event Action<int, byte[]> Received;

        public void Send(byte[] data) => m_Session.SendLobby(data);

        void OnLobby(int player, byte[] data) => Received?.Invoke(player == LockstepSession.NoPlayer ? LobbyState.DedicatedServer : player, data);

        public void Dispose() => m_Session.LobbyReceived -= OnLobby;
    }

    /// <summary>
    /// The lobby of the running multiplayer game on this machine: the
    /// controller while players meet, and the plan the game started with.
    /// Null in single player, which is unchanged. The runtime sets the
    /// controller when it connects (<see cref="Open"/>) and ends it with the
    /// session (<see cref="End"/>).
    /// </summary>
    public static class LobbySession
    {
        /// <summary>The lobby on this machine, or null (no multiplayer session).</summary>
        public static LobbyController Controller { get; private set; }

        /// <summary>What the lobby the game started with means here, or null (single player, or not started yet).</summary>
        public static LobbyStartPlan Plan { get; private set; }

        /// <summary>A lobby opened or closed.</summary>
        public static event Action Opened;

        /// <summary>
        /// Opens the lobby over <paramref name="link"/>. The machine that
        /// created the session passes <paramref name="initial"/> (the new
        /// lobby); a joiner passes null. On <see cref="LobbyController.GameStarting"/>
        /// every machine takes its plan (<see cref="Begin"/>); the coordinator
        /// also arms it for the game it then starts.
        /// </summary>
        public static LobbyController Open(ILobbyLink link, LobbyState initial = null)
        {
            End();
            Controller = new LobbyController(link, initial);
            Controller.GameStarting += OnGameStarting;
            Controller.Reopened += OnReopened;
            Opened?.Invoke();
            return Controller;
        }

        /// <summary>
        /// The runtime's one call once a session is up: opens the lobby over
        /// <paramref name="session"/>. <paramref name="created"/>: this machine
        /// created the session (it makes the new lobby, its player seated as
        /// mayor; a dedicated server makes an empty one). The lobby screen
        /// shows itself.
        /// </summary>
        public static LobbyController OpenOver(LockstepSession session, string localName, bool created)
        {
            var link = new LockstepLobbyLink(session);
            LobbyState initial = null;
            if (created)
            {
                initial = link.Dedicated
                    ? LobbyState.Create(LobbySessionKind.Server, null, new[] { (LobbyState.GovernedMunicipality, string.Empty) }, dedicated: true,
                        cityName: OpenSquare.Core.Setup.GameSetup.Current?.CityName)
                    : LobbyState.Create(link.Kind, LobbyState.CleanName(localName) ?? Localization.Translations.T("Player {0}", Math.Max(0, link.LocalPlayer) + 1), new[] { (LobbyState.GovernedMunicipality, string.Empty) },
                        creatorNumber: Math.Max(0, link.LocalPlayer), cityName: OpenSquare.Core.Setup.GameSetup.Current?.CityName);
            }

            LobbyController c = Open(link, initial);
            s_Link = link;
            return c;
        }

        static LockstepLobbyLink s_Link;

        static void OnGameStarting(LobbyState lobby)
        {
            LobbyController c = Controller;
            if (c == null) return;
            Begin(lobby, c.LocalPlayer);
            if (!c.IsCoordinator)
            {
                return;   // the others join from the coordinator's save, offices and all
            }

            GovernanceState running = GovernanceSession.Current;
            if (running == null)
            {
                // The coordinator chooses the game next; the plan seats its government when it starts.
                LobbyStart.Arm(Plan);
                return;
            }

            // The game already runs here (a dedicated server, or a host started from switches): this
            // machine is still alone in it, since joiners get its save only once the lobby started, so
            // the lobby seats it now, and the neighbours follow as commands before the first save goes out.
            LobbyStart.ApplyToGovernance(running, Plan);
            LobbyStart.ApplyToNeighbourGovernments(running.Definition, Plan, LobbyStart.MapNeighbours?.Invoke());   // issue #442
            TakeOverNeighbours?.Invoke(Plan);
        }

        /// <summary>
        /// Queues the take-over of the plan's neighbours in the running game
        /// (<c>GovernNeighbourCommand</c>s from the rules); set by the
        /// government system, which can reach the commands.
        /// </summary>
        public static Action<LobbyStartPlan> TakeOverNeighbours;

        static void OnReopened()
        {
            LobbyStart.Disarm();
            Plan = null;
        }

        /// <summary>Takes the plan of <paramref name="lobby"/> for <paramref name="localPlayer"/>: the local player, the vacancy rule, player names.</summary>
        public static void Begin(LobbyState lobby, int localPlayer)
        {
            Plan = LobbyStart.Plan(lobby, localPlayer);
            LobbyStart.ApplyToSession(Plan);
            PlayerNames.Use(lobby);
        }

        /// <summary>The person elections are about: the lobby's head in multiplayer, else <paramref name="localPlayer"/> (single player).</summary>
        public static int ElectionPlayer(int localPlayer) => Plan != null ? Plan.ElectionPlayer : localPlayer;

        /// <summary>Who gets the state's office with the god-mode cheat: from the lobby in multiplayer, else <paramref name="localPlayer"/>.</summary>
        public static int GodModePlayer(int localPlayer) => Plan != null ? Plan.GodModePlayer : localPlayer;

        /// <summary>The session ended: back to single player.</summary>
        public static void End()
        {
            LobbyStart.Disarm();
            if (Controller != null)
            {
                Controller.GameStarting -= OnGameStarting;
                Controller.Reopened -= OnReopened;
                Controller.Dispose();
                Controller = null;
                s_Link?.Dispose();
                s_Link = null;
                Opened?.Invoke();
            }

            if (Plan != null)
            {
                PlayerNames.Clear();
                GovernanceSession.LocalPlayer = GovernanceActors.LocalPlayer;
                GovernanceSession.NextVacancies = VacancyPolicy.AppointerActs;
            }

            Plan = null;
        }
    }
}
