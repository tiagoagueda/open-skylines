using System.Collections.Generic;
using OpenSkylines.Core.Politics;
using UnityEngine;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Where tools and UI hand player actions to the simulation. Main thread only.
    /// Every applied command is also kept in <see cref="History"/> with its tick,
    /// which is the seed of replays and save-game command logs: the latest
    /// <see cref="HistoryCapacity"/> of them, so a long session does not grow
    /// without end (issue #560); readers follow it with a cursor.
    ///
    /// Each command carries who issued it (a player number, or
    /// <see cref="GovernanceActors.Rules"/> for scripts and decisions politics
    /// already approved), so <see cref="ApplyCommandsSystem"/> can refuse what
    /// the issuer's office does not allow (see <see cref="CommandPermissions"/>).
    /// </summary>
    public static class CommandQueue
    {
        public readonly struct Entry
        {
            public readonly ulong Tick;
            public readonly ISimCommand Command;

            /// <summary>Who issued it: a player number, or <see cref="GovernanceActors.Rules"/>.</summary>
            public readonly int Issuer;

            public Entry(ulong tick, ISimCommand command, int issuer = GovernanceActors.LocalPlayer)
            {
                Tick = tick;
                Command = command;
                Issuer = issuer;
            }
        }

        /// <summary>How many of the latest applied commands <see cref="History"/> keeps (issue #560).</summary>
        public const int HistoryCapacity = 8192;

        /// <summary>
        /// The commands applied since the game began, by their number in that
        /// run: <see cref="Count"/> is how many were ever applied, and only the
        /// latest <see cref="HistoryCapacity"/> are kept, from <see cref="Oldest"/>
        /// on (asking for an older one throws). Readers keep a cursor, read from
        /// <c>Math.Max(cursor, Oldest)</c> up to <see cref="Count"/>, and start
        /// again when <see cref="Count"/> drops below their cursor (a new game
        /// or a load cleared it). Enumerating gives the kept ones, oldest first.
        /// </summary>
        public sealed class CommandHistory : IReadOnlyList<Entry>
        {
            readonly Entry[] m_Ring;
            int m_Count;

            public CommandHistory(int capacity = HistoryCapacity) => m_Ring = new Entry[System.Math.Max(1, capacity)];

            /// <summary>How many commands were applied since the history began (or was cleared).</summary>
            public int Count => m_Count;

            /// <summary>The number of the oldest command still kept.</summary>
            public int Oldest => System.Math.Max(0, m_Count - m_Ring.Length);

            /// <summary>The command numbered <paramref name="index"/>, from <see cref="Oldest"/> to <see cref="Count"/> less one.</summary>
            public Entry this[int index]
            {
                get
                {
                    if (index < Oldest || index >= m_Count)
                    {
                        throw new System.ArgumentOutOfRangeException(nameof(index), $"command {index} is not kept: {Oldest} to {m_Count - 1} are");
                    }

                    return m_Ring[index % m_Ring.Length];
                }
            }

            internal void Add(Entry e)
            {
                if (m_Count == int.MaxValue)
                {
                    Clear(); // two billion commands in one run: start the numbering again, as a load would
                }

                m_Ring[m_Count % m_Ring.Length] = e;
                m_Count++;
            }

            internal void Clear()
            {
                System.Array.Clear(m_Ring, 0, m_Ring.Length);
                m_Count = 0;
            }

            public IEnumerator<Entry> GetEnumerator()
            {
                for (int i = Oldest; i < m_Count; i++)
                {
                    yield return m_Ring[i % m_Ring.Length];
                }
            }

            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }

        static int s_Isolations;
        static Queue<(ISimCommand command, int issuer)> s_Pending = new Queue<(ISimCommand, int)>();
        static CommandHistory s_History = new CommandHistory();

        public static int PendingCount => s_Pending.Count;

        /// <summary>True while a second world (a replay) has the queue to itself (<see cref="Isolate"/>).</summary>
        public static bool IsIsolated => s_Isolations > 0;

        /// <summary>The latest applied commands, numbered from the start of the run (see <see cref="CommandHistory"/>).</summary>
        public static IReadOnlyList<Entry> History => s_History;

        /// <summary>The number of the oldest command <see cref="History"/> still keeps: readers start no earlier.</summary>
        public static int HistoryStart => s_History.Oldest;

        /// <summary>Queues an action of the player on this machine.</summary>
        public static void Enqueue(ISimCommand command) => Enqueue(command, GovernanceSession.LocalPlayer);

        /// <summary>
        /// Set by the multiplayer runtime while a session runs: takes a command
        /// queued outside a simulation tick (a player's action on this
        /// machine) to send it to the others, and returns true; it then
        /// applies on every machine from the session's turn, decoded, never
        /// from this object (docs/MULTIPLAYER.md, "The game loop"). Commands
        /// queued during a tick come from the simulation itself, the same on
        /// every machine, and stay local.
        /// </summary>
        public static System.Func<ISimCommand, int, bool> Outgoing;

        /// <summary>Queues an action of <paramref name="issuer"/>.</summary>
        public static void Enqueue(ISimCommand command, int issuer)
        {
            if (command == null)
            {
                throw new System.ArgumentNullException(nameof(command));
            }

            // A second world (a replay) feeds its own queue: never the session's.
            if (Outgoing != null && s_Isolations == 0 && !OpenSkylines.Simulation.SimTickGate.InTick && Outgoing(command, issuer))
            {
                return;
            }

            s_Pending.Enqueue((command, issuer));
        }

        /// <summary>Queues a command that came out of the multiplayer session's turn, for this tick, with its issuer. The runtime's only.</summary>
        public static void EnqueueFromTurn(ISimCommand command, int issuer)
        {
            if (command == null)
            {
                throw new System.ArgumentNullException(nameof(command));
            }

            s_Pending.Enqueue((command, issuer));
        }

        /// <summary>Queues what the rules do: scripts, scenarios and decisions politics approved. Never refused.</summary>
        public static void EnqueueFromRules(ISimCommand command) => Enqueue(command, GovernanceActors.Rules);

        /// <summary>Removes the next pending command; false when none is left.</summary>
        internal static bool TryDequeue(out ISimCommand command, out int issuer)
        {
            if (s_Pending.Count == 0)
            {
                command = null;
                issuer = GovernanceActors.Rules;
                return false;
            }

            (command, issuer) = s_Pending.Dequeue();
            return true;
        }

        internal static void Record(ulong tick, ISimCommand command, int issuer) => s_History.Add(new Entry(tick, command, issuer));

        public static void Clear()
        {
            s_Pending.Clear();
            s_History.Clear();
        }

        /// <summary>
        /// Sets the game's pending commands and history aside, behind an empty
        /// queue and history, until the returned handle is disposed; then puts
        /// them back and drops whatever was queued or applied meanwhile. For a
        /// second world (the before and after replay, <see cref="DayReplay"/>)
        /// whose <see cref="ApplyCommandsSystem"/> must neither take the
        /// player's commands nor add to the game's history. Main thread only;
        /// handles must be disposed in reverse order.
        /// </summary>
        public static System.IDisposable Isolate()
        {
            var pending = s_Pending;
            var history = s_History;
            s_Pending = new Queue<(ISimCommand, int)>();
            s_History = new CommandHistory();
            s_Isolations++;
            return new Isolation(pending, history);
        }

        sealed class Isolation : System.IDisposable
        {
            Queue<(ISimCommand, int)> m_Pending;
            readonly CommandHistory m_History;

            public Isolation(Queue<(ISimCommand, int)> pending, CommandHistory history)
            {
                m_Pending = pending;
                m_History = history;
            }

            public void Dispose()
            {
                if (m_Pending == null)
                {
                    return;
                }

                s_Pending = m_Pending;
                s_History = m_History;
                m_Pending = null;
                s_Isolations--;
            }
        }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Clear();
            Outgoing = null;
            s_Isolations = 0;
        }
    }
}
