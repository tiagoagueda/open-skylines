using System.Collections.Generic;

namespace OpenSkylines.Core.Economy
{
    // The economy talks to the systems other threads build only through these
    // interfaces. Each has a stand-in (Stubs.cs) so the economy runs before
    // the real system exists; the real one replaces it by setting the matching
    // property of EconomySession.Services. Every method is called on the main
    // thread, at a fixed point in the tick, in a fixed order.

    // ---------------- People and households ----------------

    /// <summary>A household as the economy sees it.</summary>
    public struct HouseholdView
    {
        public int Id;
        public MapPoint Home;
        public int Persons;

        /// <summary>Money the household holds, in cents.</summary>
        public long CashCents;

        /// <summary>All income last month after tax (wages, pensions, benefits), in cents.</summary>
        public long MonthlyIncomeCents;

        /// <summary>Assessed value of the home for property tax, in cents; 0 when someone else pays it.</summary>
        public long HomeAssessedValueCents;
    }

    /// <summary>A person who wants a job, or a better one.</summary>
    public struct JobSeeker
    {
        public long PersonId;
        public int HouseholdId;
        public SkillLevel Skill;
        public MapPoint Home;
    }

    /// <summary>Why money moves, so households and the budget can show where it went.</summary>
    public enum MoneyReason : byte
    {
        Wage,
        Purchase,
        Tax,
        Fee,
        Transfer,
    }

    /// <summary>
    /// Households and people, owned by the people model. The economy pays
    /// wages into households, charges purchases, taxes and fees, and tells the
    /// people model who works where; the people model plans the commute and
    /// shopping trips from that.
    /// </summary>
    public interface IHouseholdDirectory
    {
        /// <summary>Residents of the governed municipality.</summary>
        int Population { get; }

        /// <summary>Every household, ordered by id.</summary>
        void GetHouseholds(List<HouseholdView> into);

        /// <summary>Working-age people without a job, ordered by person id.</summary>
        void GetJobSeekers(List<JobSeeker> into);

        void Credit(int householdId, long cents, MoneyReason reason);

        /// <summary>Takes money if the household has it. Returns false and takes nothing otherwise.</summary>
        bool TryDebit(int householdId, long cents, MoneyReason reason);

        /// <summary>The person now works at <paramref name="firmId"/> (or nowhere, -1) for <paramref name="monthlyWageCents"/>.</summary>
        void SetEmployment(long personId, int firmId, MapPoint workplace, long monthlyWageCents);
    }

    // ---------------- Zoning and buildings ----------------

    /// <summary>Premises a firm can use: a lot with a building, from zoning.</summary>
    public struct FirmSite
    {
        public int Id;
        public MapPoint Position;
        public int FloorAreaM2;
        public string LandUse;
        public int MaxPollutionClass;
        public long MonthlyRentCents;
        public long AssessedValueCents;
    }

    /// <summary>
    /// Where firms can be. Owned by zoning and buildings: it knows the
    /// land-use plan, the lots, the buildings, their rents and values.
    /// </summary>
    public interface IFirmSites
    {
        /// <summary>
        /// Finds a free site of the land-use group, allowing the pollution
        /// class, with at least the floor area, nearest to <paramref name="near"/>.
        /// <paramref name="resource"/>, when not null, is a natural resource the
        /// site must reach (a quarry needs aggregates under it, a fishery a harbour).
        /// </summary>
        bool TryFindSite(string landUse, int pollutionClass, int minFloorAreaM2, string resource, MapPoint near, out FirmSite site);

        /// <summary>Current figures of a site (rent and value change with the market).</summary>
        bool TryGetSite(int siteId, out FirmSite site);

        void Occupy(int siteId, int firmId);
        void Vacate(int siteId);
    }

    // ---------------- Traffic and freight ----------------

    public enum TransportMode : byte
    {
        Road,
        Rail,
        Sea,
        Air,
        Pipeline,
    }

    /// <summary>One load of goods moving from a seller to a buyer.</summary>
    public struct Shipment
    {
        public long Id;
        public int Good;
        public long QuantityMu;
        public long MassKg;
        public MapPoint From;
        public MapPoint To;

        /// <summary>Selling firm, or -1 when it comes in through an external link.</summary>
        public int FromFirm;

        /// <summary>Buying firm, or -1 when it leaves through an external link.</summary>
        public int ToFirm;

        /// <summary>External link at the start or end, or -1.</summary>
        public int LinkId;

        public TransportMode Mode;
        public long DispatchedMs;
    }

    /// <summary>
    /// Moves goods. Owned by traffic: it turns shipments into vehicles that
    /// drive on the real network, and reports when each arrives. The economy
    /// takes the goods off the seller when it dispatches and puts them on the
    /// buyer when the carrier says they arrived.
    /// </summary>
    public interface IFreightCarrier
    {
        void Dispatch(in Shipment shipment);

        /// <summary>Adds the ids of shipments that have arrived since the last call, in arrival order.</summary>
        void CollectDelivered(long calendarMs, List<long> deliveredIds);
    }

    /// <summary>Travel times over the networks, from traffic and pathfinding.</summary>
    public interface ITravelTimes
    {
        /// <summary>Door-to-door commute time in seconds, or -1 when there is no way.</summary>
        int CommuteSeconds(MapPoint from, MapPoint to);
    }

    // ---------------- External connections ----------------

    /// <summary>Where a network leaves the map: a road, rail line, port or airport.</summary>
    public struct ExternalLinkView
    {
        public int Id;
        public TransportMode Mode;
        public MapPoint Position;

        /// <summary>Region the link leads to (an index into the economy's regions; 0 is the outside world).</summary>
        public int RegionId;

        /// <summary>Most freight it carries in a day, in kilograms.</summary>
        public long CapacityKgPerDay;
    }

    /// <summary>External connections, from the networks (roads, rail, ports, airports).</summary>
    public interface IExternalConnections
    {
        /// <summary>Changes whenever links are added or removed.</summary>
        int Version { get; }

        void GetLinks(List<ExternalLinkView> into);
    }

    // ---------------- Rules ----------------

    /// <summary>What a tax is levied on. The ruleset names it per tax.</summary>
    public enum TaxBase : byte
    {
        /// <summary>Assessed value of homes, rate per year.</summary>
        PropertyResidential,
        /// <summary>Assessed value of business premises, rate per year.</summary>
        PropertyBusiness,
        /// <summary>Firms' profit.</summary>
        BusinessProfit,
        /// <summary>Wages of residents.</summary>
        Income,
        /// <summary>Retail and service sales to households.</summary>
        Sales,
    }

    public struct TaxRate
    {
        public string Id;
        public string Name;
        public TaxBase Base;
        public int RateBp;
        public int MinRateBp;
        public int MaxRateBp;
    }

    public struct FeeRule
    {
        public string Id;
        public string Name;
        /// <summary>Cents per household per month.</summary>
        public long AmountCents;
        public long MinCents;
        public long MaxCents;
    }

    public struct TransferRule
    {
        public string Id;
        public string Name;
        /// <summary>Cents per resident per year.</summary>
        public long PerResidentPerYearCents;
        /// <summary>Fixed cents per year, whatever the size.</summary>
        public long BasePerYearCents;
    }

    public struct GrantRule
    {
        public string Id;
        public string Name;
        public long AmountCents;
        /// <summary>Share of the project the municipality pays itself, in bp.</summary>
        public int CoFundingBp;
        public int DeadlineMonths;
        /// <summary>What must be built, as a tag the building systems report (for example "transit", "school").</summary>
        public string Requires;
        public int MinPopulation;
    }

    public struct DebtRule
    {
        /// <summary>Most debt allowed, as a share of the average yearly current revenue of the last three years, in bp.</summary>
        public int LimitShareOfRevenueBp;
        /// <summary>Lowest interest rate a bank offers, in bp per year.</summary>
        public int BaseInterestBp;
        /// <summary>Extra interest per unit of debt-to-limit ratio, in bp per year.</summary>
        public int RiskPremiumBp;
        public int MaxYears;
        /// <summary>Interest on a negative balance, in bp per year.</summary>
        public int OverdraftInterestBp;
    }

    /// <summary>
    /// Fiscal rules from the ruleset script: which taxes and fees exist, their
    /// allowed ranges, transfers from higher government, grants and the legal
    /// debt limit. The scripting layer implements it over the Lua ruleset.
    /// </summary>
    public interface IFiscalRules
    {
        string Id { get; }
        IReadOnlyList<TaxRate> Taxes { get; }
        IReadOnlyList<FeeRule> Fees { get; }
        IReadOnlyList<TransferRule> Transfers { get; }
        IReadOnlyList<GrantRule> Grants { get; }
        DebtRule Debt { get; }

        /// <summary>Lowest monthly wage, in cents; 0 for none.</summary>
        long MinimumWageMonthCents { get; }

        /// <summary>Starting balance of a new game's municipality, in cents.</summary>
        long StartingCashCents { get; }

        /// <summary>
        /// Tax owed in cents on <paramref name="baseCents"/> at <paramref name="rateBp"/>
        /// (rate per year for property taxes, already divided by 12 by the caller).
        /// Rulesets may add brackets and allowances.
        /// </summary>
        long TaxDue(string taxId, long baseCents, int rateBp);
    }
}
