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
        const int MaxHeldTurns = 8192;

        readonly struct PendingCommand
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
        readonly List<PendingCommand> m_ServerPending = new List<PendingCommand>();
        readonly List<NetControl> m_ServerControls = new List<NetControl>();
        readonly Dictionary<int, long> m_LagSince = new Dictionary<int, long>();
        int m_ServerPlayer = NoPlayer;
        long m_NextUnsealed;
        long m_Sequence;

        /// <summary>Star server: how many turns a client may fall behind before the server waits for it.</summary>
        public int MaxLagTurns { get; set; } = 30;

        // ---------------------------------------------------------------- server

        void StarServerAccept(int issuer, byte[] command) => m_ServerPending.Add(new PendingCommand(issuer, m_Sequence++, (byte[])command.Clone()));

        void StarServerHandle(Link l, NetMessage m)
        {
            switch (m.Kind)
            {
                case NetMessageKind.ClientCommands:
                    if (!m_StarMembers.Contains(l.Player))
                    {
                        return; // not playing yet (or any more): ignored
                    }

                    int pending = 0;
                    foreach (PendingCommand p in m_ServerPending)
                    {
                        if (p.Issuer == l.Player)
                        {
                            pending++;
                        }
                    }

                    var batch = (ClientCommandsMessage)m;
                    if (pending + batch.Commands.Count > MaxPendingPerClient)
                    {
                        throw new NetProtocolException("too many commands waiting");
                    }

                    foreach (NetCommand c in batch.Commands)
                    {
                        // The issuer is whoever sent it, never what the message says.
                        m_ServerPending.Add(new PendingCommand(l.Player, m_Sequence++, c.Bytes));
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

                // Canonical order: by issuer (rules and AI first), then as they came.
                m_ServerPending.Sort((a, b) => a.Issuer != b.Issuer ? a.Issuer.CompareTo(b.Issuer) : a.Sequence.CompareTo(b.Sequence));
                int bytes = 0;
                int taken = 0;
                while (taken < m_ServerPending.Count && t.Commands.Count < NetLimits.MaxCommandsPerMessage && bytes + m_ServerPending[taken].Bytes.Length <= NetLimits.MaxCommandBytesPerMessage)
                {
                    PendingCommand p = m_ServerPending[taken++];
                    bytes += p.Bytes.Length;
                    t.Commands.Add(new NetCommand(p.Issuer, p.Bytes));
                }

                // What did not fit waits for the next turn.
                m_ServerPending.RemoveRange(0, taken);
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
