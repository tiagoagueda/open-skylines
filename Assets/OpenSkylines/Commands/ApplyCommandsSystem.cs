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
                GovernanceState own = GovernanceSession.GovernmentOf(issuer);   // their municipality's (issue #442); Current in single player
                if (own != null && own.IsDropped(issuer))
                {
                    continue;
                }

                if (command is IIssuedCommand issued && issuer != GovernanceActors.Rules)
                {
                    // Rules-issued copies (approved by politics) keep the player who asked.
                    issued.Issuer = issuer;
                }

                // Out of its own bounds (issue #500: a peer's bytes run no constructor), or a cheat,
                // demo or scenario command from a player who may not give it (issue #501): refused.
                string outOfBounds = CommandLimits.Problem(command);
                if (outOfBounds != null || !CommandPermissions.MayChangeRules(command, issuer))
                {
                    if (outOfBounds != null)
                    {
                        UnityEngine.Debug.LogWarning($"OpenSkylines: {command.GetType().Name} of player {issuer} refused at tick {tick}: {outOfBounds}.");
                    }
                    else if (issuer == GovernanceSession.LocalPlayer)
                    {
                        NotificationFeed.Post(clock.CalendarMs, NotificationArea.Politics, Importance.Info, Translations.T("Not your office's to do"),
                            Translations.T("Cheats, demos and the scenario's own events need the cheat turned on, or the host."), null, "politics");
                        SentCommands.Tell(Translations.T("Cheats, demos and the scenario's own events need the cheat turned on, or the host."));
                    }

                    Applied?.Invoke(command, issuer, false);
                    continue;
                }

                // Checked where the command acts: a territorial office (a parish president) only in its district (issue #327).
                string permission = null;
                string refusal = null;
                System.Collections.Generic.IReadOnlyList<int> places = null;
                if (GovernanceSession.HasNeighbourGovernments && issuer != GovernanceActors.Rules)
                {
                    // Neighbours with governments of their own (issue #442): checked against the government of the municipality acted on;
                    // a command done for a neighbour (the game's, never a player's) is checked as the command it carries, there.
                    var wrapped = command as InMunicipalityCommand;
                    if (wrapped != null && GovernanceActors.IsHuman(issuer))
                    {
                        Applied?.Invoke(command, issuer, false);
                        continue;
                    }

                    ISimCommand inner = wrapped?.Inner ?? command;
                    var needs = new System.Collections.Generic.List<string>(CommandPermissions.AllFor(inner, EntityManager));
                    MunicipalRefusal why = needs.Count == 0
                        ? MunicipalRefusal.None
                        : MunicipalChecks.Check(issuer, needs, CommandPermissions.MunicipalPlacesOf(inner, EntityManager), out permission,
                            wrapped != null ? wrapped.Municipality : (byte)0, NeighbourCommands.WorksInNeighbour(inner));
                    if (why != MunicipalRefusal.None)
                    {
                        refusal = MunicipalChecks.Explain(why, permission);
                    }
                }
                else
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
                        string why = refusal ?? (GovernanceSession.Allows(issuer, permission)
                            ? GovernanceText.OutsideTerritory(permission)
                            : GovernanceText.Missing(permission));
                        NotificationFeed.Post(clock.CalendarMs, NotificationArea.Politics, Importance.Info,
                            Translations.T("Not your office's to do"), why, null, "politics");
                        SentCommands.Tell(why);   // by the pointer too (issue #632)
                    }

                    Applied?.Invoke(command, issuer, false);
                    continue;
                }

                // A command that throws is logged and passed over, so the rest of the tick's commands still apply (issue #500).
                // Every machine applies the same command to the same state, so all of them stop at the same point.
                try
                {
                    // A neighbour's player's command is paid from its budget and put to its assembly (issue #442); nothing changes in single player.
                    using (GovernanceSession.EnterMunicipality(GovernanceSession.MunicipalityOf(issuer)))
                    {
                        command.Apply(EntityManager, tick);
                    }
                }
                catch (System.Exception e)
                {
                    UnityEngine.Debug.LogError($"OpenSkylines: {command.GetType().Name} of player {issuer} failed at tick {tick}; the tick goes on without it.");
                    UnityEngine.Debug.LogException(e);
                    Applied?.Invoke(command, issuer, false);
                    continue;
                }

                CommandQueue.Record(tick, command, issuer);
                Applied?.Invoke(command, issuer, true);
            }
        }

        /// <summary>
        /// After each command: the command applied (in a multiplayer game, the
        /// copy decoded from the turn), its issuer, and true when it applied,
        /// false when its issuer's office refused it. For the UI to read results
        /// (<see cref="SentCommands"/>, issue #544); main thread, never changes
        /// the simulation.
        /// </summary>
        public static event System.Action<ISimCommand, int, bool> Applied;
    }
}
