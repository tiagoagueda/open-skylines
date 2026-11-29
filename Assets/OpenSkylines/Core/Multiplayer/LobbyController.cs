using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Multiplayer
{
    /// <summary>A person the session knows, in the lobby's numbering.</summary>
    public sealed class LobbyMember
    {
        public int Number;
        public string Name = string.Empty;

        /// <summary>This machine hears from them (always true for itself).</summary>
        public bool Connected;
    }

    /// <summary>
    /// What the lobby needs from the network session, in the lobby's
    /// numbering (players 0 to 15, <see cref="LobbyState.DedicatedServer"/>
    /// for a dedicated server). <see cref="LockstepLobbyLink"/> wraps a
    /// <c>LockstepSession</c>; tests use a fake.
    /// </summary>
    public interface ILobbyLink
    {
        LobbySessionKind Kind { get; }

        /// <summary>This machine's player, or <see cref="LobbyState.DedicatedServer"/> on a dedicated server; negative before the session numbered it.</summary>
        int LocalPlayer { get; }

        /// <summary>Who the session takes for coordinator now, or <see cref="LobbyState.NoCoordinator"/> when it does not know yet.</summary>
        int Coordinator { get; }

        /// <summary>Everyone the session knows, by number (players only: not a dedicated server).</summary>
        IReadOnlyList<LobbyMember> Members { get; }

        /// <summary>Sends opaque lobby bytes to everyone (a star server passes a client's on to the others).</summary>
        void Send(byte[] data);

        /// <summary>Lobby bytes and who sent them (set from the connection, never from the bytes).</summary>
        event Action<int, byte[]> Received;
    }

    /// <summary>What a lobby message carries (the first byte of <see cref="LobbyEnvelope"/>).</summary>
    public enum LobbyEnvelopeKind : byte
    {
        /// <summary>A player asks the coordinator for a change.</summary>
        Request = 1,

        /// <summary>The coordinator applied a change; every peer applies it.</summary>
        Applied = 2,

        /// <summary>The coordinator's whole lobby: a joiner's first copy, or after a hand-over.</summary>
        Full = 3,

        /// <summary>The coordinator is starting the game with this lobby (also sent to players joining a game in progress).</summary>
        Start = 4,

        /// <summary>The coordinator went back to the lobby without starting.</summary>
        Reopen = 5,

        /// <summary>A peer whose copy fell behind asks for <see cref="Full"/>.</summary>
        NeedFull = 6,

        /// <summary>A chat message (#805): <see cref="ChatWire"/>, not a <see cref="LobbyEnvelope"/> body.</summary>
        Chat = 7,
    }

    /// <summary>The bytes of one lobby message: a kind byte, then a change, a lobby, or nothing. Bounded like the lobby's own bytes.</summary>
    public static class LobbyEnvelope
    {
        public static byte[] Change(LobbyEnvelopeKind kind, LobbyChange change) => Make(kind, w => change.Write(w));
        public static byte[] State(LobbyEnvelopeKind kind, LobbyState state) => Make(kind, state.Write);
        public static byte[] Empty(LobbyEnvelopeKind kind) => Make(kind, null);

        static byte[] Make(LobbyEnvelopeKind kind, Action<BinaryWriter> body)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write((byte)kind);
                body?.Invoke(w);
                w.Flush();
                return ms.ToArray();
            }
        }

        /// <summary>Reads a message; false (never throws) when the bytes are malformed or have bytes left over.</summary>
        public static bool TryRead(byte[] data, out LobbyEnvelopeKind kind, out LobbyChange change, out LobbyState state)
        {
            kind = 0;
            change = null;
            state = null;
            if (data == null || data.Length == 0 || data.Length > 512 * 1024) return false;
            try
            {
                using (var r = new BinaryReader(new MemoryStream(data, false)))
                {
                    kind = (LobbyEnvelopeKind)r.ReadByte();
                    switch (kind)
                    {
                        case LobbyEnvelopeKind.Request:
                        case LobbyEnvelopeKind.Applied:
                            change = LobbyChange.Read(r);
                            break;
                        case LobbyEnvelopeKind.Full:
                        case LobbyEnvelopeKind.Start:
                            state = LobbyState.Read(r);
                            break;
                        case LobbyEnvelopeKind.Reopen:
                        case LobbyEnvelopeKind.NeedFull:
                            break;
                        default:
                            return false;
                    }

                    return r.BaseStream.Position == r.BaseStream.Length;
                }
            }
            catch (InvalidDataException)
            {
                return false;
            }
            catch (EndOfStreamException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Runs the lobby on one machine over the session (docs/MULTIPLAYER.md,
    /// "Lobby"): keeps this machine's copy, sends the local player's
    /// requests, and on the coordinator sequences everyone's, follows the
    /// session's roster (joins, leaves, a mesh hand-over) and starts the
    /// game. Pure: call <see cref="Poll"/> once a frame.
    /// </summary>
    public sealed class LobbyController : IDisposable
    {
        readonly ILobbyLink m_Link;
        bool m_WasCoordinator;
        bool m_Disposed;

        /// <summary>This machine's copy, or null until the coordinator sent one.</summary>
        public LobbyState State { get; private set; }

        /// <summary>The coordinator started the game with <see cref="State"/>: assignments are frozen (players may still come and go).</summary>
        public bool Started { get; private set; }

        /// <summary>Why the last change this machine asked for was refused, in English (translate before showing), or null.</summary>
        public string LastError { get; private set; }

        /// <summary>On a dedicated server, seat the first player to come as mayor (<see cref="SeatTheFirstPlayer"/>). On by default.</summary>
        public bool AutoSeat { get; set; } = true;

        /// <summary>On a dedicated server, who gets which office (<c>-osroles</c>, #448); null: the first player to come is mayor. Used only with <see cref="AutoSeat"/>.</summary>
        public DedicatedSeating Seating { get; set; }

        public ILobbyLink Link => m_Link;
        public int LocalPlayer => m_Link.LocalPlayer;
        public bool IsCoordinator => m_Link.Coordinator != LobbyState.NoCoordinator && m_Link.Coordinator == m_Link.LocalPlayer;

        /// <summary>The copy changed (redraw).</summary>
        public event Action Changed;

        /// <summary>The game is starting with this lobby (on every machine, the coordinator's included), once per start; also for a player joining a game in progress. Later copies of a started lobby (players coming and going) raise only <see cref="Changed"/>.</summary>
        public event Action<LobbyState> GameStarting;

        /// <summary>The coordinator went back to the lobby without starting.</summary>
        public event Action Reopened;

        /// <summary>
        /// Runs the lobby over <paramref name="link"/>. The machine that creates
        /// the session passes the new lobby (<see cref="LobbyState.Create"/>);
        /// the others pass null and get the coordinator's.
        /// </summary>
        public LobbyController(ILobbyLink link, LobbyState initial = null, Func<long> clock = null)
        {
            m_Link = link ?? throw new ArgumentNullException(nameof(link));
            State = initial;
            if (clock == null)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                clock = () => watch.ElapsedMilliseconds;
            }

            m_Clock = clock;
            m_Link.Received += OnReceived;
        }

        /// <summary>The coordinator answers peers' <see cref="LobbyEnvelopeKind.NeedFull"/> with its whole lobby at most this often (#498); asks meanwhile wait for the next.</summary>
        public const int FullAnswerEveryMs = 1000;

        readonly Func<long> m_Clock;
        long m_LastFullMs = long.MinValue;
        bool m_FullWanted;

        /// <summary>Sends the whole lobby to everyone (a joiner's copy, a hand-over, an answer to NeedFull).</summary>
        void BroadcastFull()
        {
            m_FullWanted = false;
            m_LastFullMs = m_Clock();
            Broadcast(Started ? LobbyEnvelope.State(LobbyEnvelopeKind.Start, State) : LobbyEnvelope.State(LobbyEnvelopeKind.Full, State));
        }

        /// <summary>Answers a NeedFull heard, unless the last whole lobby went out less than <see cref="FullAnswerEveryMs"/> ago.</summary>
        void AnswerNeedFull()
        {
            if (!m_FullWanted || !IsCoordinator || State == null) return;
            long now = m_Clock();
            if (m_LastFullMs != long.MinValue && now - m_LastFullMs < FullAnswerEveryMs) return;
            BroadcastFull();
        }

        public void Dispose()
        {
            if (m_Disposed) return;
            m_Disposed = true;
            m_Link.Received -= OnReceived;
        }

        /// <summary>
        /// Once a frame. On the coordinator: admits the players the session
        /// knows and the lobby does not, marks the ones it no longer hears as
        /// gone, and after taking over (a mesh hand-over) sends its whole copy.
        /// </summary>
        public void Poll()
        {
            if (m_Disposed) return;
            bool coordinator = IsCoordinator;
            bool tookOver = coordinator && !m_WasCoordinator;
            m_WasCoordinator = coordinator;
            if (!coordinator || State == null) return;

            bool changed = SyncRoster();
            if (changed || tookOver)
            {
                BroadcastFull();
                if (changed) Changed?.Invoke();
            }

            AnswerNeedFull();
        }

        bool SyncRoster()
        {
            bool changed = false;
            int me = m_Link.LocalPlayer;
            var heard = new Dictionary<int, LobbyMember>();
            foreach (LobbyMember m in m_Link.Members)
            {
                if (m == null || m.Number < 0 || m.Number >= LobbyState.MaxPlayers || !m.Connected) continue;
                heard[m.Number] = m;
            }

            // Leaves first, so a coordinator who took over is the lobby's coordinator before it admits anyone.
            foreach (LobbyPlayer p in State.Players.Where(x => x.Connected && x.Number != me && !heard.ContainsKey(x.Number)).ToList())
            {
                changed |= State.Sequence(LobbyChange.Leave(me, p.Number)) == null;
            }

            foreach (LobbyMember m in heard.Values.OrderBy(x => x.Number))
            {
                LobbyPlayer p = State.Player(m.Number);
                if (p == null || !p.Connected)
                {
                    string name = LobbyState.CleanName(m.Name) ?? Translations.T("Player {0}", m.Number + 1);
                    changed |= State.Sequence(LobbyChange.Join(me, m.Number, name)) == null;
                }
            }

            if (AutoSeat && State.DedicatedCoordinator && !Started)
            {
                if (Seating == null)
                {
                    changed |= SeatTheFirstPlayer(me);
                }
                else
                {
                    foreach (LobbyChange c in Seating.Changes(State, me))
                    {
                        changed |= State.Sequence(c) == null;
                    }
                }
            }

            return changed;
        }

        /// <summary>
        /// On a dedicated server nobody can assign roles, so the lobby does: the
        /// lowest-numbered connected player is the mayor of the governed
        /// municipality (a mayor who left before the start makes way for the
        /// next), and everyone else watches until the mayor appoints them in
        /// the game. True when it changed something.
        /// </summary>
        bool SeatTheFirstPlayer(int me)
        {
            bool changed = false;
            int head = State.HeadOf(LobbyState.GovernedMunicipality);
            if (head >= 0 && !(State.Player(head)?.Connected ?? false))
            {
                changed |= State.Sequence(LobbyChange.Unseat(me, head)) == null;
                head = -1;
            }

            if (head < 0)
            {
                LobbyPlayer first = State.Players.FirstOrDefault(p => p.Connected && State.SeatOf(p.Number) == null);
                if (first != null)
                {
                    changed |= State.Sequence(LobbyChange.Seat(me, first.Number, LobbyState.GovernedMunicipality)) == null;
                }
            }

            return changed;
        }

        /// <summary>
        /// Asks for <paramref name="change"/> as the local player (its issuer
        /// is set here). The coordinator applies it at once and sends it to
        /// everyone; another player checks it against their copy and sends it
        /// to the coordinator. Returns why it was refused here, or null.
        /// </summary>
        public string Request(LobbyChange change)
        {
            if (change == null) return LastError = Translations.Mark("That is not a lobby change.");
            if (State == null) return LastError = Translations.Mark("Waiting for the lobby.");
            if (Started && IsAssignment(change.Kind)) return LastError = Translations.Mark("The game has started: assignments can change in the game.");
            change.Issuer = m_Link.LocalPlayer;
            if (change.Kind == LobbyChangeKind.Leave && change.Player != change.Issuer)
            {
                // Others' leaves come from the session's roster only (#498).
                return LastError = Translations.Mark("Only the player or the coordinator can say a player left.");
            }

            if (IsCoordinator)
            {
                string why = State.Sequence(change);
                LastError = why;
                if (why == null)
                {
                    Broadcast(LobbyEnvelope.Change(LobbyEnvelopeKind.Applied, change));
                    Changed?.Invoke();
                }

                return why;
            }

            LastError = State.Check(change);
            if (LastError == null)
            {
                Broadcast(LobbyEnvelope.Change(LobbyEnvelopeKind.Request, change));
            }

            return LastError;
        }

        /// <summary>
        /// The coordinator starts the game: checks the lobby
        /// (<see cref="LobbyState.StartProblems"/>), freezes it and sends it to
        /// everyone, who all raise <see cref="GameStarting"/>. Returns why not, or null.
        /// </summary>
        public string StartGame(Politics.GovernanceDefinition definition = null)
        {
            if (!IsCoordinator) return LastError = Translations.Mark("Only the coordinator starts the game.");
            if (State == null) return LastError = Translations.Mark("Waiting for the lobby.");
            List<string> problems = State.StartProblems(definition);
            if (problems.Count > 0) return LastError = problems[0];
            Started = true;
            LastError = null;
            Broadcast(LobbyEnvelope.State(LobbyEnvelopeKind.Start, State));
            Changed?.Invoke();
            GameStarting?.Invoke(State);
            return null;
        }

        /// <summary>The coordinator goes back to the lobby without starting (it did not choose a game after all).</summary>
        public void Reopen()
        {
            if (!IsCoordinator || !Started) return;
            Started = false;
            Broadcast(LobbyEnvelope.Empty(LobbyEnvelopeKind.Reopen));
            Changed?.Invoke();
            Reopened?.Invoke();
        }

        static bool IsAssignment(LobbyChangeKind kind) =>
            kind == LobbyChangeKind.Seat || kind == LobbyChangeKind.Unseat || kind == LobbyChangeKind.SetFallback || kind == LobbyChangeKind.ListMunicipality || kind == LobbyChangeKind.Ready || kind == LobbyChangeKind.Remove;

        void Broadcast(byte[] data) => m_Link.Send(data);

        // ---- chat (#805): beside the lobby, in the game too; never a command, never saved or hashed ----

        /// <summary>A player may say this many messages at once, then one a second.</summary>
        public const int SayBurst = 5;
        public const int SayPerSecond = 1;

        /// <summary>What one sender may get shown here, a little wider than what an honest one sends (a stalled link delivers in bunches). More is dropped.</summary>
        public const int HearBurst = 10;
        public const int HearPerSecond = 2;

        readonly Net.NetRateBudget m_SayBudget = new Net.NetRateBudget(SayBurst * Net.NetRateBudget.MinCost, SayPerSecond * Net.NetRateBudget.MinCost);
        readonly Dictionary<int, Net.NetRateBudget> m_HearBudgets = new Dictionary<int, Net.NetRateBudget>();

        /// <summary>This session's chat as heard here.</summary>
        public ChatLog Chat { get; } = new ChatLog();

        /// <summary>The ruleset's hierarchy, to name lobby seats in the chat; the screen sets it.</summary>
        public Politics.GovernanceDefinition RoleDefinition { get; set; }

        /// <summary>The local player says <paramref name="text"/> to everyone. Returns why not, in English (translate before showing), or null.</summary>
        public string Say(string text)
        {
            if (m_Disposed || State == null) return Translations.Mark("Waiting for the lobby.");
            int me = m_Link.LocalPlayer;
            if (me < 0 || me >= LobbyState.MaxPlayers) return Translations.Mark("Only players can chat.");
            string clean = ChatText.Clean(text);
            if (clean == null) return Translations.Mark("There is nothing to send.");
            if (!m_SayBudget.TryTake(m_Clock(), 0)) return Translations.Mark("You are sending messages too fast. Wait a moment.");
            AddChat(me, State.Player(me)?.Name, clean, true);
            Broadcast(ChatWire.Write(clean));
            return null;
        }

        // The sender is the connection's player (the session set it), never anything in the bytes.
        void HearChat(int from, byte[] data)
        {
            if (from < 0 || from >= LobbyState.MaxPlayers || from == m_Link.LocalPlayer) return;
            LobbyPlayer player = State?.Player(from);
            LobbyMember member = player != null ? null : m_Link.Members.FirstOrDefault(m => m != null && m.Number == from);
            if (player == null && member == null) return;
            if (!m_HearBudgets.TryGetValue(from, out Net.NetRateBudget budget))
            {
                m_HearBudgets[from] = budget = new Net.NetRateBudget(HearBurst * Net.NetRateBudget.MinCost, HearPerSecond * Net.NetRateBudget.MinCost);
            }

            if (!budget.TryTake(m_Clock(), 0) || !ChatWire.TryRead(data, out string text)) return;
            string clean = ChatText.Clean(text);
            if (clean != null) AddChat(from, player?.Name ?? member.Name, clean, false);
        }

        void AddChat(int from, string name, string text, bool own)
        {
            Politics.GovernanceState government = Started && Politics.GovernanceSession.Current != null ? Politics.GovernanceSession.GovernmentOf(from) : null;
            Chat.Add(new ChatMessage(from,
                ChatText.Clean(name, LobbyState.MaxNameChars) ?? Translations.T("Player {0}", from + 1),
                ChatRoles.Of(from, State, government, RoleDefinition),
                text, own));
        }

        void OnReceived(int from, byte[] data)
        {
            if (!m_Disposed && data != null && data.Length > 0 && data[0] == (byte)LobbyEnvelopeKind.Chat)
            {
                HearChat(from, data);
                return;
            }

            if (m_Disposed || !LobbyEnvelope.TryRead(data, out LobbyEnvelopeKind kind, out LobbyChange change, out LobbyState state))
            {
                return;
            }

            int coordinator = m_Link.Coordinator;
            bool fromCoordinator = coordinator != LobbyState.NoCoordinator && from == coordinator && from != m_Link.LocalPlayer;
            switch (kind)
            {
                case LobbyEnvelopeKind.Request:
                    if (!IsCoordinator || State == null) return;
                    if (Started && IsAssignment(change.Kind)) return;

                    // A player says only that they themselves left: leaves on anyone
                    // else's behalf come from this machine's own roster (SyncRoster),
                    // or player 1 could mark the coordinator gone and run the lobby (#498).
                    if (change.Kind == LobbyChangeKind.Leave && change.Player != from) return;
                    change.Issuer = from;   // who sent it, never what the bytes say
                    if (State.Sequence(change) == null)
                    {
                        Broadcast(LobbyEnvelope.Change(LobbyEnvelopeKind.Applied, change));
                        Changed?.Invoke();
                    }

                    return;

                case LobbyEnvelopeKind.Applied:
                    if (!fromCoordinator) return;
                    if (State == null || State.Apply(change) != null)
                    {
                        // Behind (or ahead): ask for the whole lobby rather than guess.
                        Broadcast(LobbyEnvelope.Empty(LobbyEnvelopeKind.NeedFull));
                        return;
                    }

                    Changed?.Invoke();
                    return;

                case LobbyEnvelopeKind.Full:
                    if (!fromCoordinator) return;
                    State = state;
                    if (Started)
                    {
                        Started = false;
                        Reopened?.Invoke();
                    }

                    Changed?.Invoke();
                    return;

                case LobbyEnvelopeKind.Start:
                    if (!fromCoordinator) return;
                    State = state;
                    bool starting = !Started;
                    Started = true;
                    Changed?.Invoke();
                    if (starting) GameStarting?.Invoke(State);
                    return;

                case LobbyEnvelopeKind.Reopen:
                    if (!fromCoordinator || !Started) return;
                    Started = false;
                    Changed?.Invoke();
                    Reopened?.Invoke();
                    return;

                case LobbyEnvelopeKind.NeedFull:
                    if (!IsCoordinator || State == null) return;
                    m_FullWanted = true;
                    AnswerNeedFull(); // at once, or on a later Poll: never more than once a second (#498)
                    return;
            }
        }
    }
}
