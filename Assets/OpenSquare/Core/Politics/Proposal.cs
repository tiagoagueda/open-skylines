using System;
using System.Collections.Generic;
using System.Linq;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;

namespace OpenSquare.Core.Politics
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

        /// <summary>
        /// Declaring the insolvent municipality bankrupt (decision kind
        /// <c>bankruptcy</c>, issue #306): the state takes over the finances,
        /// taxes go to their maximum, borrowing and spending are held down.
        /// Effect: the kind only, with the debt in cents. <paramref name="payload"/>
        /// is the command that declares it once enacted.
        /// </summary>
        public static ProposalRequest Bankruptcy(int sponsor, long debtCents, object payload)
        {
            var city = new int[Topics.Count];
            city[(int)Topic.Taxes] = -1_500; // taxes at their maximum
            city[(int)Topic.Services] = 500; // the bills get paid again
            return new ProposalRequest
            {
                Kind = Decisions.Bankruptcy,
                Title = "Declare the municipality bankrupt, with debts of {0}",
                TitleArgs = new object[] { MunicipalBudget.Money(debtCents) },
                SponsorParty = sponsor,
                Stance = new Ideology(30, 0, -20, 0),
                CityImpactBp = city,
                Effect = new ProposalEffect { Kind = Decisions.Bankruptcy, Value = debtCents },
                Payload = payload,
            };
        }

        /// <summary>
        /// Annexing part of a neighbouring municipality (decision kind
        /// <c>annexation</c>, issue #337; courts can hear a challenge): the
        /// land within <paramref name="radiusM"/> of <paramref name="location"/>
        /// that is the neighbour's becomes the municipality's. <paramref name="neighbourName"/>
        /// is its name (not translated) or a <see cref="LocalText"/> for an
        /// unnamed one. Effect: the kind, the neighbour's number in
        /// <see cref="ProposalEffect.Value"/>; the area is only in
        /// <paramref name="payload"/> (the player's command, kept by saved games).
        /// </summary>
        public static ProposalRequest Annexation(int sponsor, object neighbourName, byte neighbour, double hectares, long residents,
            MapPoint location, int radiusM, object payload)
        {
            var city = new int[Topics.Count];
            city[(int)Topic.Housing] = 400; // room to grow
            city[(int)Topic.Jobs] = 300;
            city[(int)Topic.Services] = -300; // more land for the same services
            var local = new int[Topics.Count];
            local[(int)Topic.Noise] = -300; // building on the old edge of town
            return new ProposalRequest
            {
                Kind = Decisions.Annexation,
                Title = "Annex {1} of {0}, with about {2} residents",
                TitleArgs = new object[] { neighbourName ?? string.Empty, LocalText.Area(Math.Max(hectares, 0.1) * 10_000), residents },
                HasLocation = true,
                Location = location,
                RadiusM = radiusM,
                SponsorParty = sponsor,
                Stance = new Ideology(0, -10, 40, 0),
                CityImpactBp = city,
                LocalImpactBp = local,
                Contested = true,
                Effect = new ProposalEffect { Kind = Decisions.Annexation, Value = neighbour },
                Payload = payload,
            };
        }

        /// <summary>
        /// Merging a whole neighbouring municipality into this one (decision
        /// kind <c>merger</c>, issue #337): all its land becomes the
        /// municipality's and it stops being a neighbour. Effect: the kind and
        /// the neighbour's number in <see cref="ProposalEffect.Value"/>, so it
        /// is carried out even when a save could not bring the command back.
        /// </summary>
        public static ProposalRequest Merger(int sponsor, object neighbourName, byte neighbour, long residents, object payload)
        {
            var city = new int[Topics.Count];
            city[(int)Topic.Housing] = 600;
            city[(int)Topic.Jobs] = 500;
            city[(int)Topic.Services] = -600; // the same council for many more people, at first
            city[(int)Topic.Taxes] = -300;
            return new ProposalRequest
            {
                Kind = Decisions.Merger,
                Title = "Merge with {0} and its {1} residents",
                TitleArgs = new object[] { neighbourName ?? string.Empty, residents },
                SponsorParty = sponsor,
                Stance = new Ideology(0, 0, 50, 10),
                CityImpactBp = city,
                Contested = true,
                Effect = new ProposalEffect { Kind = Decisions.Merger, Value = neighbour },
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
        /// New budget shares per department (decision kind <c>budget</c>), in
        /// basis points in <see cref="Departments.All"/> order; <paramref name="nowShares"/>
        /// null when the budget is not shared out yet. Effect: the shares as
        /// <see cref="Departments.Format"/> writes them, and their sum.
        /// </summary>
        public static ProposalRequest BudgetShares(int sponsor, IReadOnlyList<int> nowShares, IReadOnlyList<int> shares, object payload)
        {
            int Delta(int d) => nowShares == null ? 0 : shares[d] - nowShares[d];
            long total = 0;
            foreach (int s in shares) total += s;
            var city = new int[Topics.Count];
            // More for transport shortens commutes; less for the departments altogether is felt in the services.
            city[(int)Topic.Commute] = Math.Max(-1_000, Math.Min(1_000, Delta(Departments.IndexOf(Departments.Transport)) / 2));
            int moreOrLess = 0;
            for (int d = 0; d < shares.Count; d++) moreOrLess += Delta(d);
            city[(int)Topic.Services] = Math.Max(-1_000, Math.Min(1_000, moreOrLess / 2));
            string P(int d) => MunicipalBudget.SharePercent(d < shares.Count ? shares[d] : 0);
            return new ProposalRequest
            {
                Kind = Decisions.Budget,
                Title = "Budget shares: roads {0}, transport {1}, utilities {2}, services {3}",
                TitleArgs = new object[] { P(0), P(1), P(2), P(3) },
                SponsorParty = sponsor,
                Stance = new Ideology(moreOrLess > 0 ? -20 : moreOrLess < 0 ? 20 : 0, 0, 0, 0),
                CityImpactBp = city,
                Effect = new ProposalEffect { Kind = Decisions.Budget, Target = Departments.Format(shares), Value = total },
                Payload = payload,
            };
        }

        /// <summary>
        /// New public transport fares (decision kind <c>fees</c>, as municipal
        /// fees are): the single ticket and the monthly pass. It has no
        /// <see cref="ProposalRequest.Effect"/>: the fares and zones are only in
        /// <paramref name="payload"/> (the player's command, kept by saved games).
        /// </summary>
        public static ProposalRequest TransitFares(int sponsor, long nowSingleCents, long singleCents, long passCents, object payload)
        {
            bool raise = singleCents > nowSingleCents;
            var city = new int[Topics.Count];
            city[(int)Topic.Commute] = raise ? -600 : 600;
            city[(int)Topic.Services] = raise ? 300 : -300;
            return new ProposalRequest
            {
                Kind = Decisions.Fees,
                Title = "Set public transport fares: a single ticket {0}, a monthly pass {1}",
                TitleArgs = new object[] { MunicipalBudget.Money(singleCents), MunicipalBudget.Money(passCents) },
                SponsorParty = sponsor,
                Stance = new Ideology(raise ? -30 : 30, 0, 0, 0),
                CityImpactBp = city,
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

        /// <summary>
        /// A change to the land-use plan over an area (decision kind
        /// <c>land_use_plan_change</c>; courts can hear a challenge). The new
        /// class is English (<paramref name="useEnglish"/>, translated when shown),
        /// or null when the change puts back what was there (an undo). It has no
        /// <see cref="ProposalRequest.Effect"/>: the cells are only in
        /// <paramref name="payload"/> (the player's command, kept by saved games).
        /// The caller says where it pushes the town and what it does for the
        /// town and its neighbours.
        /// </summary>
        public static ProposalRequest LandUsePlanChange(int sponsor, string useEnglish, double hectares, MapPoint location, int radiusM,
            Ideology stance, int[] cityImpactBp, int[] localImpactBp, bool contested, object payload)
        {
            double area = Math.Round(Math.Max(hectares, 0.1), 1);
            return new ProposalRequest
            {
                Kind = Decisions.LandUsePlanChange,
                Title = useEnglish != null ? "Change {1} of the land-use plan to {0}" : "Put back {1} of the land-use plan as it was",
                TitleArgs = new object[] { new LocalText(useEnglish ?? string.Empty), LocalText.Area(area * 10_000) },
                HasLocation = true,
                Location = location,
                RadiusM = radiusM,
                SponsorParty = sponsor,
                Stance = stance,
                CityImpactBp = cityImpactBp ?? new int[Topics.Count],
                LocalImpactBp = localImpactBp ?? new int[Topics.Count],
                Contested = contested,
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

        /// <summary>Why each party voted as it did, with its seats that day, by party id; empty for referendums and votes saved before it was recorded.</summary>
        public PartyBallot[] Ballots = Array.Empty<PartyBallot>();

        /// <summary>What moved the voters of a referendum (issue #763); null for the votes of bodies and for referendums saved before it was recorded.</summary>
        public ReferendumReasons Why;
    }

    /// <summary>What a household's stance on a proposal is made of, in points (before it is held to -10 000 to 10 000).</summary>
    public struct StanceParts
    {
        /// <summary>How the proposal fits the household's own outlook.</summary>
        public long Outlook;

        /// <summary>What it does for the whole town, by what the household cares about.</summary>
        public long Town;

        /// <summary>What it does to the household's street, when it is near.</summary>
        public long Street;
    }

    /// <summary>One side of a referendum: how many electors voted that way, and the average of each thing that moved them (points, signed: positive pushes for).</summary>
    public struct ReferendumGroup
    {
        public long Electors;
        public int Outlook;
        public int Town;
        public int Street;
    }

    /// <summary>What moved the voters of a referendum, for those who voted yes and those who voted no (issue #763).</summary>
    public sealed class ReferendumReasons
    {
        public ReferendumGroup Yes;
        public ReferendumGroup No;

        /// <summary>Adds up a voter's stance: <paramref name="electors"/> of them, who voted yes or no.</summary>
        public void Add(StanceParts parts, long electors, bool yes)
        {
            if (electors <= 0) return;
            if (yes)
            {
                m_Yes.Add(parts, electors);
            }
            else
            {
                m_No.Add(parts, electors);
            }
        }

        /// <summary>Works the averages out once every voter is added.</summary>
        public void Close()
        {
            Yes = m_Yes.Average();
            No = m_No.Average();
        }

        struct Sum
        {
            long m_Electors, m_Outlook, m_Town, m_Street;

            public void Add(StanceParts p, long electors)
            {
                m_Electors += electors;
                m_Outlook += p.Outlook * electors;
                m_Town += p.Town * electors;
                m_Street += p.Street * electors;
            }

            public ReferendumGroup Average() => m_Electors == 0
                ? default
                : new ReferendumGroup
                {
                    Electors = m_Electors,
                    Outlook = (int)(m_Outlook / m_Electors),
                    Town = (int)(m_Town / m_Electors),
                    Street = (int)(m_Street / m_Electors),
                };
        }

        Sum m_Yes, m_No;
    }

    /// <summary>Why the voters of a referendum voted as they did, in words (issue #763).</summary>
    public static class ReferendumExplanation
    {
        /// <summary>
        /// The two heaviest things that spoke for the side (for yes, what pushed for; for no,
        /// what pushed against), in the player's language; what moved them little says so.
        /// </summary>
        public static string Why(in ReferendumGroup g, bool yes)
        {
            var factors = new List<(int points, string text)>();
            void Add(int points, string text)
            {
                if (points != 0 && (points > 0) == yes) factors.Add((points, text));
            }

            Add(g.Outlook, yes ? Translations.T("it fits their outlook") : Translations.T("it goes against their outlook"));
            Add(g.Town, yes ? Translations.T("it does the town good") : Translations.T("it does the town harm"));
            Add(g.Street, yes ? Translations.T("it helps their street") : Translations.T("it hurts their street"));
            if (factors.Count == 0) return Translations.T("Nothing moved them much either way");

            string[] ordered = factors.Select((f, i) => (f.points, f.text, i)).OrderByDescending(f => Math.Abs(f.points)).ThenBy(f => f.i)
                .Take(VoteExplanation.MaxReasons).Select(f => f.text).ToArray();
            string joined = ordered.Length == 1 ? ordered[0] : Translations.T("{0}; {1}", ordered[0], ordered[1]);
            return joined.Length == 0 ? joined : char.ToUpper(joined[0], System.Globalization.CultureInfo.CurrentCulture) + joined.Substring(1);
        }
    }

    /// <summary>What settled a party's vote.</summary>
    public enum VoteBasis : byte
    {
        /// <summary>It weighed the proposal: the points of <see cref="PartyBallot"/> added up.</summary>
        Weighed,

        /// <summary>The player chose it.</summary>
        PlayersChoice,

        /// <summary>The player's party, on its own proposal.</summary>
        OwnProposal,

        /// <summary>No confidence: the mayor's own party.</summary>
        MayorsParty,

        /// <summary>No confidence: a partner standing by the mayor.</summary>
        PartnerStands,

        /// <summary>No confidence: a partner that has lost faith in the mayor's party abstains.</summary>
        PartnerDoubts,

        /// <summary>No confidence: the party that tabled it.</summary>
        Mover,

        /// <summary>No confidence: the mayor's approval is low.</summary>
        MayorUnpopular,

        /// <summary>No confidence: the opposition sees no ground for it.</summary>
        NoGround,
    }

    /// <summary>Where a party stood to the proposal's sponsor.</summary>
    public enum VoteLoyalty : byte
    {
        None,
        Sponsor,
        Partner,
        Opposition,
        MayorsPartyAgainstOthers,
    }

    /// <summary>One party's vote explained (issue #763). The points above 30 vote for, below -30 against, in between abstain.</summary>
    public struct PartyBallot
    {
        /// <summary>Its seats in the body that day.</summary>
        public int Seats;
        public VoteBasis Basis;

        /// <summary>How the proposal fits its programme.</summary>
        public int Programme;

        /// <summary>Whether the residents are for it or against it.</summary>
        public int Voters;

        /// <summary>The neighbours' opposition, when most are against.</summary>
        public int Neighbours;

        /// <summary>Loyalty to its own proposal, to the government or to the opposition.</summary>
        public int Government;
        public VoteLoyalty Loyalty;

        public int Score => Programme + Voters + Neighbours + Government;
    }

    /// <summary>Why a party voted as it did, in words.</summary>
    public static class VoteExplanation
    {
        /// <summary>The most reasons a weighed vote names.</summary>
        public const int MaxReasons = 2;

        /// <summary>The reason for the vote, in the player's language.</summary>
        public static string Why(in PartyBallot b, Vote vote)
        {
            switch (b.Basis)
            {
                case VoteBasis.PlayersChoice: return Translations.T("You chose this vote");
                case VoteBasis.OwnProposal: return Translations.T("It is their own proposal");
                case VoteBasis.MayorsParty: return Translations.T("The mayor is theirs");
                case VoteBasis.PartnerStands: return Translations.T("They stand by the mayor they govern with");
                case VoteBasis.PartnerDoubts: return Translations.T("They govern with the mayor but have lost trust in the mayor's party");
                case VoteBasis.Mover: return Translations.T("They tabled the motion");
                case VoteBasis.MayorUnpopular: return Translations.T("Too few residents approve of the mayor");
                case VoteBasis.NoGround: return Translations.T("They see no ground to remove the mayor");
            }

            // For: what spoke for it; against: what spoke against; abstaining: both.
            var factors = new List<(int points, string text)>();
            void Add(int points, string text)
            {
                if (points != 0 && (vote == Vote.Abstain || (points > 0) == (vote == Vote.For))) factors.Add((points, text));
            }

            Add(b.Government, LoyaltyReason(b.Loyalty));
            Add(b.Programme, b.Programme > 0 ? Translations.T("it fits their programme") : Translations.T("it goes against their programme"));
            Add(b.Voters, b.Voters > 0 ? Translations.T("more residents are for it than against") : Translations.T("more residents are against it than for"));
            Add(b.Neighbours, Translations.T("most of its neighbours are against it"));
            if (factors.Count == 0) return Translations.T("Nothing moved them either way");

            // The heaviest first; equal weights keep the order above.
            var ordered = factors.Select((f, i) => (f.points, f.text, i)).OrderByDescending(f => Math.Abs(f.points)).ThenBy(f => f.i)
                .Take(MaxReasons).Select(f => f.text).ToArray();
            string joined = ordered.Length == 1 ? ordered[0] : Translations.T("{0}; {1}", ordered[0], ordered[1]);
            return vote == Vote.Abstain ? Translations.T("Not enough either way: {0}", joined) : Capitalised(joined);
        }

        static string LoyaltyReason(VoteLoyalty loyalty)
        {
            switch (loyalty)
            {
                case VoteLoyalty.Sponsor: return Translations.T("it is their own proposal");
                case VoteLoyalty.Partner: return Translations.T("they govern with the mayor");
                case VoteLoyalty.MayorsPartyAgainstOthers: return Translations.T("the mayor's party is wary of others' proposals");
                default: return Translations.T("they are in opposition to the mayor");
            }
        }

        static string Capitalised(string s) => s.Length == 0 ? s : char.ToUpper(s[0], System.Globalization.CultureInfo.CurrentCulture) + s.Substring(1);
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
