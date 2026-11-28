using OpenSkylines.Core.Economy;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Core.People
{
    /// <summary>Sex at birth. Only used for births and life expectancy.</summary>
    public enum Sex : byte
    {
        Female,
        Male,
    }

    /// <summary>Highest education completed.</summary>
    public enum Education : byte
    {
        /// <summary>Not yet through basic school (children, or never schooled).</summary>
        None,

        /// <summary>Compulsory basic school (to about 15).</summary>
        Basic,

        /// <summary>Secondary school (to about 18).</summary>
        Secondary,

        /// <summary>A university degree.</summary>
        Tertiary,
    }

    /// <summary>What a person does with their days.</summary>
    public enum Activity : byte
    {
        /// <summary>Under school age, at home or in day care.</summary>
        Infant,

        /// <summary>At basic or secondary school.</summary>
        Pupil,

        /// <summary>At university.</summary>
        Student,

        Working,

        /// <summary>Of working age, without a job, looking for one.</summary>
        JobSeeking,

        Retired,
    }

    /// <summary>A person's place in their household, used when households split.</summary>
    public enum HouseholdRole : byte
    {
        Head,
        Partner,
        Child,

        /// <summary>A lodger, relative or flatmate.</summary>
        Other,
    }

    /// <summary>Household types as censuses count them; derived from the members.</summary>
    public enum HouseholdKind : byte
    {
        Single,
        Couple,
        CoupleWithChildren,
        SingleParent,

        /// <summary>Flatmates, relatives or several generations.</summary>
        Other,
    }

    /// <summary>What a place on a trip is.</summary>
    public enum PlaceKind : byte
    {
        None,
        Home,
        Work,
        School,
        Shops,
        Leisure,

        /// <summary>Beyond the map edge, for people who work or shop outside.</summary>
        Outside,
    }

    /// <summary>
    /// A place people travel to or from. The id belongs to whoever owns that
    /// kind of place (homes to the housing market, workplaces to the job
    /// market...); the position is in map metres so traffic can route to it
    /// without asking.
    /// </summary>
    public struct PlaceRef
    {
        public PlaceKind Kind;
        public int Id;
        public float3 Position;

        public PlaceRef(PlaceKind kind, int id, float3 position)
        {
            Kind = kind;
            Id = id;
            Position = position;
        }

        public readonly bool IsSet => Kind != PlaceKind.None;

        public static PlaceRef None => default;
    }

    /// <summary>
    /// One person. People live as data inside their household (one agent per
    /// household, see the roadmap Decisions), so the population is counted
    /// exactly: a household of four is four of these.
    /// Age is not stored: it follows from <see cref="BirthDay"/> and the calendar.
    /// </summary>
    [InternalBufferCapacity(6)]
    public struct Person : IBufferElementData
    {
        /// <summary>Unique for the whole game; also the key of the person's random stream.</summary>
        public ulong Id;

        /// <summary>Day of birth, as a calendar day number (days since 1 January 1970; negative before).</summary>
        public int BirthDay;

        public Sex Sex;
        public HouseholdRole Role;
        public Education Education;
        public SkillLevel Skill;
        public Activity Activity;

        /// <summary>0 (dying) to 100 (perfect). Raises or lowers the chance of death.</summary>
        public byte Health;

        /// <summary>1 if the person is religious (one generic attribute, no specific faiths).</summary>
        public byte Religious;

        /// <summary>The job, or -1. Owned by the job market (<see cref="IJobMarket"/>).</summary>
        public int JobId;

        /// <summary>Gross monthly wage of the job, in cents.</summary>
        public int MonthlyWageCents;

        /// <summary>Where the person works, while <see cref="JobId"/> is set.</summary>
        public PlaceRef Work;

        /// <summary>Where the person studies, while a pupil or student.</summary>
        public PlaceRef School;

        /// <summary>Minute of the day the person starts work.</summary>
        public short ShiftStartMinute;

        /// <summary>Days worked in total, for experience.</summary>
        public int DaysWorked;

        /// <summary>Months in a row without work while seeking it.</summary>
        public byte MonthsSeeking;

        /// <summary>
        /// Months at school in the current level (basic, then upper secondary, then university, #293),
        /// up to 255; 0 again when a level ends (issue #292, <see cref="OpenSkylines.Core.Services.Schooling"/>).
        /// </summary>
        public byte SchoolMonths;

        /// <summary>Running mean of the quality of the school places had in the current level, 0 to 100 times 100.</summary>
        public ushort SchoolQuality;

        public readonly bool IsReligious => Religious != 0;
        public readonly bool HasJob => JobId >= 0;
    }

    /// <summary>
    /// A household: the agent of the population simulation. Its people are the
    /// <see cref="Person"/> buffer on the same entity.
    /// </summary>
    public struct Household : IComponentData
    {
        /// <summary>Unique for the whole game, never reused.</summary>
        public uint Id;

        /// <summary>
        /// The home, or -1 when homeless. Owned by the housing market
        /// (<see cref="IHousingMarket"/>); every home of one zoned building has
        /// the same number (<see cref="HomeIds"/>).
        /// </summary>
        public int HomeId;

        /// <summary>The zoned building the household lives in, or <see cref="Entity.Null"/> (homeless, or in a stand-in flat).</summary>
        public Entity HomeBuilding;

        /// <summary>Where the home is: its building's footprint centre at ground level.</summary>
        public float3 HomePosition;

        public HouseholdKind Kind;

        /// <summary>Day the household moved into this home or this city.</summary>
        public int MovedInDay;

        /// <summary>Serial for the next person born or joining, so person ids never repeat.</summary>
        public ushort NextMemberSerial;

        /// <summary>Income last month: wages, pensions and benefits, in cents.</summary>
        public int MonthlyIncomeCents;

        /// <summary>Wages and transfers paid in so far this month, in cents; becomes <see cref="MonthlyIncomeCents"/> when the month ends.</summary>
        public int IncomeThisMonthCents;

        /// <summary>Rent (or mortgage) last month, in cents.</summary>
        public int MonthlyRentCents;

        /// <summary>Savings, in cents; negative is debt.</summary>
        public long CashCents;

        /// <summary>0 to 100: how happy the household is here. Low values make it leave.</summary>
        public byte Satisfaction;

        /// <summary>Average commute of its workers and pupils, in minutes, from the last trips.</summary>
        public ushort CommuteMinutes;

        /// <summary>Where the household shops and goes out; refreshed monthly from <see cref="ICityLife"/>.</summary>
        public PlaceRef Shops;
        public PlaceRef Leisure;

        /// <summary>
        /// Cars the household owns, parked at home when nobody drives them
        /// (see <c>CarOwnership</c>): bought and sold monthly as income changes.
        /// Day planning gives them to the commuters with the longest trips.
        /// </summary>
        public byte Cars;

        /// <summary>How many of <see cref="Cars"/> are electric.</summary>
        public byte ElectricCars;

        /// <summary>
        /// Months of notice left after an eviction (issue #266): while homeless
        /// and on notice the household keeps looking for a home in the city and
        /// does not leave. 0 otherwise. See <c>HomeMoving.EvictionNoticeMonths</c>.
        /// </summary>
        public byte NoticeMonths;

        /// <summary>
        /// Months the household has been homeless (issue #268), up to 255;
        /// counts from its first month-end without a home, 0 once housed.
        /// </summary>
        public byte HomelessMonths;

        /// <summary>Homeless with a shelter bed this month (issue #268, <see cref="CityMarkets.Shelters"/>); false otherwise.</summary>
        public bool Sheltered;

        /// <summary>
        /// Whether it owns or rents its home (issue #275): its own deed, so a
        /// single flat can be sold. <see cref="Zoning.HomeTenure.Unknown"/> in
        /// older saves (it owns when the building is owner-occupied).
        /// </summary>
        public Zoning.HomeTenure Tenure;

        /// <summary>What it paid for the home it owns, cents (0 when it rents).</summary>
        public long HomePriceCents;

        /// <summary>What it still owes on its mortgage, cents.</summary>
        public long MortgageCents;

        /// <summary>The mortgage's monthly instalment, cents (0 once paid off).</summary>
        public int MortgagePaymentCents;

        /// <summary>Housed, sleeping rough or sheltered (issue #268).</summary>
        public readonly Homelessness.State HomelessState => Homelessness.Of(IsHomeless, Sheltered);

        /// <summary>Whether the household owns a car at all.</summary>
        public readonly bool HasCar => Cars > 0;

        public readonly bool IsHomeless => HomeId < 0;

        /// <summary>Homeless after an eviction and still looking in the city.</summary>
        public readonly bool OnNotice => HomeId < 0 && NoticeMonths > 0;
    }

    /// <summary>
    /// Settings of the population model that a ruleset or scenario can change.
    /// A singleton on the people entity.
    /// </summary>
    public struct PeopleSettings : IComponentData
    {
        /// <summary>Fertility against the built-in rates, in percent (100 = Portugal 2022, about 1.43 children per woman).</summary>
        public int FertilityPercent;

        /// <summary>Mortality against the built-in life table, in percent (100 = Portugal 2022).</summary>
        public int MortalityPercent;

        /// <summary>Age at which people retire.</summary>
        public int RetirementAge;

        /// <summary>Unemployment outside the map, in tenths of a percent, that migrants compare with.</summary>
        public int OutsideUnemploymentPermille;

        /// <summary>Quality of life outside the map, 0 to 100, that migrants compare with.</summary>
        public int OutsideQualityOfLife;

        /// <summary>Share of people who are religious, in percent, among newcomers.</summary>
        public int ReligiousPercent;

        /// <summary>Monthly unemployment benefit per job seeker, in cents.</summary>
        public int UnemploymentBenefitCents;

        /// <summary>Monthly living costs per adult and per child, in cents (food, clothes, bills).</summary>
        public int LivingCostAdultCents;

        public int LivingCostChildCents;

        public static PeopleSettings Default => new PeopleSettings
        {
            FertilityPercent = 100,
            MortalityPercent = 100,
            RetirementAge = 66,
            OutsideUnemploymentPermille = 65,
            OutsideQualityOfLife = 50,
            ReligiousPercent = 70,
            UnemploymentBenefitCents = 500_00,
            LivingCostAdultCents = 450_00,
            LivingCostChildCents = 250_00,
        };
    }

    /// <summary>Counters the people systems keep; a singleton next to <see cref="PeopleSettings"/>.</summary>
    public struct PeopleIds : IComponentData
    {
        public uint NextHouseholdId;
    }
}
