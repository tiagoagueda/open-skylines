using System;
using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Politics
{
    /// <summary>Where a proposal is on its way to a decision.</summary>
    public enum ProposalStage : byte
    {
        /// <summary>Public consultation: residents and petitions have their say.</summary>
        Consultation,

        /// <summary>Waiting for the national government's opinion.</summary>
        StateOpinion,

        /// <summary>On the agenda of an elected body; voted on <see cref="Proposal.StageEndsDay"/>.</summary>
        AwaitingVote,

        /// <summary>A local referendum, held on <see cref="Proposal.StageEndsDay"/>.</summary>
        Referendum,

        /// <summary>For the mayor (or the state) to decide.</summary>
        AwaitingDecision,

        /// <summary>Approved; opponents may still go to court until <see cref="Proposal.StageEndsDay"/>.</summary>
        ChallengeWindow,

        /// <summary>Before a court until <see cref="Proposal.StageEndsDay"/>; nothing happens on the ground meanwhile.</summary>
        InCourt,

        /// <summary>Approved and in force: the decision is carried out.</summary>
        Enacted,

        Rejected,

        /// <summary>A court annulled the approval.</summary>
        StruckDown,

        Withdrawn,
    }

    /// <summary>What happens when a proposal is enacted, for decisions politics itself can carry out (motions, AI mayors).</summary>
    public struct ProposalEffect
    {
        /// <summary>The decision kind (for example "tax_rate"); null when the requesting system carries the proposal out itself.</summary>
        public string Kind;

        /// <summary>What it applies to: a tax id, a promise tag...</summary>
        public string Target;

        /// <summary>The new value: a rate in basis points, an amount in cents.</summary>
        public long Value;
    }

    /// <summary>What a system or the player asks politics to decide.</summary>
    public struct ProposalRequest
    {
        /// <summary>A decision kind from <see cref="Decisions"/> (mods may add their own).</summary>
        public string Kind;

        /// <summary>English, shown to the player, with <c>{0}</c> for <see cref="TitleArgs"/>: "Landfill at {0}".</summary>
        [Localised]
        public string Title;

        public object[] TitleArgs;

        public long CostCents;

        public bool HasLocation;
        public MapPoint Location;

        /// <summary>How far its effects on neighbours reach, in metres (0: not a local matter).</summary>
        public int RadiusM;

        /// <summary>What it does to neighbours, per topic (index by <see cref="Topic"/>), -10 000 to 10 000.</summary>
        public int[] LocalImpactBp;

        /// <summary>What it does for the whole town, per topic.</summary>
        public int[] CityImpactBp;

        /// <summary>Where it pushes the town on the ideology axes.</summary>
        public Ideology Stance;

        /// <summary>The ruleset marks it contested, or the requester knows it will be (a landfill, a big road, a tower in a historic area).</summary>
        public bool Contested;

        public ProposalEffect Effect;

        /// <summary>
        /// Whatever the requester needs back when it is enacted or rejected (for
        /// example the command to apply). Not looked at by politics. Saved games
        /// keep it while the proposal is open when it is an <see cref="IProposalPayload"/>.
        /// </summary>
        public object Payload;

        /// <summary>Who proposes it: a party id, or -1 for the mayor's office.</summary>
        public int SponsorParty;
    }

    /// <summary>
    /// The requests for the player's money and transit decisions, so their
    /// commands go through <see cref="PoliticsSession.Gate"/> the way tax
    /// changes do. Each names its decision kind, so the ruleset's approvals
    /// for that kind (and for the amount, where its tiers go by amount) say
    /// who decides. <paramref name="payload"/> is the command to carry out
    /// once enacted.
    /// </summary>
    public static class PlayerRequests
    {
        /// <summary>Borrowing from a bank: decided by the tier for the amount borrowed. Effect: the amount, and the years in <see cref="ProposalEffect.Target"/>.</summary>
        public static ProposalRequest Loan(int sponsor, long amountCents, int years, object payload)
        {
            var city = new int[Topics.Count];
            city[(int)Topic.Services] = 600;
            city[(int)Topic.Taxes] = -600; // debt is paid back from taxes
            return new ProposalRequest
            {
                Kind = Decisions.Loan,
                Title = "Take out a {1}-year loan of {0}",
                TitleArgs = new object[] { MunicipalBudget.Money(amountCents), years },
                CostCents = amountCents,
                SponsorParty = sponsor,
                Stance = new Ideology(-30, 0, 20, 0),
                CityImpactBp = city,
                Effect = new ProposalEffect { Kind = Decisions.Loan, Target = years.ToString(System.Globalization.CultureInfo.InvariantCulture), Value = amountCents },
                Payload = payload,
            };
        }

        /// <summary>A new amount for a municipal fee. Effect: the fee id and the new amount.</summary>
        public static ProposalRequest Fee(int sponsor, string feeId, string feeName, long nowCents, long cents, object payload)
        {
            bool raise = cents > nowCents;
            var city = new int[Topics.Count];
            city[(int)Topic.Taxes] = raise ? -1_000 : 1_000;
            city[(int)Topic.Services] = raise ? 400 : -400;
            return new ProposalRequest
            {
                Kind = Decisions.Fees,
                Title = raise ? "Raise {0} to {1} a month" : "Cut {0} to {1} a month",
                TitleArgs = new object[] { new LocalText(feeName ?? feeId), MunicipalBudget.Money(cents) },
                SponsorParty = sponsor,
                Stance = new Ideology(raise ? -30 : 30, 0, 0, 0),
                CityImpactBp = city,
                Effect = new ProposalEffect { Kind = Decisions.Fees, Target = feeId, Value = cents },
                Payload = payload,
            };
        }

        /// <summary>
        /// A new transit line from a depot. It has no <see cref="ProposalRequest.Effect"/>:
        /// the line is only in <paramref name="payload"/>, which saved games keep
        /// when it is an <see cref="IProposalPayload"/> (the player's command is).
        /// </summary>
        public static ProposalRequest TransitLine(int sponsor, int stops, MapPoint depot, object payload)
        {
            var city = new int[Topics.Count];
            city[(int)Topic.Commute] = 1_000;
            city[(int)Topic.Pollution] = 300;
            return new ProposalRequest
            {
                Kind = Decisions.TransitLine,
                Title = "Open a transit line with {0} stops",
                TitleArgs = new object[] { stops },
                HasLocation = true,
                Location = depot,
                SponsorParty = sponsor,
                Stance = new Ideology(-10, 30, 20, 0),
                CityImpactBp = city,
                Payload = payload,
            };
        }
    }

    public sealed class Petition
    {
        public long StartedDay;

        /// <summary>Signatures so far (electors).</summary>
        public long Signatures;

        /// <summary>Signatures needed for it to be delivered and debated.</summary>
        public long Needed;

        /// <summary>Signatures that force a local referendum, where the ruleset allows one.</summary>
        public long ForReferendum;

        public bool Delivered;

        /// <summary>The player's party started it.</summary>
        public bool ByPlayer;

        public int Protests;
        public long LastProtestDay = long.MinValue;
    }

    /// <summary>How an elected body or the town voted.</summary>
    public sealed class VoteRecord
    {
        public long Day;
        public string BodyId;
        public bool Referendum;
        public long For;
        public long Against;
        public long Abstain;

        /// <summary>Seats in the body, or electors for a referendum.</summary>
        public long Total;

        public bool Passed;

        /// <summary>How each party voted, by party id (elected bodies only).</summary>
        public Vote[] ByParty = Array.Empty<Vote>();
    }

    /// <summary>
    /// A decision on its way through politics: consultation, the state's
    /// opinion, a vote or a referendum, then a possible court challenge.
    /// </summary>
    public sealed class Proposal
    {
        public int Id;
        public string Kind;
        public LocalText Title;
        public long CostCents;
        public bool HasLocation;
        public MapPoint Location;
        public int RadiusM;
        public int[] LocalImpactBp = new int[Topics.Count];
        public int[] CityImpactBp = new int[Topics.Count];
        public Ideology Stance;
        public bool Contested;
        public ProposalEffect Effect;

        /// <summary>See <see cref="ProposalRequest.Payload"/>; null after a load when it could not be saved or read back.</summary>
        public object Payload;
        public int SponsorParty;

        public ApprovalRule Rule;
        public ProposalStage Stage;
        public long SubmittedDay;
        public long StageEndsDay;

        /// <summary>Did the player choose a referendum instead of the vote, or did a petition force one.</summary>
        public bool GoesToReferendum;

        /// <summary>The national government's opinion, when one was needed: +1 favourable, -1 unfavourable, 0 none.</summary>
        public int StateOpinion;

        public Petition Petition;
        public VoteRecord Vote;

        /// <summary>Electors near it who oppose it, at the last count.</summary>
        public long LocalOpposed;

        /// <summary>Electors near it, at the last count.</summary>
        public long LocalElectors;

        /// <summary>Electors town-wide for and against, at the last count.</summary>
        public long CityFor;
        public long CityAgainst;

        /// <summary>The day it was enacted, rejected or struck down.</summary>
        public long SettledDay;

        /// <summary>The player's party's vote, when the player chose one.</summary>
        public Vote? PlayerVote;

        /// <summary>Days it was held up by petitions, protests and courts.</summary>
        public int DelayDays;

        public bool IsOpen => Stage < ProposalStage.Enacted;

        public bool Settled => !IsOpen;

        public int LocalOppositionBp => LocalElectors == 0 ? 0 : (int)(LocalOpposed * 10_000 / LocalElectors);

        public override string ToString() => $"#{Id} {Title} ({Kind}, {Stage})";
    }
}
