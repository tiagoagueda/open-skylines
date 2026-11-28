using System;
using System.Collections.Generic;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Core.Politics
{
    /// <summary>
    /// Stand-in electorate for tests and tools: a fixed number of invented
    /// households spread over a square of land, with varied but steady lives.
    /// Deterministic from the seed. A game never votes with it: the
    /// simulation replaces it with the people model's households
    /// (<c>PeopleVoters</c>, issue #314).
    /// </summary>
    public sealed class StubVoters : IVoterDirectory
    {
        /// <summary>How many households to invent.</summary>
        public Func<int> Count = () => 0;

        /// <summary>Side of the square they live in, in metres.</summary>
        public int AreaM = 4000;

        public uint Seed = 7;

        public void GetVoters(List<VoterHousehold> into)
        {
            into.Clear();
            int n = Math.Max(0, Count());
            for (int i = 0; i < n; i++)
            {
                into.Add(Make(i));
            }
        }

        VoterHousehold Make(int id)
        {
            ulong h(int k) => PoliticsRandom.Hash(Seed, id, k);
            int x = PoliticsRandom.Range(h(1), 0, AreaM), z = PoliticsRandom.Range(h(2), 0, AreaM);
            // Distance from the centre shapes commutes and services, like a real town.
            long fromCentre = new MapPoint(x, z).DistanceTo(new MapPoint(AreaM / 2, AreaM / 2));
            int ring = (int)Math.Min(10_000, fromCentre * 10_000 / Math.Max(1, AreaM / 2));
            int electors = 1 + PoliticsRandom.Range(h(3), 0, 3);
            long income = 90_000 + PoliticsRandom.Range(h(4), 0, 300_000);
            return new VoterHousehold
            {
                Id = id,
                Home = new MapPoint(x, z),
                Electors = electors,
                AgeYears = 20 + PoliticsRandom.Range(h(5), 0, 65),
                MonthlyIncomeCents = income,
                Education = PoliticsRandom.Range(h(6), 0, 4),
                OwnsHome = PoliticsRandom.Bp(h(7)) < 7_000,
                Religious = PoliticsRandom.Bp(h(8)) < 4_500,
                CommuteMinutes = 10 + ring / 250 + PoliticsRandom.Range(h(9), 0, 20),
                HousingCostShareBp = 2_000 + PoliticsRandom.Range(h(10), 0, 2_500),
                ServiceAccessBp = 7_500 - ring / 3 + PoliticsRandom.Range(h(11), -1_000, 1_000),
                PollutionBp = 3_000 - ring / 5 + PoliticsRandom.Range(h(12), -1_500, 1_500),
                NoiseBp = 3_500 - ring / 4 + PoliticsRandom.Range(h(13), -1_500, 1_500),
                CrimeBp = 2_000 + PoliticsRandom.Range(h(14), -1_000, 1_500),
                Unemployed = PoliticsRandom.Bp(h(15)) < 800 ? 1 : 0,
                LocalTaxCents = income * 3 / 100,
            };
        }
    }

    /// <summary>Stand-in city figures: whatever the functions say (constants by default).</summary>
    public sealed class StubCity : ICityReadings
    {
        public Func<long> Money = () => 0;
        public Func<long> Debt = () => 0;
        public Func<int> Unemployment = () => 700;
        public Func<string, int> Tax = _ => 0;

        public long MoneyCents => Money();
        public long DebtCents => Debt();
        public int UnemploymentRateBp => Unemployment();
        public int TaxRateBp(string taxId) => Tax(taxId);
    }

    /// <summary>
    /// Political rules without a ruleset, for tests and tools: one assembly by
    /// D'Hondt and the default approvals (the assembly votes the budget, taxes,
    /// loans, plan changes and contested projects).
    /// </summary>
    public sealed class SimpleRules : IPoliticalRules
    {
        public string Id => "simple";
        public int Seats = 21;
        public int TermYears { get; set; } = 4;
        public int MaxConsecutiveTerms { get; set; }
        public string MayorFrom => "assembly";
        // i18n-ignore: test rules, never shown in a game
        public IReadOnlyList<BodyView> Bodies { get; } = new[] { new BodyView { Id = "assembly", Name = "Municipal assembly" } };

        public IReadOnlyList<TaxView> MunicipalTaxes { get; set; } = new[]
        {
            // i18n-ignore: test rules, never shown in a game
            new TaxView { Id = "property_residential", Name = "Property tax, homes", DefaultRateBp = 40, MinRateBp = 10, MaxRateBp = 200 },
        };

        public Dictionary<string, ApprovalRule> Approvals = new Dictionary<string, ApprovalRule>
        {
            [Decisions.Budget] = new ApprovalRule { By = Approver.Body, BodyId = "assembly" },
            [Decisions.TaxRate] = new ApprovalRule { By = Approver.Body, BodyId = "assembly" },
            [Decisions.LandUsePlanChange] = new ApprovalRule { By = Approver.Body, BodyId = "assembly", ConsultationDays = 30 },
            [Decisions.ContestedProject] = new ApprovalRule { By = Approver.Body, BodyId = "assembly", ConsultationDays = 30, ReferendumAllowed = true },
            [Decisions.Expropriation] = new ApprovalRule { By = Approver.Body, BodyId = "assembly" },
            [Decisions.EnvironmentalPermit] = new ApprovalRule { By = Approver.Body, BodyId = "assembly", ConsultationDays = 30 },
            [Decisions.Merger] = new ApprovalRule { By = Approver.Referendum },
        };

        public Calendar.CalendarDate NextElection(Calendar.CalendarDate from, int gameStartYear)
        {
            int year = gameStartYear + TermYears;
            while (year < from.Year || (year == from.Year && (from.Month, from.Day).CompareTo((10, 4)) > 0))
            {
                year += TermYears;
            }

            return new Calendar.CalendarDate(year, 10, 4);
        }

        public int SeatsFor(string bodyId, long electors) => Seats;

        public int[] AllocateSeats(string bodyId, long[] votes, int seats, uint seed)
        {
            // D'Hondt, ties to the list with fewer votes, then the lower index.
            var result = new int[votes.Length];
            for (int s = 0; s < seats; s++)
            {
                int best = -1;
                for (int i = 0; i < votes.Length; i++)
                {
                    if (votes[i] <= 0) continue;
                    if (best < 0) { best = i; continue; }
                    long l = votes[i] * (result[best] + 1), r = votes[best] * (result[i] + 1);
                    if (l > r || (l == r && votes[i] < votes[best])) best = i;
                }

                if (best < 0) break;
                result[best]++;
            }

            return result;
        }

        /// <summary>
        /// Approvals that go by the amount, as a ruleset's tiers do (issue #323):
        /// for a kind listed here the first tier whose limit the amount does not
        /// pass decides; above them all, <see cref="Approvals"/> (or the mayor).
        /// Empty by default.
        /// </summary>
        public Dictionary<string, (long UpToCents, ApprovalRule Rule)[]> TiersByCost = new Dictionary<string, (long UpToCents, ApprovalRule Rule)[]>();

        public ApprovalRule ApprovalFor(string kind, long cents)
        {
            if (kind != null && TiersByCost.TryGetValue(kind, out (long UpToCents, ApprovalRule Rule)[] tiers))
            {
                foreach ((long upTo, ApprovalRule rule) in tiers)
                {
                    if (cents <= upTo) return rule;
                }
            }

            return kind != null && Approvals.TryGetValue(kind, out ApprovalRule r) ? r : ApprovalRule.MayorAlone;
        }

        /// <summary>The game's default list (<see cref="Politics.ContestedProjects.Defaults"/>).</summary>
        public IReadOnlyList<string> ContestedProjects { get; set; } = Politics.ContestedProjects.Defaults;
    }
}
