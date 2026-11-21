using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// A change to who holds which office. The rules of the hierarchy
    /// (who appoints, who may dismiss, what can be delegated) are checked by
    /// <see cref="GovernanceState"/> against the issuer. When the office
    /// needs a vote, the change becomes a proposal and an approved copy is
    /// applied once politics enacts it. Does nothing before the government starts.
    /// </summary>
    public abstract class GovernanceCommand : ISimCommand, IIssuedCommand
    {
        public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        /// <summary>Politics already approved it.</summary>
        public bool Approved { get; protected set; }

        /// <summary>Why it was refused (English), or null.</summary>
        public string Error { get; private set; }

        public void Apply(EntityManager em, ulong tick)
        {
            GovernanceState state = GovernanceSession.Current;
            if (state == null)
            {
                return;
            }

            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            long now = q.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
            state.NowMs = now;
            GovernanceResult result = Act(state, Approved);
            if (result.Outcome == GovernanceOutcome.NeedsVote)
            {
                result = PutToVote(state, result.DecisionKind);
            }

            if (result.Outcome == GovernanceOutcome.Refused)
            {
                Error = result.Reason;
                if (Issuer == GovernanceSession.LocalPlayer)
                {
                    NotificationFeed.Post(now, NotificationArea.Politics, Importance.Info, Translations.T("Not done"), Translations.T(result.Reason), null, "politics");
                }
            }
        }

        GovernanceResult PutToVote(GovernanceState state, string kind)
        {
            PoliticsWorld w = PoliticsSession.Current;
            GovernanceCommand approved = ApprovedCopy();
            approved.Issuer = Issuer;
            approved.Approved = true;
            var request = new ProposalRequest
            {
                Kind = kind,
                Title = kind == GovernanceDecisions.Dismissal ? "Remove the holder of {0}" : "Fill the office of {0}",
                TitleArgs = new object[] { state.Definition.Office(OfficeId)?.Name ?? OfficeId },
                SponsorParty = w?.PlayerPartyId ?? -1,
                Payload = approved,
            };

            // No vote needed after all (the ruleset leaves the kind to the mayor): do it now.
            return PoliticsSession.Gate(request, out _) ? Act(state, true) : GovernanceResult.Done;
        }

        public abstract string OfficeId { get; }

        protected abstract GovernanceResult Act(GovernanceState state, bool approved);

        protected abstract GovernanceCommand ApprovedCopy();
    }

    /// <summary>Puts a player (or the AI) in an appointed office, with what is delegated to them.</summary>
    public sealed class AppointCommand : GovernanceCommand
    {
        public readonly string Office;
        public readonly int Target;
        public readonly string[] Delegated;

        public AppointCommand(string office, int target, IEnumerable<string> delegated = null)
        {
            Office = office;
            Target = target;
            Delegated = (delegated ?? Enumerable.Empty<string>()).ToArray();
        }

        public override string OfficeId => Office;

        protected override GovernanceResult Act(GovernanceState state, bool approved) => state.Appoint(Issuer, Office, Target, Delegated, approved);

        protected override GovernanceCommand ApprovedCopy() => new AppointCommand(Office, Target, Delegated);
    }

    /// <summary>Removes a holder from an office. They stay in the game: they can run in the next election.</summary>
    public sealed class DismissCommand : GovernanceCommand
    {
        public readonly string Office;
        public readonly int Target;

        public DismissCommand(string office, int target)
        {
            Office = office;
            Target = target;
        }

        public override string OfficeId => Office;

        protected override GovernanceResult Act(GovernanceState state, bool approved) => state.Dismiss(Issuer, Office, Target, approved);

        protected override GovernanceCommand ApprovedCopy() => new DismissCommand(Office, Target);
    }

    /// <summary>The issuer leaves an appointed office.</summary>
    public sealed class ResignCommand : GovernanceCommand
    {
        public readonly string Office;

        public ResignCommand(string office) => Office = office;

        public override string OfficeId => Office;

        protected override GovernanceResult Act(GovernanceState state, bool approved) => state.Resign(Issuer, Office);

        protected override GovernanceCommand ApprovedCopy() => new ResignCommand(Office);
    }

    /// <summary>The appointer changes what a holder may do (gives or takes back a pelouro, a délégation).</summary>
    public sealed class DelegateCommand : GovernanceCommand
    {
        public readonly string Office;
        public readonly int Target;
        public readonly string[] Grants;

        public DelegateCommand(string office, int target, IEnumerable<string> grants)
        {
            Office = office;
            Target = target;
            Grants = (grants ?? Enumerable.Empty<string>()).ToArray();
        }

        public override string OfficeId => Office;

        protected override GovernanceResult Act(GovernanceState state, bool approved) => state.Delegate(Issuer, Office, Target, Grants);

        protected override GovernanceCommand ApprovedCopy() => new DelegateCommand(Office, Target, Grants);
    }
}

namespace OpenSkylines.Commands
{
    /// <summary>
    /// The host moves a player into an office outside the rules, to try a
    /// role's tools (dev console <c>role</c>). Needs <c>game.roles</c>.
    /// </summary>
    public sealed class TakeOfficeCommand : ISimCommand, IGovernedCommand
    {
        public readonly string Office;
        public readonly int Player;

        public TakeOfficeCommand(string office, int player)
        {
            Office = office;
            Player = player;
        }

        public string Permission => Permissions.GameRoles;

        public void Apply(EntityManager em, ulong tick)
        {
            GovernanceState state = GovernanceSession.Current;
            OfficeDefinition o = state?.Definition.Office(Office);
            if (o == null || o.Filling == OfficeFilling.ExOfficio)
            {
                return;
            }

            state.TakeOffice(Player, Office);
        }
    }
}
