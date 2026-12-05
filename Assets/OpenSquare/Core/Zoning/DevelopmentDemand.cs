using System;

namespace OpenSquare.Core.Zoning
{
    /// <summary>The single biggest reason behind today's demand (issue #678), for the line beside the demand indicator.</summary>
    public enum DemandReason : byte
    {
        /// <summary>No city to ask.</summary>
        None,

        /// <summary>Nobody wants to move in, mostly because more are out of work here than elsewhere.</summary>
        NewcomersWantJobs,

        /// <summary>Nobody wants to move in, mostly because life here is worse than elsewhere.</summary>
        NewcomersWantQualityOfLife,

        /// <summary>Homes asked for: households without one, households who would move in, or the few empty homes moves need.</summary>
        HomelessHouseholds,
        HouseholdsMovingIn,
        EmptyHomesForMoves,

        /// <summary>Business space asked for mostly to employ residents the open jobs do not take.</summary>
        NoJobs,

        /// <summary>Business space asked for mostly by firms that looked and found none.</summary>
        NoShops,
        NoOffices,
        NoIndustry,
        NoFarmBuildings,

        /// <summary>Everything wanted stands empty or is being built.</summary>
        EnoughBuilt,

        /// <summary>Taxes on households (income, sales, homes) well over the neutral rate hold back those who would move in (issue #828).</summary>
        TaxesOnHouseholds,

        /// <summary>Taxes on business (profit, business premises) well over the neutral rate hold back the space firms would look for.</summary>
        TaxesOnBusiness,
    }

    /// <summary>
    /// How heavy the taxes of one side, households or business, are against
    /// the neutral rate (issue #828): the mean over the taxes of the rate in
    /// force as a share of the ruleset's own rate, which is taken as neutral.
    /// A tax with no neutral rate to compare with leaves it out.
    /// </summary>
    public struct TaxPressure
    {
        /// <summary>Most a single tax counts for: twice the neutral rate, per mille.</summary>
        public const int MaxPermille = 2000;

        long m_Sum;
        int m_Count;

        public void Add(int rateBp, int neutralBp)
        {
            if (neutralBp <= 0) return;
            m_Sum += Math.Min(MaxPermille, Math.Max(0, rateBp) * 1000L / neutralBp);
            m_Count++;
        }

        /// <summary>1000 is neutral, 1500 half as heavy again; 1000 too when no tax counts.</summary>
        public readonly int Permille => m_Count == 0 ? 1000 : (int)(m_Sum / m_Count);
    }

    /// <summary>
    /// What the city asks developers for (issue #258), from the state of the
    /// simulation on one day. Uses are numbered as <c>BuildingUse</c>:
    /// housing, shops, offices, industry, farming.
    /// <list type="bullet">
    /// <item>Housing: the households that would move in this month if there
    /// were homes (<see cref="WouldBeArrivals"/>: a share of the city by how
    /// attractive it is, a few even when it is empty), the homeless, and a
    /// little vacancy for moves, less the homes empty or being built.</item>
    /// <item>Shops, offices, industry, farms: the floor area firms looked for
    /// and could not find last month (the economy's
    /// <c>PremisesWantedM2</c>), plus room to employ the job seekers that open
    /// jobs do not take, less the premises empty or being built.</item>
    /// </list>
    /// Each use's demand is the share of what is wanted that nothing yet
    /// supplies, 0 to 1000; <see cref="Shortfall"/> is how much is still
    /// wanted (homes for housing, m² for the rest). Integer arithmetic only.
    /// </summary>
    public sealed class DevelopmentDemand
    {
        public const int UseCount = 5;
        public const int Housing = 0, Shops = 1, Offices = 2, Industry = 3, Farming = 4;

        /// <summary>Below this attraction (0 to 100) nobody wants to move in.</summary>
        public const int MinAttraction = 30;

        /// <summary>Most the taxes move demand: at twice the neutral rate (or none at all) this share of it goes (or comes), percent.</summary>
        public const int TaxWeightPercent = 20;

        /// <summary>Taxes are named as the reason when they take away at least this share of what would be wanted, percent.</summary>
        public const int TaxReasonPercent = 10;

        /// <summary>Households an attractive place draws in a month however small it is, so an empty map starts growing.</summary>
        public const int MinArrivals = 20;

        /// <summary>Households that would arrive in a month at full attraction, per 10,000 living here.</summary>
        public const int ArrivalsPer10000 = 400;

        /// <summary>Homes kept empty for people moving, percent of all homes.</summary>
        public const int TargetVacancyPercent = 4;

        /// <summary>Floor area a job seeker's future job takes, m².</summary>
        public const int FloorAreaPerSeekerM2 = 25;

        /// <summary>How room for job seekers splits between uses, thousandths (no farm jobs: farms come from the economy).</summary>
        public static readonly int[] SeekerShareMilli = { 0, 400, 200, 400, 0 };

        /// <summary>What the city is like today.</summary>
        public struct Inputs
        {
            public int Households;
            public int Homeless;

            /// <summary>Homes in finished buildings, the empty ones among them, and homes in buildings going up.</summary>
            public int Homes;
            public int VacantHomes;
            public int HomesBuilding;

            /// <summary>How attractive the city is to people deciding where to live, 0 to 100.</summary>
            public int Attraction;

            public int JobSeekers;
            public int OpenJobs;

            /// <summary>By use: floor area firms wanted and did not find, empty premises, and premises going up, m².</summary>
            public long[] PremisesWantedM2;
            public long[] PremisesVacantM2;
            public long[] PremisesBuildingM2;

            /// <summary>
            /// What <see cref="Attraction"/> weighed: unemployment (tenths of a
            /// percent) and quality of life (0 to 100) here and where newcomers
            /// compare with. Only <see cref="MainReason()"/> reads them.
            /// </summary>
            public int UnemploymentPermille;
            public int ReferenceUnemploymentPermille;
            public int QualityOfLife;
            public int ReferenceQualityOfLife;

            /// <summary>
            /// How heavy the taxes on households and on business are against
            /// the neutral rate, per mille (<see cref="TaxPressure"/>); 0, not
            /// given, is neutral (1000).
            /// </summary>
            public int ResidentTaxPermille;
            public int BusinessTaxPermille;

            /// <summary>The game's difficulty (#645): arrivals and the business space wanted, in percent; 0 (not given) is the usual 100.</summary>
            public int DemandPercent;
        }

        // What the main reason is worked out from (not part of the demand itself).
        Inputs m_Inputs;
        long m_TargetVacancy;

        // By use, what the taxes took off (or, under the neutral rate, added to) what is wanted.
        readonly long[] m_TaxLost = new long[UseCount];

        /// <summary>By use, 0 (nothing wanted, or all of it supplied) to 1000 (all wanted, none supplied).</summary>
        public readonly int[] Permille = new int[UseCount];

        /// <summary>By use, what is wanted in all: homes for housing, m² for the rest.</summary>
        public readonly long[] Wanted = new long[UseCount];

        /// <summary>By use, what is wanted and not yet supplied.</summary>
        public readonly long[] Shortfall = new long[UseCount];

        /// <summary>Households that would move in this month.</summary>
        public int WouldBeArrivals { get; private set; }

        /// <summary>When nothing asks (no people simulated): developers build whatever the zone allows.</summary>
        public bool Unconstrained { get; private set; }

        /// <summary>Demand when there is no city to ask: every use at full demand, no limit.</summary>
        public static DevelopmentDemand Everything()
        {
            var d = new DevelopmentDemand { Unconstrained = true };
            for (int u = 0; u < UseCount; u++)
            {
                d.Permille[u] = 1000;
                d.Wanted[u] = d.Shortfall[u] = long.MaxValue / 4;
            }

            return d;
        }

        /// <summary>
        /// What share of the demand is left by taxes of this weight (per mille
        /// against neutral, 0 for not given): 1000 at the neutral rate,
        /// <see cref="TaxWeightPercent"/> less at twice it, as much more at none.
        /// </summary>
        public static int TaxFactorPermille(int taxPermille)
        {
            if (taxPermille <= 0) return 1000;
            int excess = Math.Max(-1000, Math.Min(1000, taxPermille - 1000));
            return 1000 - excess * TaxWeightPercent / 100;
        }

        /// <summary>Households that would arrive in a month for a city of this size and attraction.</summary>
        public static int Arrivals(int households, int attraction)
        {
            if (attraction < MinAttraction) return 0;
            long share = (long)Math.Max(0, households) * attraction * ArrivalsPer10000 / (100L * 10_000);
            return (int)Math.Max(MinArrivals, share);
        }

        public static DevelopmentDemand Compute(in Inputs input)
        {
            var d = new DevelopmentDemand();
            long untaxedArrivals = Setup.Difficulty.Scale(Arrivals(input.Households, input.Attraction), input.DemandPercent);
            d.WouldBeArrivals = (int)(untaxedArrivals * TaxFactorPermille(input.ResidentTaxPermille) / 1000);
            d.m_TaxLost[Housing] = untaxedArrivals - d.WouldBeArrivals;
            long targetVacancy = ((long)Math.Max(0, input.Homes) * TargetVacancyPercent + 99) / 100;
            d.m_Inputs = input;
            // The arrays are the caller's: keep the figures wanted, not the arrays.
            d.m_Inputs.PremisesWantedM2 = (long[])input.PremisesWantedM2?.Clone();
            d.m_TargetVacancy = targetVacancy;
            d.Set(Housing, d.WouldBeArrivals + (long)Math.Max(0, input.Homeless) + targetVacancy,
                (long)Math.Max(0, input.VacantHomes) + Math.Max(0, input.HomesBuilding));

            long idle = Math.Max(0, input.JobSeekers - input.OpenJobs) * (long)FloorAreaPerSeekerM2;
            for (int u = Shops; u < UseCount; u++)
            {
                long untaxed = Setup.Difficulty.Scale(At(input.PremisesWantedM2, u) + idle * SeekerShareMilli[u] / 1000, input.DemandPercent);
                long wanted = untaxed * TaxFactorPermille(input.BusinessTaxPermille) / 1000;
                d.m_TaxLost[u] = untaxed - wanted;
                d.Set(u, wanted, At(input.PremisesVacantM2, u) + At(input.PremisesBuildingM2, u));
            }

            return d;
        }

        /// <summary>
        /// The single biggest reason (issue #678). First what keeps people
        /// away: with <see cref="Inputs.Attraction"/> under
        /// <see cref="MinAttraction"/>, whichever of jobs and quality of life
        /// pulls it down more. Else the use in most demand (homes first on a
        /// tie, then the larger shortfall) and the larger part of what is
        /// wanted of it. Taxes over the neutral rate weigh on the arrivals and
        /// on the space wanted (<see cref="TaxFactorPermille"/>), and are the
        /// reason when they took a tenth of what was wanted of that use and more
        /// than is still wanted.
        /// </summary>
        public DemandReason MainReason() => MainReason(out _);

        /// <inheritdoc cref="MainReason()"/>
        /// <param name="use">The use the reason is about, or -1.</param>
        public DemandReason MainReason(out int use)
        {
            use = -1;
            if (Unconstrained) return DemandReason.None;

            if (m_Inputs.Attraction < MinAttraction)
            {
                // The two terms of NeighbourMigration.Attraction that can lower it.
                int jobs = (m_Inputs.ReferenceUnemploymentPermille - m_Inputs.UnemploymentPermille) / 4;
                int quality = m_Inputs.QualityOfLife - m_Inputs.ReferenceQualityOfLife;
                if (Math.Min(jobs, quality) < 0)
                {
                    use = Housing;
                    return jobs <= quality ? DemandReason.NewcomersWantJobs : DemandReason.NewcomersWantQualityOfLife;
                }
            }

            int top = Housing;
            for (int u = Shops; u < UseCount; u++)
            {
                if (Permille[u] > Permille[top] || (top != Housing && Permille[u] == Permille[top] && Shortfall[u] > Shortfall[top])) top = u;
            }

            // Taxes first: they are the reason when they took away a tenth of what was wanted, and more than is still wanted.
            long lost = m_TaxLost[top];
            if (lost > 0 && lost * 100 >= (Wanted[top] + lost) * TaxReasonPercent && lost >= Shortfall[top])
            {
                use = top;
                return top == Housing ? DemandReason.TaxesOnHouseholds : DemandReason.TaxesOnBusiness;
            }

            if (Permille[top] == 0) return DemandReason.EnoughBuilt;
            use = top;
            if (top == Housing)
            {
                long homeless = Math.Max(0, m_Inputs.Homeless);
                if (homeless > 0 && homeless >= WouldBeArrivals && homeless >= m_TargetVacancy) return DemandReason.HomelessHouseholds;
                return WouldBeArrivals >= m_TargetVacancy ? DemandReason.HouseholdsMovingIn : DemandReason.EmptyHomesForMoves;
            }

            long forSeekers = Math.Max(0, m_Inputs.JobSeekers - m_Inputs.OpenJobs) * (long)FloorAreaPerSeekerM2 * SeekerShareMilli[top] / 1000;
            if (forSeekers > At(m_Inputs.PremisesWantedM2, top)) return DemandReason.NoJobs;
            return top switch
            {
                Shops => DemandReason.NoShops,
                Offices => DemandReason.NoOffices,
                Industry => DemandReason.NoIndustry,
                _ => DemandReason.NoFarmBuildings,
            };
        }

        /// <summary>
        /// Takes what a new building supplies off the shortfall (homes for
        /// housing, m² by use for the rest) and lowers the demand to match, so
        /// one day's developers do not all build for the same need.
        /// </summary>
        public void Supply(int homes, ReadOnlySpan<long> areaM2)
        {
            if (Unconstrained) return;
            Take(Housing, homes);
            for (int u = Shops; u < UseCount && u < areaM2.Length; u++)
            {
                Take(u, areaM2[u]);
            }
        }

        /// <summary>
        /// Demand for a zone that allows its uses in these proportions (any
        /// weights, by use): the weighted mean of their demands, 0 to 1000.
        /// </summary>
        public int ForMix(ReadOnlySpan<long> weightByUse)
        {
            long sum = 0, total = 0;
            for (int u = 0; u < UseCount && u < weightByUse.Length; u++)
            {
                if (weightByUse[u] <= 0) continue;
                sum += weightByUse[u] * Permille[u];
                total += weightByUse[u];
            }

            return total == 0 ? 0 : (int)(sum / total);
        }

        void Set(int use, long wanted, long supplied)
        {
            Wanted[use] = Math.Max(0, wanted);
            Shortfall[use] = Math.Max(0, Wanted[use] - Math.Max(0, supplied));
            Permille[use] = Wanted[use] == 0 ? 0 : (int)(Shortfall[use] * 1000 / Wanted[use]);
        }

        void Take(int use, long amount)
        {
            if (amount <= 0 || Wanted[use] == 0) return;
            Shortfall[use] = Math.Max(0, Shortfall[use] - amount);
            Permille[use] = (int)(Shortfall[use] * 1000 / Wanted[use]);
        }

        static long At(long[] values, int use) => values != null && use < values.Length ? Math.Max(0, values[use]) : 0;
    }
}
