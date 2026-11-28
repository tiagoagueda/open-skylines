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
                // A player who dropped out of a live game acts no more until they return (issue #376):
                // what they still had in flight when the drop was applied is refused, not applied.
                if (GovernanceSession.Current != null && GovernanceSession.Current.IsDropped(issuer))
                {
                    continue;
                }

                if (command is IIssuedCommand issued && issuer != GovernanceActors.Rules)
                {
                    // Rules-issued copies (approved by politics) keep the player who asked.
                    issued.Issuer = issuer;
                }

                // Checked where the command acts: a territorial office (a parish president) only in its district (issue #327).
                string permission = null;
                System.Collections.Generic.IReadOnlyList<int> places = null;
                foreach (string needed in CommandPermissions.AllFor(command, EntityManager))
                {
                    places ??= GovernanceSession.Current == null || issuer == GovernanceActors.Rules
                        ? new[] { GovernedPlace.CityWide }
                        : CommandPermissions.PlacesOf(command, EntityManager);
                    foreach (int place in places)
                    {
                        if (!GovernanceSession.AllowsAt(issuer, needed, place))
                        {
                            permission = needed;
                            break;
                        }
                    }

                    if (permission != null)
                    {
                        break;
                    }
                }

                if (permission != null)
                {
                    if (issuer == GovernanceSession.LocalPlayer)
                    {
                        // Allowed somewhere, not here: a territorial office acting outside its district.
                        string why = GovernanceSession.Allows(issuer, permission)
                            ? GovernanceText.OutsideTerritory(permission)
                            : GovernanceText.Missing(permission);
                        NotificationFeed.Post(clock.CalendarMs, NotificationArea.Politics, Importance.Info,
                            Translations.T("Not your office's to do"), why, null, "politics");
                    }

                    continue;
                }

                command.Apply(EntityManager, tick);
                CommandQueue.Record(tick, command, issuer);
            }
        }
    }
}
