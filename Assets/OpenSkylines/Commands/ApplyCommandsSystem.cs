using OpenSkylines.Core;
using OpenSkylines.Simulation;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Drains <see cref="CommandQueue"/> at the start of each tick and applies the
    /// commands in the order they were enqueued.
    /// </summary>
    [UpdateInGroup(typeof(SimTickBeginGroup))]
    public partial class ApplyCommandsSystem : SystemBase
    {
        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            if (CommandQueue.PendingCount == 0)
            {
                return;
            }

            // Commands change structure (create roads, destroy buildings), so make
            // sure no job is still reading or writing component data.
            CompleteDependency();
            EntityManager.CompleteAllTrackedJobs();

            ulong tick = SystemAPI.GetSingleton<SimClock>().Tick;
            ISimCommand command;
            while ((command = CommandQueue.Dequeue()) != null)
            {
                command.Apply(EntityManager, tick);
                CommandQueue.Record(tick, command);
            }
        }
    }
}
