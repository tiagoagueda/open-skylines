using System.Collections.Generic;
using System.IO;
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
    public abstract class GovernanceCommand : ISimCommand, IIssuedCommand, IProposalPayload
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

        // The approved copy put to the vote is kept in saved games while its proposal is open.
        public abstract string PayloadId { get; }

        public void WritePayload(BinaryWriter o)
        {
            WriteFields(o);
            o.Write(Issuer);
            o.Write(Approved);
        }

        /// <summary>The command's own fields, read back by its <see cref="ProposalPayloadReaderAttribute"/> reader before <see cref="ReadIssued"/>.</summary>
        protected abstract void WriteFields(BinaryWriter o);

        /// <summary>Reads the issuer and approval <see cref="WritePayload"/> wrote after the fields.</summary>
        protected static GovernanceCommand ReadIssued(BinaryReader i, GovernanceCommand command)
        {
            command.Issuer = i.ReadInt32();
            command.Approved = i.ReadBoolean();
            return command;
        }

        protected static void WriteStrings(BinaryWriter o, string[] values)
        {
            o.Write(values.Length);
            foreach (string v in values) o.Write(v ?? string.Empty);
        }

        protected static string[] ReadStrings(BinaryReader i)
        {
            var values = new string[i.ReadInt32()];
            for (int k = 0; k < values.Length; k++) values[k] = i.ReadString();
            return values;
        }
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

        public override string PayloadId => "governance.appoint";

        protected override void WriteFields(BinaryWriter o)
        {
            o.Write(Office);
            o.Write(Target);
            WriteStrings(o, Delegated);
        }

        [ProposalPayloadReader("governance.appoint")]
        static GovernanceCommand ReadPayload(BinaryReader i) => ReadIssued(i, new AppointCommand(i.ReadString(), i.ReadInt32(), ReadStrings(i)));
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

        public override string PayloadId => "governance.dismiss";

        protected override void WriteFields(BinaryWriter o)
        {
            o.Write(Office);
            o.Write(Target);
        }

        [ProposalPayloadReader("governance.dismiss")]
        static GovernanceCommand ReadPayload(BinaryReader i) => ReadIssued(i, new DismissCommand(i.ReadString(), i.ReadInt32()));
    }

    /// <summary>The issuer leaves an appointed office.</summary>
    public sealed class ResignCommand : GovernanceCommand
    {
        public readonly string Office;

        public ResignCommand(string office) => Office = office;

        public override string OfficeId => Office;

        protected override GovernanceResult Act(GovernanceState state, bool approved) => state.Resign(Issuer, Office);

        protected override GovernanceCommand ApprovedCopy() => new ResignCommand(Office);

        public override string PayloadId => "governance.resign";

        protected override void WriteFields(BinaryWriter o) => o.Write(Office);

        [ProposalPayloadReader("governance.resign")]
        static GovernanceCommand ReadPayload(BinaryReader i) => ReadIssued(i, new ResignCommand(i.ReadString()));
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

        public override string PayloadId => "governance.delegate";

        protected override void WriteFields(BinaryWriter o)
        {
            o.Write(Office);
            o.Write(Target);
            WriteStrings(o, Grants);
        }

        [ProposalPayloadReader("governance.delegate")]
        static GovernanceCommand ReadPayload(BinaryReader i) => ReadIssued(i, new DelegateCommand(i.ReadString(), i.ReadInt32(), ReadStrings(i)));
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
