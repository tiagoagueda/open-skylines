using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.People
{
    /// <summary>
    /// Recounts the population every calendar day (and when asked): residents,
    /// what they do, education, skills, religion, health, the age pyramid and
    /// household income. Counts are exact, person by person.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(DayPlanSystem))]
    public partial class PopulationStatsSystem : SystemBase
    {
        EntityQuery m_Households;

        /// <summary>Set by the console or the info panel to recount before the next day.</summary>
        public static bool RecountNow;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            RequireForUpdate<PeopleSingleton>();
            m_Households = GetEntityQuery(ComponentType.ReadOnly<Household>(), ComponentType.ReadOnly<Person>());
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!clock.StartedNewDay && !RecountNow)
            {
                return;
            }

            RecountNow = false;
            Entity singleton = SystemAPI.GetSingletonEntity<PeopleSingleton>();
            var totals = new NativeReference<PopulationStats>(Allocator.TempJob);
            var pyramid = new NativeArray<AgePyramidBand>(AgePyramidBand.Count, Allocator.TempJob);
            var incomes = new NativeList<int>(Allocator.TempJob);
            var sums = new NativeArray<long>(4, Allocator.TempJob);

            new CountJob
            {
                Today = (int)clock.DayNumber,
                Totals = totals,
                Pyramid = pyramid,
                Incomes = incomes,
                Sums = sums,
            }.Run(m_Households);

            PopulationStats s = totals.Value;
            PopulationStats old = SystemAPI.GetComponent<PopulationStats>(singleton);
            s.Day = (int)clock.DayNumber;
            s.AverageHealth = s.Residents > 0 ? (int)(sums[0] / s.Residents) : 0;
            s.AverageAgeTenths = s.Residents > 0 ? (int)(sums[1] * 10 / s.Residents) : 0;
            s.AverageSatisfaction = s.Households > 0 ? (int)(sums[2] / s.Households) : 0;
            int commuters = (int)(sums[3] >> 32);
            s.AverageCommuteMinutes = commuters > 0 ? (int)((sums[3] & 0xFFFFFFFFL) / commuters) : 0;
            incomes.Sort();
            s.MedianHouseholdIncomeCents = incomes.Length > 0 ? incomes[incomes.Length / 2] : 0;

            // Event counters live across recounts.
            s.BirthsThisMonth = old.BirthsThisMonth;
            s.DeathsThisMonth = old.DeathsThisMonth;
            s.ArrivalsThisMonth = old.ArrivalsThisMonth;
            s.DeparturesThisMonth = old.DeparturesThisMonth;
            s.BirthsThisYear = old.BirthsThisYear;
            s.DeathsThisYear = old.DeathsThisYear;
            s.ArrivalsThisYear = old.ArrivalsThisYear;
            s.DeparturesThisYear = old.DeparturesThisYear;
            s.HouseholdsArrivedThisMonth = old.HouseholdsArrivedThisMonth;
            s.HouseholdsLeftThisMonth = old.HouseholdsLeftThisMonth;
            SystemAPI.SetComponent(singleton, s);

            DynamicBuffer<AgePyramidBand> bands = SystemAPI.GetBuffer<AgePyramidBand>(singleton);
            bands.CopyFrom(pyramid);

            totals.Dispose();
            pyramid.Dispose();
            incomes.Dispose();
            sums.Dispose();
        }

        [BurstCompile]
        partial struct CountJob : IJobEntity
        {
            public int Today;
            public NativeReference<PopulationStats> Totals;
            public NativeArray<AgePyramidBand> Pyramid;
            public NativeList<int> Incomes;

            /// <summary>Health, age, satisfaction, and commuters (high 32 bits) with their minutes (low).</summary>
            public NativeArray<long> Sums;

            void Execute(in Household household, in DynamicBuffer<Person> members)
            {
                PopulationStats s = Totals.Value;
                s.Households++;
                if (household.IsHomeless) s.Homeless++;
                s.Cars += household.Cars;
                s.ElectricCars += household.ElectricCars;
                if (!household.IsHomeless && household.Cars == 0) s.CarFreeHouseholds++;
                Incomes.Add(household.MonthlyIncomeCents);
                Sums[2] += household.Satisfaction;
                bool commutes = false;

                for (int i = 0; i < members.Length; i++)
                {
                    Person p = members[i];
                    int age = Demography.AgeOn(p.BirthDay, Today);
                    s.Residents++;
                    switch (p.Activity)
                    {
                        case Activity.Infant: s.Infants++; break;
                        case Activity.Pupil: s.Pupils++; commutes = true; break;
                        case Activity.Student: s.Students++; commutes = true; break;
                        case Activity.Working: s.Workers++; commutes = true; break;
                        case Activity.JobSeeking: s.JobSeekers++; break;
                        case Activity.Retired: s.Retired++; break;
                    }

                    if (age >= Demography.AdultAge)
                    {
                        s.Adults++;
                        switch (p.Education)
                        {
                            case Education.None: s.EducationNone++; break;
                            case Education.Basic: s.EducationBasic++; break;
                            case Education.Secondary: s.EducationSecondary++; break;
                            default: s.EducationTertiary++; break;
                        }
                    }

                    if (p.Activity == Activity.Working || p.Activity == Activity.JobSeeking)
                    {
                        switch (p.Skill)
                        {
                            case SkillLevel.Basic: s.SkillBasic++; break;
                            case SkillLevel.Skilled: s.SkillSkilled++; break;
                            case SkillLevel.Professional: s.SkillProfessional++; break;
                            default: s.SkillExpert++; break;
                        }
                    }

                    if (p.IsReligious) s.Religious++;
                    Sums[0] += p.Health;
                    Sums[1] += age;

                    int band = age / AgePyramidBand.Years;
                    if (band >= AgePyramidBand.Count) band = AgePyramidBand.Count - 1;
                    AgePyramidBand b = Pyramid[band];
                    if (p.Sex == Sex.Male) b.Male++;
                    else b.Female++;
                    Pyramid[band] = b;
                }

                if (commutes && household.CommuteMinutes > 0)
                {
                    Sums[3] += (1L << 32) + household.CommuteMinutes;
                }

                Totals.Value = s;
            }
        }
    }
}
