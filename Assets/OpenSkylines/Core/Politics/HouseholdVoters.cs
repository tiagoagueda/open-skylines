using System;
using System.Collections.Generic;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Core.Politics
{
    /// <summary>One resident of a household as politics reads them (issue #314).</summary>
    public struct VoterMember
    {
        public int AgeYears;

        /// <summary>0 none, 1 basic, 2 secondary, 3 higher (the people model's <c>Education</c>).</summary>
        public int Education;

        public bool Religious;

        /// <summary>Of working age, without a job and looking for one.</summary>
        public bool JobSeeking;

        /// <summary>Gross monthly wage, cents (0 without a job).</summary>
        public long MonthlyWageCents;
    }

    /// <summary>
    /// What the people model and the city's layers say about one household's
    /// life (issue #314), in the whole-number penalties the simulation itself
    /// uses, so the electorate is the same on every machine.
    /// </summary>
    public struct HouseholdLife
    {
        public int Id;
        public MapPoint Home;
        public bool Homeless;
        public bool OwnsHome;

        /// <summary>Income last month: wages after local tax, pensions and benefits, cents.</summary>
        public long MonthlyIncomeCents;

        /// <summary>What the home cost last month, cents: rent, or an owner's upkeep and mortgage instalment.</summary>
        public long HousingCostCents;

        /// <summary>Average commute of the household's workers and pupils, minutes; 0 when nobody commutes.</summary>
        public int CommuteMinutes;

        /// <summary>Quality of life at the home from the city's services, 0 to 100 (50 is an ordinary town).</summary>
        public int QualityOfLife;

        /// <summary>Health points air pollution takes at the home, 0 to <see cref="HouseholdVoters.AirPenaltyMax"/>.</summary>
        public int AirPenalty;

        /// <summary>Points sewage, spills, floods and polluted water take at the home (quality and chronic illness), 0 up.</summary>
        public int WaterPenalty;

        /// <summary>Quality of life traffic noise takes at the home, 0 to <see cref="HouseholdVoters.NoisePenaltyMax"/>.</summary>
        public int NoisePenalty;

        /// <summary>Quality of life crime takes around the home, 0 to <see cref="HouseholdVoters.CrimePenaltyMax"/>.</summary>
        public int CrimePenalty;

        /// <summary>Local taxes and fees paid last month, cents (<see cref="LocalTaxBill"/>).</summary>
        public long LocalTaxCents;
    }

    /// <summary>
    /// Turns the people model's households into the electorate (issue #314):
    /// who can vote, the traits their views come from and the life they lead.
    /// Plain C#; <c>PeopleVoters</c> gathers the facts in the game.
    /// </summary>
    public static class HouseholdVoters
    {
        /// <summary>Age from which residents vote in local elections.</summary>
        public const int VotingAge = 18;

        /// <summary>Largest health penalty air pollution gives (<c>AirPollution.MaxHealthPenalty</c>).</summary>
        public const int AirPenaltyMax = 15;

        /// <summary>Largest quality penalty traffic noise gives (<c>TrafficNoise.MaxQualityPenalty</c>).</summary>
        public const int NoisePenaltyMax = 25;

        /// <summary>Largest quality penalty crime gives (<c>Crime.QualityPenalty</c>).</summary>
        public const int CrimePenaltyMax = 25;

        /// <summary>What even a clean, quiet, safe home reads, basis points: nowhere is perfect.</summary>
        public const int PollutionFloorBp = 1_000, NoiseFloorBp = 1_000, CrimeFloorBp = 500;

        /// <summary>Housing cost share a homeless household reads: as bad as it gets.</summary>
        public const int HomelessHousingShareBp = 10_000;

        /// <summary>
        /// The household as politics sees it. Electors are the members of
        /// voting age; age, education and religion are the adults' (the oldest
        /// adult, the best educated, religious when at least half are);
        /// without adults, the members'.
        /// </summary>
        public static VoterHousehold Make(in HouseholdLife life, IReadOnlyList<VoterMember> members)
        {
            int electors = 0, oldest = 0, education = 0, religious = 0, seekers = 0;
            int oldestAny = 0, educationAny = 0;
            bool religiousAny = false;
            int count = members?.Count ?? 0;
            for (int k = 0; k < count; k++)
            {
                VoterMember m = members[k];
                oldestAny = Math.Max(oldestAny, m.AgeYears);
                educationAny = Math.Max(educationAny, m.Education);
                religiousAny |= m.Religious;
                if (m.JobSeeking) seekers++;
                if (m.AgeYears < VotingAge) continue;
                electors++;
                oldest = Math.Max(oldest, m.AgeYears);
                education = Math.Max(education, m.Education);
                if (m.Religious) religious++;
            }

            return new VoterHousehold
            {
                Id = life.Id,
                Home = life.Home,
                Electors = electors,
                AgeYears = electors > 0 ? oldest : oldestAny,
                MonthlyIncomeCents = Math.Max(0, life.MonthlyIncomeCents),
                Education = PMath.Clamp(electors > 0 ? education : educationAny, 0, 3),
                OwnsHome = life.OwnsHome && !life.Homeless,
                Religious = electors > 0 ? religious * 2 >= electors : religiousAny,
                CommuteMinutes = Math.Max(0, life.CommuteMinutes),
                HousingCostShareBp = life.Homeless ? HomelessHousingShareBp : HousingShareBp(life.HousingCostCents, life.MonthlyIncomeCents),
                ServiceAccessBp = PMath.Clamp(life.QualityOfLife * 100, 0, 10_000),
                PollutionBp = PMath.Clamp(PollutionFloorBp + Math.Max(0, life.AirPenalty) * 9_000 / AirPenaltyMax + Math.Max(0, life.WaterPenalty) * 300, 0, 10_000),
                NoiseBp = PMath.Clamp(NoiseFloorBp + Math.Max(0, life.NoisePenalty) * 9_000 / NoisePenaltyMax, 0, 10_000),
                CrimeBp = PMath.Clamp(CrimeFloorBp + Math.Max(0, life.CrimePenalty) * 9_500 / CrimePenaltyMax, 0, 10_000),
                Unemployed = seekers,
                LocalTaxCents = Math.Max(0, life.LocalTaxCents),
            };
        }

        /// <summary>The home's cost as a share of income, basis points (all of it when there is no income to pay it from).</summary>
        public static int HousingShareBp(long costCents, long incomeCents)
        {
            if (costCents <= 0) return 0;
            if (incomeCents <= 0) return 10_000;
            return (int)Math.Min(10_000, costCents * 10_000 / incomeCents);
        }
    }

    /// <summary>
    /// The local taxes and fees a household pays a month, as the economy
    /// charges them (issue #314): every municipal fee, and the municipality's
    /// share of the local income tax on each member's wage. Taxes the state
    /// keeps, and its own income tax a share of which it passes on, are not
    /// local. Read once per refresh: the rates in force now.
    /// </summary>
    public sealed class LocalTaxBill
    {
        readonly List<TaxRate> m_IncomeTaxes = new List<TaxRate>();
        readonly IFiscalRules m_Rules;

        /// <summary>The fees every household pays a month, cents.</summary>
        public long FeesCents { get; }

        /// <summary>A bill from the municipal budget; null (no economy) charges nothing.</summary>
        public LocalTaxBill(MunicipalBudget budget)
        {
            if (budget?.Rules == null) return;
            m_Rules = budget.Rules;
            m_IncomeTaxes.AddRange(budget.TaxesOn(TaxBase.Income));
            foreach (FeeRule fee in m_Rules.Fees) FeesCents += Math.Max(0, budget.FeeCents(fee.Id));
        }

        /// <summary>What a household with these members pays a month, cents.</summary>
        public long For(IReadOnlyList<VoterMember> members)
        {
            if (m_Rules == null) return 0;
            long cents = FeesCents;
            int count = members?.Count ?? 0;
            for (int k = 0; k < count; k++)
            {
                long wage = members[k].MonthlyWageCents;
                if (wage <= 0) continue;
                foreach (TaxRate t in m_IncomeTaxes)
                {
                    cents += EconomyMath.ApplyBp(m_Rules.TaxDue(t.Id, wage, t.RateBp), t.MunicipalShareBp);
                }
            }

            return cents;
        }
    }
}
