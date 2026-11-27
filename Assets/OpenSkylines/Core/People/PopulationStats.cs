using Unity.Entities;

namespace OpenSkylines.Core.People
{
    /// <summary>
    /// The city's population at a glance, recounted every calendar day. A
    /// singleton on the people entity, read by the HUD, the info panel and
    /// later by advisors and politics.
    /// </summary>
    public struct PopulationStats : IComponentData
    {
        /// <summary>Day these numbers were counted.</summary>
        public int Day;

        public int Residents;

        /// <summary>Residents aged 18 or more: the electors of local elections.</summary>
        public int Adults;

        public int Households;
        public int Homeless;

        public int Infants;
        public int Pupils;
        public int Students;
        public int Workers;
        public int JobSeekers;
        public int Retired;

        public int EducationNone;
        public int EducationBasic;
        public int EducationSecondary;
        public int EducationTertiary;

        /// <summary>Workers and job seekers by skill.</summary>
        public int SkillBasic;
        public int SkillSkilled;
        public int SkillProfessional;
        public int SkillExpert;

        public int Religious;

        /// <summary>Average health, 0 to 100.</summary>
        public int AverageHealth;

        /// <summary>Average household satisfaction, 0 to 100.</summary>
        public int AverageSatisfaction;

        /// <summary>Average age, in tenths of a year.</summary>
        public int AverageAgeTenths;

        /// <summary>Median household income, in cents a month.</summary>
        public int MedianHouseholdIncomeCents;

        /// <summary>Average commute of those who commute, in minutes.</summary>
        public int AverageCommuteMinutes;

        // Events of the current month and year (reset when they begin).
        public int BirthsThisMonth;
        public int DeathsThisMonth;
        public int ArrivalsThisMonth;
        public int DeparturesThisMonth;
        public int BirthsThisYear;
        public int DeathsThisYear;
        public int ArrivalsThisYear;
        public int DeparturesThisYear;

        /// <summary>Households that arrived or left this month.</summary>
        public int HouseholdsArrivedThisMonth;
        public int HouseholdsLeftThisMonth;

        // Car ownership (appended in save version 3 of people.households: keep them last, see CarFieldsBytes).
        /// <summary>Cars households own, and how many of them are electric.</summary>
        public int Cars;
        public int ElectricCars;

        /// <summary>Households (with a home) that own no car.</summary>
        public int CarFreeHouseholds;

        /// <summary>Bytes of the car fields above, which saves before they existed do not have.</summary>
        public const int CarFieldsBytes = 3 * sizeof(int);

        /// <summary>Unemployment among those in the labour market, in tenths of a percent.</summary>
        public readonly int UnemploymentPermille => Workers + JobSeekers == 0 ? 0 : JobSeekers * 1000 / (Workers + JobSeekers);
    }

    /// <summary>
    /// One five-year band of the population pyramid (0-4, 5-9 ... 100+): 21
    /// entries on the people entity, youngest first.
    /// </summary>
    [InternalBufferCapacity(0)]
    public struct AgePyramidBand : IBufferElementData
    {
        public const int Count = 21;
        public const int Years = 5;

        public int Male;
        public int Female;
    }

    /// <summary>One month of history, appended when a month ends; the last ten years are kept.</summary>
    [InternalBufferCapacity(0)]
    public struct PopulationMonth : IBufferElementData
    {
        public const int Kept = 120;

        /// <summary>Months since January 1970 (see <c>GameCalendar.MonthNumber</c>).</summary>
        public int Month;

        public int Residents;
        public int Households;
        public int Births;
        public int Deaths;
        public int Arrivals;
        public int Departures;
        public int Workers;
        public int JobSeekers;
    }
}
