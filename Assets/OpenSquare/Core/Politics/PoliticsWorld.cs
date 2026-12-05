using System;
using System.Collections.Generic;
using System.Linq;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;

namespace OpenSquare.Core.Politics
{
    /// <summary>Choices made when a game starts.</summary>
    public sealed class PoliticsSetup
    {
        /// <summary>Parties on the ballot, the player's included (2 to 8).</summary>
        public int PartyCount = 5;

        /// <summary>Where the player's party stands; null to let the game place it.</summary>
        public Ideology? PlayerIdeology;
    }

    /// <summary>The result of one local election.</summary>
    public sealed class ElectionResult
    {
        public long Day;
        public long Electors;
        public long Turnout;

        /// <summary>Votes per party, by party id.</summary>
        public long[] Votes;

        /// <summary>Seats per party in each elected body, by body id then party id.</summary>
        public Dictionary<string, int[]> Seats = new Dictionary<string, int[]>();

        public int MayorParty;
        public bool PlayerWon;
    }

    /// <summary>The national government: its own agenda and its own elections.</summary>
    public sealed class NationalGovernment
    {
        public string Name = Translations.Mark("National government");
        public Ideology Ideology;
        public long NextElectionDay;

        /// <summary>How generous state transfers to municipalities are, in basis points of normal (the economy reads this).</summary>
        public int TransferFactorBp = 10_000;

        /// <summary>What the state sets aside for the municipality this year, and what it has granted (issue #325, Lobbying.cs).</summary>
        public StateBudget Budget { get; } = new StateBudget();
    }

    /// <summary>
    /// Local politics of one game: the parties and the player's, the elected
    /// assembly, households' opinions, proposals on their way to a decision,
    /// campaigns and promises, elections, scandals and the national
    /// government. Plain C#: the game steps it once per calendar day and
    /// talks to it through commands; tests run it directly. Deterministic
    /// from the seed and the calls made to it.
    /// </summary>
    public sealed partial class PoliticsWorld
    {
        public const int CampaignDays = 90;
        public const int MaxCampaignPromises = 3;
        public const int VoteNoticeDays = 7;
        public const int ReferendumDays = 45;
        public const int StateOpinionDays = 30;
        public const int StateDecisionDays = 90;
        public const int MayorDecisionDays = 30;
        public const int ChallengeWindowDays = 30;
        public const int PetitionExtensionDays = 15;
        public const int ProtestDelayDays = 7;

        readonly IPoliticalRules m_Rules;
        readonly PoliticsServices m_Services;
        readonly uint m_Seed;
        readonly int m_StartYear;
        readonly List<Party> m_Parties;
        // Open proposals and those settled in the last SettledWindowDays, by id (issue #560); older
        // settled ones move to m_SettledHistory (the latest MaxSettledHistory); m_Open indexes the open
        // ones by id (it may still hold one settled since the last day stepped: check IsOpen).
        readonly List<Proposal> m_Proposals = new List<Proposal>();
        readonly List<Proposal> m_SettledHistory = new List<Proposal>();
        readonly SortedDictionary<int, Proposal> m_Open = new SortedDictionary<int, Proposal>();
        readonly List<Promise> m_Promises = new List<Promise>();
        readonly List<ElectionResult> m_Elections = new List<ElectionResult>();
        readonly Dictionary<string, int[]> m_Seats = new Dictionary<string, int[]>();
        readonly Dictionary<string, int> m_Built = new Dictionary<string, int>();
        readonly HashSet<int> m_Coalition = new HashSet<int>();
        readonly List<string> m_MayorAgenda = new List<string>();
        long[] m_Poll;
        int m_NextProposalId = 1;
        int m_NextPromiseId = 1;
        bool m_Started;

        public PoliticsWorld(IPoliticalRules rules, PoliticsServices services, uint seed, long startCalendarMs, PoliticsSetup setup = null)
        {
            m_Rules = rules ?? throw new ArgumentNullException(nameof(rules));
            m_Services = services ?? new PoliticsServices();
            m_Seed = seed == 0 ? 1u : seed;
            setup = setup ?? new PoliticsSetup();
            Day = GameCalendar.DayNumber(startCalendarMs);
            m_StartYear = GameCalendar.YearOf(startCalendarMs);
            m_Parties = PartyGenerator.Generate(m_Seed, setup.PartyCount, setup.PlayerIdeology);
            m_Poll = new long[m_Parties.Count];
            Electorate = new Electorate(m_Seed);
            News = new NewsFeed();
            National = new NationalGovernment
            {
                Ideology = new Ideology(Draw(0x4A71, 1, -70, 71), Draw(0x4A71, 2, -60, 61), Draw(0x4A71, 3, -60, 61), Draw(0x4A71, 4, -60, 61)),
                NextElectionDay = Day + Draw(0x4A72, 0, 200, 1_460),
            };
            National.TransferFactorBp = 10_000 - National.Ideology.Economy * 10;
            NextElectionDay = ComputeNextElection(Day + 1);
        }

        // ------------------------------------------------------------------ state

        public IPoliticalRules Rules => m_Rules;
        public PoliticsServices Services => m_Services;
        public uint Seed => m_Seed;

        /// <summary>True once the first day has been stepped (the founding assembly exists).</summary>
        public bool Started => m_Started;

        /// <summary>The calendar day (days since 1 January 1970) politics last stepped to.</summary>
        public long Day { get; private set; }

        public IReadOnlyList<Party> Parties => m_Parties;
        public int PlayerPartyId => 0;
        public Party PlayerParty => m_Parties[PlayerPartyId];
        public int MayorPartyId { get; private set; }
        public Party MayorParty => MayorPartyId >= 0 && MayorPartyId < m_Parties.Count ? m_Parties[MayorPartyId] : null;
        public bool PlayerIsMayor => MayorPartyId == PlayerPartyId;

        /// <summary>Cheat: the player governs whatever the elections say (elections still fill the assembly).</summary>
        public bool PlayerKeepsOffice;

        /// <summary>Cheat (god mode): the player also acts as the national government and decides what the state decides.</summary>
        public bool PlayerActsAsState;

        /// <summary>Consecutive terms the mayor's party has held the office (a new candidate resets it).</summary>
        public int MayorTerms { get; private set; } = 1;

        /// <summary>The parties governing with the mayor, the mayor's included.</summary>
        public IReadOnlyCollection<int> Coalition => m_Coalition;

        public bool InCoalition(int partyId) => m_Coalition.Contains(partyId);

        public Electorate Electorate { get; }
        public NewsFeed News { get; }
        public NationalGovernment National { get; }
        /// <summary>Open proposals and those settled in the last <see cref="SettledWindowDays"/> days, by id (older ones: <see cref="SettledHistory"/>).</summary>
        public IReadOnlyList<Proposal> Proposals => m_Proposals;

        /// <summary>Settled proposals older than <see cref="SettledWindowDays"/>, oldest first: the latest <see cref="MaxSettledHistory"/>.</summary>
        public IReadOnlyList<Proposal> SettledHistory => m_SettledHistory;

        /// <summary>The open proposals, by id (one settled since the last day stepped may still be among them: check <see cref="Proposal.IsOpen"/>).</summary>
        public IEnumerable<Proposal> OpenProposals => m_Open.Values;

        /// <summary>Days a settled proposal stays in <see cref="Proposals"/> (local projects move opinion for 180 days after they are enacted).</summary>
        public const int SettledWindowDays = 365;

        /// <summary>Settled proposals kept beyond the window.</summary>
        public const int MaxSettledHistory = 200;

        public IReadOnlyList<Promise> Promises => m_Promises;
        public IReadOnlyList<ElectionResult> Elections => m_Elections;

        /// <summary>Seats per party in an elected body, by party id.</summary>
        public IReadOnlyList<int> SeatsIn(string bodyId) => m_Seats.TryGetValue(bodyId, out int[] s) ? s : Array.Empty<int>();

        public int TotalSeats(string bodyId) => SeatsIn(bodyId).Sum();

        public int CoalitionSeats(string bodyId)
        {
            IReadOnlyList<int> seats = SeatsIn(bodyId);
            int n = 0;
            foreach (int p in m_Coalition) if (p < seats.Count) n += seats[p];
            return n;
        }

        /// <summary>True when the governing parties hold more than half the seats of the mayor's body.</summary>
        public bool CoalitionHasMajority => CoalitionSeats(m_Rules.MayorFrom) * 2 > TotalSeats(m_Rules.MayorFrom);

        public long NextElectionDay { get; private set; }
        public long CampaignStartDay => NextElectionDay - CampaignDays;
        public bool InCampaign => Day >= CampaignStartDay && Day < NextElectionDay;

        /// <summary>Share of electors who approve of the mayor.</summary>
        public int ApprovalBp => Electorate.ApprovalBp;

        /// <summary>Latest poll: share of intended votes per party, in basis points, by party id.</summary>
        public int PollBp(int partyId)
        {
            long total = m_Poll.Sum();
            return total == 0 || partyId < 0 || partyId >= m_Poll.Length ? 0 : (int)(m_Poll[partyId] * 10_000 / total);
        }

        /// <summary>What the mayor's office means to do, for systems that act for an AI mayor ("build:park", "stance:growth:+40"...).</summary>
        public IReadOnlyList<string> MayorAgenda => m_MayorAgenda;

        /// <summary>Raised when a proposal is enacted (not for those enacted the moment they were submitted).</summary>
        public event Action<Proposal> Enacted;

        /// <summary>Raised when a proposal is rejected, struck down or withdrawn.</summary>
        public event Action<Proposal> Settled;

        /// <summary>Raised after each local election.</summary>
        public event Action<ElectionResult> ElectionHeld;

        public Proposal Proposal(int id) =>
            m_Open.TryGetValue(id, out Proposal open) ? open : m_Proposals.FirstOrDefault(p => p.Id == id) ?? m_SettledHistory.FirstOrDefault(p => p.Id == id);

        /// <summary>
        /// Drops settled proposals from the open index, and moves those settled
        /// more than <see cref="SettledWindowDays"/> ago to the capped
        /// <see cref="SettledHistory"/> (issue #560). Daily, and on load.
        /// </summary>
        void RetireProposals()
        {
            List<int> settled = null;
            foreach (KeyValuePair<int, Proposal> pair in m_Open)
            {
                if (!pair.Value.IsOpen) (settled ??= new List<int>()).Add(pair.Key);
            }

            if (settled != null)
            {
                foreach (int id in settled) m_Open.Remove(id);
            }

            int kept = 0;
            for (int k = 0; k < m_Proposals.Count; k++)
            {
                Proposal p = m_Proposals[k];
                if (!p.IsOpen && Day - p.SettledDay > SettledWindowDays)
                {
                    m_SettledHistory.Add(p);
                    continue;
                }

                m_Proposals[kept++] = p;
            }

            m_Proposals.RemoveRange(kept, m_Proposals.Count - kept);
            if (m_SettledHistory.Count > MaxSettledHistory)
            {
                m_SettledHistory.Sort((a, b) => a.Id.CompareTo(b.Id));
                m_SettledHistory.RemoveRange(0, m_SettledHistory.Count - MaxSettledHistory);
            }
        }

        /// <summary>Rebuilds the open index from <see cref="Proposals"/> (after a load).</summary>
        void IndexProposals()
        {
            m_Open.Clear();
            foreach (Proposal p in m_Proposals)
            {
                if (p.IsOpen) m_Open[p.Id] = p;
            }
        }

        /// <summary>
        /// Who moves to declare an insolvent municipality bankrupt (issue #306):
        /// an AI mayor's office (-1), or, when the player is mayor, the largest
        /// party outside the government with seats in the mayor's body (ties to
        /// the lower id). Null when nobody would (no opposition in the body),
        /// or while a bankruptcy motion is already open.
        /// </summary>
        public int? BankruptcyMover()
        {
            if (m_Proposals.Any(p => p.IsOpen && p.Kind == Decisions.Bankruptcy))
            {
                return null;
            }

            if (!PlayerIsMayor)
            {
                return -1;
            }

            IReadOnlyList<int> seats = SeatsIn(m_Rules.MayorFrom);
            int best = -1;
            for (int i = 0; i < m_Parties.Count && i < seats.Count; i++)
            {
                if (m_Parties[i].IsPlayer || m_Coalition.Contains(i) || seats[i] <= 0) continue;
                if (best < 0 || seats[i] > seats[best]) best = i;
            }

            return best < 0 ? (int?)null : best;
        }

        // ------------------------------------------------------------------ the day

        /// <summary>
        /// Advances politics to the calendar day of <paramref name="calendarMs"/>.
        /// Call once per day (more often does nothing).
        /// </summary>
        public void StepDay(long calendarMs)
        {
            long day = GameCalendar.DayNumber(calendarMs);
            if (m_Started && day <= Day)
            {
                return;
            }

            Day = day;
            Electorate.Refresh(m_Services.Voters, Day, m_Services.Policies);
            if (!m_Started)
            {
                m_Started = true;
                Found();
            }

            GameCalendar.CivilFromDays(Day, out int year, out int month, out int dom);
            if (((Day % 7) + 7) % 7 == 0)
            {
                Poll();
            }

            StepProposals();
            Electorate.UpdateApproval(this);
            // Opinion over time (issue #755): the first day, then the first of each month.
            if (dom == 1 || m_TopicPolls.Count == 0)
            {
                RecordTopicPoll();
            }

            CheckPromises(false);
            JudgeOutages();
            StepLobbying(year, month, dom);

            if (dom == 1)
            {
                Monthly(year, month);
            }

            if (Day == CampaignStartDay)
            {
                StartCampaign();
            }

            if (Day == NextElectionDay - 1)
            {
                CheckPromises(true);
            }

            if (Day >= NextElectionDay)
            {
                HoldElection();
            }

            if (Day >= National.NextElectionDay)
            {
                NationalElection();
            }
        }

        /// <summary>The assembly the game starts with: the player's party governs, often without a majority.</summary>
        void Found()
        {
            var votes = new long[m_Parties.Count];
            long electors = Math.Max(1_000, Electorate.Electors);
            long rest = 10_000 - Draw(0xF0D, 0, 3_000, 3_800);
            var weights = new long[m_Parties.Count];
            long weightSum = 0;
            for (int i = 1; i < m_Parties.Count; i++)
            {
                weights[i] = Draw(0xF0D, i, 200, 1_000);
                weightSum += weights[i];
            }

            votes[0] = electors * (10_000 - rest) / 10_000;
            for (int i = 1; i < m_Parties.Count; i++)
            {
                votes[i] = Math.Min(votes[0] - 1, electors * rest / 10_000 * weights[i] / Math.Max(1, weightSum));
            }

            for (int i = 0; i < m_Parties.Count; i++)
            {
                m_Parties[i].LastVotes = votes[i];
                m_Parties[i].FundsCents = 500_000 + electors * 50;
                m_Poll[i] = votes[i];
            }

            foreach (BodyView body in m_Rules.Bodies)
            {
                int seats = m_Rules.SeatsFor(body.Id, Electorate.Electors);
                m_Seats[body.Id] = m_Rules.AllocateSeats(body.Id, votes, seats, m_Seed);
            }

            MayorPartyId = PlayerPartyId;
            m_Coalition.Clear();
            m_Coalition.Add(PlayerPartyId);
            Publish(NewsKind.Election, "{0} governs the town", PlayerPartyId, 0, 1, args: PlayerParty.Name);
            if (!CoalitionHasMajority)
            {
                Publish(NewsKind.Coalition, "{0} has no majority in the assembly: votes need partners", -1, 0, 1, args: PlayerParty.Name);
            }
        }

        void Monthly(int year, int month)
        {
            // Party funds: a state subsidy per vote won and members' dues.
            foreach (Party p in m_Parties)
            {
                p.FundsCents += p.LastVotes * 25 + m_Poll[p.Id] * 2;
            }

            CitizenVoices();
            // Also while the player's mayor dropped out of a live game (issue #376): the AI mayor moves taxes by their party's line.
            if (!PlayerIsMayor || GovernanceSession.Current?.HeadCovered == true)
            {
                AiMayor(month);
            }

            if (month == 3)
            {
                OppositionMotions();
            }
        }

        // ------------------------------------------------------------------ proposals

        /// <summary>
        /// Puts a decision through politics. Decisions the mayor takes alone
        /// (for the mayor's own side) are enacted at once: the returned
        /// proposal's <see cref="ProposalStage"/> is then
        /// <see cref="ProposalStage.Enacted"/> and the caller carries it out
        /// itself. Others go through consultation, a vote or referendum and
        /// maybe a court; <see cref="Enacted"/> fires when they pass.
        /// </summary>
        public Proposal Submit(ProposalRequest r)
        {
            var p = new Proposal
            {
                Id = m_NextProposalId++,
                Kind = r.Kind ?? Decisions.Works,
                Title = new LocalText(r.Title ?? r.Kind, r.TitleArgs ?? Array.Empty<object>()),
                CostCents = Math.Max(0, r.CostCents),
                HasLocation = r.HasLocation,
                Location = r.Location,
                RadiusM = Math.Max(0, r.RadiusM),
                Stance = r.Stance,
                Contested = r.Contested,
                Effect = r.Effect,
                Payload = r.Payload,
                SponsorParty = r.SponsorParty,
                SubmittedDay = Day,
            };
            if (r.LocalImpactBp != null) Array.Copy(r.LocalImpactBp, p.LocalImpactBp, Math.Min(Topics.Count, r.LocalImpactBp.Length));
            if (r.CityImpactBp != null) Array.Copy(r.CityImpactBp, p.CityImpactBp, Math.Min(Topics.Count, r.CityImpactBp.Length));
            p.Rule = m_Rules.ApprovalFor(p.Kind, p.CostCents);
            if (p.Kind == Decisions.NoConfidence)
            {
                p.Rule = new ApprovalRule { By = Approver.Body, BodyId = m_Rules.MayorFrom, Majority = VoteMajority.Absolute };
            }

            // A motion to declare bankruptcy from outside the mayor's side is never the mayor's alone to bury.
            if (p.Kind == Decisions.Bankruptcy && p.Rule.By == Approver.Mayor && p.SponsorParty >= 0 && p.SponsorParty != MayorPartyId)
            {
                p.Rule = new ApprovalRule { By = Approver.Body, BodyId = m_Rules.MayorFrom, Majority = VoteMajority.Simple };
            }

            p.Contested |= p.Kind == Decisions.ContestedProject || p.Rule.ConsultationDays > 0;
            m_Proposals.Add(p);
            m_Open[p.Id] = p;

            bool mayorsSide = p.SponsorParty < 0 || p.SponsorParty == MayorPartyId;
            bool asState = p.Rule.By == Approver.State && PlayerActsAsState && (p.SponsorParty == PlayerPartyId || p.SponsorParty < 0);
            if ((p.Rule.By == Approver.Mayor && p.Rule.ConsultationDays == 0 && !p.Rule.StateOpinion && mayorsSide) || asState)
            {
                p.Stage = ProposalStage.Enacted;
                p.SettledDay = Day;
                return p;
            }

            if (p.Rule.By == Approver.Referendum)
            {
                p.GoesToReferendum = true;
            }

            if (p.Rule.ConsultationDays > 0)
            {
                p.Stage = ProposalStage.Consultation;
                p.StageEndsDay = Day + p.Rule.ConsultationDays;
                Publish(NewsKind.Consultation, "Public consultation opens: {0}", -1, 0, 0, p, args: p.Title);
            }
            else
            {
                AfterConsultation(p);
            }

            return p;
        }

        /// <summary>The player's party's vote on a proposal before an elected body (null to let the party decide by its line).</summary>
        public bool SetPlayerVote(int proposalId, Vote? vote)
        {
            Proposal p = Proposal(proposalId);
            if (p == null || !p.IsOpen)
            {
                return false;
            }

            p.PlayerVote = vote;
            return true;
        }

        /// <summary>Puts a proposal to a local referendum instead of the vote, where the ruleset allows it. Only the mayor may call one.</summary>
        public bool CallReferendum(int proposalId)
        {
            Proposal p = Proposal(proposalId);
            if (p == null || !PlayerIsMayor || !p.Rule.ReferendumAllowed || p.GoesToReferendum || p.Stage > ProposalStage.AwaitingVote)
            {
                return false;
            }

            p.GoesToReferendum = true;
            if (p.Stage == ProposalStage.AwaitingVote)
            {
                StartReferendum(p);
            }

            return true;
        }

        /// <summary>Takes a proposal back. Only its sponsor (or the mayor's office for its own) can.</summary>
        public bool Withdraw(int proposalId, int byParty)
        {
            Proposal p = Proposal(proposalId);
            if (p == null || !p.IsOpen || p.Stage >= ProposalStage.ChallengeWindow)
            {
                return false;
            }

            bool sponsor = p.SponsorParty == byParty || (p.SponsorParty < 0 && byParty == MayorPartyId);
            if (!sponsor)
            {
                return false;
            }

            Settle(p, ProposalStage.Withdrawn);
            return true;
        }

        /// <summary>The player, as mayor, decides a proposal that is the mayor's to decide.</summary>
        public bool DecideAsMayor(int proposalId, bool approve)
        {
            Proposal p = Proposal(proposalId);
            if (p == null || !PlayerIsMayor || p.Stage != ProposalStage.AwaitingDecision || p.Rule.By != Approver.Mayor)
            {
                return false;
            }

            Decided(p, approve);
            return true;
        }

        /// <summary>
        /// God mode (issue #329, permission <c>state.oversight</c>): the player,
        /// acting as the state, decides a proposal the ruleset leaves to the
        /// state (an approval <c>by = "state"</c>), instead of the game's
        /// national government at the end of <see cref="StateDecisionDays"/>.
        /// </summary>
        public bool DecideAsState(int proposalId, bool approve)
        {
            Proposal p = Proposal(proposalId);
            if (p == null || !PlayerActsAsState || p.Stage != ProposalStage.AwaitingDecision || p.Rule.By != Approver.State)
            {
                return false;
            }

            Decided(p, approve);
            return true;
        }

        /// <summary>
        /// God mode (issue #329, permission <c>state.oversight</c>): the player,
        /// acting as the state, gives the state's opinion on a proposal waiting
        /// for it (an approval with <c>state_opinion</c>, such as a land-use
        /// plan change), instead of the game's national government at the end
        /// of <see cref="StateOpinionDays"/>.
        /// </summary>
        public bool GiveStateOpinion(int proposalId, bool support)
        {
            Proposal p = Proposal(proposalId);
            if (p == null || !PlayerActsAsState || p.Stage != ProposalStage.StateOpinion)
            {
                return false;
            }

            StateGivesOpinion(p, support);
            return true;
        }

        void StateGivesOpinion(Proposal p, bool support)
        {
            p.StateOpinion = support ? 1 : -1;
            Publish(NewsKind.National, p.StateOpinion > 0 ? "The state supports {0}" : "The state objects to {0}", -1, 0, 0, p, args: p.Title);
            AfterConsultation(p);
        }

        void AfterConsultation(Proposal p)
        {
            if (p.Rule.StateOpinion && p.StateOpinion == 0)
            {
                p.Stage = ProposalStage.StateOpinion;
                p.StageEndsDay = Day + StateOpinionDays;
                return;
            }

            if (p.GoesToReferendum)
            {
                StartReferendum(p);
                return;
            }

            switch (p.Rule.By)
            {
                case Approver.Body:
                    p.Stage = ProposalStage.AwaitingVote;
                    p.StageEndsDay = Day + VoteNoticeDays;
                    break;
                case Approver.State:
                    p.Stage = ProposalStage.AwaitingDecision;
                    p.StageEndsDay = Day + StateDecisionDays;
                    break;
                default:
                    p.Stage = ProposalStage.AwaitingDecision;
                    p.StageEndsDay = Day + (PlayerIsMayor ? MayorDecisionDays : 1);
                    if (PlayerIsMayor && (p.SponsorParty < 0 || p.SponsorParty == MayorPartyId))
                    {
                        // The mayor's own proposal, after its consultation: the mayor goes ahead.
                        Decided(p, true);
                    }

                    break;
            }
        }

        void StartReferendum(Proposal p)
        {
            p.GoesToReferendum = true;
            p.Stage = ProposalStage.Referendum;
            p.StageEndsDay = Day + ReferendumDays;
            Publish(NewsKind.Referendum, "Referendum called on {0}", -1, 0, 1, p, args: p.Title);
        }

        void StepProposals()
        {
            // Copy: settling may submit new proposals (a court's ruling, motions). Only the open ones, by id (issue #560).
            RetireProposals();
            foreach (Proposal p in m_Open.Values.ToArray())
            {
                if (!p.IsOpen)
                {
                    continue;
                }

                if (p.Stage <= ProposalStage.AwaitingDecision)
                {
                    Count(p);
                    Petitions(p);
                }

                if (Day < p.StageEndsDay)
                {
                    continue;
                }

                switch (p.Stage)
                {
                    case ProposalStage.Consultation:
                        Publish(NewsKind.Consultation, "Consultation closed: {0}", -1, 0, 0, p, args: p.Title);
                        AfterConsultation(p);
                        break;
                    case ProposalStage.StateOpinion:
                        StateGivesOpinion(p, National.Ideology.Agreement(p.Stance) >= -20);
                        break;
                    case ProposalStage.AwaitingVote:
                        BodyVote(p);
                        break;
                    case ProposalStage.Referendum:
                        Referendum(p);
                        break;
                    case ProposalStage.AwaitingDecision:
                        if (p.Rule.By == Approver.State)
                        {
                            Decided(p, National.Ideology.Agreement(p.Stance) + (p.CityFor > p.CityAgainst ? 20 : -20) >= 0);
                        }
                        else if (PlayerIsMayor)
                        {
                            // The mayor let the deadline pass.
                            Decided(p, false);
                        }
                        else
                        {
                            Decided(p, PartyScore(MayorParty, p) > 0);
                        }

                        break;
                    case ProposalStage.ChallengeWindow:
                        MaybeChallenge(p);
                        break;
                    case ProposalStage.InCourt:
                        Ruling(p);
                        break;
                }
            }
        }

        /// <summary>Counts who is for and against, near the proposal and in the whole town.</summary>
        void Count(Proposal p)
        {
            long localOpposed = 0, localElectors = 0, cityFor = 0, cityAgainst = 0;
            IReadOnlyList<VoterHousehold> voters = Electorate.Voters;
            IReadOnlyList<HouseholdOpinion> opinions = Electorate.Opinions;
            for (int i = 0; i < voters.Count; i++)
            {
                VoterHousehold v = voters[i];
                int stance = Electorate.Stance(opinions[i], v, p);
                long e = Math.Max(0, v.Electors);
                if (stance > 1_500) cityFor += e;
                else if (stance < -1_500) cityAgainst += e;
                if (p.HasLocation && p.RadiusM > 0 && v.Home.DistanceTo(p.Location) < p.RadiusM)
                {
                    localElectors += e;
                    if (stance < -1_500) localOpposed += e;
                }
            }

            p.LocalOpposed = localOpposed;
            p.LocalElectors = localElectors;
            p.CityFor = cityFor;
            p.CityAgainst = cityAgainst;
        }

        /// <summary>Strong opposition organises: a petition, then protests. Both move opinion and hold the decision up.</summary>
        void Petitions(Proposal p)
        {
            long electors = Math.Max(1, Electorate.Electors);
            bool localAnger = p.LocalElectors > 0 && p.LocalOppositionBp >= 3_000 && p.LocalOpposed >= 10;
            bool cityAnger = p.CityAgainst * 10_000 / electors >= 4_000;
            long opposed = Math.Max(p.LocalOpposed, p.CityAgainst);
            if (p.Petition == null)
            {
                if (!localAnger && !cityAnger)
                {
                    return;
                }

                p.Petition = NewPetition(false);
                Publish(NewsKind.Petition, "Residents start a petition against {0}", Sponsor(p), -1_500, 1, p, args: p.Title);
            }

            Petition pet = p.Petition;
            if (pet.Signatures < opposed)
            {
                pet.Signatures = Math.Min(opposed, pet.Signatures + Math.Max(1, opposed * 4 / 100));
            }

            if (!pet.Delivered && pet.Signatures >= pet.Needed)
            {
                pet.Delivered = true;
                Publish(NewsKind.Petition, "Petition against {0} delivered with {1} signatures", Sponsor(p), -2_500, 2, p, args: new object[] { p.Title, pet.Signatures });
                if (p.Stage == ProposalStage.Consultation)
                {
                    Delay(p, PetitionExtensionDays);
                }
            }

            if (pet.Signatures >= pet.ForReferendum && p.Rule.ReferendumAllowed && !p.GoesToReferendum && p.Stage <= ProposalStage.AwaitingVote)
            {
                p.GoesToReferendum = true;
                Publish(NewsKind.Referendum, "Enough signatures to force a referendum on {0}", -1, 0, 2, p, args: p.Title);
                if (p.Stage == ProposalStage.AwaitingVote)
                {
                    StartReferendum(p);
                }
            }

            bool furious = p.LocalOppositionBp >= 5_000 || p.CityAgainst * 10_000 / electors >= 5_000;
            if (pet.Delivered && furious && pet.Protests < 3 && Day - pet.LastProtestDay >= 30)
            {
                pet.Protests++;
                pet.LastProtestDay = Day;
                Delay(p, ProtestDelayDays);
                Publish(NewsKind.Protest, "Protest against {0}", Sponsor(p), -3_000, 2, p, args: p.Title);
            }
        }

        Petition NewPetition(bool byPlayer)
        {
            long electors = Math.Max(1, Electorate.Electors);
            return new Petition
            {
                StartedDay = Day,
                Needed = Math.Max(50, electors * 2 / 100),
                ForReferendum = Math.Max(300, electors * 8 / 100),
                ByPlayer = byPlayer,
            };
        }

        /// <summary>The player's party starts a petition against a proposal (most useful in opposition).</summary>
        public bool StartPetition(int proposalId)
        {
            Proposal p = Proposal(proposalId);
            if (p == null || p.Stage > ProposalStage.AwaitingDecision || p.Petition != null)
            {
                return false;
            }

            p.Petition = NewPetition(true);
            // The party's own supporters sign at once.
            p.Petition.Signatures = m_Poll[PlayerPartyId] / 10;
            Publish(NewsKind.Petition, "{0} starts a petition against {1}", Sponsor(p), -1_000, 1, p, args: new object[] { PlayerParty.Name, p.Title });
            return true;
        }

        void Delay(Proposal p, int days)
        {
            p.StageEndsDay += days;
            p.DelayDays += days;
        }

        int Sponsor(Proposal p) => p.SponsorParty >= 0 ? p.SponsorParty : MayorPartyId;

        void BodyVote(Proposal p)
        {
            string body = p.Rule.BodyId ?? m_Rules.MayorFrom;
            IReadOnlyList<int> seats = SeatsIn(body);
            var record = new VoteRecord { Day = Day, BodyId = body, ByParty = new Vote[m_Parties.Count], Ballots = new PartyBallot[m_Parties.Count] };
            foreach (Party party in m_Parties)
            {
                int s = party.Id < seats.Count ? seats[party.Id] : 0;
                Vote v = PartyVote(party, p, out PartyBallot ballot);
                ballot.Seats = s;
                record.Ballots[party.Id] = ballot;
                record.ByParty[party.Id] = v;
                record.Total += s;
                if (v == Vote.For) record.For += s;
                else if (v == Vote.Against) record.Against += s;
                else record.Abstain += s;
            }

            record.Passed = Passes(p.Rule.Majority, record);
            p.Vote = record;
            if (p.Kind == Decisions.NoConfidence)
            {
                NoConfidenceResult(p, record);
                return;
            }

            Publish(NewsKind.Vote, record.Passed ? "Assembly approves {0} ({1} for, {2} against)" : "Assembly rejects {0} ({1} for, {2} against)",
                Sponsor(p), record.Passed ? 1_000 : -1_000, 1, p, args: new object[] { p.Title, record.For, record.Against });
            Decided(p, record.Passed, announce: false);
        }

        static bool Passes(VoteMajority majority, VoteRecord r)
        {
            switch (majority)
            {
                case VoteMajority.Absolute: return r.For * 2 > r.Total;
                case VoteMajority.TwoThirds: return r.For > 0 && r.For * 3 >= (r.For + r.Against) * 2;
                default: return r.For > r.Against;
            }
        }

        /// <summary>How a party votes: its own line, what its voters think, and loyalty to (or against) the mayor.</summary>
        public Vote PartyVote(Party party, Proposal p) => PartyVote(party, p, out _);

        /// <summary>As <see cref="PartyVote(Party, Proposal)"/>, with why (issue #763). The ballot's seats are left to the caller.</summary>
        public Vote PartyVote(Party party, Proposal p, out PartyBallot ballot)
        {
            ballot = default;
            if (party.IsPlayer && p.PlayerVote.HasValue)
            {
                ballot.Basis = VoteBasis.PlayersChoice;
                return p.PlayerVote.Value;
            }

            if (party.IsPlayer && p.SponsorParty == party.Id)
            {
                ballot.Basis = VoteBasis.OwnProposal;
                return Vote.For;
            }

            if (p.Kind == Decisions.NoConfidence)
            {
                if (party.Id == MayorPartyId)
                {
                    ballot.Basis = VoteBasis.MayorsParty;
                    return Vote.Against;
                }

                if (m_Coalition.Contains(party.Id))
                {
                    bool doubts = MayorParty.TrustBp < 3_000;
                    ballot.Basis = doubts ? VoteBasis.PartnerDoubts : VoteBasis.PartnerStands;
                    return doubts ? Vote.Abstain : Vote.Against;
                }

                bool mover = party.Id == p.SponsorParty;
                bool unpopular = ApprovalBp < 4_500;
                ballot.Basis = mover ? VoteBasis.Mover : unpopular ? VoteBasis.MayorUnpopular : VoteBasis.NoGround;
                return unpopular || mover ? Vote.For : Vote.Abstain;
            }

            ballot = Weigh(party, p);
            int score = ballot.Score;
            return score > 30 ? Vote.For : score < -30 ? Vote.Against : Vote.Abstain;
        }

        int PartyScore(Party party, Proposal p) => party == null ? 0 : Weigh(party, p).Score;

        PartyBallot Weigh(Party party, Proposal p)
        {
            var b = new PartyBallot { Basis = VoteBasis.Weighed, Programme = party.Ideology.Agreement(p.Stance) / 2 };
            // What its voters think, from the last count.
            long electors = Math.Max(1, p.CityFor + p.CityAgainst);
            b.Voters = (int)((p.CityFor - p.CityAgainst) * 100 / electors);
            if (p.LocalOppositionBp >= 5_000) b.Neighbours = -40;
            if (p.SponsorParty == party.Id)
            {
                b.Government = 300;
                b.Loyalty = VoteLoyalty.Sponsor;
            }
            else if (p.SponsorParty < 0 || p.SponsorParty == MayorPartyId)
            {
                bool partner = m_Coalition.Contains(party.Id);
                b.Government = partner ? 120 : -40;
                b.Loyalty = partner ? VoteLoyalty.Partner : VoteLoyalty.Opposition;
            }
            else if (p.SponsorParty >= 0 && party.Id == MayorPartyId)
            {
                b.Government = -60;
                b.Loyalty = VoteLoyalty.MayorsPartyAgainstOthers;
            }

            return b;
        }

        void Referendum(Proposal p)
        {
            long yes = 0, no = 0, electors = 0;
            // What moved them (#829): each part of the voters' stances, by their electors.
            var reasons = new ReferendumReasons();
            var parts = new long[Topics.Count];
            var byTopic = new long[Topics.Count];
            IReadOnlyList<VoterHousehold> voters = Electorate.Voters;
            IReadOnlyList<HouseholdOpinion> opinions = Electorate.Opinions;
            for (int i = 0; i < voters.Count; i++)
            {
                VoterHousehold v = voters[i];
                HouseholdOpinion o = opinions[i];
                electors += Math.Max(0, v.Electors);
                if (PoliticsRandom.Bp(PoliticsRandom.Hash(m_Seed, 0x7EF, v.Id, p.Id)) >= Electorate.TurnoutBp(o, v))
                {
                    continue;
                }

                System.Array.Clear(parts, 0, parts.Length);
                StanceParts stanceParts = Electorate.StanceOf(o, v, p, parts);
                int stance = stanceParts.Stance + PoliticsRandom.Range(PoliticsRandom.Hash(m_Seed, 0x7EF0, v.Id, p.Id), -800, 801);
                long e = Math.Max(0, v.Electors);
                if (stance >= 0) yes += e;
                else no += e;
                reasons.Views += stanceParts.Views * e;
                reasons.Town += stanceParts.Town * e;
                reasons.Street += stanceParts.Street * e;
                for (int t = 0; t < Topics.Count; t++) byTopic[t] += parts[t] * e;
                if (stanceParts.Near)
                {
                    reasons.NearVoted += e;
                    if (stance >= 0) reasons.NearFor += e;
                }
            }

            // The topic that weighed most for the side that won.
            int sign = yes > no ? 1 : -1;
            for (int t = 0; t < Topics.Count; t++)
            {
                if (byTopic[t] * sign > 0 && (reasons.Topic < 0 || byTopic[t] * sign > byTopic[reasons.Topic] * sign)) reasons.Topic = t;
            }

            var record = new VoteRecord
            {
                Day = Day, Referendum = true, For = yes, Against = no, Abstain = electors - yes - no, Total = electors, Passed = yes > no, Reasons = reasons,
            };
            p.Vote = record;
            Publish(NewsKind.Referendum, record.Passed ? "Referendum: yes to {0}" : "Referendum: no to {0}", Sponsor(p), record.Passed ? 1_500 : -1_500, 2, p, args: p.Title);
            Decided(p, record.Passed, announce: false);
        }

        void Decided(Proposal p, bool approved, bool announce = true)
        {
            if (!approved)
            {
                if (announce) Publish(NewsKind.Vote, "{0} is turned down", -1, 0, 1, p, args: p.Title);
                Settle(p, ProposalStage.Rejected);
                return;
            }

            if (announce && p.Rule.By != Approver.Mayor) Publish(NewsKind.Vote, "{0} is approved", -1, 0, 1, p, args: p.Title);
            if (p.Contested || Decisions.Challengeable(p.Kind))
            {
                p.Stage = ProposalStage.ChallengeWindow;
                p.StageEndsDay = Day + ChallengeWindowDays;
                return;
            }

            Enact(p);
        }

        void MaybeChallenge(Proposal p)
        {
            Count(p);
            int chance = Math.Min(9_000, p.LocalOppositionBp + (p.Petition != null && p.Petition.Delivered ? 3_000 : 0) + (p.StateOpinion < 0 ? 2_000 : 0));
            bool filed = (p.LocalOpposed >= 20 || (p.Petition?.Delivered ?? false))
                && PoliticsRandom.Bp(PoliticsRandom.Hash(m_Seed, 0xC0, p.Id)) < chance;
            if (!filed)
            {
                Enact(p);
                return;
            }

            int days = PoliticsRandom.Range(PoliticsRandom.Hash(m_Seed, 0xC1, p.Id), 180, 541);
            p.Stage = ProposalStage.InCourt;
            p.StageEndsDay = Day + days;
            p.DelayDays += days;
            Publish(NewsKind.Court, "Opponents take {0} to court", Sponsor(p), -1_000, 2, p, args: p.Title);
        }

        void Ruling(Proposal p)
        {
            int strike = 1_500 + (p.StateOpinion < 0 ? 2_500 : 0) + (p.Kind == Decisions.Expropriation ? 1_500 : 0)
                + (p.Kind == Decisions.HeritageDemolition ? 2_000 : 0) + (p.Rule.ConsultationDays == 0 && p.Contested ? 1_500 : 0);
            if (PoliticsRandom.Bp(PoliticsRandom.Hash(m_Seed, 0xC2, p.Id)) < strike)
            {
                Publish(NewsKind.Court, "Court annuls the approval of {0}", Sponsor(p), -3_000, 2, p, args: p.Title);
                Settle(p, ProposalStage.StruckDown);
                return;
            }

            Publish(NewsKind.Court, "Court upholds {0}", Sponsor(p), 1_000, 1, p, args: p.Title);
            Enact(p);
        }

        void Enact(Proposal p)
        {
            p.Stage = ProposalStage.Enacted;
            p.SettledDay = Day;
            Enacted?.Invoke(p);
        }

        void Settle(Proposal p, ProposalStage stage)
        {
            p.Stage = stage;
            p.SettledDay = Day;
            Settled?.Invoke(p);
        }

        /// <summary>Approval change for a household from projects near its home that the mayor's side is pushing or has just done.</summary>
        internal int LocalProjectEffect(HouseholdOpinion o, in VoterHousehold v)
        {
            int effect = 0;
            foreach (Proposal p in m_Proposals)
            {
                if (!p.HasLocation || p.RadiusM <= 0)
                {
                    continue;
                }

                bool mayors = p.SponsorParty < 0 || p.SponsorParty == MayorPartyId;
                bool live = p.IsOpen || (p.Stage == ProposalStage.Enacted && Day - p.SettledDay < 180);
                if (!mayors || !live || v.Home.DistanceTo(p.Location) >= p.RadiusM)
                {
                    continue;
                }

                int stance = Electorate.Stance(o, v, p);
                if (stance < -1_500) effect += stance / 3;
                else if (stance > 1_500) effect += stance / 6;
            }

            return PMath.Clamp(effect, -5_000, 3_000);
        }

        // ------------------------------------------------------------------ coalitions

        /// <summary>
        /// The player, as mayor, asks a party to govern with them. The party
        /// accepts when it stands close enough; its price is its top goal,
        /// which becomes a coalition term the player must keep.
        /// </summary>
        public bool ProposeCoalition(int partyId, out string reason)
        {
            reason = null;
            if (!PlayerIsMayor || partyId < 0 || partyId >= m_Parties.Count || partyId == PlayerPartyId || m_Coalition.Contains(partyId))
            {
                reason = Translations.Mark("Not possible now");
                return false;
            }

            Party party = m_Parties[partyId];
            int score = 380 - party.Ideology.DistanceTo(PlayerParty.Ideology) + (PlayerParty.TrustBp - 5_000) / 25;
            if (!CoalitionHasMajority) score += 60;
            if (score < 0)
            {
                reason = Translations.Mark("They stand too far from you");
                Publish(NewsKind.Coalition, "{0} refuses to govern with {1}", -1, 0, 1, args: new[] { party.Name, PlayerParty.Name });
                return false;
            }

            m_Coalition.Add(partyId);
            if (party.Goals.Count > 0)
            {
                AddPromise(PlayerPartyId, party.Goals[0], coalitionWith: partyId);
            }

            Publish(NewsKind.Coalition, "{0} joins {1} in government", PlayerPartyId, 500, 1, args: new[] { party.Name, PlayerParty.Name });
            return true;
        }

        /// <summary>The player, as mayor, ends the coalition with a party.</summary>
        public bool EndCoalition(int partyId)
        {
            if (!PlayerIsMayor || partyId == PlayerPartyId || !m_Coalition.Remove(partyId))
            {
                return false;
            }

            DropCoalitionTerms(partyId);
            Publish(NewsKind.Coalition, "{0} leaves the government", -1, 0, 1, args: m_Parties[partyId].Name);
            return true;
        }

        void DropCoalitionTerms(int partyId)
        {
            foreach (Promise pr in m_Promises)
            {
                if (pr.CoalitionTerm && pr.WithParty == partyId && pr.Status == PromiseStatus.Open)
                {
                    pr.Status = PromiseStatus.Lapsed;
                    pr.SettledDay = Day;
                }
            }
        }

        void FormAiCoalition()
        {
            m_Coalition.Clear();
            m_Coalition.Add(MayorPartyId);
            Party mayor = MayorParty;
            var partners = m_Parties.Where(p => p.Id != MayorPartyId && !p.IsPlayer && SeatsIn(m_Rules.MayorFrom).ElementAtOrDefault(p.Id) > 0)
                .OrderBy(p => p.Ideology.DistanceTo(mayor.Ideology)).ThenBy(p => p.Id).ToList();
            foreach (Party p in partners)
            {
                if (CoalitionHasMajority || p.Ideology.DistanceTo(mayor.Ideology) > 380)
                {
                    break;
                }

                m_Coalition.Add(p.Id);
                Publish(NewsKind.Coalition, "{0} joins {1} in government", MayorPartyId, 300, 0, args: new[] { p.Name, mayor.Name });
            }
        }

        // ------------------------------------------------------------------ campaigns and promises

        /// <summary>Promises the player's campaign may still make.</summary>
        public List<PromiseSpec> PromiseOptions()
        {
            List<PromiseSpec> all = PromiseCatalog.Options(m_Rules);
            all.RemoveAll(s => m_Promises.Any(p => p.PartyId == PlayerPartyId && p.Status == PromiseStatus.Open && p.Spec.Equals(s)));
            return all;
        }

        public int CampaignPromisesMade(int partyId) =>
            m_Promises.Count(p => p.PartyId == partyId && !p.CoalitionTerm && p.MadeDay >= CampaignStartDay && p.MadeDay < NextElectionDay);

        /// <summary>The player's campaign promises something. Only during the campaign, at most three.</summary>
        public bool MakePromise(PromiseSpec spec, out string reason)
        {
            reason = null;
            if (!InCampaign)
            {
                reason = Translations.Mark("Promises are made in the campaign");
                return false;
            }

            if (CampaignPromisesMade(PlayerPartyId) >= MaxCampaignPromises)
            {
                reason = Translations.Mark("Three promises at most");
                return false;
            }

            if (m_Promises.Any(p => p.PartyId == PlayerPartyId && p.Status == PromiseStatus.Open && !p.CoalitionTerm && p.Spec.Equals(spec)))
            {
                reason = Translations.Mark("Already promised");
                return false;
            }

            AddPromise(PlayerPartyId, spec);
            Publish(NewsKind.Promise, "{0} promises: {1}", -1, 0, 0, args: new object[] { PlayerParty.Name, spec.AsText });
            return true;
        }

        /// <summary>How much of the party funds to spend on the coming campaign.</summary>
        public bool SetCampaignSpending(long cents)
        {
            if (cents < 0 || cents > PlayerParty.FundsCents)
            {
                return false;
            }

            PlayerParty.CampaignCents = cents;
            return true;
        }

        /// <summary>How far a party's campaign reaches voters, in basis points: word of mouth, plus what it spends (a euro per elector reaches everyone).</summary>
        public int CampaignReachBp(Party party)
        {
            long electors = Math.Max(1, Electorate.Electors);
            return (int)Math.Min(10_000, 3_000 + party.CampaignCents * 7_000 / (electors * 100));
        }

        Promise AddPromise(int partyId, PromiseSpec spec, int coalitionWith = -1)
        {
            var p = new Promise
            {
                Id = m_NextPromiseId++,
                PartyId = partyId,
                Spec = spec,
                MadeDay = Day,
                CoalitionTerm = coalitionWith >= 0,
                WithParty = coalitionWith,
                // Campaign promises run for the term they are made for; coalition terms for the current one.
                DueDay = coalitionWith >= 0 || !InCampaign ? NextElectionDay : ComputeNextElection(NextElectionDay + 1),
                Baseline = Measure(spec),
            };
            m_Promises.Add(p);
            return p;
        }

        long Measure(PromiseSpec s)
        {
            switch (s.Kind)
            {
                case PromiseKind.FreezeTax:
                case PromiseKind.CutTax: return m_Services.City.TaxRateBp(s.Target);
                case PromiseKind.Build: return m_Built.TryGetValue(s.Target ?? string.Empty, out int n) ? n : 0;
                case PromiseKind.Improve: return Electorate.TopicSatisfaction[(int)s.Topic];
                case PromiseKind.MoreJobs: return m_Services.City.UnemploymentRateBp;
                case PromiseKind.NoNewDebt: return m_Services.City.DebtCents;
                default: return 0;
            }
        }

        void StartCampaign()
        {
            Publish(NewsKind.Election, "The election campaign begins: choose up to three promises", -1, 0, 2);
            foreach (Party party in m_Parties)
            {
                if (party.IsPlayer)
                {
                    continue;
                }

                foreach (PromiseSpec goal in party.Goals.Take(2))
                {
                    AddPromise(party.Id, goal);
                }

                party.CampaignCents = party.FundsCents * 6 / 10;
            }
        }

        /// <summary>Settles promises: broken ones the day they break, the rest on the election's eve.</summary>
        void CheckPromises(bool eve)
        {
            foreach (Promise p in m_Promises)
            {
                if (p.Status != PromiseStatus.Open || Day < p.MadeDay)
                {
                    continue;
                }

                // Only those who govern can keep their word; the rest wait for their chance.
                bool governs = p.PartyId == MayorPartyId;
                if (!governs)
                {
                    if (eve && p.DueDay <= NextElectionDay) Lapse(p);
                    continue;
                }

                long now = Measure(p.Spec);
                PromiseStatus result = PromiseStatus.Open;
                switch (p.Spec.Kind)
                {
                    case PromiseKind.FreezeTax:
                        if (now > p.Baseline) result = PromiseStatus.Broken;
                        else if (eve && p.DueDay <= NextElectionDay) result = PromiseStatus.Kept;
                        break;
                    case PromiseKind.NoNewDebt:
                        if (now > DebtLimitCents(p.Baseline)) result = PromiseStatus.Broken;
                        else if (eve && p.DueDay <= NextElectionDay) result = PromiseStatus.Kept;
                        break;
                    case PromiseKind.Build:
                        if (now > p.Baseline) result = PromiseStatus.Kept;
                        else if (eve && p.DueDay <= NextElectionDay) result = PromiseStatus.Broken;
                        break;
                    case PromiseKind.BlockProject:
                        if (int.TryParse(p.Spec.Target, out int id) && Proposal(id) is Proposal target)
                        {
                            if (target.Stage == ProposalStage.Enacted) result = PromiseStatus.Broken;
                            else if (target.Settled || (eve && p.DueDay <= NextElectionDay)) result = PromiseStatus.Kept;
                        }

                        break;
                    default:
                        if (eve && p.DueDay <= NextElectionDay)
                        {
                            bool kept = p.Spec.Kind == PromiseKind.CutTax ? now < p.Baseline
                                : p.Spec.Kind == PromiseKind.MoreJobs ? now < p.Baseline
                                : now >= p.Baseline + ImproveTargetBp;
                            result = kept ? PromiseStatus.Kept : PromiseStatus.Broken;
                        }

                        break;
                }

                if (result != PromiseStatus.Open)
                {
                    SettlePromise(p, result);
                }
            }
        }

        void Lapse(Promise p)
        {
            p.Status = PromiseStatus.Lapsed;
            p.SettledDay = Day;
        }

        void SettlePromise(Promise p, PromiseStatus result)
        {
            p.Status = result;
            p.SettledDay = Day;
            Party party = m_Parties[p.PartyId];
            if (result == PromiseStatus.Kept)
            {
                party.TrustBp = Math.Min(9_500, party.TrustBp + 600);
                Publish(NewsKind.Promise, "Promise kept: {0}", party.Id, 3_000, 1, args: p.Spec.AsText);
                return;
            }

            party.TrustBp = Math.Max(500, party.TrustBp - 1_200);
            Publish(NewsKind.Scandal, "Promise broken: {0}", party.Id, -5_000, 2, decayDays: 120, args: p.Spec.AsText);
            if (p.CoalitionTerm && p.WithParty >= 0 && m_Coalition.Remove(p.WithParty))
            {
                Publish(NewsKind.Coalition, "{0} leaves the government over a broken agreement", -1, 0, 2, args: m_Parties[p.WithParty].Name);
            }
        }

        // ------------------------------------------------------------------ real failures

        /// <summary>
        /// A real failure another system noticed: a project over budget or
        /// late, a disaster handled badly. <paramref name="subject"/> is a name
        /// or a <see cref="LocalText"/> ("the bridge over {0}"). Big enough failures become
        /// scandals for the mayor's party; there is no other way to have one.
        /// </summary>
        public void ReportFailure(FailureKind kind, object subject, long expected, long actual, MapPoint? where = null)
        {
            int severity;
            switch (kind)
            {
                case FailureKind.CostOverrun:
                case FailureKind.Delay:
                    severity = expected <= 0 ? 0 : (int)Math.Min(20_000, (actual - expected) * 10_000 / expected);
                    if (severity < (kind == FailureKind.CostOverrun ? 2_500 : 5_000)) return;
                    break;
                case FailureKind.Outage:
                    // Expected and actual are the share of buildings supplied, out of 10 000:
                    // a tenth of the city without is a scandal, half of it a big one.
                    severity = (int)Math.Max(0, Math.Min(10_000, expected - actual));
                    if (severity < 1_000) return;
                    break;
                default:
                    // Disaster response: expected and actual are a quality out of 10 000.
                    severity = (int)Math.Max(0, Math.Min(10_000, expected - actual)) * 2;
                    if (severity < 3_000) return;
                    break;
            }

            Party mayor = MayorParty;
            mayor.TrustBp = Math.Max(500, mayor.TrustBp - Math.Min(3_000, severity / 4));
            string headline = kind == FailureKind.CostOverrun ? Translations.Mark("Scandal: {0} runs far over budget")
                : kind == FailureKind.Delay ? Translations.Mark("Scandal: {0} is badly delayed")
                : kind == FailureKind.Outage ? Translations.Mark("Scandal: {0} drags on for days")
                : Translations.Mark("Scandal: {0} was handled poorly");
            Publish(NewsKind.Scandal, headline, mayor.Id, -Math.Min(8_000, 2_000 + severity / 2), 3, decayDays: 150,
                location: where, radius: where.HasValue ? 1_500 : 0, args: subject);
            Scandals++;

            // A big scandal lets the opposition move against the mayor, when it could win.
            int opposition = TotalSeats(m_Rules.MayorFrom) - CoalitionSeats(m_Rules.MayorFrom);
            bool open = m_Proposals.Any(p => p.Kind == Decisions.NoConfidence && p.IsOpen);
            if (severity >= 5_000 && !open && opposition * 2 > TotalSeats(m_Rules.MayorFrom) - 1)
            {
                int mover = m_Parties.Where(p => !m_Coalition.Contains(p.Id) && !p.IsPlayer).OrderByDescending(p => SeatsIn(m_Rules.MayorFrom).ElementAtOrDefault(p.Id)).Select(p => p.Id).DefaultIfEmpty(-1).First();
                if (mover >= 0)
                {
                    TableNoConfidence(mover);
                }
            }
        }

        public int Scandals { get; private set; }

        /// <summary>A motion of no confidence in the mayor, tabled by a party (the player's, in opposition, too).</summary>
        public Proposal TableNoConfidence(int byParty)
        {
            if (byParty == MayorPartyId || m_Proposals.Any(p => p.Kind == Decisions.NoConfidence && p.IsOpen))
            {
                return null;
            }

            Publish(NewsKind.Vote, "{0} tables a motion of no confidence in the mayor", MayorPartyId, -1_500, 2, args: m_Parties[byParty].Name);
            return Submit(new ProposalRequest { Kind = Decisions.NoConfidence, Title = "No confidence in the mayor", SponsorParty = byParty });
        }

        void NoConfidenceResult(Proposal p, VoteRecord record)
        {
            if (!record.Passed || (PlayerKeepsOffice && PlayerIsMayor))
            {
                Publish(NewsKind.Vote, "The mayor survives a motion of no confidence", MayorPartyId, 800, 1);
                Settle(p, ProposalStage.Rejected);
                return;
            }

            // The largest party that voted for it takes the office, with those who backed the motion.
            Party next = m_Parties.Where(x => record.ByParty[x.Id] == Vote.For)
                .OrderByDescending(x => SeatsIn(m_Rules.MayorFrom).ElementAtOrDefault(x.Id)).ThenBy(x => x.Id).First();
            bool playerWasMayor = PlayerIsMayor;
            MayorPartyId = next.Id;
            MayorTerms = 1;
            m_Coalition.Clear();
            foreach (Party x in m_Parties)
            {
                if (record.ByParty[x.Id] == Vote.For) m_Coalition.Add(x.Id);
            }

            Publish(NewsKind.Vote, "Motion of no confidence passes: {0} takes over the town", next.Id, 0, 3, args: next.Name);
            Enact(p);
            if (playerWasMayor && !PlayerIsMayor)
            {
                Publish(NewsKind.Election, "You are in opposition until the next election", -1, 0, 3);
            }
        }

        /// <summary>Something was built that promises may be about ("park", "transit", "social_housing", "school", "road").</summary>
        public void ReportBuilt(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return;
            m_Built[tag] = (m_Built.TryGetValue(tag, out int n) ? n : 0) + 1;
        }

        // ------------------------------------------------------------------ elections

        long ComputeNextElection(long fromDay)
        {
            GameCalendar.CivilFromDays(fromDay, out int y, out int m, out int d);
            CalendarDate next = m_Rules.NextElection(new CalendarDate(y, m, d), m_StartYear);
            return GameCalendar.DaysFromCivil(next.Year, next.Month, next.Day);
        }

        /// <summary>Who each household would vote for today, for the polls.</summary>
        void Poll()
        {
            Array.Clear(m_Poll, 0, m_Poll.Length);
            IReadOnlyList<VoterHousehold> voters = Electorate.Voters;
            IReadOnlyList<HouseholdOpinion> opinions = Electorate.Opinions;
            for (int i = 0; i < voters.Count; i++)
            {
                int best = Choose(opinions[i], Day / 7, false);
                opinions[i].Intention = best;
                if (best >= 0) m_Poll[best] += Math.Max(0, voters[i].Electors);
            }

            if (voters.Count == 0)
            {
                for (int i = 0; i < m_Parties.Count; i++) m_Poll[i] = m_Parties[i].LastVotes;
            }
        }

        int Choose(HouseholdOpinion o, long salt, bool freshCandidate)
        {
            int best = -1, bestU = int.MinValue;
            foreach (Party party in m_Parties)
            {
                int u = Electorate.Utility(o, party, this, m_Promises, m_Seed, salt);
                if (freshCandidate && party.Id == MayorPartyId) u -= (o.ApprovalBp - 5_000) / 50;
                if (u > bestU)
                {
                    bestU = u;
                    best = party.Id;
                }
            }

            return best;
        }

        void HoldElection()
        {
            long day = NextElectionDay;
            bool freshCandidate = m_Rules.MaxConsecutiveTerms > 0 && MayorTerms >= m_Rules.MaxConsecutiveTerms;
            if (freshCandidate)
            {
                Publish(NewsKind.Election, "The mayor cannot stand again: {0} fields a new candidate", MayorPartyId, 0, 1, args: MayorParty.Name);
            }

            var votes = new long[m_Parties.Count];
            long turnout = 0;
            IReadOnlyList<VoterHousehold> voters = Electorate.Voters;
            IReadOnlyList<HouseholdOpinion> opinions = Electorate.Opinions;
            for (int i = 0; i < voters.Count; i++)
            {
                VoterHousehold v = voters[i];
                HouseholdOpinion o = opinions[i];
                if (v.Electors <= 0 || PoliticsRandom.Bp(PoliticsRandom.Hash(m_Seed, 0xE1EC, v.Id, day)) >= Electorate.TurnoutBp(o, v))
                {
                    continue;
                }

                int choice = Choose(o, day, freshCandidate);
                if (choice >= 0)
                {
                    votes[choice] += v.Electors;
                    turnout += v.Electors;
                }
            }

            if (turnout == 0)
            {
                // No electors yet: the parties keep their standing.
                for (int i = 0; i < votes.Length; i++) votes[i] = Math.Max(1, m_Parties[i].LastVotes * m_Parties[i].TrustBp / 5_000);
            }

            var result = new ElectionResult { Day = day, Electors = Electorate.Electors, Turnout = turnout, Votes = votes };
            foreach (BodyView body in m_Rules.Bodies)
            {
                int seats = m_Rules.SeatsFor(body.Id, Electorate.Electors);
                int[] allocated = m_Rules.AllocateSeats(body.Id, votes, seats, (uint)(m_Seed ^ (ulong)day));
                m_Seats[body.Id] = allocated;
                result.Seats[body.Id] = allocated;
            }

            int[] mayorBody = m_Seats.TryGetValue(m_Rules.MayorFrom, out int[] mb) ? mb : new int[votes.Length];
            int winner = 0;
            for (int i = 1; i < votes.Length; i++)
            {
                if (votes[i] > votes[winner] || (votes[i] == votes[winner] && mayorBody[i] > mayorBody[winner])) winner = i;
            }

            bool playerWasMayor = PlayerIsMayor;
            if (PlayerKeepsOffice)
            {
                winner = PlayerPartyId;
            }

            MayorTerms = winner == MayorPartyId && !freshCandidate ? MayorTerms + 1 : 1;
            MayorPartyId = winner;
            result.MayorParty = winner;
            result.PlayerWon = winner == PlayerPartyId;

            foreach (Party p in m_Parties)
            {
                p.LastVotes = votes[p.Id];
                p.FundsCents = Math.Max(0, p.FundsCents - p.CampaignCents);
                p.CampaignCents = 0;
            }

            // Promises of parties that will not govern lapse with the defeat.
            foreach (Promise pr in m_Promises)
            {
                if (pr.Status == PromiseStatus.Open && pr.PartyId != MayorPartyId) Lapse(pr);
            }

            m_Elections.Add(result);
            if (PlayerIsMayor)
            {
                m_Coalition.Clear();
                m_Coalition.Add(PlayerPartyId);
                Publish(NewsKind.Election, playerWasMayor ? "{0} is re-elected" : "{0} wins the election", PlayerPartyId, 2_000, 3, args: PlayerParty.Name);
                if (!CoalitionHasMajority)
                {
                    Publish(NewsKind.Coalition, "{0} has no majority in the assembly: votes need partners", -1, 0, 2, args: PlayerParty.Name);
                }
            }
            else
            {
                FormAiCoalition();
                Publish(NewsKind.Election, "{0} wins the election; you lead the opposition", MayorPartyId, 2_000, 3, args: MayorParty.Name);
            }

            NextElectionDay = ComputeNextElection(day + 1);
            for (int i = 0; i < votes.Length; i++) m_Poll[i] = votes[i];
            ElectionHeld?.Invoke(result);
        }

        void NationalElection()
        {
            int Shift(int axis, int k) => PMath.Clamp(National.Ideology[(Axis)axis] + Draw(0x4A73, k * 4 + axis, -80, 81), -90, 90);
            long k = National.NextElectionDay;
            National.Ideology = new Ideology(Shift(0, (int)k), Shift(1, (int)k), Shift(2, (int)k), Shift(3, (int)k));
            National.TransferFactorBp = 10_000 - National.Ideology.Economy * 10;
            National.NextElectionDay += 4 * 365 + 1;
            Publish(NewsKind.National, "A new national government takes office", -1, 0, 1);
            if (National.Budget.Year != 0)
            {
                SetStateBudget(National.Budget.Year); // the new government's own line for the rest of the year
            }

        }

        // ------------------------------------------------------------------ AI

        /// <summary>
        /// An AI mayor governs by its party's line: it moves taxes towards
        /// what its party believes in (through the assembly where the
        /// ruleset requires) and sets an agenda other systems carry out.
        /// </summary>
        void AiMayor(int month)
        {
            Party mayor = MayorParty;
            m_MayorAgenda.Clear();
            foreach (Promise p in m_Promises)
            {
                if (p.PartyId == mayor.Id && p.Status == PromiseStatus.Open && p.Spec.Kind == PromiseKind.Build)
                {
                    m_MayorAgenda.Add("build:" + p.Spec.Target);
                }
            }

            foreach (Axis a in new[] { Axis.Economy, Axis.Environment, Axis.Growth, Axis.Social })
            {
                m_MayorAgenda.Add($"stance:{a.ToString().ToLowerInvariant()}:{mayor.Ideology[a]}");
            }

            if (month != 1)
            {
                return;
            }

            foreach (TaxView tax in m_Rules.MunicipalTaxes)
            {
                int now = m_Services.City.TaxRateBp(tax.Id);
                if (now <= 0) now = tax.DefaultRateBp;
                int target = TargetRate(tax, mayor.Ideology.Economy);
                int step = (target - now) / 2;
                if (Math.Abs(step) < 1 || m_Proposals.Any(p => p.IsOpen && p.Effect.Kind == Decisions.TaxRate && p.Effect.Target == tax.Id))
                {
                    continue;
                }

                SubmitTaxChange(tax, now + step, mayor.Id);
            }
        }

        static int TargetRate(TaxView tax, int economy) =>
            economy >= 0
                ? tax.DefaultRateBp - (tax.DefaultRateBp - tax.MinRateBp) * economy / 100
                : tax.DefaultRateBp + (tax.MaxRateBp - tax.DefaultRateBp) * -economy / 100;

        Proposal SubmitTaxChange(TaxView tax, int rateBp, int sponsor)
        {
            int now = m_Services.City.TaxRateBp(tax.Id);
            if (now <= 0) now = tax.DefaultRateBp;
            rateBp = PMath.Clamp(rateBp, tax.MinRateBp, tax.MaxRateBp);
            bool raise = rateBp > now;
            var city = new int[Topics.Count];
            city[(int)Topic.Taxes] = raise ? -2_000 : 2_000;
            city[(int)Topic.Services] = raise ? 800 : -800;
            return Submit(new ProposalRequest
            {
                Kind = Decisions.TaxRate,
                Title = raise ? "Raise {0}" : "Cut {0}",
                TitleArgs = new object[] { tax.Name },
                SponsorParty = sponsor,
                Stance = new Ideology(raise ? -50 : 50, 0, 0, 0),
                CityImpactBp = city,
                Effect = new ProposalEffect { Kind = Decisions.TaxRate, Target = tax.Id, Value = rateBp },
            });
        }

        /// <summary>Opposition parties table motions for what they want: lower or higher taxes, by their line.</summary>
        void OppositionMotions()
        {
            foreach (Party party in m_Parties)
            {
                if (party.IsPlayer || m_Coalition.Contains(party.Id) || SeatsIn(m_Rules.MayorFrom).ElementAtOrDefault(party.Id) == 0)
                {
                    continue;
                }

                foreach (TaxView tax in m_Rules.MunicipalTaxes)
                {
                    int now = m_Services.City.TaxRateBp(tax.Id);
                    if (now <= 0) now = tax.DefaultRateBp;
                    int target = TargetRate(tax, party.Ideology.Economy);
                    if (Math.Abs(target - now) * 5 >= Math.Max(1, tax.MaxRateBp - tax.MinRateBp)
                        && !m_Proposals.Any(p => p.IsOpen && p.Effect.Kind == Decisions.TaxRate && p.Effect.Target == tax.Id))
                    {
                        SubmitTaxChange(tax, now + (target - now) / 2, party.Id);
                        break;
                    }
                }
            }
        }

        /// <summary>The citizen opinion feed: once a month, what residents complain or brag about most.</summary>
        void CitizenVoices()
        {
            if (Electorate.Electors == 0)
            {
                return;
            }

            int worst = 0, best = 0;
            for (int t = 1; t < Topics.Count; t++)
            {
                if (Electorate.TopicSatisfaction[t] < Electorate.TopicSatisfaction[worst]) worst = t;
                if (Electorate.TopicSatisfaction[t] > Electorate.TopicSatisfaction[best]) best = t;
            }

            if (Electorate.TopicSatisfaction[worst] < 4_000)
            {
                Publish(NewsKind.Citizens, Complaint((Topic)worst), MayorPartyId, -(5_000 - Electorate.TopicSatisfaction[worst]) / 2, 1, decayDays: 30);
            }
            else if (Electorate.TopicSatisfaction[best] > 7_000 && Day % 3 == 0)
            {
                Publish(NewsKind.Citizens, Praise((Topic)best), MayorPartyId, (Electorate.TopicSatisfaction[best] - 5_000) / 3, 0, decayDays: 30);
            }
        }

        static string Complaint(Topic t)
        {
            switch (t)
            {
                case Topic.Commute: return Translations.Mark("Residents are fed up with their commutes");
                case Topic.Housing: return Translations.Mark("Residents say homes cost too much");
                case Topic.Services: return Translations.Mark("Residents miss schools, clinics and parks nearby");
                case Topic.Pollution: return Translations.Mark("Residents complain about dirty air");
                case Topic.Noise: return Translations.Mark("Residents complain about noise");
                case Topic.Safety: return Translations.Mark("Residents feel unsafe in their streets");
                case Topic.Jobs: return Translations.Mark("Residents cannot find work");
                default: return Translations.Mark("Residents say local taxes are too high");
            }
        }

        static string Praise(Topic t)
        {
            switch (t)
            {
                case Topic.Commute: return Translations.Mark("Residents praise how easy it is to get around");
                case Topic.Housing: return Translations.Mark("Residents find homes affordable");
                case Topic.Services: return Translations.Mark("Residents are pleased with public services");
                case Topic.Pollution: return Translations.Mark("Residents enjoy the clean air");
                case Topic.Noise: return Translations.Mark("Residents enjoy quiet streets");
                case Topic.Safety: return Translations.Mark("Residents feel safe");
                case Topic.Jobs: return Translations.Mark("Residents find work easily");
                default: return Translations.Mark("Residents find local taxes fair");
            }
        }

        // ------------------------------------------------------------------ helpers

        int Draw(long stream, long k, int min, int maxExclusive) => PoliticsRandom.Range(PoliticsRandom.Hash(m_Seed, stream, k), min, maxExclusive);

        NewsItem Publish(NewsKind kind, [Localised] string headline, int partyId, int sentiment, int importance, Proposal about = null,
            int decayDays = 60, MapPoint? location = null, int radius = 0, object args = null)
        {
            var n = new NewsItem
            {
                Day = Day,
                Kind = kind,
                Headline = headline,
                Args = args == null ? Array.Empty<object>() : args as object[] ?? (args is string[] many ? Array.ConvertAll(many, x => (object)x) : new[] { args }),
                PartyId = partyId,
                Sentiment = sentiment,
                Importance = importance,
                DecayDays = decayDays,
            };
            if (about != null && about.HasLocation)
            {
                n.HasLocation = true;
                n.Location = about.Location;
                n.RadiusM = Math.Max(about.RadiusM, 500);
            }
            else if (location.HasValue)
            {
                n.HasLocation = true;
                n.Location = location.Value;
                n.RadiusM = radius;
            }

            return News.Publish(n);
        }
    }

    public enum FailureKind : byte
    {
        /// <summary>A project cost more than budgeted (expected and actual in cents).</summary>
        CostOverrun,

        /// <summary>A project finished late (expected and actual durations in days).</summary>
        Delay,

        /// <summary>A disaster was handled poorly (expected and actual response quality, 0 to 10 000).</summary>
        DisasterResponse,

        /// <summary>Power or water out for days (expected and actual share of buildings supplied, 0 to 10 000; see <see cref="PoliticsWorld.ReportOutage"/>).</summary>
        Outage,
    }
}
