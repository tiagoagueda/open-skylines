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

        /// <summary>Members at primary or secondary school (clients of a private school, issue #298); 0 where the directory does not say.</summary>
        public int Pupils;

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

    /// <summary>A person who left their job without the economy firing them: died, retired, moved away.</summary>
    public struct JobLeaver
    {
        public long PersonId;
        public int FirmId;
    }

    /// <summary>Why money moves, so households and the budget can show where it went.</summary>
    public enum MoneyReason : byte
    {
        Wage,
        Purchase,
        Tax,
        Fee,
        Transfer,
        /// <summary>Electricity, water, sewage, gas and district heating bills.</summary>
        Utility,
        /// <summary>Repairing a home flooded by a storm, and the cars in its car park (issue #241).</summary>
        FloodRepair,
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

        /// <summary>
        /// Adds everyone who left a job since the last call (death, retirement,
        /// moving away), and forgets them. The economy calls it once a day,
        /// before it matches job seekers, and frees those jobs.
        /// </summary>
        void TakeLeavers(List<JobLeaver> into);

        /// <summary>The person now works at <paramref name="firmId"/> (or nowhere, -1) for <paramref name="monthlyWageCents"/>.</summary>
        void SetEmployment(long personId, int firmId, MapPoint workplace, long monthlyWageCents);
    }

    /// <summary>
    /// Optional, for an <see cref="IHouseholdDirectory"/> that keeps work
    /// hours: after each <see cref="IHouseholdDirectory.SetEmployment"/> at a
    /// firm, the economy says when the person's shift starts there, from the
    /// firm's opening hours (issue #272).
    /// </summary>
    public interface IWorkShifts
    {
        /// <summary>The person's shift starts at <paramref name="minuteOfDay"/> (0 to 1439).</summary>
        void SetShiftStart(long personId, int minuteOfDay);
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

        /// <summary>The city lets it (a unit inside a municipal asset, #418): the rent goes to the city's budget (<see cref="EconomyWorld.CityRentLine"/>).</summary>
        public bool CityLandlord;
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

    /// <summary>
    /// The natural resources under the map (issue #134), owned by the
    /// geology: what an extraction site (a quarry, clay pit, mine or field of
    /// wells) can still take out of the deposits it reaches. Amounts are
    /// tonnes (MWh for geothermal). Null in <see cref="EconomyServices"/>:
    /// resources never run out (the stand-in, and developer demos).
    /// </summary>
    public interface INaturalResources
    {
        /// <summary>
        /// Whether a survey shows a deposit of <paramref name="resource"/> (an
        /// industry's <c>resource</c>) within reach of premises at
        /// <paramref name="at"/> with that floor area: an extraction site opens
        /// only there.
        /// </summary>
        bool Reaches(string resource, MapPoint at, int floorAreaM2);

        /// <summary>
        /// What is left of the deposits that make <paramref name="good"/>
        /// (crude oil and natural gas come from different ones) within reach
        /// and depth of the premises; <see cref="double.PositiveInfinity"/> for
        /// a resource that is not underground (fish, forest).
        /// </summary>
        double RemainingTonnes(string resource, string good, MapPoint at, int floorAreaM2);

        /// <summary>Takes up to <paramref name="tonnes"/> out of those deposits; returns what it got.</summary>
        double Extract(string resource, string good, MapPoint at, int floorAreaM2, double tonnes);
    }

    /// <summary>The utilities at a firm's premises now.</summary>
    public struct SiteServices
    {
        public bool Power;
        public bool Water;

        /// <summary>Internet as fast as businesses expect this year.</summary>
        public bool Broadband;

        /// <summary>
        /// Premises being repaired after a flood (or still under water): the
        /// share of the most a flood could do that it did, thousandths; 0 when
        /// none (issue #241, see <see cref="FirmOutages"/>).
        /// </summary>
        public int FloodDamagePermille;

        public static SiteServices All => new SiteServices { Power = true, Water = true, Broadband = true };
    }

    /// <summary>
    /// What reaches each site: power, water and broadband. Owned by the
    /// utilities. A firm whose premises lose one works less or not at all
    /// (<see cref="FirmOutages"/>); a site it cannot answer for (not a real
    /// building) has everything.
    /// </summary>
    public interface ISiteServices
    {
        bool TryGetServices(int siteId, out SiteServices services);
    }

    /// <summary>
    /// Utility bills (<see cref="Utilities.UtilityTariffs"/>), owned by the
    /// utilities: a month of what each customer used at the last solve, at the
    /// ruleset's tariffs, with the lines the municipality collects. The economy
    /// charges them when the month closes.
    /// </summary>
    public interface IUtilityBilling
    {
        /// <summary>A household's bill; false when nothing is metered (no solve yet, no homes on the networks).</summary>
        bool TryBillHousehold(int householdId, out Utilities.UtilityBill bill);

        /// <summary>The bill for a firm's premises; false for a site the utilities do not meter.</summary>
        bool TryBillSite(int siteId, out Utilities.UtilityBill bill);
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

    /// <summary>
    /// Optional, beside <see cref="ITravelTimes"/> (issue #550): many commutes
    /// to one place in one search (backwards from the place), for a workplace's
    /// candidates or a road link's out-commuters. The times may differ a little
    /// from <see cref="ITravelTimes.CommuteSeconds"/>'s (another search), but
    /// they are as deterministic.
    /// </summary>
    public interface ICommutesTo
    {
        /// <summary>
        /// Sets <paramref name="seconds"/>[i] to the door-to-door seconds from
        /// <paramref name="froms"/>[i] to <paramref name="to"/>, as
        /// <see cref="ITravelTimes.CommuteSeconds"/> (the better of driving and
        /// public transport), or -1 when there is no way within <paramref name="maxSeconds"/>
        /// (a time over it may also be given).
        /// </summary>
        void CommuteSecondsTo(MapPoint to, IReadOnlyList<MapPoint> froms, int maxSeconds, int[] seconds);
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

        /// <summary>
        /// Most freight it carries in a day, both ways together, in kilograms; 0 for no
        /// limit, below 0 for none (a high-speed railway: <see cref="RailLinkCapacity"/>).
        /// </summary>
        public long CapacityKgPerDay;

        /// <summary>
        /// Most in-commuters who come in by it each morning; 0 for no limit, below 0
        /// for none (a one-way road leaving the map, a railway no passenger line comes in by).
        /// Roads: <see cref="RoadLinkCapacity"/>; railways: <see cref="RailLinkCapacity"/>.
        /// </summary>
        public int CommutersPerDay;
    }

    /// <summary>External connections, from the networks (roads, rail, ports, airports).</summary>
    public interface IExternalConnections
    {
        /// <summary>Changes whenever links are added or removed.</summary>
        int Version { get; }

        void GetLinks(List<ExternalLinkView> into);
    }

    // ---------------- Rules ----------------

    /// <summary>What a tax is levied on, read from the ruleset's <c>base</c>.</summary>
    public enum TaxBase : byte
    {
        /// <summary>Assessed value of property ("assessed_value"), rate per year, charged monthly.</summary>
        Property,
        /// <summary>Firms' monthly profit ("taxable_profit").</summary>
        BusinessProfit,
        /// <summary>Residents' wages ("taxable_income").</summary>
        Income,
        /// <summary>The state's income tax on residents' wages ("income_tax_collected"), for a municipal share of it.</summary>
        IncomeTaxCollected,
        /// <summary>Shop and service sales to households ("sale_price"), paid by the customer on top of the price.</summary>
        Sales,

        /// <summary>The tourist tax: hotel rooms let to guests from outside ("room_price"), paid by the guests on top of the price each night (issue #307).</summary>
        RoomPrice,

        /// <summary>
        /// The property transfer tax ("sale_price" with a "transaction" period
        /// on property: Portugal's IMT, France's droits de mutation), paid by
        /// whoever buys a home on its price (issue #275, <c>Core.Zoning.PropertyTransferTax</c>).
        /// </summary>
        PropertyTransfer,
    }

    /// <summary>Which property a property tax applies to, from its id (residential, business, urban, rural).</summary>
    public enum PropertyScope : byte
    {
        All,
        Homes,
        Business,
        /// <summary>Homes and business premises outside farmland and natural land.</summary>
        Urban,
        /// <summary>Farmland and natural land.</summary>
        Rural,
    }

    public struct TaxRate
    {
        public string Id;
        public string Name;
        public TaxBase Base;
        public PropertyScope Scope;
        public int RateBp;
        public int MinRateBp;
        public int MaxRateBp;

        /// <summary>Share of what is collected that reaches the municipal budget, in bp; the rest goes to the state.</summary>
        public int MunicipalShareBp;

        /// <summary>True when the state sets the rate and the player cannot change it.</summary>
        public bool SetByState;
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

    /// <summary>Bank lending terms. The legal debt limit itself is <see cref="IFiscalRules.DebtLimitCents"/>.</summary>
    public struct DebtRule
    {
        /// <summary>Lowest interest rate a bank offers, in bp per year.</summary>
        public int BaseInterestBp;
        /// <summary>Extra interest per unit of debt-to-limit ratio, in bp per year.</summary>
        public int RiskPremiumBp;
        public int MaxYears;
        /// <summary>Interest on a negative balance, in bp per year.</summary>
        public int OverdraftInterestBp;
    }

    /// <summary>
    /// Fiscal rules: the taxes and the legal debt limit come from the ruleset
    /// script; fees, transfers from higher government, grants, bank terms and
    /// the minimum wage from the economy's fiscal profile for that ruleset.
    /// The scripting layer implements it over both.
    /// </summary>
    /// <summary>
    /// Fiscal rules that tell the property transfer tax on a home bought to
    /// live in from other sales (Portugal's IMT has its own brackets for an
    /// own permanent home). Rules without it charge <see cref="IFiscalRules.TaxDue"/> (issue #275).
    /// </summary>
    public interface IPropertyTransferRules
    {
        /// <summary>The transfer tax owed on a sale at <paramref name="priceCents"/>, cents; <paramref name="ownHome"/> when the buyer will live in it.</summary>
        long TransferTaxDue(string taxId, long priceCents, int rateBp, bool ownHome);
    }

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

        /// <summary>Effective rate of the state's income tax on wages, in bp, for taxes on "income_tax_collected".</summary>
        int StateIncomeTaxBp { get; }

        /// <summary>
        /// Most the municipality may owe, in cents, given its revenue (taxes,
        /// fees, transfers) in each past year, most recent first;
        /// long.MaxValue when the rules set no limit.
        /// </summary>
        long DebtLimitCents(IReadOnlyList<long> yearlyRevenueCents);

        /// <summary>
        /// Tax owed in cents on <paramref name="baseCents"/> at <paramref name="rateBp"/>.
        /// For property taxes the caller passes a twelfth of the assessed value
        /// (they are yearly, charged monthly). Rulesets may add brackets and allowances.
        /// </summary>
        long TaxDue(string taxId, long baseCents, int rateBp);
    }
}
