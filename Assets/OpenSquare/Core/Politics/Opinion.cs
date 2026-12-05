using System;
using System.Collections.Generic;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;

namespace OpenSquare.Core.Politics
{
    /// <summary>What one household thinks: where it stands and how its life is going.</summary>
    public sealed class HouseholdOpinion
    {
        public int Id;
        public Ideology Ideology;

        /// <summary>Satisfaction per topic (index by <see cref="Topic"/>), 0 to 10 000, 5 000 neutral. Moves slowly towards what life is like.</summary>
        public readonly int[] Satisfaction = new int[Topics.Count];

        /// <summary>How much each topic matters to this household, 50 to 300 (100 typical).</summary>
        public readonly int[] Weight = new int[Topics.Count];

        /// <summary>Overall mood from the topics, 0 to 10 000.</summary>
        public int MoodBp = 5_000;

        /// <summary>Approval of the mayor, 0 to 10 000; above 5 000 approves.</summary>
        public int ApprovalBp = 5_000;

        /// <summary>The household's party now, as a poll would find it (-1 would not vote).</summary>
        public int Intention = -1;

        internal bool Initialised;
    }

    /// <summary>The town's satisfaction per topic on one day, kept for the poll charts (issue #755).</summary>
    public sealed class TopicPoll
    {
        public long Day;
        public int ApprovalBp;

        /// <summary>City-wide satisfaction per topic (index by <see cref="Topic"/>), 0 to 10 000.</summary>
        public int[] SatisfactionBp = new int[Topics.Count];
    }

    /// <summary>The lines of the poll chart: what it calls housing, traffic, safety and the environment.</summary>
    public enum PollTheme
    {
        Housing,
        Traffic,
        Safety,
        Environment,
    }

    /// <summary>A household's stance on a proposal in its parts (<see cref="Electorate.StanceOf"/>).</summary>
    public struct StanceParts
    {
        /// <summary>Where it stands against the proposal's stance.</summary>
        public long Views;

        /// <summary>What the proposal does for the whole town, by what the household cares about.</summary>
        public long Town;

        /// <summary>What it does to the household's street, nearer counting more.</summary>
        public long Street;

        /// <summary>The household lives within the proposal's reach.</summary>
        public bool Near;

        /// <summary>The stance, -10 000 to 10 000.</summary>
        public int Stance => (int)PMath.Clamp(Views + Town + Street, -10_000, 10_000);
    }

    public static class PollThemes
    {
        public const int Count = 4;

        /// <summary>The theme's name in English, for <see cref="Translations.T(string)"/>.</summary>
        public static string Name(PollTheme theme)
        {
            switch (theme)
            {
                case PollTheme.Housing: return Translations.Mark("Housing");
                case PollTheme.Traffic: return Translations.Mark("Traffic");
                case PollTheme.Safety: return Translations.Mark("Safety");
                default: return Translations.Mark("Environment");
            }
        }

        /// <summary>Satisfaction with a theme in a poll, 0 to 10 000: the environment is the air and the noise together.</summary>
        public static int Value(TopicPoll poll, PollTheme theme)
        {
            int Of(Topic t) => poll.SatisfactionBp[(int)t];
            switch (theme)
            {
                case PollTheme.Housing: return Of(Topic.Housing);
                case PollTheme.Traffic: return Of(Topic.Commute);
                case PollTheme.Safety: return Of(Topic.Safety);
                default: return (Of(Topic.Pollution) + Of(Topic.Noise)) / 2;
            }
        }
    }

    public sealed partial class PoliticsWorld
    {
        /// <summary>The most monthly polls kept (20 years); the oldest go first.</summary>
        public const int MaxTopicPolls = 240;

        readonly List<TopicPoll> m_TopicPolls = new List<TopicPoll>();

        /// <summary>Opinion by topic over time, oldest first: the first day with electors, then the first of each month.</summary>
        public IReadOnlyList<TopicPoll> TopicPolls => m_TopicPolls;

        void RecordTopicPoll()
        {
            // A town with no electors has no opinion: no point on the chart, rather than a made-up 50 %.
            if (Electorate.Electors == 0) return;
            var poll = new TopicPoll { Day = Day, ApprovalBp = ApprovalBp };
            Array.Copy(Electorate.TopicSatisfaction, poll.SatisfactionBp, Topics.Count);
            m_TopicPolls.Add(poll);
            if (m_TopicPolls.Count > MaxTopicPolls) m_TopicPolls.RemoveRange(0, m_TopicPolls.Count - MaxTopicPolls);
        }
    }

    /// <summary>
    /// Households' opinions, formed from their own lives (commute, rent,
    /// services, pollution, noise, safety, jobs, taxes) and from the news.
    /// Each household is looked at again once a week, a seventh of them each
    /// day; approval of the mayor is summed every day.
    /// </summary>
    public sealed partial class Electorate
    {
        readonly uint m_Seed;
        readonly Dictionary<int, HouseholdOpinion> m_ById = new Dictionary<int, HouseholdOpinion>();
        readonly List<VoterHousehold> m_Voters = new List<VoterHousehold>();
        readonly List<HouseholdOpinion> m_Opinions = new List<HouseholdOpinion>();

        public Electorate(uint seed)
        {
            m_Seed = seed;
        }

        /// <summary>Households as last read, ordered by id.</summary>
        public IReadOnlyList<VoterHousehold> Voters => m_Voters;

        /// <summary>Opinions in the same order as <see cref="Voters"/>.</summary>
        public IReadOnlyList<HouseholdOpinion> Opinions => m_Opinions;

        public long Electors { get; private set; }

        /// <summary>Share of electors who approve of the mayor, in basis points.</summary>
        public int ApprovalBp { get; private set; } = 5_000;

        /// <summary>City-wide satisfaction per topic, weighted by electors.</summary>
        public readonly int[] TopicSatisfaction = new int[Topics.Count];

        public bool TryGet(int householdId, out HouseholdOpinion o) => m_ById.TryGetValue(householdId, out o);

        /// <summary>
        /// Reads the households and refreshes the seventh of them whose turn it is today.
        /// <paramref name="policies"/> (issue #318) moves what each feels by the policies in
        /// force where it lives; null for none.
        /// </summary>
        public void Refresh(IVoterDirectory directory, long day, IPolicyOpinion policies = null)
        {
            m_Policies = policies;
            directory.GetVoters(m_Voters);
            m_Voters.Sort((a, b) => a.Id.CompareTo(b.Id));
            for (int i = m_Voters.Count - 1; i > 0; i--)
            {
                if (m_Voters[i].Id == m_Voters[i - 1].Id) m_Voters.RemoveAt(i);
            }

            m_Opinions.Clear();
            var seen = new HashSet<int>();
            long electors = 0;
            foreach (VoterHousehold v in m_Voters)
            {
                seen.Add(v.Id);
                if (!m_ById.TryGetValue(v.Id, out HouseholdOpinion o))
                {
                    o = new HouseholdOpinion { Id = v.Id };
                    m_ById.Add(v.Id, o);
                }

                if (!o.Initialised)
                {
                    Initialise(o, v);
                }
                else if (((v.Id + day) % 7 + 7) % 7 == 0)
                {
                    Experience(o, v, 8);
                }

                m_Opinions.Add(o);
                electors += Math.Max(0, v.Electors);
            }

            if (m_ById.Count > m_Opinions.Count)
            {
                // Households that left take their opinions with them.
                var gone = new List<int>();
                foreach (int id in m_ById.Keys)
                {
                    if (!seen.Contains(id)) gone.Add(id);
                }

                foreach (int id in gone) m_ById.Remove(id);
            }

            Electors = electors;
        }

        void Initialise(HouseholdOpinion o, VoterHousehold v)
        {
            int Noise(int k, int span) => PoliticsRandom.Range(PoliticsRandom.Hash(m_Seed, 0x1DE0, v.Id, k), -span, span + 1);
            int economy = (int)((v.MonthlyIncomeCents - 200_000) / 3_000) + (v.OwnsHome ? 15 : -10) - v.Unemployed * 20 + Noise(1, 65);
            int environment = v.Education * 15 - 22 + (45 - v.AgeYears) / 2 + (v.PollutionBp - 3_000) / 200 + Noise(2, 65);
            int growth = (45 - v.AgeYears) * 2 / 3 + (v.OwnsHome ? -20 : 20) + Noise(3, 65);
            int social = (50 - v.AgeYears) + v.Education * 10 - 15 - (v.Religious ? 40 : 0) + Noise(4, 65);
            o.Ideology = new Ideology(economy, environment, growth, social);

            for (int t = 0; t < Topics.Count; t++)
            {
                o.Weight[t] = 100;
            }

            o.Weight[(int)Topic.Pollution] = 100 + Math.Max(0, o.Ideology.Environment);
            o.Weight[(int)Topic.Noise] = 80 + Math.Max(0, o.Ideology.Environment) / 2;
            o.Weight[(int)Topic.Taxes] = 100 + Math.Max(0, o.Ideology.Economy);
            o.Weight[(int)Topic.Services] = 100 + Math.Max(0, -o.Ideology.Economy);
            o.Weight[(int)Topic.Safety] = 100 + Math.Max(0, -o.Ideology.Social) / 2;
            Experience(o, v, 1);
            o.Initialised = true;
        }

        /// <summary>The policies' part in what households feel, for this refresh (see <see cref="Refresh"/>).</summary>
        IPolicyOpinion m_Policies;

        /// <summary>Moves satisfaction a <paramref name="inertia"/>-th of the way to what life is like now (and under the policies in force there).</summary>
        void Experience(HouseholdOpinion o, in VoterHousehold v, int inertia)
        {
            o.Weight[(int)Topic.Jobs] = v.Unemployed > 0 ? 250 : 80;
            o.Weight[(int)Topic.Commute] = v.CommuteMinutes > 0 ? 120 : 50;
            o.Weight[(int)Topic.Housing] = v.OwnsHome ? 70 : 160;

            for (int t = 0; t < Topics.Count; t++)
            {
                int target = Target((Topic)t, v);
                if (m_Policies != null) target = PMath.Clamp(target + m_Policies.TopicShiftBp(v, (Topic)t), 0, 10_000);
                o.Satisfaction[t] += (target - o.Satisfaction[t]) / Math.Max(1, inertia);
                if (inertia == 1) o.Satisfaction[t] = target;
            }

            long sum = 0, weights = 0;
            for (int t = 0; t < Topics.Count; t++)
            {
                sum += (long)o.Satisfaction[t] * o.Weight[t];
                weights += o.Weight[t];
            }

            o.MoodBp = (int)(sum / Math.Max(1, weights));
        }

        /// <summary>How happy a household would be on a topic living as it does now.</summary>
        public static int Target(Topic topic, in VoterHousehold v)
        {
            switch (topic)
            {
                case Topic.Commute:
                    return v.CommuteMinutes <= 0 ? 6_000 : v.CommuteMinutes <= 45
                        ? PMath.Lerp(v.CommuteMinutes, 15, 8_000, 45, 5_000)
                        : PMath.Lerp(v.CommuteMinutes, 45, 5_000, 90, 1_000);
                case Topic.Housing:
                    return v.HousingCostShareBp <= 3_500
                        ? PMath.Lerp(v.HousingCostShareBp, 2_000, 8_000, 3_500, 5_000)
                        : PMath.Lerp(v.HousingCostShareBp, 3_500, 5_000, 6_000, 1_000);
                case Topic.Services: return PMath.Clamp(v.ServiceAccessBp, 0, 10_000);
                case Topic.Pollution: return PMath.Clamp(10_000 - v.PollutionBp * 3 / 2, 0, 10_000);
                case Topic.Noise: return PMath.Clamp(10_000 - v.NoiseBp * 5 / 4, 0, 10_000);
                case Topic.Safety: return PMath.Clamp(10_000 - v.CrimeBp * 2, 0, 10_000);
                case Topic.Jobs:
                    return v.Electors <= 0 ? 5_000 : PMath.Lerp(v.Unemployed * 10_000L / v.Electors, 0, 7_000, 10_000, 1_000);
                default:
                    if (v.MonthlyIncomeCents <= 0) return 5_000;
                    return PMath.Lerp(v.LocalTaxCents * 10_000 / v.MonthlyIncomeCents, 0, 8_000, 1_500, 2_000);
            }
        }

        /// <summary>
        /// Sums the day's approval of the mayor: mood, trust in the mayor's
        /// party, how close the household stands to it, the news it heard and
        /// projects near its home.
        /// </summary>
        public void UpdateApproval(PoliticsWorld world)
        {
            Party mayor = world.MayorParty;
            long approving = 0, total = 0;
            var topicSum = new long[Topics.Count];
            for (int i = 0; i < m_Opinions.Count; i++)
            {
                HouseholdOpinion o = m_Opinions[i];
                VoterHousehold v = m_Voters[i];
                // A typical household (mood 6 000, standing 150 from the mayor) is undecided.
                int approval = 5_000 + (o.MoodBp - 6_000) * 3 / 2;
                if (mayor != null)
                {
                    approval += (mayor.TrustBp - 5_000) / 2;
                    approval += (150 - o.Ideology.DistanceTo(mayor.Ideology)) * 12;
                    approval += world.News.EffectOn(mayor.Id, v.Home, world.Day);
                }

                approval += world.LocalProjectEffect(o, v);
                o.ApprovalBp = PMath.Clamp(approval, 0, 10_000);

                int e = Math.Max(0, v.Electors);
                total += e;
                if (o.ApprovalBp > 5_000) approving += e;
                for (int t = 0; t < Topics.Count; t++) topicSum[t] += (long)o.Satisfaction[t] * e;
            }

            ApprovalBp = total == 0 ? 5_000 : (int)(approving * 10_000 / total);
            for (int t = 0; t < Topics.Count; t++)
            {
                TopicSatisfaction[t] = total == 0 ? 5_000 : (int)(topicSum[t] / total);
            }
        }

        /// <summary>
        /// How much a household is for (positive) or against (negative) a
        /// proposal, -10 000 to 10 000: where it stands, what the proposal
        /// does to its street and what it does for the whole town.
        /// </summary>
        public static int Stance(HouseholdOpinion o, in VoterHousehold v, Proposal p) => StanceOf(o, v, p, null).Stance;

        /// <summary>
        /// <see cref="Stance"/> in its parts (issue #763, to explain a
        /// referendum): where the household stands against the proposal's
        /// stance, what it does for the whole town, and what it does to its
        /// street; each topic's points (town and street) are added to
        /// <paramref name="byTopic"/> when given (<see cref="Topics.Count"/> long).
        /// </summary>
        public static StanceParts StanceOf(HouseholdOpinion o, in VoterHousehold v, Proposal p, long[] byTopic)
        {
            var parts = new StanceParts { Views = o.Ideology.Agreement(p.Stance) * 12L };
            for (int t = 0; t < Topics.Count; t++)
            {
                if (p.CityImpactBp[t] != 0)
                {
                    long points = (long)p.CityImpactBp[t] * o.Weight[t] / 200;
                    parts.Town += points;
                    if (byTopic != null) byTopic[t] += points;
                }
            }

            if (p.HasLocation && p.RadiusM > 0)
            {
                long d = v.Home.DistanceTo(p.Location);
                if (d < p.RadiusM)
                {
                    parts.Near = true;
                    long closeness = (p.RadiusM - d) * 1_000 / p.RadiusM;
                    for (int t = 0; t < Topics.Count; t++)
                    {
                        if (p.LocalImpactBp[t] != 0)
                        {
                            long points = (long)p.LocalImpactBp[t] * o.Weight[t] / 100 * closeness / 1_000;
                            parts.Street += points;
                            if (byTopic != null) byTopic[t] += points;
                        }
                    }
                }
            }

            return parts;
        }

        /// <summary>
        /// How much the household likes a party, in points: closeness, trust,
        /// how the party has governed (for the mayor's party and partners) and
        /// promises that speak to its worries. Higher is better.
        /// </summary>
        public static int Utility(HouseholdOpinion o, Party party, PoliticsWorld world, IReadOnlyList<Promise> campaign, uint seed, long salt)
        {
            int u = -o.Ideology.DistanceTo(party.Ideology);
            u += (party.TrustBp - 5_000) / 25;
            if (party.Id == world.MayorPartyId)
            {
                u += (o.ApprovalBp - 5_000) / 25;
            }
            else if (world.InCoalition(party.Id))
            {
                u += (o.ApprovalBp - 5_000) / 60;
            }

            int appeal = 0;
            foreach (Promise p in campaign)
            {
                if (p.PartyId != party.Id || p.Status != PromiseStatus.Open || p.CoalitionTerm)
                {
                    continue;
                }

                int worry = Math.Max(0, 5_000 - o.Satisfaction[(int)p.Spec.Topic]) / 50;
                appeal += worry * o.Weight[(int)p.Spec.Topic] / 100 + o.Ideology.Agreement(p.Spec.Stance) / 4;
            }

            // Promises reach voters through the campaign: funds buy reach, trust makes it believed.
            int reach = world.CampaignReachBp(party);
            u += (int)((long)appeal * reach / 10_000 * party.TrustBp / 10_000);
            u += PoliticsRandom.Range(PoliticsRandom.Hash(seed, 0x707E, o.Id, party.Id, salt), 0, 140);
            return u;
        }

        /// <summary>Chance a household turns out to vote, in basis points.</summary>
        public static int TurnoutBp(HouseholdOpinion o, in VoterHousehold v)
        {
            int t = 5_200 + Math.Abs(o.ApprovalBp - 5_000) / 3;
            if (v.AgeYears >= 45) t += 1_000;
            if (v.AgeYears < 30) t -= 1_000;
            t += v.Education * 300;
            return PMath.Clamp(t, 1_500, 9_500);
        }
    }
}
