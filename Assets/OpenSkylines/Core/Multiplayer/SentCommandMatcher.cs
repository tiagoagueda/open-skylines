using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Multiplayer
{
    /// <summary>
    /// Pairs the commands this machine sent in a multiplayer game with the
    /// copies that came back from the session and were applied (issue #544).
    /// In a session a tool's command object is encoded and sent; every machine,
    /// this one too, applies a decoded copy from the turn, so results the
    /// command writes (a refusal, a cost, a new district's id) land on the copy.
    ///
    /// Sent commands are tracked with their wire bytes. An applied command of
    /// this machine's player is matched to the oldest tracked one of the same
    /// type with the same bytes (results are not sent, so a copy has its
    /// original's bytes); one with no such twin (another tool's, not tracked)
    /// matches nothing. A command applied by reference (sent while the game
    /// was still local) matches itself. Older
    /// commands of the same type that were passed over never made it into a
    /// turn (they could not be encoded or sent), since one player's commands
    /// apply in the order they were sent: they are dropped.
    ///
    /// Pure and main-thread only; Commands' SentCommands wires it to the game.
    /// </summary>
    public sealed class SentCommandMatcher
    {
        /// <summary>At most this many commands wait at once; the oldest goes when another comes.</summary>
        public const int MaxWaiting = 64;

        readonly struct Waiting
        {
            public readonly object Command;
            public readonly byte[] Bytes;

            public Waiting(object command, byte[] bytes)
            {
                Command = command;
                Bytes = bytes;
            }
        }

        readonly List<Waiting> m_Waiting = new List<Waiting>();

        public int WaitingCount => m_Waiting.Count;

        /// <summary>Starts waiting for <paramref name="sent"/>, whose wire bytes are <paramref name="bytes"/> (null when unknown).</summary>
        public void Track(object sent, byte[] bytes)
        {
            if (sent == null)
            {
                throw new ArgumentNullException(nameof(sent));
            }

            if (m_Waiting.Count >= MaxWaiting)
            {
                m_Waiting.RemoveAt(0);
            }

            m_Waiting.Add(new Waiting(sent, bytes));
        }

        /// <summary>True when a command of <paramref name="type"/> is waiting: only then is the applied copy worth encoding.</summary>
        public bool Waits(Type type)
        {
            foreach (Waiting w in m_Waiting)
            {
                if (w.Command.GetType() == type)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// The tracked command <paramref name="applied"/> answers, or null;
        /// <paramref name="bytesOf"/> gives the applied command's wire bytes
        /// (null when it cannot be encoded) and is called at most once.
        /// </summary>
        public object Match(object applied, Func<object, byte[]> bytesOf)
        {
            if (applied == null)
            {
                return null;
            }

            for (int i = 0; i < m_Waiting.Count; i++)
            {
                if (ReferenceEquals(m_Waiting[i].Command, applied))
                {
                    m_Waiting.RemoveAt(i);
                    return applied;
                }
            }

            Type type = applied.GetType();
            int exact = -1;
            byte[] bytes = null;
            bool encoded = false;
            for (int i = 0; i < m_Waiting.Count; i++)
            {
                Waiting w = m_Waiting[i];
                if (w.Command.GetType() != type)
                {
                    continue;
                }

                if (!encoded)
                {
                    bytes = bytesOf?.Invoke(applied);
                    encoded = true;
                }

                if (bytes != null && w.Bytes != null && Same(bytes, w.Bytes))
                {
                    exact = i;
                    break;
                }
            }

            int at = exact;
            if (at < 0)
            {
                return null;
            }

            object sent = m_Waiting[at].Command;

            // Same-type commands sent before this one never reached a turn.
            for (int i = at; i >= 0; i--)
            {
                if (m_Waiting[i].Command.GetType() == type)
                {
                    m_Waiting.RemoveAt(i);
                }
            }

            return sent;
        }

        public void Clear() => m_Waiting.Clear();

        static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length)
            {
                return false;
            }

            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                {
                    return false;
                }
            }

            return true;
        }
    }
}
