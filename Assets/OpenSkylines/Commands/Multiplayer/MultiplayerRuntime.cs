using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Sockets;
using OpenSkylines.Commands.Net;
using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Net;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Saving;
using OpenSkylines.Simulation;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.Commands.Multiplayer
{
    /// <summary>How to host a game (the Host dialog, -oshost, -osserver).</summary>
    public sealed class MultiplayerHostOptions
    {
        public SessionKind Kind = SessionKind.Mesh;
        public int Port = NetAddress.DefaultPort;

        /// <summary>A dedicated server: a server game (star) with no player of its own.</summary>
        public bool Dedicated;
        public int MaxPlayers = 8;
        public string PlayerName = "";

        /// <summary>The game's own session settings (opaque to the network), sent to every joiner at Welcome.</summary>
        public byte[] GameSettings;

        /// <summary>Who this machine is, with its mod set filled in (MultiplayerContent.Fill); null: name only.</summary>
        public LocalIdentity Identity;
    }

    /// <summary>How to join a game (the Join dialog, -osjoin).</summary>
    public sealed class MultiplayerJoinOptions
    {
        /// <summary>"host:port" (the port may be left out: <see cref="NetAddress.DefaultPort"/>).</summary>
        public string Address = "";
        public string PlayerName = "";

        /// <summary>The port this machine listens on for the other peers of a serverless game; 0 lets the system choose.</summary>
        public int ListenPort;

        /// <summary>To come back after a drop: the number and token of the first Welcome.</summary>
        public int ReturningPlayer = LockstepSession.NoPlayer;
        public byte[] Token;

        /// <summary>Who this machine is, with its mod set filled in (MultiplayerContent.Fill); null: name only.</summary>
        public LocalIdentity Identity;
    }

    /// <summary>
    /// The one place a multiplayer game meets the simulation (issue #371,
    /// docs/MULTIPLAYER.md "The game loop"). It holds the
    /// <see cref="LockstepSession"/>, polls it each frame, holds every tick
    /// until the session has its turn (<see cref="SimTickGate"/>), sends this
    /// machine's commands encoded instead of applying them
    /// (<see cref="CommandQueue.Outgoing"/>), and queues the commands decoded
    /// from each turn, with their senders as issuers, for the tick they belong
    /// to. Other parts plug in through the hooks below; nothing here changes
    /// outside a session.
    /// </summary>
    public static class MultiplayerRuntime
    {
        const string LogPrefix = "OpenSkylines multiplayer: ";
        const byte SnapshotFormat = 1;
        static readonly byte[] s_SnapshotMagic = { (byte)'O', (byte)'S', (byte)'M', (byte)'P' };

        static bool s_AwaitingLoad;
        static MultiplayerJoinOptions s_LastJoin;
        static string s_ResyncReason;
        static float s_RejoinAt = -1f;
        static int s_RejoinTries;
        static string s_PlayerName;
        static LocalIdentity s_Identity;
        static bool s_HadCity;
        static bool s_Created;
        static bool s_StartedPace;
        static long s_LastHashed = -1;
        static float s_PausedTime;
        static MultiplayerDriver s_Driver;
        static Core.Multiplayer.LobbyState s_Lobby;

        // ---------------------------------------------------------------- hooks for the other parts

        /// <summary>
        /// The join agent's: the game's save, as bytes, now (between ticks, at
        /// the session's <see cref="LockstepSession.NextTick"/>); null when
        /// there is no game to send yet (the request waits).
        /// </summary>
        public static Func<byte[]> SnapshotProvider;

        /// <summary>
        /// The join agent's: load this save, received for session tick
        /// <c>tick</c>, then call <see cref="NotifyLoaded"/> once the city
        /// runs. It must not queue commands (they would apply on this machine only).
        /// </summary>
        public static Action<ulong, byte[]> SnapshotLoader;

        /// <summary>
        /// The desync agent's: the state hash to report after a hash turn
        /// (called between ticks). Unset: <see cref="WorldSaver.StateHash"/> of
        /// the whole world.
        /// </summary>
        public static Func<ulong> HashSource;

        /// <summary>Optional, after the runtime opened the lobby (LobbySession.OpenOver) once connected: after Host, and at Welcome when joining.</summary>
        public static Action OpenLobby;

        /// <summary>The mod-set agent's: this machine's mod-set digest for Hello (unset: empty).</summary>
        public static Func<byte[]> ModSetDigest;

        /// <summary>The mod-set agent's: compares a joiner's digest (second) with ours (first); null when they match, else the reason.</summary>
        public static Func<byte[], byte[], string> CheckModSet;

        /// <summary>Set by the UI: a city is open and its simulation may run (not the start menu).</summary>
        public static Func<bool> CityRunning;

        /// <summary>A session was made: subscribe to its own events here (desync, lobby data).</summary>
        public static event Action<LockstepSession> SessionCreated;

        /// <summary>Welcomed into someone else's game (the player number is known).</summary>
        public static event Action Welcomed;

        /// <summary>A membership change from the turn stream, at its tick (the same on every machine): kind, player, tick.</summary>
        public static event Action<TurnEntryKind, int, ulong> MembershipChanged;

        /// <summary>The session ended (this machine left, was refused or dropped, or the server went).</summary>
        public static event Action<SessionEndReason, string> SessionEnded;

        // ---------------------------------------------------------------- state

        public static LockstepSession Session { get; private set; }

        public static bool InSession => Session != null && Session.Phase != SessionPhase.Ended;

        /// <summary>How the last session ended (for the notices), or null.</summary>
        public static SessionEndReason? LastEndReason { get; private set; }
        public static string LastEndText { get; private set; }
        public static float LastEndTime { get; private set; }

        /// <summary>Waiting for the join agent's loader to open the received city.</summary>
        public static bool AwaitingLoad => s_AwaitingLoad;

        /// <summary>A city of this session has run on this machine.</summary>
        public static bool HadCity => s_HadCity;

        /// <summary>The port this machine listens on (0: none).</summary>
        public static int ListenPort { get; private set; }

        /// <summary>
        /// The lobby, set by the lobby agent. Setting it makes the players'
        /// names show everywhere (<see cref="PlayerNames.Use"/>); they go back
        /// to "Player N" when the session ends.
        /// </summary>
        public static Core.Multiplayer.LobbyState Lobby
        {
            get => s_Lobby;
            set
            {
                s_Lobby = value;
                if (value != null)
                {
                    PlayerNames.Use(value);
                }
                else
                {
                    PlayerNames.Clear();
                }
            }
        }

        /// <summary>Ticks may run: a session in play, a city open, nothing still loading.</summary>
        public static bool GameRunning
        {
            get
            {
                LockstepSession s = Session;
                if (s == null || s_AwaitingLoad || (s.Phase != SessionPhase.Active && s.Phase != SessionPhase.CatchingUp))
                {
                    return false;
                }

                return (CityRunning?.Invoke() ?? true) && HasClock();
            }
        }

        static bool HasClock()
        {
            World w = World.DefaultGameObjectInjectionWorld;
            if (w == null || !w.IsCreated)
            {
                return false;
            }

            using EntityQuery q = w.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return q.CalculateEntityCount() == 1;
        }

        // ---------------------------------------------------------------- hosting, joining, leaving

        /// <summary>Hosts a game; null on success, else why not (shown to the player).</summary>
        public static string Host(MultiplayerHostOptions options)
        {
            string problem = Precheck();
            if (problem != null)
            {
                return problem;
            }

            TcpNetListener listener;
            try
            {
                listener = new TcpNetListener(options.Port);
            }
            catch (SocketException e)
            {
                return Translations.T("Cannot listen on port {0}: {1}", options.Port, e.Message);
            }

            var settings = new SessionSettings
            {
                Kind = options.Dedicated ? SessionKind.Star : options.Kind,
                MaxPlayers = Math.Max(1, Math.Min(NetLimits.MaxPlayers, options.MaxPlayers)),
                GameSettings = options.GameSettings ?? Array.Empty<byte>(),
            };
            Session = LockstepSession.Create(settings, Identity(options.PlayerName, options.Identity), listener, !options.Dedicated);
            ListenPort = listener.Port;
            s_Created = true;
            Begin();
            GovernanceSession.LocalPlayer = Session.LocalPlayer;
            Debug.Log(LogPrefix + $"hosting a {(options.Dedicated ? "dedicated server" : settings.Kind == SessionKind.Mesh ? "serverless" : "server")} game on port {ListenPort} as player {Session.LocalPlayer}");
            OpenLobbyScreen(true);
            return null;
        }

        /// <summary>Joins a game; null when the connection is under way (the outcome comes as <see cref="Welcomed"/> or <see cref="SessionEnded"/>), else why not.</summary>
        public static string Join(MultiplayerJoinOptions options)
        {
            string problem = Precheck();
            if (problem != null)
            {
                return problem;
            }

            if (!NetAddress.TryParse(options.Address, out _, out _))
            {
                return Translations.T("\"{0}\" is not an address: write host:port, for example 192.168.1.20:{1}.", options.Address, NetAddress.DefaultPort);
            }

            // A serverless game needs this machine to accept the other peers; a server game ignores it.
            TcpNetListener listener = null;
            try
            {
                listener = new TcpNetListener(options.ListenPort);
            }
            catch (SocketException e)
            {
                Debug.LogWarning(LogPrefix + $"cannot listen on port {options.ListenPort} ({e.Message}); only a server game can be joined");
            }

            Session = LockstepSession.Join(options.Address, Identity(options.PlayerName, options.Identity), new TcpNetDialer(), listener, options.ReturningPlayer, options.Token);
            ListenPort = listener?.Port ?? 0;
            s_Created = false;
            s_LastJoin = options;
            Begin();
            Debug.Log(LogPrefix + $"joining {options.Address} (listening on port {ListenPort})");
            return null;
        }

        /// <summary>Leaves the session (tells the others); the city, if any, goes on here alone, paused.</summary>
        public static void Leave()
        {
            if (Session == null)
            {
                return;
            }

            Session.Leave();
            Finish();
        }

        /// <summary>The join agent's loader calls this once the received city runs: the session catches up from there.</summary>
        public static void NotifyLoaded()
        {
            s_AwaitingLoad = false;
            s_LastHashed = -1;
        }

        /// <summary>The lobby over the session (LobbySession.OpenOver; its screen shows itself), then the optional extra hook.</summary>
        static void OpenLobbyScreen(bool created)
        {
            try
            {
                Core.Multiplayer.LobbySession.OpenOver(Session, s_PlayerName, created);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            OpenLobby?.Invoke();
        }

        static string Precheck()
        {
            if (Session != null && !InSession)
            {
                Finish(); // ended this frame, not yet torn down
            }

            if (InSession)
            {
                return Translations.T("Already in a multiplayer game.");
            }

            // A player build whose code stripping took command fields cannot play with others.
            return CommandCodec.BuildProblem;
        }

        static LocalIdentity Identity(string name, LocalIdentity given)
        {
            LocalIdentity me = given ?? new LocalIdentity();
            if (!string.IsNullOrWhiteSpace(name))
            {
                me.PlayerName = name;
            }
            else if (given == null || string.IsNullOrWhiteSpace(me.PlayerName))
            {
                me.PlayerName = Environment.UserName;
            }

            if (string.IsNullOrEmpty(me.GameVersion))
            {
                me.GameVersion = GameVersion.Current.ToString();
            }

            if (given == null || me.ModSetDigest == null || me.ModSetDigest.Length == 0)
            {
                me.ModSetDigest = ModSetDigest?.Invoke() ?? me.ModSetDigest ?? Array.Empty<byte>();
            }

            me.CheckModSet ??= CheckModSet;
            s_PlayerName = me.PlayerName;
            s_Identity = me;
            return me;
        }

        static void Begin()
        {
            LastEndReason = null;
            LastEndText = null;
            s_AwaitingLoad = false;
            s_HadCity = false;
            s_StartedPace = false;
            s_LastHashed = -1;
            s_PausedTime = 0;

            GameSpeed.BeginShared();
            GameSpeed.RequestPace = (paused, multiplier) => CommandQueue.Enqueue(new SetGameSpeedCommand(paused, multiplier));
            CommandQueue.Outgoing = Outgoing;
            SimTickGate.BeforeTick = BeforeTick;
            SimTickGate.CatchUpTicks = CatchUpTicks;
            OpenSkylines.Simulation.Multiplayer.MultiplayerDesync.Resync = RequestResync;

            LockstepSession s = Session;
            s.Welcomed += () =>
            {
                GovernanceSession.LocalPlayer = s.LocalPlayer;

                // A client of a server game stops listening once welcomed (#494): nobody may dial it.
                if (!s.IsListening)
                {
                    ListenPort = 0;
                }

                Debug.Log(LogPrefix + $"welcomed as player {s.LocalPlayer} in a {(s.Kind == SessionKind.Mesh ? "serverless" : "server")} game");
                Welcomed?.Invoke();
                OpenLobbyScreen(false);
            };
            s.HashReceived += (player, turn, hash) => Debug.Log(LogPrefix + $"player {player} reports turn {turn} hash {hash:x16}");
            s.DesyncDetected += (player, turn, theirs, ours) => Debug.LogWarning(LogPrefix + $"DESYNC: player {player} has hash {theirs:x16} after turn {turn}, this machine {ours:x16}");
            s.WaitingChanged += () =>
            {
                if (s.WaitingFor.Count > 0)
                {
                    Debug.Log(LogPrefix + $"waiting for player(s) {string.Join(", ", s.WaitingFor)} at tick {s.NextTick}");
                }
            };

            if (s_Driver == null)
            {
                var go = new GameObject("Multiplayer");
                UnityEngine.Object.DontDestroyOnLoad(go);
                s_Driver = go.AddComponent<MultiplayerDriver>();
            }

            SessionCreated?.Invoke(s);
        }

        // ---------------------------------------------------------------- resync after a desync (#372)

        /// <summary>
        /// The desync code's recovery: leave, then join again as the same
        /// player (number and token), which loads the coordinator's city.
        /// Called from inside Poll, so it only takes note; <see cref="Update"/>
        /// does it after. It rejoins through the coordinator, or, when this
        /// machine is the mesh coordinator (or created the game), through the
        /// lowest-numbered other player it hears from, who coordinates once it
        /// has left. False when it cannot: a server, or nobody to rejoin through.
        /// </summary>
        static bool RequestResync(string reason)
        {
            LockstepSession s = Session;
            if (s == null || s.IsServer || s.LocalPlayer < 0 || RejoinAddress(s) == null)
            {
                return false;
            }

            s_ResyncReason = string.IsNullOrEmpty(reason) ? "resync" : reason;
            return true;
        }

        static string RejoinAddress(LockstepSession s)
        {
            if (!s.IsCoordinator)
            {
                return s.AddressOf(s.Coordinator) ?? s_LastJoin?.Address;
            }

            foreach (NetPeerInfo p in s.Players)
            {
                if (p.Player != s.LocalPlayer && p.Member && p.Connected && s.AddressOf(p.Player) is string address)
                {
                    return address;
                }
            }

            return null;
        }

        static void Resync()
        {
            LockstepSession s = Session;
            string reason = s_ResyncReason;
            s_ResyncReason = null;
            MultiplayerJoinOptions first = s_LastJoin ?? new MultiplayerJoinOptions { PlayerName = s_PlayerName, Identity = s_Identity };
            MultiplayerJoinOptions again = Rejoining(first, RejoinAddress(s), s.LocalPlayer, s.RejoinToken);
            Debug.Log(LogPrefix + $"leaving to rejoin as player {s.LocalPlayer}: {reason}");
            s.Leave(reason);
            Finish();
            s_RejoinTries = 0;
            Rejoin(again);
        }

        static MultiplayerJoinOptions Rejoining(MultiplayerJoinOptions first, string address, int player, byte[] token) => new MultiplayerJoinOptions
        {
            Address = address ?? first.Address,
            PlayerName = first.PlayerName,
            ListenPort = first.ListenPort,
            Identity = first.Identity,
            ReturningPlayer = player,
            Token = token,
        };

        static MultiplayerJoinOptions s_PendingRejoin;

        static void Rejoin(MultiplayerJoinOptions options)
        {
            string problem = Join(options);
            if (problem != null)
            {
                Debug.LogWarning(LogPrefix + "could not rejoin: " + problem);
                s_PendingRejoin = null;
                return;
            }

            s_PendingRejoin = options;
        }

        /// <summary>The others may not have let go of this player yet (refused as busy): try again shortly, a few times.</summary>
        static void RejoinWhenDue()
        {
            if (s_RejoinAt < 0f || Time.realtimeSinceStartup < s_RejoinAt || s_PendingRejoin == null)
            {
                return;
            }

            s_RejoinAt = -1f;
            Rejoin(s_PendingRejoin);
        }

        static void Finish()
        {
            LockstepSession s = Session;
            if (s == null)
            {
                return;
            }

            LastEndReason = s.EndReason;
            LastEndText = s.EndText;
            LastEndTime = Time.realtimeSinceStartup;
            Debug.Log(LogPrefix + $"session ended at tick {s.NextTick}: {s.EndReason} {s.EndText}");

            CommandQueue.Outgoing = null;
            SimTickGate.BeforeTick = null;
            SimTickGate.CatchUpTicks = null;
            GameSpeed.EndShared();
            Core.Multiplayer.LobbySession.End();
            GovernanceSession.LocalPlayer = GovernanceActors.LocalPlayer;
            Lobby = null;
            s_AwaitingLoad = false;
            s.Dispose();
            Session = null;
            ListenPort = 0;

            // A rejoin the others refused as busy (still dropping the old session): again in 2 s, up to 10 times.
            bool busy = LastEndReason == SessionEndReason.Refused && (LastEndText ?? string.Empty).StartsWith(nameof(NetRefusal.Busy), StringComparison.Ordinal);
            if (s_PendingRejoin != null && busy && ++s_RejoinTries <= 10)
            {
                s_RejoinAt = Time.realtimeSinceStartup + 2f;
            }
            else
            {
                s_PendingRejoin = null;
            }

            SessionEnded?.Invoke(LastEndReason.Value, LastEndText);
        }

        // ---------------------------------------------------------------- the tick

        /// <summary>The rate manager's gate: run the next tick only when its turn is here, with its commands queued.</summary>
        static bool BeforeTick() => GameRunning && RunSessionTick();

        static bool RunSessionTick()
        {
            LockstepSession s = Session;
            ReportDueHash(s);
            if (!s.TryRunTick(out ulong tick, out IReadOnlyList<TurnEntry> entries))
            {
                return false;
            }

            Apply(entries, tick);
            return true;
        }

        /// <summary>Queues a turn's entries for this tick: decoded commands with their senders, the session's own drops and returns from the rules.</summary>
        static void Apply(IReadOnlyList<TurnEntry> entries, ulong tick)
        {
            foreach (TurnEntry e in entries)
            {
                switch (e.Kind)
                {
                    case TurnEntryKind.Command:
                        ISimCommand command;
                        try
                        {
                            command = CommandCodec.Decode(e.Bytes);
                        }
                        catch (CommandCodecException ex)
                        {
                            // The same bytes reach every machine of the same build, so all skip it alike.
                            Debug.LogWarning(LogPrefix + $"a command of player {e.Player} could not be read at tick {tick}: {ex.Message}");
                            continue;
                        }

                        CommandQueue.EnqueueFromTurn(command, e.Player);
                        break;
                    case TurnEntryKind.PlayerDropped:
                        Debug.Log(LogPrefix + $"player {e.Player} dropped at tick {tick}");
                        CommandQueue.EnqueueFromTurn(new PlayerDroppedCommand(e.Player), GovernanceActors.Rules);
                        MembershipChanged?.Invoke(e.Kind, e.Player, tick);
                        break;
                    case TurnEntryKind.PlayerReturned:
                        Debug.Log(LogPrefix + $"player {e.Player} returned at tick {tick}");
                        CommandQueue.EnqueueFromTurn(new PlayerReturnedCommand(e.Player), GovernanceActors.Rules);
                        MembershipChanged?.Invoke(e.Kind, e.Player, tick);
                        break;
                    case TurnEntryKind.PlayerJoined:
                        Debug.Log(LogPrefix + $"player {e.Player} joined at tick {tick}");
                        MembershipChanged?.Invoke(e.Kind, e.Player, tick);
                        break;
                }
            }
        }

        /// <summary>At the first tick of a turn after a hash turn, the state is the one after that turn on every machine: report it.</summary>
        static void ReportDueHash(LockstepSession s)
        {
            ulong next = s.NextTick;
            if (!s.IsTurnStart(next))
            {
                return;
            }

            long done = s.TurnOf(next) - 1;
            if (done < 0 || done <= s_LastHashed || !s.IsHashTurn(done))
            {
                return;
            }

            s_LastHashed = done;
            ulong hash;
            try
            {
                hash = HashSource != null ? HashSource() : WorldSaver.StateHash(World.DefaultGameObjectInjectionWorld.EntityManager);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return;
            }

            s.ReportHash(done, hash);
            Debug.Log(LogPrefix + $"turn {done} tick {next} hash {hash.ToString("x16", CultureInfo.InvariantCulture)}");
        }

        static int CatchUpTicks()
        {
            LockstepSession s = Session;
            if (s == null || !GameRunning)
            {
                return 0;
            }

            int behind = s.TurnsAhead() - (s.Settings.InputDelayTurns + 1);
            return behind <= 0 ? 0 : Math.Min(behind * s.Settings.TicksPerTurn, s.Phase == SessionPhase.CatchingUp ? 240 : 30);
        }

        /// <summary>
        /// A command queued outside a tick on this machine: in play, it is
        /// encoded and sent (true: taken); it then applies everywhere from its
        /// turn. While a game is still being set up here (before its city
        /// runs) commands stay local, so a new game's start applies before the
        /// save goes out.
        /// </summary>
        static bool Outgoing(ISimCommand command, int issuer)
        {
            LockstepSession s = Session;
            if (s == null || s.Phase == SessionPhase.Ended || !GameRunning)
            {
                return false;
            }

            if (issuer == GovernanceActors.Rules || issuer == GovernanceActors.Ai)
            {
                // From the UI as the rules (an import): it would apply on this machine only.
                Debug.LogWarning(LogPrefix + $"{command.GetType().Name} queued as the rules outside the simulation is not sent and not applied in a multiplayer game");
                return true;
            }

            byte[] bytes;
            try
            {
                bytes = CommandCodec.Encode(command);
            }
            catch (CommandCodecException e)
            {
                Debug.LogWarning(LogPrefix + $"{command.GetType().Name} cannot be sent: {e.Message}");
                Notify(Translations.T("This action cannot be sent to the other players."), e.Message);
                return true;
            }

            if (bytes.Length > NetLimits.MaxCommandBytes)
            {
                Notify(Translations.T("This action is too big to send to the other players."), Translations.T("{0} KB; at most {1} KB.", bytes.Length / 1024, NetLimits.MaxCommandBytes / 1024));
                return true;
            }

            try
            {
                s.QueueCommand(bytes);
            }
            catch (InvalidOperationException e)
            {
                Debug.LogWarning(LogPrefix + e.Message);
            }

            return true;
        }

        static void Notify(string title, string body)
        {
            long now = 0;
            World w = World.DefaultGameObjectInjectionWorld;
            if (w != null && w.IsCreated)
            {
                using EntityQuery q = w.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
                if (q.TryGetSingleton(out SimClock clock))
                {
                    now = clock.CalendarMs;
                }
            }

            NotificationFeed.Post(now, NotificationArea.General, Importance.Info, title, body);
        }

        // ---------------------------------------------------------------- each frame

        internal static void Update()
        {
            LockstepSession s = Session;
            if (s == null)
            {
                RejoinWhenDue();
                return;
            }

            s.Poll();
            if (s_ResyncReason != null)
            {
                Resync();
                return;
            }

            if (s.Phase == SessionPhase.Ended)
            {
                Finish();
                return;
            }

            // A world torn down on the way (a load) forgets who plays here (GovernanceSession.EndGame).
            if (s.LocalPlayer != LockstepSession.NoPlayer || s.IsServer)
            {
                GovernanceSession.LocalPlayer = s.LocalPlayer;
            }

            bool running = GameRunning;
            s_HadCity |= running;

            // The game's creator starts the shared clock once its city runs (through the stream, like any pace change).
            if (running && s_Created && !s_StartedPace && s.IsCoordinator)
            {
                s_StartedPace = true;
                CommandQueue.Enqueue(new SetGameSpeedCommand(false, 1));
            }

            AnswerSnapshotRequests(s, running);
            TakeSnapshot(s);
            RunPausedTicks(s, running);
        }

        static void AnswerSnapshotRequests(LockstepSession s, bool running)
        {
            // Only once the city has run a tick here and nothing is left to apply: the save must hold all of it.
            if (s.SnapshotRequests.Count == 0 || !running || s.NextTick == s.Settings.BaseTick || CommandQueue.PendingCount > 0)
            {
                return;
            }

            // Only once the coordinator's game has started from the lobby; from then on joiners come in as a join in progress.
            Core.Multiplayer.LobbyController lobby = Core.Multiplayer.LobbySession.Controller;
            if (SnapshotProvider == null || (lobby != null && !lobby.Started))
            {
                return;
            }

            byte[] save;
            try
            {
                save = SnapshotProvider();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return;
            }

            if (save == null)
            {
                return;
            }

            byte[] wrapped = WrapSnapshot(save);
            foreach (int player in new List<int>(s.SnapshotRequests))
            {
                Debug.Log(LogPrefix + $"sending the city ({save.Length / 1024} KB) to player {player} at tick {s.NextTick}");
                s.SendSnapshot(player, wrapped);
            }
        }

        static void TakeSnapshot(LockstepSession s)
        {
            if (s.Phase != SessionPhase.Loading || !s.TryTakeSnapshot(out ulong tick, out byte[] wrapped))
            {
                return;
            }

            byte[] save = UnwrapSnapshot(wrapped);
            Debug.Log(LogPrefix + $"received the city ({save.Length / 1024} KB) at tick {tick}");
            if (SnapshotLoader == null)
            {
                Debug.LogError(LogPrefix + "no snapshot loader is installed; cannot open the received city");
                Leave();
                return;
            }

            s_AwaitingLoad = true;
            try
            {
                SnapshotLoader(tick, save);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                Leave();
            }
        }

        /// <summary>
        /// While the shared pace is paused, turns still run (decision 6), as
        /// ticks that only apply commands: the simulation does not advance, but
        /// the command that resumes it can arrive. The rate manager runs no
        /// tick while paused; these run here at the 1x rate.
        /// </summary>
        static void RunPausedTicks(LockstepSession s, bool running)
        {
            if (!running || !GameSpeed.Paused)
            {
                s_PausedTime = 0;
                return;
            }

            int extra = CatchUpTicks();
            s_PausedTime += Mathf.Min(Time.unscaledDeltaTime, 0.25f) + extra * SimConstants.TickSeconds;
            int budget = SimTickRateManager.MaxTicksPerFramePerSpeed + extra;
            World world = World.DefaultGameObjectInjectionWorld;
            ApplyCommandsSystem apply = world?.GetExistingSystemManaged<ApplyCommandsSystem>();
            while (s_PausedTime >= SimConstants.TickSeconds && budget-- > 0 && GameSpeed.Paused && Session == s)
            {
                if (!RunSessionTick())
                {
                    s_PausedTime = Mathf.Min(s_PausedTime, SimConstants.TickSeconds * 2);
                    return;
                }

                s_PausedTime -= SimConstants.TickSeconds;
                SimTickGate.InTick = true;
                try
                {
                    apply?.Update();
                }
                finally
                {
                    SimTickGate.InTick = false;
                }
            }
        }

        // The save travels with the shared pace in front of it: a joiner must
        // know whether the ticks it catches up through run or only apply commands.
        static byte[] WrapSnapshot(byte[] save)
        {
            var b = new byte[s_SnapshotMagic.Length + 3 + save.Length];
            Buffer.BlockCopy(s_SnapshotMagic, 0, b, 0, s_SnapshotMagic.Length);
            b[4] = SnapshotFormat;
            b[5] = GameSpeed.Paused ? (byte)1 : (byte)0;
            b[6] = (byte)GameSpeed.Multiplier;
            Buffer.BlockCopy(save, 0, b, 7, save.Length);
            return b;
        }

        static byte[] UnwrapSnapshot(byte[] b)
        {
            bool ours = b.Length >= 7 && b[0] == s_SnapshotMagic[0] && b[1] == s_SnapshotMagic[1] && b[2] == s_SnapshotMagic[2] && b[3] == s_SnapshotMagic[3] && b[4] == SnapshotFormat;
            if (!ours)
            {
                return b;
            }

            GameSpeed.ApplyShared(b[5] == 1, b[6]);
            var save = new byte[b.Length - 7];
            Buffer.BlockCopy(b, 7, save, 0, save.Length);
            return save;
        }

        internal static void Quitting()
        {
            if (Session != null)
            {
                Leave();
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Session = null;
            s_Driver = null;
            s_AwaitingLoad = false;
            s_HadCity = false;
            s_Lobby = null;
            LastEndReason = null;
            LastEndText = null;
            ListenPort = 0;
            s_LastJoin = null;
            s_Identity = null;
            s_ResyncReason = null;
            s_PendingRejoin = null;
            s_RejoinAt = -1f;
            s_RejoinTries = 0;
        }
    }
}
