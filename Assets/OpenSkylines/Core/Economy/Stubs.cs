using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenSkylines.Core.Economy
{
    // Stand-ins for the systems other threads are building. They keep the
    // economy runnable and testable today; each is replaced by setting the
    // matching EconomyServices property to the real implementation.

    /// <summary>No residents: the default until the people model plugs in.</summary>
    public sealed class NoHouseholds : IHouseholdDirectory
    {
        public int Population => 0;
        public void GetHouseholds(List<HouseholdView> into) { }
        public void GetJobSeekers(List<JobSeeker> into) { }
        public void Credit(int householdId, long cents, MoneyReason reason) { }
        public bool TryDebit(int householdId, long cents, MoneyReason reason) => false;
        public void TakeLeavers(List<JobLeaver> into) { }
        public void SetEmployment(long personId, int firmId, MapPoint workplace, long monthlyWageCents) { }
    }

    /// <summary>
    /// Households made up from a seed, spread around a centre, for the demo,
    /// tests and benchmarks until the people model exists. Each person of
    /// working age has a skill; the rest get a pension or benefit each month.
    /// </summary>
    public sealed partial class SyntheticHouseholds : IHouseholdDirectory, IEconomyMonthListener, ISkillTraining
    {
        sealed class Person
        {
            public long Id;
            public SkillLevel Skill;
            public bool Works;
            public int FirmId = -1;
            public long Wage;
        }

        sealed class Household
        {
            public int Id;
            public MapPoint Home;
            public long Cash;
            public long IncomeThisMonth;
            public long IncomeLastMonth;
            public long HomeValue;
            public readonly List<Person> Workers = new List<Person>();
            public int Dependants;
        }

        readonly List<Household> m_Households = new List<Household>();
        readonly Dictionary<long, Person> m_People = new Dictionary<long, Person>();

        /// <summary>Monthly pension or benefit of a person not of working age, in cents.</summary>
        public long BenefitCents = 450_00;

        /// <summary>Empty, to read a saved one into.</summary>
        internal SyntheticHouseholds()
        {
        }

        public SyntheticHouseholds(int households, MapPoint centre, int radiusM, uint seed)
        {
            var rng = new EconomyRandom(seed, 0x5EED0001u, 0);
            long nextPerson = 1;
            for (int i = 0; i < households; i++)
            {
                // Points spread evenly over a disc: radius grows with the square root.
                long r = EconomyMath.Sqrt((long)rng.Range(1_000_000) * radiusM * radiusM / 1_000_000);
                double angle = rng.Range(36_000) * (Math.PI / 18_000);
                var home = new MapPoint(centre.X + (int)(r * Math.Cos(angle)), centre.Z + (int)(r * Math.Sin(angle)));
                var h = new Household { Id = i, Home = home, HomeValue = (120_000_00L + rng.Range(200_000) * 100L) };
                int adults = 1 + rng.Range(2);
                for (int a = 0; a < adults; a++)
                {
                    int roll = rng.Range(100);
                    var p = new Person
                    {
                        Id = nextPerson++,
                        Skill = roll < 35 ? SkillLevel.Basic : roll < 75 ? SkillLevel.Skilled : roll < 95 ? SkillLevel.Professional : SkillLevel.Expert,
                    };
                    // About one adult in five is retired or out of the labour force.
                    if (rng.Range(5) == 0) h.Dependants++;
                    else
                    {
                        h.Workers.Add(p);
                        m_People.Add(p.Id, p);
                    }
                }

                h.Dependants += rng.Range(3);
                h.IncomeLastMonth = h.Dependants * BenefitCents + h.Workers.Count * 900_00;
                h.Cash = h.IncomeLastMonth * 2;
                m_Households.Add(h);
            }
        }

        public int Population => m_Households.Sum(h => h.Workers.Count + h.Dependants);

        public void GetHouseholds(List<HouseholdView> into)
        {
            foreach (Household h in m_Households)
            {
                into.Add(new HouseholdView
                {
                    Id = h.Id,
                    Home = h.Home,
                    Persons = h.Workers.Count + h.Dependants,
                    CashCents = h.Cash,
                    MonthlyIncomeCents = h.IncomeLastMonth,
                    HomeAssessedValueCents = h.HomeValue,
                });
            }
        }

        public void GetJobSeekers(List<JobSeeker> into)
        {
            foreach (Household h in m_Households)
            {
                foreach (Person p in h.Workers)
                {
                    if (!p.Works) into.Add(new JobSeeker { PersonId = p.Id, HouseholdId = h.Id, Skill = p.Skill, Home = h.Home });
                }
            }
        }

        public void Credit(int householdId, long cents, MoneyReason reason)
        {
            Household h = m_Households[householdId];
            h.Cash += cents;
            if (reason == MoneyReason.Wage || reason == MoneyReason.Transfer) h.IncomeThisMonth += cents;
        }

        public bool TryDebit(int householdId, long cents, MoneyReason reason)
        {
            Household h = m_Households[householdId];
            if (cents < 0 || h.Cash < cents) return false;
            h.Cash -= cents;
            return true;
        }

        public void SetEmployment(long personId, int firmId, MapPoint workplace, long monthlyWageCents)
        {
            if (!m_People.TryGetValue(personId, out Person p)) return;
            p.Works = firmId >= 0;
            p.FirmId = firmId;
            p.Wage = monthlyWageCents;
        }

        public int Employed => m_People.Values.Count(p => p.Works);

        /// <summary>A course (issue #312): an unskilled job seeker becomes skilled.</summary>
        public bool Train(long personId)
        {
            if (!m_People.TryGetValue(personId, out Person p) || p.Works || p.Skill >= SkillLevel.Skilled) return false;
            p.Skill = SkillLevel.Skilled;
            return true;
        }

        /// <summary>Made-up people never leave their jobs.</summary>
        public void TakeLeavers(List<JobLeaver> into) { }

        public void OnEconomyMonthClosed(long calendarMs)
        {
            foreach (Household h in m_Households)
            {
                long benefits = h.Dependants * BenefitCents;
                h.Cash += benefits;
                h.IncomeLastMonth = h.IncomeThisMonth + benefits;
                h.IncomeThisMonth = 0;
            }
        }
    }

    /// <summary>
    /// Premises on demand: any land use, anywhere, sized to fit. Stands in for
    /// zoning and buildings. Rents and values are typical European figures per
    /// square metre.
    /// </summary>
    public sealed partial class VirtualSites : IFirmSites
    {
        readonly List<FirmSite> m_Sites = new List<FirmSite>();
        readonly List<int> m_Occupant = new List<int>();

        /// <summary>
        /// Natural resources the stand-in pretends to have. Empty by default, so
        /// no quarries or oil fields appear until the map knows its deposits.
        /// </summary>
        public readonly HashSet<string> Resources = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Monthly rent per square metre of lot, in cents (farmland about 300 a hectare a year).</summary>
        public static long RentPerM2Cents(string landUse) => landUse switch
        {
            "commercial" => 12_00,
            "mixed" => 10_00,
            "office" => 14_00,
            "agricultural" => 1,
            "natural" => 1,
            _ => 4_00,
        };

        /// <summary>Assessed value per square metre, in cents.</summary>
        public static long ValuePerM2Cents(string landUse) => landUse switch
        {
            "commercial" => 1_500_00,
            "mixed" => 1_200_00,
            "office" => 1_800_00,
            "agricultural" => 3_00,
            "natural" => 1_00,
            _ => 400_00,
        };

        public bool TryFindSite(string landUse, int pollutionClass, int minFloorAreaM2, string resource, MapPoint near, out FirmSite site)
        {
            if (resource != null && !Resources.Contains(resource))
            {
                site = default;
                return false;
            }

            // Reuse a free site of the same use near enough and big enough, else make one.
            int best = -1;
            long bestD = long.MaxValue;
            for (int i = 0; i < m_Sites.Count; i++)
            {
                if (m_Occupant[i] >= 0 || m_Sites[i].LandUse != landUse || m_Sites[i].FloorAreaM2 < minFloorAreaM2) continue;
                long d = m_Sites[i].Position.DistanceTo(near);
                if (d < bestD && d < 2_000)
                {
                    bestD = d;
                    best = i;
                }
            }

            if (best < 0)
            {
                int id = m_Sites.Count;
                int area = Math.Max(200, minFloorAreaM2 * 2);
                // Spread new sites on a spiral around the point asked for, about 60 m apart.
                double turn = id * 2.39996;
                int r = 60 + (int)(Math.Sqrt(id) * 60);
                var p = new MapPoint(near.X + (int)(r * Math.Cos(turn)), near.Z + (int)(r * Math.Sin(turn)));
                m_Sites.Add(new FirmSite
                {
                    Id = id,
                    Position = p,
                    FloorAreaM2 = area,
                    LandUse = landUse,
                    MaxPollutionClass = 3,
                    MonthlyRentCents = area * RentPerM2Cents(landUse),
                    AssessedValueCents = area * ValuePerM2Cents(landUse),
                });
                m_Occupant.Add(-1);
                best = id;
            }

            site = m_Sites[best];
            return true;
        }

        public bool TryGetSite(int siteId, out FirmSite site)
        {
            bool ok = siteId >= 0 && siteId < m_Sites.Count;
            site = ok ? m_Sites[siteId] : default;
            return ok;
        }

        public void Occupy(int siteId, int firmId)
        {
            if (siteId >= 0 && siteId < m_Occupant.Count) m_Occupant[siteId] = firmId;
        }

        public void Vacate(int siteId)
        {
            if (siteId >= 0 && siteId < m_Occupant.Count) m_Occupant[siteId] = -1;
        }
    }

    /// <summary>
    /// Freight without vehicles: each shipment arrives after the time a lorry
    /// (or train, ship, plane) would take at typical speeds, plus loading.
    /// Stands in for traffic, which will drive the shipments on the network.
    /// </summary>
    public sealed partial class DirectFreight : IFreightCarrier
    {
        readonly SortedDictionary<(long arrive, long id), Shipment> m_OnTheWay = new SortedDictionary<(long, long), Shipment>();

        /// <summary>Average speeds by mode, in metres per second (road 40 km/h door to door).</summary>
        public static readonly int[] SpeedMps = { 11, 17, 7, 200, 2 };

        public const long LoadingMs = 30 * 60 * 1000;

        public int OnTheWay => m_OnTheWay.Count;

        public void Dispatch(in Shipment shipment)
        {
            long metres = shipment.From.DistanceTo(shipment.To) * 13 / 10;
            long ms = LoadingMs + metres * 1000 / SpeedMps[(int)shipment.Mode];
            m_OnTheWay.Add((shipment.DispatchedMs + ms, shipment.Id), shipment);
        }

        public void CollectDelivered(long calendarMs, List<long> deliveredIds)
        {
            while (m_OnTheWay.Count > 0)
            {
                KeyValuePair<(long arrive, long id), Shipment> first = m_OnTheWay.First();
                if (first.Key.arrive > calendarMs) break;
                deliveredIds.Add(first.Key.id);
                m_OnTheWay.Remove(first.Key);
            }
        }
    }

    /// <summary>Commute times from straight-line distance, at 30 km/h door to door. Stands in for pathfinding.</summary>
    public sealed class StraightLineTravel : ITravelTimes
    {
        public int CommuteSeconds(MapPoint from, MapPoint to) => (int)Math.Min(int.MaxValue, 300 + from.DistanceTo(to) * 13 / 10 * 10 / 83);
    }

    /// <summary>A fixed list of external links, for the demo and tests (and until the networks report theirs).</summary>
    public sealed partial class FixedConnections : IExternalConnections
    {
        readonly List<ExternalLinkView> m_Links = new List<ExternalLinkView>();

        public int Version { get; private set; }

        public void Set(IEnumerable<ExternalLinkView> links)
        {
            m_Links.Clear();
            m_Links.AddRange(links);
            Version++;
        }

        public void GetLinks(List<ExternalLinkView> into) => into.AddRange(m_Links);
    }

    /// <summary>Fiscal rules given in code, for tests and when no ruleset is loaded. Mirrors the default ruleset.</summary>
    public sealed class FixedFiscalRules : IFiscalRules
    {
        public string Id { get; set; } = "fixed";
        public List<TaxRate> TaxList = new List<TaxRate>
        {
            new TaxRate { Id = "property_residential", Name = "Property tax, homes", Base = TaxBase.Property, Scope = PropertyScope.Homes, RateBp = 35, MinRateBp = 30, MaxRateBp = 45, MunicipalShareBp = 10_000 },
            new TaxRate { Id = "property_business", Name = "Property tax, business", Base = TaxBase.Property, Scope = PropertyScope.Business, RateBp = 40, MinRateBp = 30, MaxRateBp = 80, MunicipalShareBp = 10_000 },
            new TaxRate { Id = "business_profit", Name = "Business profit tax", Base = TaxBase.BusinessProfit, RateBp = 100, MinRateBp = 0, MaxRateBp = 150, MunicipalShareBp = 10_000 },
            new TaxRate { Id = "income", Name = "Local income tax", Base = TaxBase.Income, RateBp = 300, MinRateBp = 0, MaxRateBp = 800, MunicipalShareBp = 10_000 },
            new TaxRate { Id = "sales", Name = "Local sales tax", Base = TaxBase.Sales, RateBp = 100, MinRateBp = 0, MaxRateBp = 300, MunicipalShareBp = 10_000 },
        };
        public List<FeeRule> FeeList = new List<FeeRule>
        {
            new FeeRule { Id = "waste", Name = "Waste collection fee", AmountCents = 8_00, MinCents = 0, MaxCents = 30_00 },
        };
        public List<TransferRule> TransferList = new List<TransferRule>
        {
            new TransferRule { Id = "general_fund", Name = "State general fund", PerResidentPerYearCents = 150_00, BasePerYearCents = 250_000_00 },
        };
        public List<GrantRule> GrantList = new List<GrantRule>
        {
            new GrantRule { Id = "urban_mobility", Name = "Urban mobility fund", AmountCents = 2_000_000_00, CoFundingBp = 4000, DeadlineMonths = 36, Requires = "transit" },
        };

        public IReadOnlyList<TaxRate> Taxes => TaxList;
        public IReadOnlyList<FeeRule> Fees => FeeList;
        public IReadOnlyList<TransferRule> Transfers => TransferList;
        public IReadOnlyList<GrantRule> Grants => GrantList;
        public DebtRule Debt { get; set; } = new DebtRule { BaseInterestBp = 300, RiskPremiumBp = 400, MaxYears = 30, OverdraftInterestBp = 1200 };
        public long MinimumWageMonthCents { get; set; } = 870_00;
        public long StartingCashCents { get; set; } = 5_000_000_00;
        public int StateIncomeTaxBp { get; set; } = 1300;

        /// <summary>Debt may reach this multiple of the average yearly revenue of up to three past years, in thousandths.</summary>
        public int DebtRevenueMultipleMilli = 1500;

        public long DebtLimitCents(IReadOnlyList<long> yearlyRevenueCents)
        {
            int n = Math.Min(3, yearlyRevenueCents.Count);
            if (n == 0) return 0;
            long sum = 0;
            for (int i = 0; i < n; i++) sum += yearlyRevenueCents[i];
            return EconomyMath.MulDiv(sum / n, DebtRevenueMultipleMilli, 1000);
        }

        public long TaxDue(string taxId, long baseCents, int rateBp) => Math.Max(0, EconomyMath.ApplyBp(baseCents, rateBp));
    }

    /// <summary>Stand-in until the utilities answer: every site has power, water and broadband.</summary>
    public sealed class AllServices : ISiteServices
    {
        public bool TryGetServices(int siteId, out SiteServices services)
        {
            services = SiteServices.All;
            return false;
        }
    }

    /// <summary>Stand-in until the utilities meter anyone: nobody gets a bill.</summary>
    public sealed class NoUtilityBills : IUtilityBilling
    {
        public bool TryBillHousehold(int householdId, out Utilities.UtilityBill bill)
        {
            bill = default;
            return false;
        }

        public bool TryBillSite(int siteId, out Utilities.UtilityBill bill)
        {
            bill = default;
            return false;
        }
    }
}
