using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using OpenSkylines.Core.Multiplayer;

namespace OpenSkylines.Core.Net
{
    /// <summary>
    /// A multiplayer session in lockstep: every machine runs the same ticks
    /// and applies the same commands at the same ticks. One API for both kinds
    /// of game (<see cref="SessionKind"/>): the serverless mesh (the default)
    /// and the server game (star). The game loop calls, each frame:
    /// <see cref="Poll"/>, then while it wants to run a tick
    /// <see cref="TryRunTick"/>, applying the entries it returns at that tick.
    /// Commands go in with <see cref="QueueCommand(byte[])"/>. Main thread
    /// only. Pure .NET; see docs/MULTIPLAYER.md.
    /// </summary>
    public sealed partial class LockstepSession : IDisposable
    {
        /// <summary>No player: before Welcome, or a dedicated server; the lobby's actor for a dedicated server (<see cref="LobbyState.DedicatedServer"/>).</summary>
        public const int NoPlayer = LobbyState.DedicatedServer;
        const long Forever = long.MaxValue;

        static readonly IReadOnlyList<TurnEntry> s_NoEntries = Array.Empty<TurnEntry>();

        readonly Func<long> m_Clock;
        readonly LocalIdentity m_Me;
        readonly INetListener m_Listener;
        readonly INetDialer m_Dialer;
        readonly List<Link> m_Links = new List<Link>();
        readonly Dictionary<int, RosterEntry> m_Roster = new Dictionary<int, RosterEntry>();
        readonly HashLedger m_Hashes = new HashLedger();
        readonly List<NetCommand> m_Queued = new List<NetCommand>();
        readonly List<int> m_SnapshotRequests = new List<int>();
        readonly List<int> m_WaitingFor = new List<int>();
        long m_Now;
        long m_LastPollMs = long.MinValue;
        bool m_IsServer;
        bool m_ListenerClosed;
        ulong m_FirstTurnTick;
        byte[] m_Token = Array.Empty<byte>();

        // Joining.
        Link m_Contact;
        string m_ContactAddress;
        int m_Redirects;
        HelloMessage m_Hello;
        MemoryStream m_SnapshotBuffer;
        SnapshotBeginMessage m_SnapshotHeader;
        byte[] m_PendingSnapshot;
        bool m_ReadySent;
        long m_ReadySentMs;

        LockstepSession(SessionSettings settings, LocalIdentity me, INetListener listener, INetDialer dialer, Func<long> clock)
        {
            Settings = settings;
            m_Me = me ?? new LocalIdentity();
            m_Listener = listener;
            m_Dialer = dialer;
            if (clock == null)
            {
                var watch = Stopwatch.StartNew();
                clock = () => watch.ElapsedMilliseconds;
            }

            m_Clock = clock;
            m_Now = m_Clock();
            m_Hashes.Mismatch += (player, turn, theirs, ours) => DesyncDetected?.Invoke(player, turn, theirs, ours);
        }

        // ---------------------------------------------------------------- creating and joining

        /// <summary>
        /// Creates a game. Mesh: this machine is player 0 and the first
        /// coordinator; <paramref name="listener"/> is required. Star: this
        /// machine is the server; it plays as player 0 when
        /// <paramref name="serverPlays"/>, else it is a dedicated server with no
        /// player of its own.
        /// </summary>
        public static LockstepSession Create(SessionSettings settings, LocalIdentity me, INetListener listener, bool serverPlays = true, Func<long> clock = null)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            string bad = settings.Problem();
            if (bad != null)
            {
                throw new ArgumentException(bad, nameof(settings));
            }

            if (listener == null)
            {
                throw new ArgumentException("a game that others join needs a listener", nameof(listener));
            }

            var s = new LockstepSession(settings.Clone(), me, listener, null, clock);
            s.NextTick = s.Settings.BaseTick;
            s.m_FirstTurnTick = s.Settings.BaseTick;
            s.Phase = SessionPhase.Active;
            s.m_Token = NewToken();
            if (settings.Kind == SessionKind.Mesh)
            {
                s.LocalPlayer = 0;
                s.m_Roster[0] = new RosterEntry { Player = 0, Name = NetNames.Clean(s.m_Me.PlayerName, 0), Address = "", Token = s.m_Token };
                s.m_Members[0] = new Member { From = 0, Until = Forever, Name = s.m_Roster[0].Name };
                s.m_Sending = true;
                s.m_LastSentTurn = -1;
                s.MeshEmitInputs();
            }
            else
            {
                s.m_IsServer = true;
                s.LocalPlayer = serverPlays ? 0 : NoPlayer;
                if (serverPlays)
                {
                    s.m_Roster[0] = new RosterEntry { Player = 0, Name = NetNames.Clean(s.m_Me.PlayerName, 0), Address = "", Token = s.m_Token };
                    s.m_StarMembers.Add(0);
                }
            }

            return s;
        }

        /// <summary>
        /// Joins the game at <paramref name="address"/> ("host:port"), whichever
        /// kind it is. A mesh game needs <paramref name="listener"/> (the
        /// others connect to it); a server game does not. To come back after a
        /// drop, pass the player number and token from the first Welcome
        /// (<see cref="LocalPlayer"/>, <see cref="RejoinToken"/>).
        /// </summary>
        public static LockstepSession Join(string address, LocalIdentity me, INetDialer dialer, INetListener listener = null, int returningPlayer = NoPlayer, byte[] token = null, Func<long> clock = null)
        {
            if (dialer == null)
            {
                throw new ArgumentNullException(nameof(dialer));
            }

            var s = new LockstepSession(new SessionSettings(), me, listener, dialer, clock);
            s.Phase = SessionPhase.Joining;
            s.LocalPlayer = NoPlayer;
            s.m_Hello = new HelloMessage
            {
                GameVersion = s.m_Me.GameVersion ?? "",
                PlayerName = NetNames.Clean(s.m_Me.PlayerName, 0),
                ModSetDigest = s.m_Me.ModSetDigest ?? Array.Empty<byte>(),
                ListenPort = listener?.Port ?? 0,
                ReturningPlayer = returningPlayer,
                Token = token ?? Array.Empty<byte>(),
            };
            s.DialContact(address);
            return s;
        }

        void DialContact(string address)
        {
            m_ContactAddress = address;
            m_Contact = AddLink(m_Dialer.Dial(address), LinkKind.Contact);
            m_Contact.Send(m_Hello);
        }

        static byte[] NewToken()
        {
            var b = new byte[16];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(b);
            }

            return b;
        }

        // ---------------------------------------------------------------- state

        public SessionSettings Settings { get; private set; }
        public SessionKind Kind => Settings.Kind;
        public SessionPhase Phase { get; private set; }

        /// <summary>This machine's player number; <see cref="NoPlayer"/> before Welcome and on a dedicated server.</summary>
        public int LocalPlayer { get; private set; }

        /// <summary>Keep this to come back with the same player number after a drop.</summary>
        public byte[] RejoinToken => (byte[])m_Token.Clone();

        /// <summary>The address ("host:port") this machine knows for <paramref name="player"/>, or null (itself, or not known).</summary>
        public string AddressOf(int player) =>
            player != LocalPlayer && m_Roster.TryGetValue(player, out RosterEntry r) && !string.IsNullOrEmpty(r.Address) ? r.Address : null;

        /// <summary>This machine is the star server.</summary>
        public bool IsServer => m_IsServer;

        /// <summary>The coordinator: the server (star), or the lowest-numbered player this machine hears from (mesh). <see cref="NoPlayer"/> for a dedicated server.</summary>
        public int Coordinator => Kind == SessionKind.Star ? (m_IsServer ? LocalPlayer : m_ServerPlayer) : MeshCoordinator(NoPlayer);

        public bool IsCoordinator => m_IsServer || (Kind == SessionKind.Mesh && LocalPlayer != NoPlayer && Coordinator == LocalPlayer);

        /// <summary>The tick <see cref="TryRunTick"/> runs next.</summary>
        public ulong NextTick { get; private set; }

        /// <summary>The turn of <see cref="NextTick"/>.</summary>
        public long NextTurn => TurnOf(NextTick);

        public SessionEndReason EndReason { get; private set; }
        public string EndText { get; private set; }

        /// <summary>Players whose input (mesh), the server's turn (star client) or acknowledgement (star server) the next turn waits for.</summary>
        public IReadOnlyList<int> WaitingFor => m_WaitingFor;

        /// <summary>Players waiting for a save from this machine; answer each with <see cref="SendSnapshot"/>.</summary>
        public IReadOnlyList<int> SnapshotRequests => m_SnapshotRequests;

        /// <summary>
        /// Mesh: false when this machine hears from too few players to go on
        /// (a network split): it waits, and is dropped by the side that has
        /// the quorum. See docs/MULTIPLAYER.md, "Splits".
        /// </summary>
        public bool HasQuorum => Kind == SessionKind.Star || MeshHasQuorum();

        /// <summary>A new player asked for the save (only on the machine that must send it).</summary>
        public event Action<int> SnapshotRequested;

        /// <summary>Lobby data from a player (opaque).</summary>
        public event Action<int, byte[]> LobbyReceived;

        /// <summary>A player's state hash: (player, turn, hash).</summary>
        public event Action<int, long, ulong> HashReceived;

        /// <summary>(player, turn, their hash, our hash).</summary>
        public event Action<int, long, ulong, ulong> DesyncDetected;

        /// <summary>A player's per-save-section hashes for a hash turn: (player, turn, sections). See <see cref="ReportSectionHashes"/>.</summary>
        public event Action<int, long, IReadOnlyList<NetSectionHash>> SectionHashesReceived;
        public event Action Welcomed;
        public event Action<SessionEndReason, string> Ended;
        public event Action WaitingChanged;

        /// <summary>Who is in the session, for the UI.</summary>
        public IReadOnlyList<NetPeerInfo> Players
        {
            get
            {
                var list = new List<NetPeerInfo>();
                var numbers = new List<int>(m_Roster.Keys);
                numbers.Sort();
                foreach (int p in numbers)
                {
                    RosterEntry r = m_Roster[p];
                    Link l = LinkOf(p);
                    bool member = IsPlayingMember(p);
                    bool connected = p == LocalPlayer || (l != null && IsAlive(l));
                    list.Add(new NetPeerInfo(p, r.Name, member, connected, l?.RttMs ?? 0));
                }

                return list;
            }
        }

        public long TurnOf(ulong tick) => tick < Settings.BaseTick ? -1 : (long)((tick - Settings.BaseTick) / (ulong)Settings.TicksPerTurn);

        public ulong TickOfTurn(long turn) => Settings.BaseTick + (ulong)turn * (ulong)Settings.TicksPerTurn;

        /// <summary>Whether <paramref name="tick"/> is the first tick of a turn (the only ticks that carry entries).</summary>
        public bool IsTurnStart(ulong tick) => IsFirstTickOfTurn(tick);

        bool IsFirstTickOfTurn(ulong tick) => tick >= Settings.BaseTick && (tick - Settings.BaseTick) % (ulong)Settings.TicksPerTurn == 0;

        /// <summary>Whether to report a hash after running <paramref name="turn"/>.</summary>
        public bool IsHashTurn(long turn) => turn >= 0 && (turn + 1) % Settings.HashEveryTurns == 0;

        // ---------------------------------------------------------------- the game loop's calls

        /// <summary>Reads the network, sends what is due, notices who went silent. Call once a frame, before running ticks.</summary>
        public void Poll()
        {
            if (Phase == SessionPhase.Ended)
            {
                return;
            }

            m_Now = m_Clock();

            // This machine itself was stalled (a long frame, a load): what it did
            // not hear meanwhile says nothing about the others. Start their clocks again.
            if (m_LastPollMs != long.MinValue && m_Now - m_LastPollMs > Settings.TimeoutMs / 2)
            {
                ForgiveOwnStall();
            }

            m_LastPollMs = m_Now;
            if (m_Listener != null && !m_ListenerClosed)
            {
                // At most MaxUnidentifiedLinks strangers at once (#502); the rest wait in the listener.
                while (UnidentifiedLinks() < MaxUnidentifiedLinks && m_Listener.TryAccept(out INetConnection c))
                {
                    AddLink(c, LinkKind.Incoming);
                }
            }

            foreach (Link l in m_Links.ToArray())
            {
                ReadLink(l);
                if (Phase == SessionPhase.Ended)
                {
                    return;
                }
            }

            foreach (Link l in m_Links.ToArray())
            {
                if (l.Closed)
                {
                    continue;
                }

                if (l.Conn.State == NetConnectionState.Closed)
                {
                    LoseLink(l, l.Conn.CloseReason ?? "closed");
                    continue;
                }

                // Liveness is the transport's: anything arrived (a keepalive from the
                // other side's network thread counts), however busy its game is.
                long activity = l.Conn.Activity;
                if (activity != l.LastActivity)
                {
                    l.LastActivity = activity;
                    l.LastHeardMs = m_Now;
                }

                if (l.Conn.State == NetConnectionState.Open && m_Now - l.LastPingMs >= Settings.HeartbeatMs)
                {
                    l.LastPingMs = m_Now;
                    l.Send(new PingMessage(NetMessageKind.Ping) { Sequence = ++l.PingSequence, TimeMs = m_Now });
                }

                // A stranger that never says Hello (or PeerHello) goes, keepalives or not (#502).
                if (l.Kind == LinkKind.Incoming && l.WaitingPeerHello == null && m_Now - l.WaitingSinceMs > HelloWaitMs)
                {
                    CloseLink(l);
                    continue;
                }

                if (m_Now - l.LastHeardMs > TimeoutFor(l))
                {
                    LoseLink(l, "timed out");
                }

                if (Phase == SessionPhase.Ended)
                {
                    return;
                }
            }

            m_Links.RemoveAll(l => l.Closed);

            if (Kind == SessionKind.Mesh && Phase != SessionPhase.Joining)
            {
                MeshDuties();
            }
            else if (m_IsServer)
            {
                StarServerDuties();
            }
            else if (Kind == SessionKind.Star && Phase != SessionPhase.Joining)
            {
                StarClientDuties();
            }

            if (Phase == SessionPhase.CatchingUp && !m_ReadySent && TurnsAhead() <= Settings.InputDelayTurns + 1)
            {
                SendReady();
            }

            UpdateWaiting();
        }

        /// <summary>
        /// Queues a command of this machine's player (on a dedicated server,
        /// of <see cref="NoPlayer"/>, the server's own actor), for the earliest
        /// turn the input delay allows. Nothing travels as the rules or the AI:
        /// what every machine must apply from the rules comes from the
        /// session's own entries (docs/MULTIPLAYER.md, "Issuers").
        /// </summary>
        public void QueueCommand(byte[] command)
        {
            if (command == null || command.Length == 0 || command.Length > NetLimits.MaxCommandBytes)
            {
                throw new ArgumentException($"a command is 1 to {NetLimits.MaxCommandBytes} bytes", nameof(command));
            }

            int issuer = LocalPlayer;
            if (issuer == NoPlayer && !m_IsServer)
            {
                throw new InvalidOperationException("not a player of the session yet");
            }

            if (Phase == SessionPhase.Ended)
            {
                return;
            }

            if (m_IsServer)
            {
                StarServerAccept(issuer, command);
            }
            else
            {
                m_Queued.Add(new NetCommand(issuer, (byte[])command.Clone()));
            }
        }

        /// <summary>Whether the next tick may run now (its turn is complete here).</summary>
        public bool CanRunTick()
        {
            if (!CanRunAtAll)
            {
                return false;
            }

            if (NextTick < m_FirstTurnTick || !IsFirstTickOfTurn(NextTick))
            {
                return true;
            }

            long turn = NextTurn;
            return Kind == SessionKind.Mesh ? MeshTurnComplete(turn, null) : (m_IsServer ? StarServerMayEnter(turn) : m_HeldTurns.ContainsKey(turn));
        }

        bool CanRunAtAll => Phase == SessionPhase.Active || Phase == SessionPhase.CatchingUp;

        /// <summary>
        /// Runs the next tick when it may: true, with <paramref name="tick"/>
        /// and what to apply at it (empty except at a turn's first tick).
        /// False when the turn is not complete yet: try again next frame.
        /// </summary>
        public bool TryRunTick(out ulong tick, out IReadOnlyList<TurnEntry> entries)
        {
            tick = NextTick;
            entries = s_NoEntries;
            if (!CanRunAtAll)
            {
                return false;
            }

            if (NextTick >= m_FirstTurnTick && IsFirstTickOfTurn(NextTick))
            {
                long turn = NextTurn;
                List<TurnEntry> built = Kind == SessionKind.Mesh ? MeshRunTurn(turn) : (m_IsServer ? StarServerRunTurn(turn) : StarClientRunTurn(turn));
                if (built == null)
                {
                    return false;
                }

                entries = built;
            }

            NextTick++;
            if (IsFirstTickOfTurn(NextTick) && NextTick > m_FirstTurnTick)
            {
                long done = NextTurn - 1;
                if (Kind == SessionKind.Mesh)
                {
                    MeshTurnDone(done);
                }
                else if (!m_IsServer && m_Contact != null)
                {
                    m_Contact.Send(new TurnNumberMessage(NetMessageKind.Ack) { Player = LocalPlayer, Turn = done });
                }
            }

            return true;
        }

        /// <summary>Reports this machine's state hash after running <paramref name="turn"/>; every other machine compares it.</summary>
        public void ReportHash(long turn, ulong hash)
        {
            m_Hashes.RecordOwn(turn, hash);
            var m = new HashMessage { Player = LocalPlayer, Turn = turn, Hash = hash };
            foreach (Link l in m_Links)
            {
                if (l.Identified)
                {
                    l.Send(m);
                }
            }
        }

        /// <summary>
        /// Sends this machine's per-save-section hashes for a hash turn to
        /// everyone (a star client to the server, which passes them on), after
        /// a desync (#372, docs/MULTIPLAYER.md "Desync detection"). At most
        /// <see cref="SectionHashesMessage.MaxSections"/>; ids longer than
        /// <see cref="SectionHashesMessage.MaxIdBytes"/> are cut.
        /// </summary>
        public void ReportSectionHashes(long turn, IReadOnlyList<NetSectionHash> sections)
        {
            var m = new SectionHashesMessage { Player = LocalPlayer, Turn = turn };
            if (sections != null)
            {
                for (int i = 0; i < sections.Count && m.Sections.Count < SectionHashesMessage.MaxSections; i++)
                {
                    string id = sections[i].Id;
                    while (System.Text.Encoding.UTF8.GetByteCount(id) > SectionHashesMessage.MaxIdBytes)
                    {
                        id = id.Substring(0, id.Length - 1);
                    }

                    m.Sections.Add(new NetSectionHash(id, sections[i].Hash));
                }
            }

            foreach (Link l in m_Links)
            {
                if (l.Identified)
                {
                    l.Send(m);
                }
            }
        }

        byte[] m_InfoPackages;

        /// <summary>
        /// What this machine tells a <see cref="NetMessageKind.Probe"/> (#587):
        /// the game version, kind, players and the packages it runs
        /// (<see cref="SessionPackages.FromDigest"/> of its own digest, worked out once).
        /// </summary>
        public SessionInfoMessage Info()
        {
            m_InfoPackages ??= SessionPackages.FromDigest(m_Me.ModSetDigest).ToBytes();
            int players = 0;
            foreach (NetPeerInfo p in Players)
            {
                if (p.Player >= 0 && p.Connected) players++;
            }

            return new SessionInfoMessage
            {
                GameVersion = m_Me.GameVersion ?? "",
                SessionKind = Kind,
                Players = players,
                MaxPlayers = Settings.MaxPlayers,
                Packages = m_InfoPackages,
            };
        }

        /// <summary>Sends lobby data (opaque) to everyone this machine is linked to; a star server passes clients' data on.</summary>
        public void SendLobby(byte[] data)
        {
            var m = new LobbyMessage { Player = LocalPlayer, Data = data ?? Array.Empty<byte>() };
            foreach (Link l in m_Links)
            {
                if (l.Identified)
                {
                    l.Send(m);
                }
            }
        }

        /// <summary>
        /// Sends the save to a player in <see cref="SnapshotRequests"/>: the
        /// game's state before <see cref="NextTick"/>. Call between ticks.
        /// </summary>
        public void SendSnapshot(int player, byte[] save)
        {
            if (save == null || save.Length > NetLimits.MaxSnapshotBytes)
            {
                throw new ArgumentException("no save, or one too big to send", nameof(save));
            }

            if (!m_SnapshotRequests.Remove(player))
            {
                throw new InvalidOperationException($"player {player} did not ask for a save");
            }

            Link l = LinkOf(player);
            if (l == null)
            {
                return;
            }

            long firstTurn = IsFirstTickOfTurn(NextTick) ? NextTurn : NextTurn + 1;
            var begin = new SnapshotBeginMessage { Tick = NextTick, FirstTurn = firstTurn, TotalBytes = save.Length };
            if (Kind == SessionKind.Mesh)
            {
                MeshDescribeMembers(begin.Members);
            }
            else
            {
                foreach (int p in m_StarMembers)
                {
                    begin.Members.Add(new NetMemberEntry { Player = p, From = 0, Until = Forever, Name = m_Roster.TryGetValue(p, out RosterEntry r) ? r.Name : "" });
                }
            }

            l.Send(begin);
            for (int at = 0; at < save.Length; at += NetLimits.MaxSnapshotChunkBytes)
            {
                int n = Math.Min(NetLimits.MaxSnapshotChunkBytes, save.Length - at);
                var chunk = new byte[n];
                Buffer.BlockCopy(save, at, chunk, 0, n);
                l.Send(new SnapshotChunkMessage { Data = chunk });
            }

            l.Send(new SnapshotEndMessage { Checksum = NetCodec.Checksum(save) });
            l.SnapshotSent = true;
            if (Kind == SessionKind.Mesh)
            {
                MeshRelayInputsFrom(firstTurn, l);
            }
            else
            {
                StarSendTurnsFrom(firstTurn, l);
            }
        }

        /// <summary>The save that arrived, for the game to load; afterwards the session runs from its tick.</summary>
        public bool TryTakeSnapshot(out ulong tick, out byte[] save)
        {
            tick = 0;
            save = null;
            if (Phase != SessionPhase.Loading || m_PendingSnapshot == null)
            {
                return false;
            }

            save = m_PendingSnapshot;
            tick = m_SnapshotHeader.Tick;
            m_PendingSnapshot = null;
            NextTick = tick;
            m_FirstTurnTick = TickOfTurn(m_SnapshotHeader.FirstTurn);
            Phase = SessionPhase.CatchingUp;
            if (Kind == SessionKind.Mesh)
            {
                MeshLoadMembers(m_SnapshotHeader);
            }
            else
            {
                foreach (NetMemberEntry m in m_SnapshotHeader.Members)
                {
                    m_StarMembers.Add(m.Player);
                }
            }

            return true;
        }

        /// <summary>Leaves the session: tells everyone, closes every connection.</summary>
        public void Leave(string text = "")
        {
            if (Phase == SessionPhase.Ended)
            {
                return;
            }

            foreach (Link l in m_Links)
            {
                l.Send(new LeaveMessage { Reason = NetLeaveReason.Left, Text = text ?? "" });
            }

            End(SessionEndReason.Left, text ?? "");
        }

        public void Dispose()
        {
            Leave();
            StopListening();
        }

        /// <summary>
        /// Stops accepting connections and closes those not yet identified: a
        /// star client talks only to its server (#494), so nobody may dial it.
        /// </summary>
        void StopListening()
        {
            if (m_ListenerClosed)
            {
                return;
            }

            m_ListenerClosed = true;
            m_Listener?.Dispose();
            foreach (Link l in m_Links)
            {
                if (l.Kind == LinkKind.Incoming)
                {
                    CloseLink(l);
                }
            }
        }

        /// <summary>Whether this machine listens for others (false on a star client once welcomed).</summary>
        public bool IsListening => m_Listener != null && !m_ListenerClosed;

        // ---------------------------------------------------------------- links

        enum LinkKind : byte
        {
            /// <summary>Accepted, nothing heard yet.</summary>
            Incoming,

            /// <summary>Dialled by a joiner, waiting for Welcome.</summary>
            Contact,

            /// <summary>A known player: a mesh peer, a star client (on the server), the server (on a client).</summary>
            Player,
        }

        sealed class Link
        {
            public INetConnection Conn;
            public LinkKind Kind;
            public int Player = NoPlayer;
            public long LastHeardMs;
            public long LastActivity;
            public long LastPingMs;
            public uint PingSequence;
            public int RttMs;
            public bool Closed;
            public bool LeaveHeard;
            public bool SnapshotSent;

            /// <summary>Mesh joiner: the peer answered our PeerHello.</summary>
            public bool Confirmed;

            /// <summary>The link from a joiner to the coordinator (its Hello link, after Welcome).</summary>
            public bool IsServerLink;
            public long AckedTurn = -1;
            public PeerHelloMessage WaitingPeerHello;
            public long WaitingSinceMs;
            public int ListenPort;

            /// <summary>Star server: how much of this client's lobby bytes it still passes on (#498).</summary>
            public NetRateBudget LobbyBudget;

            public bool Identified => Kind == LinkKind.Player;

            public void Send(NetMessage m)
            {
                if (!Closed)
                {
                    Conn.Send(NetCodec.Encode(m));
                }
            }
        }

        sealed class RosterEntry
        {
            public int Player;
            public string Name;
            public string Address;
            public byte[] Token;
        }

        /// <summary>Accepted connections that have not said who they are, at most (#502).</summary>
        internal const int MaxUnidentifiedLinks = 8;

        /// <summary>How long an accepted connection has to send Hello or PeerHello (#502).</summary>
        internal const int HelloWaitMs = 5000;

        /// <summary>Peers' hashes count from <see cref="HashLedger.KeepTurns"/> turns behind this machine's next turn to this many ahead (#497).</summary>
        internal const int MaxHashTurnsAhead = 2048;

        /// <summary>A star server passes on a client's lobby bytes up to this burst, refilled at <see cref="LobbyRelayBytesPerSecond"/> (#498); a client's requests are tens of bytes.</summary>
        internal const int LobbyRelayBurstBytes = 64 * 1024;
        internal const int LobbyRelayBytesPerSecond = 16 * 1024;

        Link AddLink(INetConnection c, LinkKind kind)
        {
            // WaitingSinceMs: for an Incoming link, since when it waits for its Hello.
            var l = new Link { Conn = c, Kind = kind, LastHeardMs = m_Now, LastPingMs = m_Now, WaitingSinceMs = m_Now };
            m_Links.Add(l);
            return l;
        }

        int UnidentifiedLinks()
        {
            int n = 0;
            foreach (Link l in m_Links)
            {
                if (!l.Closed && l.Kind == LinkKind.Incoming)
                {
                    n++;
                }
            }

            return n;
        }

        Link LinkOf(int player)
        {
            if (player < 0 && !(Kind == SessionKind.Star && !m_IsServer))
            {
                return null;
            }

            foreach (Link l in m_Links)
            {
                if (!l.Closed && l.Identified && l.Player == player)
                {
                    return l;
                }
            }

            return null;
        }

        long TimeoutFor(Link l)
        {
            // A joiner loading a big save cannot answer: give it longer.
            bool loading = l.Identified && l.Player >= 0 && !IsPlayingMember(l.Player);
            return loading || l.Kind != LinkKind.Player ? Settings.TimeoutMs * 6L : Settings.TimeoutMs;
        }

        bool IsPlayingMember(int player) => Kind == SessionKind.Mesh ? IsActiveMember(player) : m_StarMembers.Contains(player);

        bool IsAlive(Link l) => !l.Closed && !l.LeaveHeard && l.Conn.State == NetConnectionState.Open && m_Now - l.LastHeardMs <= Settings.TimeoutMs;

        void ReadLink(Link l)
        {
            int budget = 4096;
            while (!l.Closed && budget-- > 0 && l.Conn.TryReceive(out byte[] payload))
            {
                l.LastHeardMs = m_Now;
                if (!NetCodec.TryDecode(payload, out NetMessage m, out string error))
                {
                    Violation(l, error);
                    return;
                }

                try
                {
                    Handle(l, m);
                }
                catch (NetProtocolException e)
                {
                    Violation(l, e.Message);
                    return;
                }

                if (Phase == SessionPhase.Ended)
                {
                    return;
                }
            }
        }

        void Violation(Link l, string error)
        {
            l.Send(new LeaveMessage { Reason = NetLeaveReason.ProtocolError, Text = Trim(error) });
            if (l == m_Contact && Phase != SessionPhase.Active)
            {
                End(SessionEndReason.ProtocolError, error);
                return;
            }

            LoseLink(l, "protocol error: " + error);
        }

        static string Trim(string s) => s == null ? "" : (s.Length > 200 ? s.Substring(0, 200) : s);

        void CloseLink(Link l)
        {
            if (l.Closed)
            {
                return;
            }

            l.Closed = true;
            l.Conn.Close();
        }

        /// <summary>A link closed or went silent.</summary>
        void LoseLink(Link l, string reason)
        {
            if (l.Closed)
            {
                return;
            }

            CloseLink(l);
            if (Phase == SessionPhase.Ended)
            {
                return;
            }

            if (l == m_Contact && (Phase == SessionPhase.Joining || (Kind == SessionKind.Star && !m_IsServer)))
            {
                if (Phase == SessionPhase.Joining && l.Kind == LinkKind.Contact && m_Redirects > 0 && reason == "redirected")
                {
                    return;
                }

                End(Kind == SessionKind.Star && Phase != SessionPhase.Joining ? SessionEndReason.ServerLost : SessionEndReason.ConnectionFailed, reason);
                return;
            }

            if (m_IsServer && l.Identified)
            {
                StarServerLost(l.Player);
            }
            else if (Kind == SessionKind.Mesh && l.Identified)
            {
                MeshLinkLost(l);
            }
        }

        void End(SessionEndReason reason, string text)
        {
            if (Phase == SessionPhase.Ended)
            {
                return;
            }

            Phase = SessionPhase.Ended;
            EndReason = reason;
            EndText = text ?? "";
            foreach (Link l in m_Links)
            {
                CloseLink(l);
            }

            m_Links.Clear();
            Ended?.Invoke(reason, EndText);
        }

        // ---------------------------------------------------------------- messages

        void Handle(Link l, NetMessage m)
        {
            switch (m.Kind)
            {
                case NetMessageKind.Ping:
                    var ping = (PingMessage)m;
                    l.Send(new PingMessage(NetMessageKind.Pong) { Sequence = ping.Sequence, TimeMs = ping.TimeMs });
                    return;
                case NetMessageKind.Pong:
                    var pong = (PingMessage)m;
                    if (pong.Sequence == l.PingSequence)
                    {
                        l.RttMs = (int)Math.Max(0, Math.Min(int.MaxValue, m_Now - pong.TimeMs));
                    }

                    return;
                case NetMessageKind.Leave:
                    var leave = (LeaveMessage)m;
                    if (l == m_Contact && (Phase != SessionPhase.Active || Kind == SessionKind.Star) && !m_IsServer)
                    {
                        l.LeaveHeard = true;
                        End(leave.Reason == NetLeaveReason.Dropped ? SessionEndReason.Dropped : (Kind == SessionKind.Star ? SessionEndReason.ServerLost : SessionEndReason.ConnectionFailed), leave.Text);
                        return;
                    }

                    // Only a known peer speaks for the game: anyone else is just closed (#493).
                    if (!l.Identified)
                    {
                        CloseLink(l);
                        return;
                    }

                    // A peer applied our drop: we are out, but only when our coordinator
                    // says so (asked before this link counts as gone); from anyone else
                    // it is that peer leaving.
                    if (leave.Reason == NetLeaveReason.Dropped && Kind == SessionKind.Mesh && l.Player >= 0 && MeshCoordinator(LocalPlayer) == l.Player)
                    {
                        l.LeaveHeard = true;
                        End(SessionEndReason.Dropped, leave.Text);
                        return;
                    }

                    l.LeaveHeard = true;
                    LoseLink(l, "left");
                    return;
            }

            if (l.Kind == LinkKind.Incoming)
            {
                if (m_ListenerClosed || (Kind == SessionKind.Star && !m_IsServer && Phase != SessionPhase.Joining))
                {
                    // A star client serves nobody (#494).
                    Refuse(l, NetRefusal.NotAccepting, "this machine is a client of a server game");
                    return;
                }

                if (m.Kind == NetMessageKind.Probe)
                {
                    // Someone deciding whether to join (#587): what this game is and runs, then goodbye.
                    l.Send(Info());
                    CloseLink(l);
                    return;
                }

                if (m.Kind == NetMessageKind.Hello)
                {
                    OnHello(l, (HelloMessage)m);
                }
                else if (m.Kind == NetMessageKind.PeerHello && Kind == SessionKind.Mesh)
                {
                    MeshOnPeerHello(l, (PeerHelloMessage)m);
                }
                else
                {
                    throw new NetProtocolException("expected Hello, got " + m.Kind);
                }

                return;
            }

            if (l.Kind == LinkKind.Contact)
            {
                OnContactReply(l, m);
                return;
            }

            if (Kind == SessionKind.Star && !m_IsServer && !l.IsServerLink)
            {
                // Lobby, hashes, everything: a star client hears only its server (#494).
                throw new NetProtocolException("a server client talks only to the server");
            }

            switch (m.Kind)
            {
                case NetMessageKind.Hash:
                    var h = (HashMessage)m;
                    int from = l.Player;
                    if (!HashLedger.InWindow(h.Turn, NextTurn, MaxHashTurnsAhead))
                    {
                        return; // a far turn: neither kept nor passed on (#497)
                    }

                    if (m_IsServer)
                    {
                        // The issuer is whoever sent it; pass it on so everyone compares.
                        h.Player = from;
                        foreach (Link other in m_Links)
                        {
                            if (other != l && other.Identified && other.SnapshotSent)
                            {
                                other.Send(h);
                            }
                        }
                    }
                    else if (Kind == SessionKind.Mesh)
                    {
                        h.Player = from;
                    }

                    m_Hashes.Record(h.Player, h.Turn, h.Hash);
                    HashReceived?.Invoke(h.Player, h.Turn, h.Hash);
                    return;
                case NetMessageKind.SectionHashes:
                    // Like Hash: the sender is the connection's player; a star server passes it on.
                    var sh = (SectionHashesMessage)m;
                    if (!HashLedger.InWindow(sh.Turn, NextTurn, MaxHashTurnsAhead))
                    {
                        return; // #497
                    }

                    if (m_IsServer)
                    {
                        sh.Player = l.Player;
                        foreach (Link other in m_Links)
                        {
                            if (other != l && other.Identified && other.SnapshotSent)
                            {
                                other.Send(sh);
                            }
                        }
                    }
                    else if (Kind == SessionKind.Mesh)
                    {
                        sh.Player = l.Player;
                    }

                    SectionHashesReceived?.Invoke(sh.Player, sh.Turn, sh.Sections);
                    return;
                case NetMessageKind.Lobby:
                    var lobby = (LobbyMessage)m;
                    if (m_IsServer || Kind == SessionKind.Mesh)
                    {
                        lobby.Player = l.Player;
                    }

                    // A star server passes clients' lobby bytes on to everyone: only so much a second (#498).
                    if (m_IsServer)
                    {
                        if (l.LobbyBudget == null)
                        {
                            l.LobbyBudget = new NetRateBudget(LobbyRelayBurstBytes, LobbyRelayBytesPerSecond);
                        }

                        if (!l.LobbyBudget.TryTake(m_Now, lobby.Data.Length))
                        {
                            return;
                        }
                    }

                    if (m_IsServer)
                    {
                        foreach (Link other in m_Links)
                        {
                            if (other != l && other.Identified)
                            {
                                other.Send(lobby);
                            }
                        }
                    }

                    LobbyReceived?.Invoke(lobby.Player, lobby.Data);
                    return;
                case NetMessageKind.SnapshotBegin:
                case NetMessageKind.SnapshotChunk:
                case NetMessageKind.SnapshotEnd:
                    OnSnapshotPart(l, m);
                    return;
            }

            if (Kind == SessionKind.Mesh)
            {
                MeshHandle(l, m);
            }
            else if (m_IsServer)
            {
                StarServerHandle(l, m);
            }
            else
            {
                StarClientHandle(l, m);
            }
        }

        /// <summary>Someone wants to join (or a mesh peer we do not coordinate for: send them on).</summary>
        void OnHello(Link l, HelloMessage hello)
        {
            if (Phase != SessionPhase.Active)
            {
                Refuse(l, NetRefusal.NotAccepting, "this machine is still joining");
                return;
            }

            if (Kind == SessionKind.Mesh && !IsCoordinator)
            {
                if (m_Roster.TryGetValue(Coordinator, out RosterEntry c) && !string.IsNullOrEmpty(c.Address))
                {
                    l.Send(new RedirectMessage { Address = c.Address });
                    CloseLink(l);
                }
                else
                {
                    Refuse(l, NetRefusal.Busy, "the coordinator is changing; try again");
                }

                return;
            }

            if (hello.Mismatched)
            {
                Refuse(l, NetRefusal.ProtocolMismatch, $"protocol {hello.ProtocolVersion}, not {NetCodec.ProtocolVersion}");
                return;
            }

            if (hello.GameVersion != (m_Me.GameVersion ?? ""))
            {
                Refuse(l, NetRefusal.GameVersionMismatch, $"game version {hello.GameVersion}, not {m_Me.GameVersion}");
                return;
            }

            byte[] mine = m_Me.ModSetDigest ?? Array.Empty<byte>();
            string modProblem = m_Me.CheckModSet != null ? m_Me.CheckModSet(mine, hello.ModSetDigest) : (SameBytes(mine, hello.ModSetDigest) ? null : "different mods");
            if (modProblem != null)
            {
                Refuse(l, NetRefusal.ModSetMismatch, modProblem);
                return;
            }

            if (Kind == SessionKind.Mesh && hello.ListenPort == 0)
            {
                Refuse(l, NetRefusal.NoListener, "a serverless game needs every player to accept connections");
                return;
            }

            int player;
            byte[] token;
            if (hello.ReturningPlayer >= 0)
            {
                if (!m_Roster.TryGetValue(hello.ReturningPlayer, out RosterEntry old) || !SameBytes(old.Token, hello.Token) || hello.ReturningPlayer == LocalPlayer)
                {
                    Refuse(l, NetRefusal.BadRejoin, "not a player of this game");
                    return;
                }

                if (IsPlayingMember(hello.ReturningPlayer) || LinkOf(hello.ReturningPlayer) != null)
                {
                    Refuse(l, NetRefusal.Busy, "that player is still in the game; try again shortly");
                    return;
                }

                player = old.Player;
                token = old.Token;
            }
            else
            {
                // The lowest number nobody had: a player who dropped keeps theirs for coming back.
                player = 0;
                while (player < NetLimits.MaxPlayers && m_Roster.ContainsKey(player))
                {
                    player++;
                }

                if (player >= NetLimits.MaxPlayers)
                {
                    Refuse(l, NetRefusal.Full, "no player numbers left");
                    return;
                }

                token = NewToken();
            }

            if (PlayerCount() >= Settings.MaxPlayers)
            {
                Refuse(l, NetRefusal.Full, "the game is full");
                return;
            }

            string name = NetNames.Clean(hello.PlayerName, player);
            string address = hello.ListenPort > 0 ? NetAddress.Join(l.Conn.RemoteHost ?? "", hello.ListenPort) : "";
            m_Roster[player] = new RosterEntry { Player = player, Name = name, Address = address, Token = token };
            l.Kind = LinkKind.Player;
            l.Player = player;
            l.ListenPort = hello.ListenPort;

            var welcome = new WelcomeMessage { Player = player, Token = token, Settings = Settings, Coordinator = LocalPlayer };
            foreach (RosterEntry r in m_Roster.Values)
            {
                if (r.Player != player)
                {
                    // A star client never dials or admits anyone: it gets no addresses or rejoin tokens of others (#494).
                    bool mesh = Kind == SessionKind.Mesh;
                    welcome.Peers.Add(new NetPeerEntry { Player = r.Player, Name = r.Name, Address = r.Player == LocalPlayer || !mesh ? "" : r.Address, Token = mesh ? r.Token : Array.Empty<byte>(), Dial = r.Player == LocalPlayer || (LinkOf(r.Player) is Link pl && IsAlive(pl)) });
                }
            }

            if (Kind == SessionKind.Mesh)
            {
                var admitted = new AdmittedMessage { Player = player, Name = name, Address = address, Token = token };
                foreach (Link other in m_Links)
                {
                    if (other != l && other.Identified)
                    {
                        other.Send(admitted);
                    }
                }

                l.Send(welcome);
                MeshAdmitted(l);
            }
            else
            {
                l.Send(welcome);
                RequestSnapshot(player);
            }
        }

        int PlayerCount()
        {
            int n = 0;
            foreach (Link l in m_Links)
            {
                if (l.Identified && l.Player >= 0 && !IsPlayingMember(l.Player))
                {
                    n++; // joining
                }
            }

            if (Kind == SessionKind.Mesh)
            {
                foreach (KeyValuePair<int, Member> kv in m_Members)
                {
                    if (kv.Value.Until == Forever)
                    {
                        n++;
                    }
                }
            }
            else
            {
                n += m_StarMembers.Count;
            }

            return n;
        }

        void RequestSnapshot(int player)
        {
            if (!m_SnapshotRequests.Contains(player))
            {
                m_SnapshotRequests.Add(player);
                SnapshotRequested?.Invoke(player);
            }
        }

        void Refuse(Link l, NetRefusal reason, string text)
        {
            l.Send(new RefusedMessage { Reason = reason, Text = text });
            CloseLink(l);
        }

        static bool SameBytes(byte[] a, byte[] b)
        {
            a = a ?? Array.Empty<byte>();
            b = b ?? Array.Empty<byte>();
            if (a.Length != b.Length)
            {
                return false;
            }

            int diff = 0;
            for (int i = 0; i < a.Length; i++)
            {
                diff |= a[i] ^ b[i];
            }

            return diff == 0;
        }

        /// <summary>The joiner's first contact answered.</summary>
        void OnContactReply(Link l, NetMessage m)
        {
            switch (m.Kind)
            {
                case NetMessageKind.Refused:
                    var refused = (RefusedMessage)m;
                    End(SessionEndReason.Refused, refused.Reason + ": " + refused.Text);
                    return;
                case NetMessageKind.Redirect:
                    if (++m_Redirects > 3)
                    {
                        End(SessionEndReason.ConnectionFailed, "redirected too often");
                        return;
                    }

                    LoseLink(l, "redirected");
                    DialContact(((RedirectMessage)m).Address);
                    return;
                case NetMessageKind.Welcome:
                    var w = (WelcomeMessage)m;
                    if (w.Player < 0)
                    {
                        throw new NetProtocolException("welcomed as no player");
                    }

                    Settings = w.Settings;
                    LocalPlayer = w.Player;
                    m_Token = w.Token;
                    l.Kind = LinkKind.Player;
                    l.Player = w.Coordinator;
                    l.IsServerLink = true;
                    m_Roster[LocalPlayer] = new RosterEntry { Player = LocalPlayer, Name = m_Hello.PlayerName, Address = "", Token = w.Token };
                    foreach (NetPeerEntry p in w.Peers)
                    {
                        if (p.Player >= 0 && p.Player != LocalPlayer)
                        {
                            m_Roster[p.Player] = new RosterEntry { Player = p.Player, Name = NetNames.Clean(p.Name, p.Player), Address = p.Player == w.Coordinator ? m_ContactAddress : p.Address, Token = p.Token };
                        }
                    }

                    if (Kind == SessionKind.Mesh)
                    {
                        if (w.Coordinator < 0)
                        {
                            throw new NetProtocolException("a mesh coordinator must be a player");
                        }

                        Phase = SessionPhase.Linking;
                        MeshStartLinking(w);
                    }
                    else
                    {
                        m_ServerPlayer = w.Coordinator;
                        Phase = SessionPhase.AwaitingSnapshot;
                        StopListening();
                    }

                    Welcomed?.Invoke();
                    return;
                default:
                    throw new NetProtocolException("expected Welcome, got " + m.Kind);
            }
        }

        void OnSnapshotPart(Link l, NetMessage m)
        {
            if (Phase != SessionPhase.AwaitingSnapshot || !l.IsServerLink)
            {
                throw new NetProtocolException("unexpected save");
            }

            switch (m.Kind)
            {
                case NetMessageKind.SnapshotBegin:
                    m_SnapshotHeader = (SnapshotBeginMessage)m;
                    if (m_SnapshotHeader.Tick < Settings.BaseTick || TurnOf(m_SnapshotHeader.Tick) > m_SnapshotHeader.FirstTurn || TickOfTurn(m_SnapshotHeader.FirstTurn) < m_SnapshotHeader.Tick)
                    {
                        throw new NetProtocolException("save tick and turn disagree");
                    }

                    m_SnapshotBuffer = new MemoryStream();
                    return;
                case NetMessageKind.SnapshotChunk:
                    if (m_SnapshotBuffer == null)
                    {
                        throw new NetProtocolException("save chunk before its start");
                    }

                    byte[] data = ((SnapshotChunkMessage)m).Data;
                    if (m_SnapshotBuffer.Length + data.Length > m_SnapshotHeader.TotalBytes)
                    {
                        throw new NetProtocolException("save longer than announced");
                    }

                    m_SnapshotBuffer.Write(data, 0, data.Length);
                    return;
                default:
                    if (m_SnapshotBuffer == null || m_SnapshotBuffer.Length != m_SnapshotHeader.TotalBytes)
                    {
                        throw new NetProtocolException("save incomplete");
                    }

                    byte[] save = m_SnapshotBuffer.ToArray();
                    m_SnapshotBuffer = null;
                    if (NetCodec.Checksum(save) != ((SnapshotEndMessage)m).Checksum)
                    {
                        throw new NetProtocolException("save damaged");
                    }

                    m_PendingSnapshot = save;
                    Phase = SessionPhase.Loading;
                    return;
            }
        }

        void SendReady()
        {
            Link c = Kind == SessionKind.Mesh ? LinkOf(Coordinator) : m_Contact;
            if (c == null)
            {
                return;
            }

            m_ReadySent = true;
            m_ReadySentMs = m_Now;
            c.Send(new SignalMessage(NetMessageKind.Ready));
            if (Kind == SessionKind.Mesh)
            {
                MeshStartSending();
            }
        }

        /// <summary>Complete turns held from <see cref="NextTurn"/> on (how far behind the others this machine is).</summary>
        public int TurnsAhead()
        {
            int n = 0;
            long t = NextTick < m_FirstTurnTick ? TurnOf(m_FirstTurnTick) : NextTurn;
            if (!IsFirstTickOfTurn(NextTick) && NextTick >= m_FirstTurnTick)
            {
                t++;
            }

            while (n < 100_000 && (Kind == SessionKind.Mesh ? MeshTurnComplete(t, null) : m_HeldTurns.ContainsKey(t)))
            {
                n++;
                t++;
            }

            return n;
        }

        /// <summary>After this machine's own stall: every link heard just now, every wait counted from now.</summary>
        void ForgiveOwnStall()
        {
            foreach (Link l in m_Links)
            {
                l.LastHeardMs = m_Now;
                l.LastPingMs = m_Now;
                l.WaitingSinceMs = m_Now;
            }

            m_WaitingSince.Clear();
            m_LagSince.Clear();
            if (m_Round != null)
            {
                m_Round.StartMs = m_Now;
            }

            m_ReadySentMs = m_Now;
            for (int i = 0; i < m_PendingQueries.Count; i++)
            {
                m_PendingQueries[i] = (m_PendingQueries[i].from, m_PendingQueries[i].query, m_Now);
            }

            for (int i = 0; i < m_PendingDrops.Count; i++)
            {
                m_PendingDrops[i] = (m_PendingDrops[i].from, m_PendingDrops[i].drop, m_Now);
            }
        }

        void UpdateWaiting()
        {
            var now = new List<int>();
            if (CanRunAtAll && NextTick >= m_FirstTurnTick)
            {
                long turn = IsFirstTickOfTurn(NextTick) ? NextTurn : NextTurn + 1;
                if (Kind == SessionKind.Mesh)
                {
                    MeshTurnComplete(turn, now);
                }
                else if (m_IsServer)
                {
                    StarServerLagging(turn, now);
                }
                else if (!m_HeldTurns.ContainsKey(turn))
                {
                    now.Add(m_ServerPlayer);
                }
            }

            bool same = now.Count == m_WaitingFor.Count;
            for (int i = 0; same && i < now.Count; i++)
            {
                same = now[i] == m_WaitingFor[i];
            }

            if (!same)
            {
                m_WaitingFor.Clear();
                m_WaitingFor.AddRange(now);
                WaitingChanged?.Invoke();
            }
        }
    }
}
