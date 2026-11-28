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
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        /// <summary>Politics already approved it.</summary>
        public bool Approved { get; protected set; }

        /// <summary>Why it was refused (English), or null.</summary>
        public string Error { get; private set; }

        public void Apply(EntityManager em, ulong tick)
        {
            // The issuer's own municipality's government (issue #442): Current in single player.
            GovernanceState state = GovernanceSession.GovernmentOf(Issuer);
            if (state == null)
            {
                return;
            }

            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            long now = q.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
            state.NowMs = now;
            GovernanceResult result = Act(state, Approved);
            // A neighbour's office goes to its own assembly: its politics is the running one while its players' commands apply (issue #442).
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
            var values = new string[global::OpenSkylines.Core.Saving.BoundedRead.Count(i, 1, what: "a list of names")];
            for (int k = 0; k < values.Length; k++) values[k] = i.ReadString();
            return values;
        }
    }

    /// <summary>
    /// Puts a player (or the AI) in an appointed office, with what is
    /// delegated to them. A territorial office (a district manager) is filled
    /// for one district, <see cref="Territory"/> (issue #327).
    /// </summary>
    public sealed class AppointCommand : GovernanceCommand
    {
        public readonly string Office;
        public readonly int Target;
        public readonly string[] Delegated;

        /// <summary>The district a territorial office's new holder serves; 0 for any other office.</summary>
        public readonly byte Territory;

        public AppointCommand(string office, int target, IEnumerable<string> delegated = null, byte territory = 0)
        {
            Office = office;
            Target = target;
            Delegated = (delegated ?? Enumerable.Empty<string>()).ToArray();
            Territory = territory;
        }

        public override string OfficeId => Office;

        protected override GovernanceResult Act(GovernanceState state, bool approved) => state.Appoint(Issuer, Office, Target, Delegated, approved, Territory);

        protected override GovernanceCommand ApprovedCopy() => new AppointCommand(Office, Target, Delegated, Territory);

        // ".2" adds the territory; "governance.appoint" is still read from older saves.
        public override string PayloadId => "governance.appoint.2";

        protected override void WriteFields(BinaryWriter o)
        {
            o.Write(Office);
            o.Write(Target);
            WriteStrings(o, Delegated);
            o.Write(Territory);
        }

        [ProposalPayloadReader("governance.appoint")]
        static GovernanceCommand ReadPayload(BinaryReader i) => ReadIssued(i, new AppointCommand(i.ReadString(), i.ReadInt32(), ReadStrings(i)));

        [ProposalPayloadReader("governance.appoint.2")]
        static GovernanceCommand ReadPayload2(BinaryReader i) => ReadIssued(i, new AppointCommand(i.ReadString(), i.ReadInt32(), ReadStrings(i), i.ReadByte()));
    }

    /// <summary>Removes a holder from an office. They stay in the game: they can run in the next election.</summary>
    public sealed class DismissCommand : GovernanceCommand
    {
        public readonly string Office;
        public readonly int Target;

        /// <summary>For a territorial office: only the seat in this district (0: every seat they hold).</summary>
        public readonly byte Territory;

        public DismissCommand(string office, int target, byte territory = 0)
        {
            Office = office;
            Target = target;
            Territory = territory;
        }

        public override string OfficeId => Office;

        protected override GovernanceResult Act(GovernanceState state, bool approved) => state.Dismiss(Issuer, Office, Target, approved, Territory);

        protected override GovernanceCommand ApprovedCopy() => new DismissCommand(Office, Target, Territory);

        // ".2" adds the territory (issue #327); "governance.dismiss" is still read from older saves.
        public override string PayloadId => "governance.dismiss.2";

        protected override void WriteFields(BinaryWriter o)
        {
            o.Write(Office);
            o.Write(Target);
            o.Write(Territory);
        }

        [ProposalPayloadReader("governance.dismiss")]
        static GovernanceCommand ReadPayload(BinaryReader i) => ReadIssued(i, new DismissCommand(i.ReadString(), i.ReadInt32()));

        [ProposalPayloadReader("governance.dismiss.2")]
        static GovernanceCommand ReadPayload2(BinaryReader i) => ReadIssued(i, new DismissCommand(i.ReadString(), i.ReadInt32(), i.ReadByte()));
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
    /// role's tools (dev console <c>role</c>). Needs <c>game.roles</c>. A
    /// territorial office is taken for district <see cref="Territory"/>.
    /// </summary>
    public sealed class TakeOfficeCommand : ISimCommand, IGovernedCommand
    {
        public readonly string Office;
        public readonly int Player;
        public readonly byte Territory;

        public TakeOfficeCommand(string office, int player, byte territory = 0)
        {
            Office = office;
            Player = player;
            Territory = territory;
        }

        public string Permission => Permissions.GameRoles;

        public void Apply(EntityManager em, ulong tick)
        {
            GovernanceState state = GovernanceSession.GovernmentOf(Player);   // the player's municipality's (issue #442)
            OfficeDefinition o = state?.Definition.Office(Office);
            if (o == null || o.Filling == OfficeFilling.ExOfficio)
            {
                return;
            }

            state.TakeOffice(Player, Office, Territory);
        }
    }
}

namespace OpenSkylines.Commands
{
    /// <summary>
    /// A member's own politics (issue #328): speaking out against the head,
    /// changing party, running against the head. Checked by
    /// <see cref="GovernanceState"/> against the issuer (a person who is not
    /// the head); no office's permission is needed, so they are in
    /// <see cref="CommandPermissions.Ungoverned"/>. What they say is
    /// published in the politics news. Does nothing before the government starts.
    /// </summary>
    public abstract class TeamPoliticsCommand : ISimCommand, IIssuedCommand
    {
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        /// <summary>Why it was refused (English), or null.</summary>
        public string Error { get; private set; }

        public void Apply(EntityManager em, ulong tick)
        {
            GovernanceState state = GovernanceSession.GovernmentOf(Issuer);   // the issuer's municipality's (issue #442)
            if (state == null)
            {
                return;
            }

            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            long now = q.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
            state.NowMs = now;
            GovernanceResult result = Act(state);
            if (result.Outcome == GovernanceOutcome.Refused)
            {
                Error = result.Reason;
                if (Issuer == GovernanceSession.LocalPlayer)
                {
                    NotificationFeed.Post(now, NotificationArea.Politics, Importance.Info, Translations.T("Not done"), Translations.T(result.Reason), null, "politics");
                }
            }
        }

        protected abstract GovernanceResult Act(GovernanceState state);
    }

    /// <summary>The issuer, a member of the team, criticises its head in public: it moves opinion against the governing party.</summary>
    public sealed class SpeakOutCommand : TeamPoliticsCommand
    {
        protected override GovernanceResult Act(GovernanceState state) => state.SpeakOut(Issuer);
    }

    /// <summary>The issuer leaves for another party (and so the team). <see cref="PartyId"/> is a party of the running politics.</summary>
    public sealed class ChangePartyCommand : TeamPoliticsCommand
    {
        public readonly int PartyId;

        public ChangePartyCommand(int partyId) => PartyId = partyId;

        protected override GovernanceResult Act(GovernanceState state)
        {
            PoliticsWorld politics = PoliticsSession.Current;
            if (politics == null || PartyId < 0 || PartyId >= politics.Parties.Count)
            {
                return GovernanceResult.Refused(Translations.Mark("There is no such party"));
            }

            return state.ChangeParty(Issuer, PartyId, politics.PlayerPartyId);
        }
    }

    /// <summary>The issuer stands against the head at the next election (for the party they changed to, if any), leaving the team.</summary>
    public sealed class RunAgainstMayorCommand : TeamPoliticsCommand
    {
        protected override GovernanceResult Act(GovernanceState state) => state.RunAgainstMayor(Issuer);
    }
}
