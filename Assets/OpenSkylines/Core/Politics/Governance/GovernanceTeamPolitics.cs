using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Politics
{
    /// <summary>What a team member (or a former one) says or does in public.</summary>
    public enum TeamStatementKind : byte
    {
        /// <summary>A member criticises the head of government in public.</summary>
        SpokeOut,

        /// <summary>A party colleague the game plays left their office in protest.</summary>
        ResignedInProtest,

        /// <summary>Someone left the governing party for another (<see cref="TeamStatement.PartyId"/>).</summary>
        ChangedParty,

        /// <summary>Someone stands against the head of government at the next election.</summary>
        RunsAgainstMayor,

        /// <summary>During the campaign, a runner campaigns against their old team.</summary>
        Campaigns,
    }

    /// <summary>
    /// One public statement of the team's politics, for the news: the
    /// governance model says what happened and how good it is for whom; the
    /// rules layer publishes it in the politics news, which moves opinion.
    /// </summary>
    public sealed class TeamStatement
    {
        public TeamStatementKind Kind { get; internal set; }

        /// <summary>Who: a player, or <see cref="GovernanceActors.Ai"/> for a party colleague the game plays.</summary>
        public int Player { get; internal set; }

        /// <summary>The office they hold, or the one they left (see <see cref="Former"/>), or null.</summary>
        public string Office { get; internal set; }

        /// <summary>They no longer hold <see cref="Office"/>.</summary>
        public bool Former { get; internal set; }

        /// <summary>The party they joined or run for, or -1 (an independent).</summary>
        public int PartyId { get; internal set; } = -1;

        /// <summary>How good the story is for the governing party, -10 000 to 0.</summary>
        public int MayorSentiment { get; internal set; }

        /// <summary>How good it is for <see cref="PartyId"/>, 0 to 10 000.</summary>
        public int PartySentiment { get; internal set; }

        public long AtMs { get; internal set; }
    }

    /// <summary>What a former team member does next.</summary>
    public enum FormerMemberFate : byte
    {
        Undecided,

        /// <summary>Stands against the head of government at the next election, to win the job back or replace them.</summary>
        RunsAgainstMayor,

        /// <summary>Left for another party and campaigns for it against the old team.</summary>
        ChangedParty,
    }

    /// <summary>Someone who was dismissed from the team or left it in protest. They stay in the game.</summary>
    public sealed class FormerMember
    {
        public int Player { get; internal set; }
        public string Office { get; internal set; }
        public long LeftMs { get; internal set; }

        /// <summary>Fired (true) or resigned in protest (false).</summary>
        public bool Dismissed { get; internal set; }

        public FormerMemberFate Fate { get; internal set; }

        /// <summary>The party they joined or run for, or -1.</summary>
        public int PartyId { get; internal set; } = -1;
    }

    /// <summary>A party colleague the game plays in an office of the team, and how loyal they are to the head.</summary>
    public sealed class AiColleague
    {
        /// <summary>0 (about to quit) to 10 000; new appointees start at <see cref="GovernanceState.StartLoyaltyBp"/>.</summary>
        public int LoyaltyBp { get; internal set; } = GovernanceState.StartLoyaltyBp;

        /// <summary>Calendar time they last spoke out, or <see cref="long.MinValue"/>.</summary>
        public long SpokeOutMs { get; internal set; } = long.MinValue;
    }

    /// <summary>What the team's politics reads from the rest of politics once a month.</summary>
    public struct TeamClimate
    {
        /// <summary>The head of government's approval, 0 to 10 000.</summary>
        public int ApprovalBp;

        /// <summary>The governing party.</summary>
        public int MayorPartyId;

        /// <summary>The local election campaign is on.</summary>
        public bool InCampaign;

        /// <summary>How many local elections have been held: a change means one just was.</summary>
        public int ElectionsHeld;

        /// <summary>Every party, by id (to pick where a defector goes); may be null.</summary>
        public IReadOnlyList<Party> Parties;
    }

    /// <summary>
    /// The team's own politics (issue #328): party colleagues the game plays
    /// grow less loyal when the head is unpopular, when colleagues are fired
    /// and when responsibilities are taken back from them; an unhappy one
    /// criticises the head in public, and at worst resigns in protest. Former
    /// members stay in the game: a fired one runs against the head at the
    /// next election, one who quit joins the rival party closest to the old
    /// line; people decide that themselves (<see cref="SpeakOut"/>,
    /// <see cref="ChangeParty"/>, <see cref="RunAgainstMayor"/>). Everything
    /// said in public comes out as a <see cref="TeamStatement"/> through
    /// <see cref="Spoke"/>, which the rules layer turns into news. Deterministic:
    /// fixed rules, no randomness, script order.
    /// </summary>
    public sealed partial class GovernanceState
    {
        public const int StartLoyaltyBp = 7_000;

        /// <summary>Below this a colleague criticises the head in public.</summary>
        public const int SpeakOutBelowBp = 4_000;

        /// <summary>Below this a colleague resigns in protest.</summary>
        public const int ResignBelowBp = 1_500;

        /// <summary>A dismissal shakes every other colleague by this much.</summary>
        public const int DismissalShockBp = 1_500;

        /// <summary>Taking back responsibilities from a colleague costs this much of their loyalty.</summary>
        public const int DelegationCutShockBp = 2_000;

        /// <summary>Handing a colleague more pleases them this much.</summary>
        public const int DelegationGiftBp = 500;

        public const int AiSpeakOutEveryDays = 90;
        public const int HumanSpeakOutEveryDays = 30;

        /// <summary>A former colleague the game plays decides what to do this long after leaving.</summary>
        public const int FormerDecidesAfterDays = 30;

        const int MaxFormer = 20;
        const long MsPerDay = 86_400_000L;
        const int MonthDays = 30;

        readonly SortedDictionary<string, AiColleague> m_Colleagues = new SortedDictionary<string, AiColleague>(StringComparer.Ordinal);
        readonly List<FormerMember> m_Former = new List<FormerMember>();
        readonly SortedDictionary<int, int> m_PartyOf = new SortedDictionary<int, int>();
        readonly SortedSet<int> m_Running = new SortedSet<int>();
        long m_TeamMonth = -1;
        int m_ElectionsSeen = -1;

        /// <summary>Something the team said or did in public: publish it in the news.</summary>
        public event Action<TeamStatement> Spoke;

        /// <summary>People and colleagues who were fired or quit in protest, oldest first (at most 20).</summary>
        public IReadOnlyList<FormerMember> FormerMembers => m_Former;

        /// <summary>The party a player changed to, or -1 (the one they started in).</summary>
        public int PartyOf(int player) => m_PartyOf.TryGetValue(player, out int p) ? p : -1;

        /// <summary>The player has declared they stand against the head at the next election.</summary>
        public bool IsRunningAgainstHead(int player) => m_Running.Contains(player);

        /// <summary>How loyal the party colleague the game plays in <paramref name="officeId"/> is (0 to 10 000), or -1 when the AI does not hold that team office. Reading only.</summary>
        public int LoyaltyOf(string officeId)
        {
            OfficeDefinition o = Definition.Office(officeId);
            if (o == null || !IsTeamOffice(o) || !Holds(GovernanceActors.Ai, officeId))
            {
                return -1;
            }

            return m_Colleagues.TryGetValue(officeId, out AiColleague c) ? c.LoyaltyBp : StartLoyaltyBp;
        }

        /// <summary>The party colleague the game plays in <paramref name="officeId"/> (created with the starting loyalty on first use), or null when the AI does not hold it.</summary>
        public AiColleague Colleague(string officeId)
        {
            OfficeDefinition o = Definition.Office(officeId);
            if (o == null || !IsTeamOffice(o) || !Holds(GovernanceActors.Ai, officeId))
            {
                return null;
            }

            if (!m_Colleagues.TryGetValue(officeId, out AiColleague c))
            {
                c = new AiColleague();
                m_Colleagues[officeId] = c;
            }

            return c;
        }

        /// <summary>An office of the head's team: appointed, on the player's level.</summary>
        public bool IsTeamOffice(OfficeDefinition o) =>
            o != null && o.Filling == OfficeFilling.Appointment && o.Level == Definition.PlayerLevel;

        /// <summary>The team offices <paramref name="player"/> holds, in script order.</summary>
        public IEnumerable<OfficeDefinition> TeamOfficesOf(int player) => Definition.Offices.Where(o => IsTeamOffice(o) && Holds(player, o.Id));

        // ---- what people decide ---------------------------------------------

        /// <summary>True when <paramref name="player"/>, a person in the team (not its head), may criticise the head in public now.</summary>
        public bool CanSpeakOut(int player) =>
            GovernanceActors.IsHuman(player) && player != Head && TeamOfficesOf(player).Any() && !SpokeRecently(player);

        /// <summary>A person in the team criticises the head in public: it moves opinion against the governing party.</summary>
        public GovernanceResult SpeakOut(int player)
        {
            OfficeDefinition office = GovernanceActors.IsHuman(player) ? TeamOfficesOf(player).FirstOrDefault() : null;
            if (office == null || player == Head)
            {
                return GovernanceResult.Refused(Translations.Mark("Only a member of the team can speak out against its head"));
            }

            if (SpokeRecently(player))
            {
                return GovernanceResult.Refused(Translations.Mark("You spoke out recently; wait a while"));
            }

            m_HumanSpokeMs[player] = NowMs;
            Say(TeamStatementKind.SpokeOut, player, office.Id, false, -1, -1_500, 0);
            return GovernanceResult.Done;
        }

        readonly SortedDictionary<int, long> m_HumanSpokeMs = new SortedDictionary<int, long>();

        bool SpokeRecently(int player) =>
            m_HumanSpokeMs.TryGetValue(player, out long at) && NowMs - at < HumanSpeakOutEveryDays * MsPerDay;

        /// <summary>True when <paramref name="player"/>, a person who is not the head, may change party.</summary>
        public bool CanChangeParty(int player) => GovernanceActors.IsHuman(player) && player != Head;

        /// <summary>
        /// A person leaves for party <paramref name="partyId"/> (back to
        /// <paramref name="homePartyId"/>, the one players start in, clears it).
        /// A defector cannot stay in the team: they leave its offices.
        /// </summary>
        public GovernanceResult ChangeParty(int player, int partyId, int homePartyId)
        {
            if (!CanChangeParty(player))
            {
                return GovernanceResult.Refused(Translations.Mark("The head of government cannot leave their party"));
            }

            int now = PartyOf(player) < 0 ? homePartyId : PartyOf(player);
            if (partyId < 0 || partyId == now)
            {
                return GovernanceResult.Refused(Translations.Mark("You are already in that party"));
            }

            string left = LeaveTeam(player);
            if (partyId == homePartyId)
            {
                m_PartyOf.Remove(player);
            }
            else
            {
                m_PartyOf[player] = partyId;
            }

            Say(TeamStatementKind.ChangedParty, player, left ?? FormerOfficeOf(player), left != null || FormerOfficeOf(player) != null, partyId, -1_500, 1_500);
            return GovernanceResult.Done;
        }

        /// <summary>True when <paramref name="player"/>, a person who is not the head, may declare they run against the head.</summary>
        public bool CanRunAgainstMayor(int player) => GovernanceActors.IsHuman(player) && player != Head && !m_Running.Contains(player);

        /// <summary>A person stands against the head at the next election (for their party, if they changed it). Standing, they leave the team.</summary>
        public GovernanceResult RunAgainstMayor(int player)
        {
            if (!GovernanceActors.IsHuman(player) || player == Head)
            {
                return GovernanceResult.Refused(Translations.Mark("The head of government cannot run against themselves"));
            }

            if (m_Running.Contains(player))
            {
                return GovernanceResult.Refused(Translations.Mark("You are already running"));
            }

            string left = LeaveTeam(player);
            m_Running.Add(player);
            Say(TeamStatementKind.RunsAgainstMayor, player, left ?? FormerOfficeOf(player), left != null || FormerOfficeOf(player) != null, PartyOf(player), -1_500, 500);
            return GovernanceResult.Done;
        }

        // Leaves every team office; returns the first one left, or null.
        string LeaveTeam(int player)
        {
            string first = null;
            foreach (OfficeDefinition o in TeamOfficesOf(player).ToList())
            {
                m_Holders[o.Id].RemoveAll(h => h.Player == player);
                Record(GovernanceEventKind.Resigned, o.Id, player, player);
                first = first ?? o.Id;
            }

            return first;
        }

        string FormerOfficeOf(int player) => m_Former.LastOrDefault(f => f.Player == player)?.Office;

        // ---- hooks from the team's changes -----------------------------------

        // Someone was fired: they become a former member, and the rest of the team is shaken.
        void OnDismissed(string officeId, int target)
        {
            OfficeDefinition o = Definition.Office(officeId);
            if (!IsTeamOffice(o))
            {
                return;
            }

            if (target == GovernanceActors.Ai)
            {
                m_Colleagues.Remove(officeId);
            }

            AddFormer(target, officeId, dismissed: true);
            foreach (OfficeDefinition other in TeamOfficesOf(GovernanceActors.Ai).ToList())
            {
                AiColleague c = Colleague(other.Id);
                c.LoyaltyBp = Math.Max(0, c.LoyaltyBp - DismissalShockBp);
            }
        }

        // The appointer changed what a holder may do: taking things back hurts, giving more pleases.
        void OnDelegationChanged(string officeId, int target, IReadOnlyList<string> before, IReadOnlyList<string> after)
        {
            AiColleague c = target == GovernanceActors.Ai ? Colleague(officeId) : null;
            if (c == null)
            {
                return;
            }

            if (before.Any(g => !after.Contains(g)))
            {
                c.LoyaltyBp = Math.Max(0, c.LoyaltyBp - DelegationCutShockBp);
            }
            else if (after.Any(g => !before.Contains(g)))
            {
                c.LoyaltyBp = Math.Min(10_000, c.LoyaltyBp + DelegationGiftBp);
            }
        }

        void AddFormer(int player, string officeId, bool dismissed)
        {
            m_Former.Add(new FormerMember { Player = player, Office = officeId, LeftMs = NowMs, Dismissed = dismissed });
            if (m_Former.Count > MaxFormer)
            {
                m_Former.RemoveAt(0);
            }
        }

        // ---- once a month ------------------------------------------------------

        /// <summary>
        /// Steps the team's politics; call it every tick (it acts once per
        /// 30-day month of <see cref="NowMs"/>, and once after each election).
        /// Party colleagues the game plays judge the head, speak out or quit;
        /// former colleagues decide what to do and campaign. Returns true when
        /// this call began a new month (not the first one seen): the moment
        /// for the game's monthly duties in the offices it runs (<see cref="OfficeAi"/>).
        /// </summary>
        public bool StepTeam(in TeamClimate climate)
        {
            if (m_ElectionsSeen != climate.ElectionsHeld)
            {
                if (m_ElectionsSeen >= 0)
                {
                    AfterElection();
                }

                m_ElectionsSeen = climate.ElectionsHeld;
            }

            long month = Math.Max(0, NowMs) / MsPerDay / MonthDays;
            if (month == m_TeamMonth)
            {
                return false;
            }

            bool first = m_TeamMonth < 0;
            m_TeamMonth = month;
            if (first)
            {
                return false;
            }

            // Forget colleagues who are no longer there (their term ended, the office was taken).
            foreach (string gone in m_Colleagues.Keys.Where(k => !Holds(GovernanceActors.Ai, k)).ToList())
            {
                m_Colleagues.Remove(gone);
            }

            if (GovernanceActors.IsHuman(Head))
            {
                JudgeTheHead(climate);
            }

            DecideFormers(climate);
            if (climate.InCampaign)
            {
                Campaign();
            }

            return true;
        }

        void JudgeTheHead(in TeamClimate climate)
        {
            int target = PMathClamp(1_000 + climate.ApprovalBp * 3 / 4, 0, 10_000);
            foreach (OfficeDefinition o in Definition.Offices.Where(o => IsTeamOffice(o) && Holds(GovernanceActors.Ai, o.Id)).ToList())
            {
                AiColleague c = Colleague(o.Id);

                // How they feel now decides what they do; then the month's mood moves them.
                if (c.LoyaltyBp < ResignBelowBp)
                {
                    m_Holders[o.Id].RemoveAll(h => h.Player == GovernanceActors.Ai);
                    m_Colleagues.Remove(o.Id);
                    Record(GovernanceEventKind.Resigned, o.Id, GovernanceActors.Ai, GovernanceActors.Ai);
                    AddFormer(GovernanceActors.Ai, o.Id, dismissed: false);
                    Say(TeamStatementKind.ResignedInProtest, GovernanceActors.Ai, o.Id, true, -1, -2_000, 0);
                    continue;
                }

                if (c.LoyaltyBp < SpeakOutBelowBp && (c.SpokeOutMs == long.MinValue || NowMs - c.SpokeOutMs >= AiSpeakOutEveryDays * MsPerDay))
                {
                    c.SpokeOutMs = NowMs;
                    Say(TeamStatementKind.SpokeOut, GovernanceActors.Ai, o.Id, false, -1, -(1_000 + (SpeakOutBelowBp - c.LoyaltyBp) / 2), 0);
                }

                c.LoyaltyBp = PMathClamp(c.LoyaltyBp + (target - c.LoyaltyBp) / 4, 0, 10_000);
            }
        }

        void DecideFormers(in TeamClimate climate)
        {
            foreach (FormerMember f in m_Former)
            {
                if (f.Player != GovernanceActors.Ai || f.Fate != FormerMemberFate.Undecided || NowMs - f.LeftMs < FormerDecidesAfterDays * MsPerDay)
                {
                    continue;
                }

                int party = f.Dismissed ? -1 : ClosestRival(climate);
                if (party < 0)
                {
                    // Fired (or nowhere to go): they stand against the head to win the job back or replace them.
                    f.Fate = FormerMemberFate.RunsAgainstMayor;
                    Say(TeamStatementKind.RunsAgainstMayor, f.Player, f.Office, true, -1, -1_500, 0);
                }
                else
                {
                    f.Fate = FormerMemberFate.ChangedParty;
                    f.PartyId = party;
                    Say(TeamStatementKind.ChangedParty, f.Player, f.Office, true, party, -1_500, 1_500);
                }
            }
        }

        // The rival party nearest the governing party's line, or -1.
        static int ClosestRival(in TeamClimate climate)
        {
            IReadOnlyList<Party> parties = climate.Parties;
            if (parties == null || climate.MayorPartyId < 0 || climate.MayorPartyId >= parties.Count)
            {
                return -1;
            }

            Ideology line = parties[climate.MayorPartyId].Ideology;
            int best = -1, bestDistance = int.MaxValue;
            for (int k = 0; k < parties.Count; k++)
            {
                int d = parties[k].Ideology.DistanceTo(line);
                if (k != climate.MayorPartyId && d < bestDistance)
                {
                    best = k;
                    bestDistance = d;
                }
            }

            return best;
        }

        void Campaign()
        {
            foreach (FormerMember f in m_Former.Where(f => f.Player == GovernanceActors.Ai && f.Fate != FormerMemberFate.Undecided))
            {
                Say(TeamStatementKind.Campaigns, f.Player, f.Office, true, f.PartyId, -800, f.PartyId >= 0 ? 800 : 0);
            }

            foreach (int player in m_Running)
            {
                Say(TeamStatementKind.Campaigns, player, FormerOfficeOf(player), FormerOfficeOf(player) != null, PartyOf(player), -800, PartyOf(player) >= 0 ? 800 : 0);
            }
        }

        // The campaign is over: colleagues who ran or defected leave the story; people must declare again next time.
        void AfterElection()
        {
            m_Former.RemoveAll(f => f.Player == GovernanceActors.Ai && f.Fate != FormerMemberFate.Undecided);
            m_Running.Clear();
        }

        void Say(TeamStatementKind kind, int player, string office, bool former, int partyId, int mayorSentiment, int partySentiment)
        {
            Spoke?.Invoke(new TeamStatement
            {
                Kind = kind,
                Player = player,
                Office = office,
                Former = former,
                PartyId = partyId,
                MayorSentiment = mayorSentiment,
                PartySentiment = partyId >= 0 ? partySentiment : 0,
                AtMs = NowMs,
            });
        }

        static int PMathClamp(int v, int min, int max) => v < min ? min : v > max ? max : v;

        // ---- saving (version 3) -------------------------------------------------

        void WriteTeam(BinaryWriter o)
        {
            o.Write(m_TeamMonth);
            o.Write(m_ElectionsSeen);
            o.Write(m_Colleagues.Count);
            foreach (KeyValuePair<string, AiColleague> c in m_Colleagues)
            {
                o.Write(c.Key);
                o.Write(c.Value.LoyaltyBp);
                o.Write(c.Value.SpokeOutMs);
            }

            o.Write(m_Former.Count);
            foreach (FormerMember f in m_Former)
            {
                o.Write(f.Player);
                o.Write(f.Office ?? string.Empty);
                o.Write(f.LeftMs);
                o.Write(f.Dismissed);
                o.Write((byte)f.Fate);
                o.Write(f.PartyId);
            }

            o.Write(m_PartyOf.Count);
            foreach (KeyValuePair<int, int> p in m_PartyOf)
            {
                o.Write(p.Key);
                o.Write(p.Value);
            }

            o.Write(m_Running.Count);
            foreach (int p in m_Running)
            {
                o.Write(p);
            }

            o.Write(m_HumanSpokeMs.Count);
            foreach (KeyValuePair<int, long> p in m_HumanSpokeMs)
            {
                o.Write(p.Key);
                o.Write(p.Value);
            }
        }

        void ReadTeam(BinaryReader i)
        {
            m_TeamMonth = i.ReadInt64();
            m_ElectionsSeen = i.ReadInt32();
            int colleagues = i.ReadInt32();
            for (int k = 0; k < colleagues; k++)
            {
                string office = i.ReadString();
                var c = new AiColleague { LoyaltyBp = i.ReadInt32(), SpokeOutMs = i.ReadInt64() };
                if (Definition.Office(office) != null)
                {
                    m_Colleagues[office] = c;
                }
            }

            int former = i.ReadInt32();
            for (int k = 0; k < former; k++)
            {
                var f = new FormerMember
                {
                    Player = i.ReadInt32(),
                    Office = i.ReadString(),
                    LeftMs = i.ReadInt64(),
                    Dismissed = i.ReadBoolean(),
                    Fate = (FormerMemberFate)i.ReadByte(),
                    PartyId = i.ReadInt32(),
                };
                if (f.Office.Length == 0 || Definition.Office(f.Office) == null)
                {
                    f.Office = null;
                }

                m_Former.Add(f);
            }

            int parties = i.ReadInt32();
            for (int k = 0; k < parties; k++)
            {
                m_PartyOf[i.ReadInt32()] = i.ReadInt32();
            }

            int running = i.ReadInt32();
            for (int k = 0; k < running; k++)
            {
                m_Running.Add(i.ReadInt32());
            }

            int spoke = i.ReadInt32();
            for (int k = 0; k < spoke; k++)
            {
                m_HumanSpokeMs[i.ReadInt32()] = i.ReadInt64();
            }
        }
    }
}
