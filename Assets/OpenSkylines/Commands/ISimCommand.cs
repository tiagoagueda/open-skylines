using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// One player action (place road, zone, bulldoze, set tax...). Tools never
    /// change simulation state directly: they build a command and enqueue it, and
    /// the simulation applies it at the start of the next tick.
    ///
    /// Commands must be deterministic: given the same world state they must make
    /// the same change. That is what makes undo, replays and lockstep possible.
    /// </summary>
    public interface ISimCommand
    {
        /// <summary>Applies the command. Called on the main thread at a tick boundary.</summary>
        void Apply(EntityManager entityManager, ulong tick);
    }
}
