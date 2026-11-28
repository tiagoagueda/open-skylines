using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Net
{
    /// <summary>
    /// The server game (star): clients connect only to the server, which puts
    /// each command into the earliest turn at or after its current turn plus
    /// the input delay, in a canonical order, and sends every turn to every
    /// client. The server is always the coordinator. See docs/MULTIPLAYER.md.
    /// </summary>
    public sealed partial class LockstepSession
    {
        const int MaxPendingPerClient = 4096;

        /// <summary>What one client may have waiting on the server, in command bytes (#504): about ten full turns.</summary>
        internal const long MaxPendingBytesPerClient = 8L * 1024 * 1024;
        const int MaxHeldTurns = 8192;

        internal readonly struct PendingCommand
        {
            public readonly int Issuer;
            public readonly long Sequence;
            public readonly byte[] Bytes;

            public PendingCommand(int issuer, long sequence, byte[] bytes)
            {
                Issuer = issuer;
                Sequence = sequence;
                Bytes = bytes;
            }
        }

        readonly HashSet<int> m_StarMembers = new HashSet<int>();
        readonly HashSet<int> m_EverMembers = new HashSet<int>();
        readonly SortedDictionary<long, TurnMessage> m_HeldTurns = new SortedDictionary<long, TurnMessage>();
        readonly SortedDictionary<long, TurnMessage> m_Sealed = new SortedDictionary<long, TurnMessage>();

        // Each issuer's commands waiting for a turn, in the order they came, and their bytes.
        readonly SortedDictionary<int, Queue<PendingCommand>> m_ServerPending = new SortedDictionary<int, Queue<PendingCommand>>();
        readonly Dictionary<int, long> m_PendingBytes = new Dictionary<int, long>();
        readonly List<NetControl> m_ServerControls = new List<NetControl>();
        readonly Dictionary<int, long> m_LagSince = new Dictionary<int, long>();
        int m_ServerPlayer = NoPlayer;
        long m_NextUnsealed;
        long m_Sequence;

        /// <summary>Star server: how many turns a client may fall behind before the server waits for it.</summary>
        public int MaxLagTurns { get; set; } = 30;

        // ---------------------------------------------------------------- server

        void StarServerAccept(int issuer, byte[] command) => Enqueue(issuer, (byte[])command.Clone());

        void Enqueue(int issuer, byte[] bytes)
        {
            if (!m_ServerPending.TryGetValue(issuer, out Queue<PendingCommand> q))
            {
                q = new Queue<PendingCommand>();
                m_ServerPending[issuer] = q;
            }

            q.Enqueue(new PendingCommand(issuer, m_Sequence++, bytes));
            m_PendingBytes.TryGetValue(issuer, out long had);
            m_PendingBytes[issuer] = had + bytes.Length;
        }

        /// <summary>
        /// Takes one turn's commands from the issuers' queues, round-robin
        /// (#504): one command from each issuer in turn, starting from a
        /// different issuer each turn, until <paramref name="maxCommands"/> or
        /// <paramref name="maxBytes"/>; an issuer whose next command does not
        /// fit any more waits for the next turn. So a client that keeps its
        /// queue full delays only itself. The turn lists them by issuer, then
        /// as they came. Empty queues are removed.
        /// </summary>
        internal static List<PendingCommand> ShareTurn(SortedDictionary<int, Queue<PendingCommand>> pending, long turn, int maxCommands, int maxBytes)
        {
            var taken = new List<PendingCommand>();
            var issuers = new List<int>();
            foreach (KeyValuePair<int, Queue<PendingCommand>> kv in pending)
            {
                if (kv.Value.Count > 0)
                {
                    issuers.Add(kv.Key);
                }
            }

            if (issuers.Count > 0)
            {
                int start = (int)(Math.Abs(turn) % issuers.Count);
                var open = new List<int>(issuers.Count);
                for (int i = 0; i < issuers.Count; i++)
                {
                    open.Add(issuers[(start + i) % issuers.Count]);
                }

                long bytes = 0;
                while (open.Count > 0 && taken.Count < maxCommands)
                {
                    for (int i = 0; i < open.Count && taken.Count < maxCommands;)
                    {
                        Queue<PendingCommand> q = pending[open[i]];
                        if (q.Count == 0 || bytes + q.Peek().Bytes.Length > maxBytes)
                        {
                            open.RemoveAt(i);
                            continue;
                        }

                        PendingCommand p = q.Dequeue();
                        bytes += p.Bytes.Length;
                        taken.Add(p);
                        i++;
                    }
                }
            }

            foreach (int issuer in issuers)
            {
                if (pending[issuer].Count == 0)
                {
                    pending.Remove(issuer);
                }
            }

            taken.Sort((a, b) => a.Issuer != b.Issuer ? a.Issuer.CompareTo(b.Issuer) : a.Sequence.CompareTo(b.Sequence));
            return taken;
        }

        void StarServerHandle(Link l, NetMessage m)
        {
            switch (m.Kind)
            {
                case NetMessageKind.ClientCommands:
                    if (!m_StarMembers.Contains(l.Player))
                    {
                        return; // not playing yet (or any more): ignored
                    }

                    int pending = m_ServerPending.TryGetValue(l.Player, out Queue<PendingCommand> waiting) ? waiting.Count : 0;
                    m_PendingBytes.TryGetValue(l.Player, out long pendingBytes);
                    var batch = (ClientCommandsMessage)m;
                    long batchBytes = 0;
                    foreach (NetCommand c in batch.Commands)
                    {
                        batchBytes += c.Bytes.Length;
                    }

                    if (pending + batch.Commands.Count > MaxPendingPerClient || pendingBytes + batchBytes > MaxPendingBytesPerClient)
                    {
                        throw new NetProtocolException("too many commands waiting");
                    }

                    foreach (NetCommand c in batch.Commands)
                    {
                        // The issuer is whoever sent it, never what the message says.
                        Enqueue(l.Player, c.Bytes);
                    }

                    return;
                case NetMessageKind.Ack:
                    long turn = ((TurnNumberMessage)m).Turn;
                    if (turn >= m_NextUnsealed)
                    {
                        throw new NetProtocolException("acknowledged a turn not sent");
                    }

                    l.AckedTurn = Math.Max(l.AckedTurn, turn);
                    return;
                case NetMessageKind.Ready:
                    if (l.SnapshotSent && !m_StarMembers.Contains(l.Player))
                    {
                        m_StarMembers.Add(l.Player);
                        m_ServerControls.Add(new NetControl(m_EverMembers.Contains(l.Player) ? NetControlKind.Returned : NetControlKind.Joined, l.Player));
                        m_EverMembers.Add(l.Player);
                    }

                    return;
                default:
                    throw new NetProtocolException("unexpected " + m.Kind);
            }
        }

        void StarServerLost(int player)
        {
            m_SnapshotRequests.Remove(player);
            m_LagSince.Remove(player);
            if (m_StarMembers.Remove(player))
            {
                m_ServerControls.Add(new NetControl(NetControlKind.Dropped, player));
            }
        }

        bool StarServerMayEnter(long turn)
        {
            var lagging = new List<int>();
            StarServerLagging(turn, lagging);
            return lagging.Count == 0;
        }

        void StarServerLagging(long turn, List<int> into)
        {
            foreach (Link l in m_Links)
            {
                if (l.Identified && !l.Closed && m_StarMembers.Contains(l.Player) && turn - 1 - l.AckedTurn > MaxLagTurns)
                {
                    into.Add(l.Player);
                }
            }

            into.Sort();
        }

        List<TurnEntry> StarServerRunTurn(long turn)
        {
            if (!StarServerMayEnter(turn))
            {
                return null;
            }

            SealThrough(turn + Settings.InputDelayTurns);
            TurnMessage t = m_Sealed[turn];
            m_Sealed.Remove(turn);
            return EntriesOf(t, true);
        }

        /// <summary>Closes every turn up to <paramref name="last"/> and sends it to every client.</summary>
        void SealThrough(long last)
        {
            while (m_NextUnsealed <= last)
            {
                var t = new TurnMessage { Turn = m_NextUnsealed++ };
                int controls = Math.Min(m_ServerControls.Count, NetLimits.MaxControls);
                t.Controls.AddRange(m_ServerControls.GetRange(0, controls));
                m_ServerControls.RemoveRange(0, controls);

                // A fair share for every issuer (#504), listed by issuer (rules and
                // AI first), then as they came; what did not fit waits for the next turn.
                foreach (PendingCommand p in ShareTurn(m_ServerPending, t.Turn, NetLimits.MaxCommandsPerMessage, NetLimits.MaxCommandBytesPerMessage))
                {
                    t.Commands.Add(new NetCommand(p.Issuer, p.Bytes));
                    long left = m_PendingBytes[p.Issuer] - p.Bytes.Length;
                    if (left > 0)
                    {
                        m_PendingBytes[p.Issuer] = left;
                    }
                    else
                    {
                        m_PendingBytes.Remove(p.Issuer);
                    }
                }

                m_Sealed[t.Turn] = t;
                foreach (Link l in m_Links)
                {
                    if (l.Identified && l.SnapshotSent)
                    {
                        l.Send(t);
                    }
                }
            }
        }

        void StarSendTurnsFrom(long firstTurn, Link l)
        {
            foreach (KeyValuePair<long, TurnMessage> kv in m_Sealed)
            {
                if (kv.Key >= firstTurn)
                {
                    l.Send(kv.Value);
                }
            }

            l.AckedTurn = firstTurn - 1;
        }

        void StarServerDuties()
        {
            var lagging = new List<int>();
            if (CanRunAtAll && IsFirstTickOfTurn(NextTick))
            {
                StarServerLagging(NextTurn, lagging);
            }

            foreach (int p in new List<int>(m_LagSince.Keys))
            {
                if (!lagging.Contains(p))
                {
                    m_LagSince.Remove(p);
                }
            }

            foreach (int p in lagging)
            {
                if (!m_LagSince.TryGetValue(p, out long since))
                {
                    m_LagSince[p] = m_Now;
                }
                else if (m_Now - since > StallDropMs)
                {
                    Link l = LinkOf(p);
                    if (l != null)
                    {
                        l.Send(new LeaveMessage { Reason = NetLeaveReason.Dropped, Text = "too far behind" });
                        CloseLink(l);
                    }

                    StarServerLost(p);
                }
            }
        }

        // ---------------------------------------------------------------- client

        void StarClientHandle(Link l, NetMessage m)
        {
            if (!l.IsServerLink)
            {
                throw new NetProtocolException("a server client talks only to the server");
            }

            switch (m.Kind)
            {
                case NetMessageKind.Turn:
                    var t = (TurnMessage)m;
                    if (m_SnapshotHeader == null || t.Turn < m_SnapshotHeader.FirstTurn)
                    {
                        return;
                    }

                    if (m_HeldTurns.Count >= MaxHeldTurns)
                    {
                        throw new NetProtocolException("too many turns held");
                    }

                    if (!m_HeldTurns.ContainsKey(t.Turn))
                    {
                        m_HeldTurns[t.Turn] = t;
                    }

                    return;
                default:
                    throw new NetProtocolException("unexpected " + m.Kind);
            }
        }

        List<TurnEntry> StarClientRunTurn(long turn)
        {
            if (!m_HeldTurns.TryGetValue(turn, out TurnMessage t))
            {
                return null;
            }

            m_HeldTurns.Remove(turn);
            return EntriesOf(t, false);
        }

        List<TurnEntry> EntriesOf(TurnMessage t, bool server)
        {
            var entries = new List<TurnEntry>();
            var controls = new List<NetControl>(t.Controls);
            controls.Sort((a, b) => a.Player.CompareTo(b.Player));
            foreach (NetControl c in controls)
            {
                TurnEntryKind kind = c.Kind == NetControlKind.Joined ? TurnEntryKind.PlayerJoined : c.Kind == NetControlKind.Returned ? TurnEntryKind.PlayerReturned : TurnEntryKind.PlayerDropped;
                entries.Add(new TurnEntry(kind, c.Player, null));
                if (!server)
                {
                    if (kind == TurnEntryKind.PlayerDropped)
                    {
                        m_StarMembers.Remove(c.Player);
                    }
                    else
                    {
                        m_StarMembers.Add(c.Player);
                        if (c.Player == LocalPlayer && Phase == SessionPhase.CatchingUp)
                        {
                            Phase = SessionPhase.Active;
                        }
                    }
                }
            }

            foreach (NetCommand c in t.Commands)
            {
                entries.Add(new TurnEntry(TurnEntryKind.Command, c.Issuer, c.Bytes));
            }

            return entries;
        }

        void StarClientDuties()
        {
            if (Phase != SessionPhase.Active || m_Queued.Count == 0 || m_Contact == null)
            {
                return;
            }

            while (m_Queued.Count > 0)
            {
                var batch = new ClientCommandsMessage();
                int bytes = 0;
                int taken = 0;
                while (taken < m_Queued.Count && batch.Commands.Count < NetLimits.MaxCommandsPerMessage && bytes + m_Queued[taken].Bytes.Length <= NetLimits.MaxCommandBytesPerMessage)
                {
                    bytes += m_Queued[taken].Bytes.Length;
                    batch.Commands.Add(m_Queued[taken]);
                    taken++;
                }

                m_Queued.RemoveRange(0, taken);
                m_Contact.Send(batch);
            }
        }
    }
}
