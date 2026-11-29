using OpenSkylines.Simulation;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// The shared pace of a multiplayer game: paused or running, and at what
    /// speed (docs/MULTIPLAYER.md, "Pace"). The speed button and keys ask for
    /// it in a session (<see cref="GameSpeed.RequestPace"/>); it applies at
    /// the same tick on every machine, and from the next tick on the game runs
    /// (or waits) at that pace everywhere. Only the host's office may set it
    /// (<c>game.pace</c>). Outside a session, and in a second world (a replay),
    /// it changes nothing.
    /// </summary>
    public sealed class SetGameSpeedCommand : ISimCommand
    {
        public readonly bool Paused;

        /// <summary>The tick-rate multiplier (one of <see cref="GameSpeed.Steps"/>; up to <see cref="GameSpeed.MaxMultiplier"/>).</summary>
        public readonly int Multiplier;

        public SetGameSpeedCommand(bool paused, int multiplier)
        {
            Paused = paused;
            Multiplier = multiplier;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (GameSpeed.Shared && entityManager.World == World.DefaultGameObjectInjectionWorld)
            {
                GameSpeed.ApplyShared(Paused, Multiplier);
            }
        }
    }
}
