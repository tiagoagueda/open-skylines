using System.Collections.Generic;
using UnityEngine;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Where tools and UI hand player actions to the simulation. Main thread only.
    /// Every applied command is also kept in <see cref="History"/> with its tick,
    /// which is the seed of replays and save-game command logs.
    /// </summary>
    public static class CommandQueue
    {
        public readonly struct Entry
        {
            public readonly ulong Tick;
            public readonly ISimCommand Command;

            public Entry(ulong tick, ISimCommand command)
            {
                Tick = tick;
                Command = command;
            }
        }

        static readonly Queue<ISimCommand> s_Pending = new Queue<ISimCommand>();
        static readonly List<Entry> s_History = new List<Entry>();

        public static int PendingCount => s_Pending.Count;
        public static IReadOnlyList<Entry> History => s_History;

        public static void Enqueue(ISimCommand command)
        {
            if (command == null)
            {
                throw new System.ArgumentNullException(nameof(command));
            }

            s_Pending.Enqueue(command);
        }

        /// <summary>Removes and returns the next pending command, or null when empty.</summary>
        internal static ISimCommand Dequeue() => s_Pending.Count > 0 ? s_Pending.Dequeue() : null;

        internal static void Record(ulong tick, ISimCommand command) => s_History.Add(new Entry(tick, command));

        public static void Clear()
        {
            s_Pending.Clear();
            s_History.Clear();
        }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Clear();
    }
}
