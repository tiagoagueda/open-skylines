using OpenSkylines.Core;
using OpenSkylines.Core.Politics;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// A change to who takes part in a live game (issue #376,
    /// docs/MULTIPLAYER.md "AI cover"). Issued by the rules only, never sent
    /// over the network: when the lockstep session's turn for a tick carries
    /// its own <c>PlayerDropped(P)</c> or <c>PlayerReturned(P)</c> entry,
    /// every machine enqueues this command with
    /// <see cref="CommandQueue.EnqueueFromRules"/> for that tick, so all
    /// apply it at the same tick. A copy issued by a player (any command
    /// decoded from the network carries its sender) is refused. The payload is
    /// one plain field, <see cref="Player"/>; <see cref="Issuer"/> is set by
    /// <see cref="ApplyCommandsSystem"/> and is not part of it.
    /// </summary>
    public abstract class PlayerPresenceCommand : ISimCommand, IIssuedCommand
    {
        /// <summary>The player who dropped out or returned (a player number, 0 and up).</summary>
        public readonly int Player;

        /// <summary>Who issued it; anything but <see cref="GovernanceActors.Rules"/> is refused.</summary>
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.Rules;

        /// <summary>True once it changed the government (false: refused, or nothing to change).</summary>
        public bool Changed { get; private set; }

        protected PlayerPresenceCommand(int player) => Player = player;

        public void Apply(EntityManager em, ulong tick)
        {
            GovernanceState state = GovernanceSession.GovernmentOf(Player);   // the player's municipality's (issue #442)
            if (state == null || Issuer != GovernanceActors.Rules || !GovernanceActors.IsHuman(Player))
            {
                return;
            }

            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            if (q.TryGetSingleton(out SimClock clock))
            {
                state.NowMs = clock.CalendarMs;
            }

            Changed = Act(state);
        }

        protected abstract bool Act(GovernanceState state);
    }

    /// <summary>
    /// <see cref="Player"/> dropped out: the game runs every office they hold
    /// (and the vacant ones they ran as appointer) until they return, the AI
    /// mayor their municipality if they are its head (<see cref="GovernanceState.Drop"/>).
    /// They keep their offices; their commands still in flight are refused.
    /// </summary>
    public sealed class PlayerDroppedCommand : PlayerPresenceCommand
    {
        public PlayerDroppedCommand(int player) : base(player)
        {
        }

        protected override bool Act(GovernanceState state) => state.Drop(Player);
    }

    /// <summary><see cref="Player"/> is back and takes their offices back from the game (<see cref="GovernanceState.Return"/>).</summary>
    public sealed class PlayerReturnedCommand : PlayerPresenceCommand
    {
        public PlayerReturnedCommand(int player) : base(player)
        {
        }

        protected override bool Act(GovernanceState state) => state.Return(Player);
    }
}
