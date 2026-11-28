using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Net
{
    /// <summary>
    /// The serverless mesh: every peer sends its input (possibly empty) for
    /// every turn to every other peer; a turn runs once every member's input
    /// for it is here. The coordinator (lowest-numbered peer heard from) only
    /// admits joiners, schedules their joins in its own input, sends them the
    /// save, and drops peers that went silent. See docs/MULTIPLAYER.md.
    /// </summary>
    public sealed partial class LockstepSession
    {
        /// <summary>Executed turns kept, for joiners and drop rounds.</summary>
        const int KeepTurns = 128;
        const int MaxTurnsAhead = 2048;
        const int MaxHeldTurnsBeforeSnapshot = 8192;

        /// <summary>Input bytes held for one player (or relayed by one link), at most (#495).</summary>
        const long MaxHeldInputBytesPerPlayer = 8L * 1024 * 1024;

        sealed class Member
        {
            /// <summary>The first turn this player's input counts; -1 while their join is not yet run here.</summary>
            public long From = -1;

            /// <summary>The first turn without them (a drop), or <see cref="Forever"/>.</summary>
            public long Until = Forever;
            public bool Returning;
            public string Name = "";

            /// <summary>Their drop arrived before their join ran here.</summary>
            public bool PendingCut => From < 0 && Until != Forever;
        }

        sealed class DropRound
        {
            public int Player;
            public uint Id;
            public long StartMs;
            public readonly HashSet<int> Awaiting = new HashSet<int>();
            public readonly HashSet<int> Responders = new HashSet<int>();
        }

        readonly Dictionary<int, Member> m_Members = new Dictionary<int, Member>();
        readonly SortedDictionary<long, Dictionary<int, InputMessage>> m_Inputs = new SortedDictionary<long, Dictionary<int, InputMessage>>();
        readonly Dictionary<int, long> m_LastRunWith = new Dictionary<int, long>();
        readonly List<NetControl> m_PendingControls = new List<NetControl>();
        readonly List<(Link from, DropRoundMessage query, long atMs)> m_PendingQueries = new List<(Link, DropRoundMessage, long)>();
        readonly List<(Link from, TurnNumberMessage drop, long atMs)> m_PendingDrops = new List<(Link, TurnNumberMessage, long)>();
        readonly Dictionary<int, long> m_WaitingSince = new Dictionary<int, long>();
        readonly Dictionary<int, long> m_HeldInputBytes = new Dictionary<int, long>();
        readonly Dictionary<(Link from, int player, long turn), InputMessage> m_Relayed = new Dictionary<(Link, int, long), InputMessage>();
        readonly Dictionary<Link, long> m_RelayedBytes = new Dictionary<Link, long>();
        bool m_Sending;
        long m_LastSentTurn = -1;
        DropRound m_Round;
        uint m_RoundSequence;
        long m_RoundRetryMs;

        /// <summary>
        /// How long everyone waits for a peer whose network is alive but whose
        /// game sends nothing (hung, not just busy) before the coordinator (a
        /// server: for a client that far behind) drops it: 2 minutes.
        /// </summary>
        public int StallDropMs { get; set; } = 120_000;

        /// <summary>Drop queries and drops waiting for their sender to be this machine's coordinator (tests, #503).</summary>
        internal int PendingDropMessages => m_PendingQueries.Count + m_PendingDrops.Count;

        /// <summary>Input bytes held for <paramref name="player"/> (tests, #495).</summary>
        internal long HeldInputBytes(int player) => m_HeldInputBytes.TryGetValue(player, out long b) ? b : 0;

        bool IsActiveMember(int p) => m_Members.TryGetValue(p, out Member m) && m.From >= 0 && m.Until == Forever;

        bool Required(Member m, long turn) => m.From >= 0 && m.From <= turn && turn < m.Until;

        List<int> SortedMembers()
        {
            var list = new List<int>(m_Members.Keys);
            list.Sort();
            return list;
        }

        bool Hears(int p) => p == LocalPlayer || (LinkOf(p) is Link l && IsAlive(l));

        /// <summary>The lowest-numbered active member this machine hears from, leaving out <paramref name="exclude"/>.</summary>
        int MeshCoordinator(int exclude)
        {
            foreach (int p in SortedMembers())
            {
                if (p != exclude && IsActiveMember(p) && Hears(p))
                {
                    return p;
                }
            }

            // Not yet holding the table (joining): whoever welcomed us.
            return m_Contact != null && m_Contact.IsServerLink ? m_Contact.Player : NoPlayer;
        }

        /// <summary>
        /// The split rule: a group may go on when it holds more than half of
        /// the active members, or exactly half including the lowest-numbered one.
        /// </summary>
        bool Quorum(ICollection<int> voters)
        {
            int active = 0;
            int lowest = int.MaxValue;
            foreach (KeyValuePair<int, Member> kv in m_Members)
            {
                if (IsActiveMember(kv.Key))
                {
                    active++;
                    lowest = Math.Min(lowest, kv.Key);
                }
            }

            int v = 0;
            bool hasLowest = false;
            foreach (int p in voters)
            {
                if (IsActiveMember(p))
                {
                    v++;
                    hasLowest |= p == lowest;
                }
            }

            return 2 * v > active || (2 * v == active && hasLowest);
        }

        bool MeshHasQuorum()
        {
            if (!IsActiveMember(LocalPlayer))
            {
                return true;
            }

            var heard = new List<int>();
            foreach (int p in m_Members.Keys)
            {
                if (IsActiveMember(p) && Hears(p))
                {
                    heard.Add(p);
                }
            }

            return Quorum(heard);
        }

        // ---------------------------------------------------------------- inputs

        void MeshStartSending()
        {
            if (m_Sending)
            {
                return;
            }

            m_Sending = true;
            m_LastSentTurn = (NextTick < m_FirstTurnTick ? TurnOf(m_FirstTurnTick) : NextTurn) - 1;
            MeshEmitInputs();
        }

        /// <summary>The lowest-numbered member whose input <paramref name="turn"/> needs: the one whose joins count.</summary>
        int LowestRequired(long turn)
        {
            int lowest = NoPlayer;
            foreach (KeyValuePair<int, Member> kv in m_Members)
            {
                if (Required(kv.Value, turn) && (lowest == NoPlayer || kv.Key < lowest))
                {
                    lowest = kv.Key;
                }
            }

            return lowest;
        }

        bool LocalCounts(long turn) => m_Members.TryGetValue(LocalPlayer, out Member me) && Required(me, turn);

        /// <summary>Sends this machine's input for every turn up to the current one plus the delay.</summary>
        void MeshEmitInputs()
        {
            if (!m_Sending || Phase == SessionPhase.Ended)
            {
                return;
            }

            long upTo = (NextTick < m_FirstTurnTick ? TurnOf(m_FirstTurnTick) : NextTurn) + Settings.InputDelayTurns;
            while (m_LastSentTurn < upTo)
            {
                long t = ++m_LastSentTurn;
                var input = new InputMessage { Player = LocalPlayer, Turn = t };
                if (LocalCounts(t))
                {
                    int bytes = 0;
                    int taken = 0;
                    while (taken < m_Queued.Count && input.Commands.Count < NetLimits.MaxCommandsPerMessage && bytes + m_Queued[taken].Bytes.Length <= NetLimits.MaxCommandBytesPerMessage)
                    {
                        bytes += m_Queued[taken].Bytes.Length;
                        input.Commands.Add(m_Queued[taken]);
                        taken++;
                    }

                    m_Queued.RemoveRange(0, taken);

                    // Joins count only in the lowest member's input (see MeshRunTurn): keep them till then.
                    while (m_PendingControls.Count > 0 && input.Controls.Count < NetLimits.MaxControls && LowestRequired(t) == LocalPlayer)
                    {
                        input.Controls.Add(m_PendingControls[0]);
                        m_PendingControls.RemoveAt(0);
                    }
                }

                StoreInput(input);
                foreach (Link l in m_Links)
                {
                    if (l.Identified && !l.Closed)
                    {
                        l.Send(input);
                    }
                }
            }
        }

        /// <summary>Keeps the first copy of an input; false when it was already held.</summary>
        bool StoreInput(InputMessage input)
        {
            if (!m_Inputs.TryGetValue(input.Turn, out Dictionary<int, InputMessage> d))
            {
                d = new Dictionary<int, InputMessage>();
                m_Inputs[input.Turn] = d;
            }

            if (d.ContainsKey(input.Player))
            {
                return false;
            }

            d[input.Player] = input;
            m_HeldInputBytes.TryGetValue(input.Player, out long held);
            m_HeldInputBytes[input.Player] = held + InputBytes(input);
            return true;
        }

        /// <summary>Forgets every input of <paramref name="turn"/>.</summary>
        void RemoveInputTurn(long turn)
        {
            if (!m_Inputs.TryGetValue(turn, out Dictionary<int, InputMessage> d))
            {
                return;
            }

            m_Inputs.Remove(turn);
            foreach (KeyValuePair<int, InputMessage> kv in d)
            {
                if (m_HeldInputBytes.TryGetValue(kv.Key, out long held))
                {
                    m_HeldInputBytes[kv.Key] = Math.Max(0, held - InputBytes(kv.Value));
                }
            }
        }

        void OnInput(Link l, InputMessage input)
        {
            if (input.Player < 0 || input.Player == LocalPlayer)
            {
                return;
            }

            bool placed = CanRunAtAll;
            if (placed)
            {
                if (input.Turn < NextTurn - KeepTurns)
                {
                    return;
                }

                if (input.Turn > NextTurn + MaxTurnsAhead)
                {
                    throw new NetProtocolException("input too far ahead");
                }
            }
            else if (m_Inputs.Count > MaxHeldTurnsBeforeSnapshot && !m_Inputs.ContainsKey(input.Turn))
            {
                throw new NetProtocolException("too many turns held");
            }

            if (!MayCarryInputOf(l, input.Player))
            {
                // Nobody sends input as another player (#495): at most a relay, held apart.
                HoldRelayed(l, input);
                return;
            }

            if (m_Inputs.TryGetValue(input.Turn, out Dictionary<int, InputMessage> d) && d.ContainsKey(input.Player))
            {
                return; // the first copy stays
            }

            m_HeldInputBytes.TryGetValue(input.Player, out long held);
            if (held + InputBytes(input) > MaxHeldInputBytesPerPlayer)
            {
                throw new NetProtocolException($"too much input held for player {input.Player}");
            }

            StoreInput(input);
        }

        /// <summary>
        /// Whether link <paramref name="l"/> may bring <paramref name="player"/>'s
        /// input straight into the turns (#495): the player's own; to a joiner,
        /// everyone's from the coordinator that sends it the save; and to the
        /// coordinator during a drop round, the gone player's from those it
        /// asked. The coordinator's relay before a Drop is held apart instead
        /// (<see cref="HoldRelayed"/>).
        /// </summary>
        bool MayCarryInputOf(Link l, int player)
        {
            if (l.Player == player)
            {
                return true;
            }

            if (l.Player < 0)
            {
                return false;
            }

            if (l.IsServerLink && Phase != SessionPhase.Active)
            {
                return true;
            }

            return m_Round != null && m_Round.Player == player && IsCoordinator && m_Round.Awaiting.Contains(l.Player);
        }

        /// <summary>
        /// Another player's input from a peer that is not that player: kept
        /// aside, and taken only if the same link's Drop of that player is
        /// applied (the coordinator relays the gone player's input before its
        /// Drop). Bounded per player.
        /// </summary>
        void HoldRelayed(Link l, InputMessage input)
        {
            var key = (l, input.Player, input.Turn);
            if (m_Relayed.ContainsKey(key) || (CanRunAtAll && input.Turn < NextTurn - KeepTurns))
            {
                return;
            }

            int bytes = InputBytes(input);
            m_RelayedBytes.TryGetValue(l, out long held);
            if (held + bytes > MaxHeldInputBytesPerPlayer)
            {
                return; // more than any coordinator relays: not kept
            }

            m_RelayedBytes[l] = held + bytes;
            m_Relayed[key] = input;
        }

        /// <summary>A Drop of <paramref name="player"/> from <paramref name="from"/> is applied: its relay of their input before <paramref name="cut"/> counts.</summary>
        void TakeRelayed(Link from, int player, long cut)
        {
            if (m_Relayed.Count == 0)
            {
                return;
            }

            var taken = new List<(Link, int, long)>();
            foreach (KeyValuePair<(Link from, int player, long turn), InputMessage> kv in m_Relayed)
            {
                if (kv.Key.from == from && kv.Key.player == player)
                {
                    taken.Add(kv.Key);
                    if (kv.Key.turn < cut)
                    {
                        StoreInput(kv.Value);
                    }
                }
            }

            foreach ((Link, int, long) k in taken)
            {
                ForgetRelayed(k);
            }
        }

        void ForgetRelayed((Link from, int player, long turn) key)
        {
            if (m_Relayed.TryGetValue(key, out InputMessage input))
            {
                m_Relayed.Remove(key);
                if (m_RelayedBytes.TryGetValue(key.from, out long b))
                {
                    b -= InputBytes(input);
                    if (b <= 0)
                    {
                        m_RelayedBytes.Remove(key.from);
                    }
                    else
                    {
                        m_RelayedBytes[key.from] = b;
                    }
                }
            }
        }

        /// <summary>Relayed input of turns already run, or from closed links, is no use any more.</summary>
        void PruneRelayed()
        {
            if (m_Relayed.Count == 0)
            {
                return;
            }

            var old = new List<(Link, int, long)>();
            foreach ((Link from, int player, long turn) k in m_Relayed.Keys)
            {
                if (k.from.Closed || k.turn < NextTurn - KeepTurns)
                {
                    old.Add(k);
                }
            }

            foreach ((Link, int, long) k in old)
            {
                ForgetRelayed(k);
            }
        }

        static int InputBytes(InputMessage input)
        {
            int n = 32 + 8 * input.Controls.Count;
            foreach (NetCommand c in input.Commands)
            {
                n += 8 + c.Bytes.Length;
            }

            return n;
        }

        bool MeshTurnComplete(long turn, List<int> waiting)
        {
            bool complete = true;
            m_Inputs.TryGetValue(turn, out Dictionary<int, InputMessage> held);
            foreach (int p in SortedMembers())
            {
                if (Required(m_Members[p], turn) && (held == null || !held.ContainsKey(p)))
                {
                    complete = false;
                    waiting?.Add(p);
                }
            }

            return complete;
        }

        List<TurnEntry> MeshRunTurn(long turn)
        {
            if (!MeshTurnComplete(turn, null))
            {
                return null;
            }

            var entries = new List<TurnEntry>();
            List<int> players = SortedMembers();
            foreach (int p in players)
            {
                Member m = m_Members[p];
                if (m.From == turn && m.From < m.Until)
                {
                    entries.Add(new TurnEntry(m.Returning ? TurnEntryKind.PlayerReturned : TurnEntryKind.PlayerJoined, p, null));
                }
                else if (m.Until == turn && m.From >= 0 && m.From < turn)
                {
                    entries.Add(new TurnEntry(TurnEntryKind.PlayerDropped, p, null));
                }
            }

            m_Inputs.TryGetValue(turn, out Dictionary<int, InputMessage> held);
            var joins = new List<int>();
            int scheduler = NoPlayer;
            foreach (int p in players)
            {
                if (!Required(m_Members[p], turn))
                {
                    continue;
                }

                // Joins count only from the coordinator's input: the lowest-numbered
                // member of this turn, the same on every machine (#495).
                bool coordinates = scheduler == NoPlayer;
                scheduler = coordinates ? p : scheduler;
                m_LastRunWith[p] = turn;
                InputMessage input = held[p];
                foreach (NetCommand c in input.Commands)
                {
                    // Only the sender's own commands: nobody issues as another player, the rules or the AI.
                    // The same bytes reach everyone, so skipping is deterministic.
                    if (c.Issuer == p)
                    {
                        entries.Add(new TurnEntry(TurnEntryKind.Command, c.Issuer, c.Bytes));
                    }
                }

                foreach (NetControl c in input.Controls)
                {
                    if (c.Kind == NetControlKind.Joined && coordinates)
                    {
                        joins.Add(c.Player);
                    }
                }
            }

            foreach (int j in joins)
            {
                ApplyJoin(j, turn);
            }

            return entries;
        }

        /// <summary>A join the coordinator scheduled in turn <paramref name="turn"/>: the player's input counts from the next turn.</summary>
        void ApplyJoin(int player, long turn)
        {
            if (!m_Members.TryGetValue(player, out Member m))
            {
                m = new Member { Name = m_Roster.TryGetValue(player, out RosterEntry r) ? r.Name : "" };
                m_Members[player] = m;
            }

            if (m.From >= 0 && m.Until == Forever)
            {
                return;
            }

            long from = turn + 1;
            bool pendingCut = m.PendingCut && m.Until >= from;
            m.Returning = m.Returning || (m.From >= 0 && m.From < m.Until);
            m.Until = pendingCut ? m.Until : Forever;
            m.From = from;
            if (player == LocalPlayer && Phase == SessionPhase.CatchingUp)
            {
                Phase = SessionPhase.Active;
            }
        }

        void MeshTurnDone(long turn)
        {
            while (m_Inputs.Count > 0)
            {
                long first = FirstInputTurn();
                if (first >= turn - KeepTurns)
                {
                    break;
                }

                RemoveInputTurn(first);
            }

            PruneRelayed();
            MeshEmitInputs();
        }

        long FirstInputTurn()
        {
            foreach (long k in m_Inputs.Keys)
            {
                return k;
            }

            return long.MaxValue;
        }

        long MaxInputTurn(int player)
        {
            long max = -1;
            foreach (KeyValuePair<long, Dictionary<int, InputMessage>> kv in m_Inputs)
            {
                if (kv.Value.ContainsKey(player))
                {
                    max = Math.Max(max, kv.Key);
                }
            }

            return max;
        }

        void RelayInputsOf(int player, long beforeTurn, Link to)
        {
            foreach (KeyValuePair<long, Dictionary<int, InputMessage>> kv in m_Inputs)
            {
                if (kv.Key < beforeTurn && kv.Value.TryGetValue(player, out InputMessage input))
                {
                    to.Send(input);
                }
            }
        }

        void MeshRelayInputsFrom(long firstTurn, Link to)
        {
            foreach (KeyValuePair<long, Dictionary<int, InputMessage>> kv in m_Inputs)
            {
                if (kv.Key >= firstTurn)
                {
                    foreach (InputMessage input in kv.Value.Values)
                    {
                        to.Send(input);
                    }
                }
            }
        }

        // ---------------------------------------------------------------- the membership table in a save

        void MeshDescribeMembers(List<NetMemberEntry> into)
        {
            foreach (int p in SortedMembers())
            {
                Member m = m_Members[p];
                into.Add(new NetMemberEntry { Player = p, From = m.From, Until = m.Until, Returning = m.Returning, Name = m.Name });
            }
        }

        void MeshLoadMembers(SnapshotBeginMessage header)
        {
            m_Members.Clear();
            foreach (NetMemberEntry e in header.Members)
            {
                m_Members[e.Player] = new Member { From = e.From, Until = e.Until, Returning = e.Returning, Name = NetNames.Clean(e.Name, e.Player) };
            }

            var old = new List<long>();
            foreach (long t in m_Inputs.Keys)
            {
                if (t < header.FirstTurn)
                {
                    old.Add(t);
                }
            }

            foreach (long t in old)
            {
                RemoveInputTurn(t);
            }
        }

        // ---------------------------------------------------------------- joining the mesh

        /// <summary>Welcomed: connect to every other peer of the game.</summary>
        void MeshStartLinking(WelcomeMessage w)
        {
            if (m_Listener == null)
            {
                End(SessionEndReason.ConnectionFailed, "a serverless game needs this machine to accept connections");
                return;
            }

            foreach (NetPeerEntry p in w.Peers)
            {
                if (!p.Dial || p.Player == w.Coordinator || p.Player < 0)
                {
                    continue;
                }

                if (string.IsNullOrEmpty(p.Address))
                {
                    End(SessionEndReason.ConnectionFailed, $"no address for player {p.Player}");
                    return;
                }

                Link l = AddLink(m_Dialer.Dial(p.Address), LinkKind.Player);
                l.Player = p.Player;
                l.Send(new PeerHelloMessage { Player = LocalPlayer, Token = m_Token, ListenPort = m_Listener.Port });
            }
        }

        void MeshOnPeerHello(Link l, PeerHelloMessage ph)
        {
            if (ph.Player < 0 || ph.Player == LocalPlayer || ph.ListenPort < 0 || ph.ListenPort > 65535)
            {
                throw new NetProtocolException("bad peer hello");
            }

            l.WaitingPeerHello = ph;
            l.WaitingSinceMs = m_Now;
            TryAcceptPeer(l);
        }

        /// <summary>A joiner's link: accept it once the coordinator's Admitted with the same token is here.</summary>
        void TryAcceptPeer(Link l)
        {
            PeerHelloMessage ph = l.WaitingPeerHello;
            if (ph == null || !m_Roster.TryGetValue(ph.Player, out RosterEntry r) || !SameBytes(r.Token, ph.Token) || IsActiveMember(ph.Player) && LinkOf(ph.Player) is Link live && IsAlive(live))
            {
                return;
            }

            Link old = LinkOf(ph.Player);
            if (old != null && old != l)
            {
                CloseLink(old);
            }

            l.WaitingPeerHello = null;
            l.Confirmed = true;
            l.Kind = LinkKind.Player;
            l.Player = ph.Player;
            l.ListenPort = ph.ListenPort;
            l.Send(new PeerHelloMessage { Player = LocalPlayer, Token = Array.Empty<byte>(), ListenPort = m_Listener?.Port ?? 0 });

            // Our inputs it may have missed while connecting.
            foreach (Dictionary<int, InputMessage> d in m_Inputs.Values)
            {
                if (d.TryGetValue(LocalPlayer, out InputMessage mine))
                {
                    l.Send(mine);
                }
            }
        }

        /// <summary>The coordinator admitted a joiner on link <paramref name="l"/>; it now waits for Linked.</summary>
        void MeshAdmitted(Link l)
        {
            // Our own inputs, so it can run turns from the save on.
            foreach (Dictionary<int, InputMessage> d in m_Inputs.Values)
            {
                if (d.TryGetValue(LocalPlayer, out InputMessage mine))
                {
                    l.Send(mine);
                }
            }
        }

        void MeshLinkLost(Link l)
        {
            m_SnapshotRequests.Remove(l.Player);
            if (Phase == SessionPhase.Linking || Phase == SessionPhase.AwaitingSnapshot)
            {
                End(SessionEndReason.ConnectionFailed, $"lost the connection to player {l.Player} while joining ({l.Conn.CloseReason})");
            }
        }

        // ---------------------------------------------------------------- messages

        void MeshHandle(Link l, NetMessage m)
        {
            switch (m.Kind)
            {
                case NetMessageKind.Input:
                    OnInput(l, (InputMessage)m);
                    return;
                case NetMessageKind.PeerHello:
                    if (Phase != SessionPhase.Linking || l.Confirmed || ((PeerHelloMessage)m).Player != l.Player)
                    {
                        throw new NetProtocolException("unexpected peer hello");
                    }

                    l.Confirmed = true;
                    return;
                case NetMessageKind.Admitted:
                    var a = (AdmittedMessage)m;
                    if (a.Player < 0 || a.Player == LocalPlayer)
                    {
                        throw new NetProtocolException("bad admission");
                    }

                    // Only the coordinator admits, and never over a player in the game (#496).
                    if (IsCoordinator || l.Player != Coordinator || IsActiveMember(a.Player) || (LinkOf(a.Player) is Link holder && IsAlive(holder)))
                    {
                        return;
                    }

                    m_Roster[a.Player] = new RosterEntry { Player = a.Player, Name = NetNames.Clean(a.Name, a.Player), Address = a.Address, Token = a.Token };
                    return;
                case NetMessageKind.Linked:
                    if (IsCoordinator && !IsActiveMember(l.Player) && !l.SnapshotSent)
                    {
                        RequestSnapshot(l.Player);
                    }

                    return;
                case NetMessageKind.Ready:
                    if (IsCoordinator && !IsActiveMember(l.Player) && !m_PendingControls.Exists(c => c.Player == l.Player))
                    {
                        m_PendingControls.Add(new NetControl(NetControlKind.Joined, l.Player));
                    }

                    return;
                case NetMessageKind.DropQuery:
                    // One waiting query per link and player: a flood replaces, never piles up (#503).
                    var query = (DropRoundMessage)m;
                    m_PendingQueries.RemoveAll(x => x.from == l && x.query.Player == query.Player);
                    m_PendingQueries.Add((l, query, m_Now));
                    AnswerQueries(m_PendingQueries.Count - 1);
                    return;
                case NetMessageKind.DropReport:
                    var report = (DropRoundMessage)m;
                    if (m_Round != null && report.Round == m_Round.Id && report.Player == m_Round.Player && m_Round.Awaiting.Remove(l.Player))
                    {
                        m_Round.Responders.Add(l.Player);
                    }

                    return;
                case NetMessageKind.Drop:
                    var drop = (TurnNumberMessage)m;
                    if (drop.Player < 0)
                    {
                        throw new NetProtocolException("bad drop");
                    }

                    m_PendingDrops.RemoveAll(x => x.from == l && x.drop.Player == drop.Player);
                    m_PendingDrops.Add((l, drop, m_Now));
                    AcceptDrops(m_PendingDrops.Count - 1);
                    return;
                default:
                    throw new NetProtocolException("unexpected " + m.Kind);
            }
        }

        /// <summary>Answers drop queries from whoever is now our coordinator (leaving the player in question out).</summary>
        /// <param name="only">Just that entry (one that just arrived; the rest wait for the next poll, #503), or -1 for all.</param>
        void AnswerQueries(int only = -1)
        {
            for (int i = m_PendingQueries.Count - 1; i >= 0; i--)
            {
                if (only >= 0 && i != only)
                {
                    continue;
                }

                (Link from, DropRoundMessage q, long at) = m_PendingQueries[i];
                if (from.Closed || m_Now - at > Settings.TimeoutMs * 4L)
                {
                    m_PendingQueries.RemoveAt(i);
                    continue;
                }

                if (q.Player != LocalPlayer && MeshCoordinator(Hears(q.Player) ? NoPlayer : q.Player) == from.Player)
                {
                    RelayInputsOf(q.Player, long.MaxValue, from);
                    from.Send(new DropRoundMessage(NetMessageKind.DropReport) { Player = q.Player, Round = q.Round });
                    m_PendingQueries.RemoveAt(i);
                }
            }
        }

        /// <summary>Applies drops from the sender we take for coordinator, leaving the dropped player out.</summary>
        /// <param name="only">Just that entry (one that just arrived; the rest wait for the next poll, #503), or -1 for all.</param>
        void AcceptDrops(int only = -1)
        {
            for (int i = m_PendingDrops.Count - 1; i >= 0; i--)
            {
                if (only >= 0 && i != only)
                {
                    continue;
                }

                (Link from, TurnNumberMessage d, long at) = m_PendingDrops[i];
                if (m_Now - at > Settings.TimeoutMs * 4L)
                {
                    m_PendingDrops.RemoveAt(i);
                    continue;
                }

                // Our own drop too: only from our coordinator (#493).
                if (MeshCoordinator(d.Player) == from.Player)
                {
                    m_PendingDrops.RemoveAt(i);
                    TakeRelayed(from, d.Player, d.Turn);
                    ApplyDrop(d.Player, d.Turn);
                    if (Phase == SessionPhase.Ended)
                    {
                        return;
                    }
                }
            }
        }

        /// <summary>Player <paramref name="player"/>'s input no longer counts from <paramref name="cut"/> on, on every machine.</summary>
        void ApplyDrop(int player, long cut)
        {
            if (player == LocalPlayer)
            {
                End(SessionEndReason.Dropped, $"the others went on without this machine from turn {cut}");
                return;
            }

            if (m_LastRunWith.TryGetValue(player, out long ran) && ran >= cut)
            {
                End(SessionEndReason.Diverged, $"turn {ran} ran here with player {player}, whom the others dropped from turn {cut}");
                return;
            }

            if (!m_Members.TryGetValue(player, out Member m))
            {
                m = new Member { Name = m_Roster.TryGetValue(player, out RosterEntry r) ? r.Name : "" };
                m_Members[player] = m;
            }

            if (m.From >= 0 && m.Until == Forever)
            {
                m.Until = Math.Max(cut, m.From);
            }
            else if (m.From < 0)
            {
                m.Until = cut;
            }

            m_PendingControls.RemoveAll(c => c.Player == player);
            m_SnapshotRequests.Remove(player);
            Link l = LinkOf(player);
            if (l != null)
            {
                l.Send(new LeaveMessage { Reason = NetLeaveReason.Dropped, Text = "dropped" });
                CloseLink(l);
            }
        }

        // ---------------------------------------------------------------- each poll

        void MeshDuties()
        {
            foreach (Link l in m_Links.ToArray())
            {
                if (l.WaitingPeerHello != null)
                {
                    TryAcceptPeer(l);
                    if (l.WaitingPeerHello != null && m_Now - l.WaitingSinceMs > Settings.TimeoutMs * 2L)
                    {
                        Refuse(l, NetRefusal.BadRejoin, "not admitted by the coordinator");
                    }
                }
            }

            if (Phase == SessionPhase.Linking)
            {
                bool all = true;
                foreach (Link l in m_Links)
                {
                    if (l.Identified && !l.IsServerLink && !l.Confirmed)
                    {
                        all = false;
                    }
                }

                if (all)
                {
                    Phase = SessionPhase.AwaitingSnapshot;
                    m_Contact.Send(new SignalMessage(NetMessageKind.Linked));
                }
            }

            AnswerQueries();
            AcceptDrops();
            if (Phase == SessionPhase.Ended)
            {
                return;
            }

            // Joined but not yet active after a while: the coordinator may have changed.
            if (m_ReadySent && !IsActiveMember(LocalPlayer) && m_Now - m_ReadySentMs > Settings.TimeoutMs)
            {
                SendReady();
            }

            // Mesh links are never made again once lost, so a member left with
            // none and without the quorum can only be dropped by the others.
            if (IsActiveMember(LocalPlayer) && !MeshHasQuorum() && !m_Links.Exists(l => l.Identified && !l.Closed))
            {
                End(SessionEndReason.Dropped, "lost contact with the other players");
                return;
            }

            MeshEmitInputs();
            if (IsCoordinator)
            {
                CoordinatorDuties();
            }
        }

        void CoordinatorDuties()
        {
            m_PendingControls.RemoveAll(c => LinkOf(c.Player) == null);
            m_SnapshotRequests.RemoveAll(p => LinkOf(p) == null);

            // Who has kept everyone waiting too long.
            var waiting = new List<int>();
            if (CanRunAtAll)
            {
                MeshTurnComplete(IsFirstTickOfTurn(NextTick) ? NextTurn : NextTurn + 1, waiting);
            }

            foreach (int p in new List<int>(m_WaitingSince.Keys))
            {
                if (!waiting.Contains(p))
                {
                    m_WaitingSince.Remove(p);
                }
            }

            foreach (int p in waiting)
            {
                if (!m_WaitingSince.ContainsKey(p))
                {
                    m_WaitingSince[p] = m_Now;
                }
            }

            if (m_Round == null)
            {
                if (m_Now < m_RoundRetryMs)
                {
                    return;
                }

                foreach (int p in SortedMembers())
                {
                    bool slow = m_WaitingSince.TryGetValue(p, out long since) && m_Now - since > StallDropMs;
                    if (p != LocalPlayer && IsActiveMember(p) && (!Hears(p) || slow))
                    {
                        StartRound(p);
                        break;
                    }
                }
            }

            if (m_Round != null)
            {
                m_Round.Awaiting.RemoveWhere(p => !Hears(p));
                if (m_Round.Awaiting.Count == 0 || m_Now - m_Round.StartMs > Settings.TimeoutMs)
                {
                    FinishRound();
                }
            }
        }

        void StartRound(int player)
        {
            m_Round = new DropRound { Player = player, Id = ++m_RoundSequence, StartMs = m_Now };
            var q = new DropRoundMessage(NetMessageKind.DropQuery) { Player = player, Round = m_Round.Id };
            foreach (int p in SortedMembers())
            {
                if (p != player && p != LocalPlayer && IsActiveMember(p) && Hears(p))
                {
                    m_Round.Awaiting.Add(p);
                    LinkOf(p).Send(q);
                }
            }
        }

        /// <summary>
        /// Every reply is in (their inputs of the gone player came first, on
        /// the same links): drop them from the turn after the last input anyone
        /// holds, if this side has the quorum.
        /// </summary>
        void FinishRound()
        {
            DropRound round = m_Round;
            m_Round = null;
            var voters = new List<int>(round.Responders) { LocalPlayer };
            if (!Quorum(voters))
            {
                m_RoundRetryMs = m_Now + Settings.TimeoutMs;
                return;
            }

            Member m = m_Members[round.Player];
            long cut = Math.Max(MaxInputTurn(round.Player) + 1, m.From);
            var drop = new TurnNumberMessage(NetMessageKind.Drop) { Player = round.Player, Turn = cut };
            foreach (Link l in m_Links)
            {
                if (l.Identified && l.Player != round.Player)
                {
                    RelayInputsOf(round.Player, cut, l);
                    l.Send(drop);
                }
            }

            m_WaitingSince.Remove(round.Player);
            ApplyDrop(round.Player, cut);
        }
    }
}
