using System;
using System.Collections.Generic;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Scripting
{
    /// <summary>Broad families of land-use plan zones, inspired by the French PLU.</summary>
    public enum LandUseGroup
    {
        Residential,
        Commercial,
        Industrial,
        Mixed,
        Agricultural,
        Natural,
        Protected,
    }

    /// <summary>Who owns, runs or decides something.</summary>
    public enum GovernmentLevel
    {
        /// <summary>The municipality: the player while they are mayor.</summary>
        Municipality,

        /// <summary>An association of municipalities or a metropolitan authority the player negotiates with.</summary>
        Intermunicipal,

        /// <summary>The national government: the player lobbies, co-funds or objects.</summary>
        State,

        /// <summary>Split between the municipality and the state (for example school buildings local, teachers national).</summary>
        Shared,

        /// <summary>Private firms under the market or a concession.</summary>
        Private,
    }

    /// <summary>One zone type of the land-use plan, as a ruleset defines it.</summary>
    public sealed class LandUseClass
    {
        public string Id { get; internal set; }
        public string Name { get; internal set; }
        public LandUseGroup Group { get; internal set; }
        /// <summary>Tallest building allowed, in centimetres; 0 means nothing may be built.</summary>
        public long MaxHeightCm { get; internal set; }
        /// <summary>Most floor area per unit of plot area, in thousandths (800 = 0.8).</summary>
        public long MaxFloorAreaRatioMilli { get; internal set; }
        /// <summary>Most polluting industry class allowed, 0 (none) to 3 (heavy).</summary>
        public int MaxPollutionClass { get; internal set; }
        /// <summary>Largest share of floor area that may go to other uses than the main one, in basis points (zones are not exclusive).</summary>
        public int OtherUseShareBp { get; internal set; }
        /// <summary>Distance buildings keep from the road edge, in centimetres.</summary>
        public long FrontSetbackCm { get; internal set; }
        /// <summary>Parking spaces required per 100 m² of floor area, in thousandths.</summary>
        public long ParkingPer100M2Milli { get; internal set; }

        /// <summary>The full planning rules (setbacks, coverage, plot sizes, uses, parking) the zoning and building code use.</summary>
        public Core.Zoning.ZoneRules Rules { get; internal set; }
    }

    /// <summary>One tax, who sets it and how much of it the municipality keeps.</summary>
    public sealed class TaxRule
    {
        public string Id { get; internal set; }
        public string Name { get; internal set; }
        /// <summary>Rates in basis points (100 = 1 %).</summary>
        public int DefaultRateBp { get; internal set; }
        public int MinRateBp { get; internal set; }
        public int MaxRateBp { get; internal set; }
        /// <summary>Who chooses the rate. Only <see cref="GovernmentLevel.Municipality"/> rates can be changed in game.</summary>
        public GovernmentLevel SetBy { get; internal set; }
        /// <summary>Share of the revenue that reaches the municipal budget, in basis points.</summary>
        public int MunicipalShareBp { get; internal set; }
        /// <summary>What the rate applies to, for the economy: "assessed_value", "taxable_income", "taxable_profit", "sale_price", "income_tax_collected", "room_price" (the tourist tax), ...</summary>
        public string Base { get; internal set; }
        /// <summary>How often it is charged: "year", "month" or "transaction".</summary>
        public string Period { get; internal set; }

        public bool MunicipalitySetsRate => SetBy == GovernmentLevel.Municipality;
    }

    /// <summary>An elected body (assembly, council, executive) and how its seats are filled.</summary>
    public sealed class ElectedBody
    {
        public string Id { get; internal set; }
        public string Name { get; internal set; }
        public SeatMethod Method { get; internal set; }
        public SeatTieBreak TieBreak { get; internal set; }
        /// <summary>Share of valid votes a list needs to win seats, in basis points.</summary>
        public int ThresholdBp { get; internal set; }
        /// <summary>Share of the seats the list in first place takes outright before the rest is shared, in basis points (5000 in France); 0 for none.</summary>
        public int MajorityBonusBp { get; internal set; }

        internal int FixedSeats;
        internal List<(long upToElectors, int seats)> SeatBrackets;
        internal Lua.LuaValue SeatsFunction = Lua.LuaValue.Nil;
        internal string SeatsFromBody;
        internal int SeatsMultiple;
    }

    /// <summary>Election calendar and the bodies elected.</summary>
    public sealed class ElectionRules
    {
        public int TermYears { get; internal set; }
        /// <summary>A year with a local election, fixing the cycle (2025 in Portugal); 0 means the first election is one term after the game starts.</summary>
        public int CycleYear { get; internal set; }
        public int WindowStartMonth { get; internal set; }
        public int WindowStartDay { get; internal set; }
        public int WindowEndMonth { get; internal set; }
        public int WindowEndDay { get; internal set; }
        /// <summary>Day of the week elections fall on, or null for the first day of the window.</summary>
        public DayOfWeek? Weekday { get; internal set; }
        /// <summary>Most consecutive terms a mayor may serve; 0 for no limit.</summary>
        public int MaxConsecutiveTerms { get; internal set; }
        /// <summary>The body whose winning list provides the mayor.</summary>
        public string MayorFrom { get; internal set; }
        public IReadOnlyList<ElectedBody> Bodies { get; internal set; }

        /// <summary>
        /// Date of the first election on or after <paramref name="from"/>, in
        /// a game that started in <paramref name="gameStartYear"/>.
        /// </summary>
        public CalendarDate NextElection(CalendarDate from, int gameStartYear)
        {
            int anchor = CycleYear != 0 ? CycleYear : gameStartYear + TermYears;
            int year = from.Year;
            int offset = ((year - anchor) % TermYears + TermYears) % TermYears;
            if (offset != 0)
            {
                year += TermYears - offset;
            }

            if (CycleYear == 0 && year < anchor)
            {
                year = anchor;
            }

            CalendarDate day = ElectionDay(year);
            if (year == from.Year && (day.Month, day.Day).CompareTo((from.Month, from.Day)) < 0)
            {
                day = ElectionDay(year + TermYears);
            }

            return day;
        }

        /// <summary>The election day in a given year: the first matching weekday in the window.</summary>
        public CalendarDate ElectionDay(int year)
        {
            long first = GameCalendar.DaysFromCivil(year, WindowStartMonth, WindowStartDay);
            long last = GameCalendar.DaysFromCivil(year, WindowEndMonth, WindowEndDay);
            for (long d = first; d <= last; d++)
            {
                if (Weekday == null || DayOfWeekOf(d) == Weekday.Value)
                {
                    GameCalendar.CivilFromDays(d, out int y, out int m, out int dd);
                    return new CalendarDate(y, m, dd);
                }
            }

            return new CalendarDate(year, WindowStartMonth, WindowStartDay);
        }

        /// <summary>Day of the week of a day number counted from 1 January 1970 (a Thursday).</summary>
        public static DayOfWeek DayOfWeekOf(long dayNumber) => (DayOfWeek)(int)(((dayNumber + 4) % 7 + 7) % 7);
    }

    /// <summary>Who must approve a kind of decision.</summary>
    public enum ApproverKind
    {
        /// <summary>The mayor alone.</summary>
        Mayor,

        /// <summary>A vote in an elected body (see <see cref="ApprovalTier.BodyId"/>).</summary>
        Body,

        /// <summary>A local referendum.</summary>
        Referendum,

        /// <summary>The national government decides; the player can only ask.</summary>
        State,
    }

    public enum Majority
    {
        /// <summary>More for than against among those voting.</summary>
        Simple,

        /// <summary>More than half of all seats.</summary>
        Absolute,

        /// <summary>Two thirds of those voting.</summary>
        TwoThirds,
    }

    /// <summary>One band of an approval rule: decisions up to an amount need this approver.</summary>
    public sealed class ApprovalTier
    {
        /// <summary>Decisions costing up to this many cents use this tier; <see cref="long.MaxValue"/> for no limit.</summary>
        public long UpToCents { get; internal set; } = long.MaxValue;
        public ApproverKind By { get; internal set; }
        public string BodyId { get; internal set; }
        public Majority Majority { get; internal set; }
        /// <summary>Public consultation before the decision, in calendar days; 0 for none.</summary>
        public int ConsultationDays { get; internal set; }
        /// <summary>A national body must give its opinion (and can delay) before the vote.</summary>
        public bool StateOpinion { get; internal set; }
        /// <summary>The player may call a local referendum on it instead of the vote.</summary>
        public bool ReferendumAllowed { get; internal set; }

        public static readonly ApprovalTier MayorAlone = new ApprovalTier { By = ApproverKind.Mayor };

        public override string ToString() =>
            By == ApproverKind.Body ? $"{BodyId} ({Majority.ToString().ToLowerInvariant()} majority)" : By.ToString().ToLowerInvariant();
    }

    /// <summary>
    /// Kinds of decision a ruleset assigns approvers to. Politics calls
    /// <see cref="Ruleset.ApprovalFor"/> with one of these; other names work
    /// too, so mods can add decisions.
    /// </summary>
    public static class PoliticalActions
    {
        public const string Budget = "budget";
        public const string TaxRate = "tax_rate";
        public const string Fees = "fees";
        public const string Loan = "loan";
        public const string LandUsePlanChange = "land_use_plan_change";
        public const string Expropriation = "expropriation";
        public const string ContestedProject = "contested_project";
        public const string Works = "works";
        public const string ServiceLevel = "service_level";
        public const string TransitLine = "transit_line";
        public const string SellLand = "sell_land";
        public const string Concession = "concession";
        public const string Annexation = "annexation";
        public const string Merger = "merger";
        public const string HeritageDemolition = "heritage_demolition";

        /// <summary>Declaring the insolvent municipality bankrupt (issue #306).</summary>
        public const string Bankruptcy = "bankruptcy";

        /// <summary>An environmental permit for an extraction site (issue #136).</summary>
        public const string EnvironmentalPermit = "environmental_permit";

        /// <summary>An agreement with a neighbouring municipality or the region (issue #336).</summary>
        public const string Agreement = "agreement";

        public static readonly string[] All =
        {
            Budget, TaxRate, Fees, Loan, LandUsePlanChange, Expropriation, ContestedProject, Works,
            ServiceLevel, TransitLine, SellLand, Concession, Annexation, Merger, HeritageDemolition, Bankruptcy,
            EnvironmentalPermit, Agreement,
        };
    }

    /// <summary>Who runs a city service under this ruleset.</summary>
    public sealed class ServiceRule
    {
        public string Id { get; internal set; }
        public GovernmentLevel Owner { get; internal set; }
        /// <summary>The municipality may run its own as well (a municipal police next to the national one).</summary>
        public bool MunicipalOption { get; internal set; }
        /// <summary>Share of the running cost the municipal budget pays, in basis points.</summary>
        public int MunicipalCostShareBp { get; internal set; }

        /// <summary>True when the player can build and run this service's buildings (state services too, in god mode).</summary>
        public bool PlayerBuilds => MunicipalOption || Owner == GovernmentLevel.Intermunicipal || Rules.PlayerActsAs(Owner);
    }

    /// <summary>A class of road: who owns it, its limits and its design rules.</summary>
    public sealed class RoadClassRule
    {
        public string Id { get; internal set; }
        public string Name { get; internal set; }
        public GovernmentLevel Owner { get; internal set; }
        public bool Urban { get; internal set; }
        public int SpeedLimitKmh { get; internal set; }
        /// <summary>Limit for heavy goods vehicles and buses; equal to <see cref="SpeedLimitKmh"/> when the ruleset gives none.</summary>
        public int HeavySpeedLimitKmh { get; internal set; }
        /// <summary>
        /// With this many driving lanes or more one way, lorries keep out of the overtaking lane
        /// (the leftmost where traffic keeps right), from `lorry_offside_ban_from`; 0 for never (issue #166).
        /// </summary>
        public int LorryOffsideBanFrom { get; internal set; }
        /// <summary>
        /// Whether buses and trams may stop on a road of this kind, from `bus_stops` (issue #824);
        /// left out, everywhere but motorways. A road preset's own `bus_stops` comes first.
        /// </summary>
        public bool BusStops { get; internal set; } = true;
        public int DesignSpeedKmh { get; internal set; }
        /// <summary>Steepest grade, in basis points (700 = 7 %).</summary>
        public int MaxGradeBp { get; internal set; }
        /// <summary>Tightest curve for the design speed, in centimetres.</summary>
        public long MinCurveRadiusCm { get; internal set; }
        /// <summary>Clear height under a structure over the road, in centimetres.</summary>
        public long MinClearanceCm { get; internal set; }

        /// <summary>
        /// The game's own kind of road this class governs (`local`, `collector`,
        /// `arterial`, `rural`, `trunk`, `motorway` or `footway`), from `game_class`;
        /// empty when the class governs none. Its grade and clearance limits apply
        /// to roads of that kind.
        /// </summary>
        public string GameClass { get; internal set; } = string.Empty;

        /// <summary>True when the player may build, rebuild and demolish roads of this class (state roads too, in god mode).</summary>
        public bool PlayerBuilds => Rules.PlayerActsAs(Owner);

        /// <summary>The speed limit in centimetres per second, rounded down, for the traffic simulation.</summary>
        public int SpeedLimitCmPerS => (int)(SpeedLimitKmh * 100_000L / 3600);
    }

    /// <summary>Priority where no sign or signal says otherwise.</summary>
    public enum JunctionPriority
    {
        /// <summary>Give way to traffic from the right (Portugal, France, Germany).</summary>
        Right,

        /// <summary>Give way to traffic from the left (left-hand traffic countries).</summary>
        Left,

        /// <summary>First come, first served (four-way stops).</summary>
        FirstToArrive,
    }

    public enum RoundaboutPriority
    {
        /// <summary>Traffic already on the roundabout goes first.</summary>
        Circulating,

        /// <summary>Traffic entering goes first (old French "priorité à droite" circles).</summary>
        Entering,
    }

    public enum TurnOnRed
    {
        Never,
        /// <summary>Only where a sign or a flashing arrow allows it.</summary>
        WhereSigned,
        /// <summary>Turning towards the kerb side after stopping, unless a sign forbids it.</summary>
        KerbSideAfterStop,
    }

    /// <summary>The road code: which side, who gives way, limits, and the road classes.</summary>
    public sealed class TrafficRules
    {
        /// <summary>The ruleset's sides per mode; the new-game screen starts from these.</summary>
        public TrafficSides Sides { get; internal set; }
        public JunctionPriority JunctionPriority { get; internal set; }
        public RoundaboutPriority RoundaboutPriority { get; internal set; }
        public TurnOnRed TurnOnRed { get; internal set; }
        public bool PedestrianPriorityAtCrossings { get; internal set; }

        /// <summary><c>emergency_signal_preemption</c>: emergency vehicles turn signals green for their approach (issue #157). Default true.</summary>
        public bool EmergencySignalPreemption { get; internal set; } = true;

        /// <summary><c>transit_signal_priority</c>: trams, and buses on bus lanes, get green held or brought forward at signals (#430). Default true.</summary>
        public bool TransitSignalPriority { get; internal set; } = true;

        /// <summary><c>tram_priority</c>: trams have right of way at junctions without signals (#430). Default true.</summary>
        public bool TramPriority { get; internal set; } = true;
        public int MinDrivingAge { get; internal set; }
        /// <summary>Blood alcohol limit in milligrams per litre of blood (0.5 g/l = 500).</summary>
        public int BloodAlcoholLimitMgPerL { get; internal set; }
        public int NoviceBloodAlcoholLimitMgPerL { get; internal set; }

        /// <summary>
        /// <c>lorry_delivery_window = { from = 7, to = 11 }</c> (hours, decimals for minutes): the hours
        /// a district's delivery window for lorries takes when the players turn it on without giving
        /// hours (issue #182). Null when the ruleset gives none (07:00 to 11:00).
        /// </summary>
        public Core.Transport.DeliveryWindow? LorryDeliveryWindow { get; internal set; }
        public IReadOnlyList<RoadClassRule> RoadClasses { get; internal set; }
    }

    /// <summary>The legal limit on municipal borrowing.</summary>
    public sealed class DebtRules
    {
        /// <summary>Debt may reach this multiple of average yearly revenue, in thousandths (1500 = 1.5x); 0 for no limit.</summary>
        public int RevenueMultipleMilli { get; internal set; }
        /// <summary>How many past years the average covers.</summary>
        public int Years { get; internal set; }

        /// <summary>The most the municipality may owe, in cents, from its revenue in each of the last years (most recent first); long.MaxValue when unlimited.</summary>
        public long LimitCents(IReadOnlyList<long> yearlyRevenueCents)
        {
            if (RevenueMultipleMilli == 0)
            {
                return long.MaxValue;
            }

            int n = Math.Min(Years, yearlyRevenueCents?.Count ?? 0);
            if (n == 0)
            {
                return 0;
            }

            long sum = 0;
            for (int i = 0; i < n; i++)
            {
                sum += Math.Max(0, yearlyRevenueCents[i]);
            }

            return sum / n * RevenueMultipleMilli / 1000;
        }
    }
}
