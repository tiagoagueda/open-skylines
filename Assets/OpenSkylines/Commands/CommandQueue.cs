using System.Collections.Generic;
using OpenSkylines.Core.Politics;
using UnityEngine;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Where tools and UI hand player actions to the simulation. Main thread only.
    /// Every applied command is also kept in <see cref="History"/> with its tick,
    /// which is the seed of replays and save-game command logs.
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

        static readonly Queue<(ISimCommand command, int issuer)> s_Pending = new Queue<(ISimCommand, int)>();
        static readonly List<Entry> s_History = new List<Entry>();

        public static int PendingCount => s_Pending.Count;
        public static IReadOnlyList<Entry> History => s_History;

        /// <summary>Queues an action of the player on this machine.</summary>
        public static void Enqueue(ISimCommand command) => Enqueue(command, GovernanceSession.LocalPlayer);

        /// <summary>Queues an action of <paramref name="issuer"/>.</summary>
        public static void Enqueue(ISimCommand command, int issuer)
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

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Clear();
    }
}
