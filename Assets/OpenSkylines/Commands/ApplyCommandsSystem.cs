using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Simulation;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Drains <see cref="CommandQueue"/> at the start of each tick and applies the
    /// commands in the order they were enqueued. A command whose issuer's office
    /// does not allow it (<see cref="CommandPermissions"/>,
    /// <see cref="GovernanceSession"/>) is refused and posted to the timeline.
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

            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            ulong tick = clock.Tick;
            while (CommandQueue.TryDequeue(out ISimCommand command, out int issuer))
            {
                if (command is IIssuedCommand issued && issuer != GovernanceActors.Rules)
                {
                    // Rules-issued copies (approved by politics) keep the player who asked.
                    issued.Issuer = issuer;
                }

                string permission = null;
                foreach (string needed in CommandPermissions.AllFor(command, EntityManager))
                {
                    if (!GovernanceSession.Allows(issuer, needed))
                    {
                        permission = needed;
                        break;
                    }
                }

                if (permission != null)
                {
                    if (issuer == GovernanceSession.LocalPlayer)
                    {
                        NotificationFeed.Post(clock.CalendarMs, NotificationArea.Politics, Importance.Info,
                            Translations.T("Not your office's to do"), GovernanceText.Missing(permission), null, "politics");
                    }

                    continue;
                }

                command.Apply(EntityManager, tick);
                CommandQueue.Record(tick, command, issuer);
            }
        }
    }
}
