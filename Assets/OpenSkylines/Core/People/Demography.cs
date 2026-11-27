using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Core.People
{
    /// <summary>
    /// Life-cycle rules of one person, as plain functions so they run in Burst
    /// jobs and in tests. Births and deaths are drawn every calendar day for
    /// every person from age-based rates, with the person's own seeded random
    /// stream, so a population never moves in synchronised waves and the same
    /// seed always gives the same lives.
    ///
    /// <para>Rates are integer thresholds out of 2^32 per day, compared with a
    /// random <c>uint</c>, so the result is the same on every machine. They were
    /// derived from a Gompertz-Makeham fit to Portugal's 2022 life table (life
    /// expectancy 78.0 for men and 83.5 for women) and its 2022 fertility by age
    /// (1.43 children per woman); see <c>Tools/people/tables.py</c>.</para>
    /// </summary>
    public static class Demography
    {
        public const int MaxAge = 110;
        public const int SchoolAge = 6;
        public const int BasicSchoolEndAge = 15;
        public const int AdultAge = 18;
        public const int DegreeAge = 22;
        public const int FertileFrom = 15;
        public const int FertileTo = 49;

        /// <summary>Boys per 100 girls at birth.</summary>
        public const int BoysPer100Girls = 105;

        /// <summary>Daily death threshold (out of 2^32) for men by age in years, 0 to 110.</summary>
        static readonly uint[] s_DailyDeathMale =
        {
            32971, 2175, 2216, 2261, 2311, 2365, 2425, 2491, 2564, 2644, 2731, 2828, 2934, 3050, 3179, 3320,
            3475, 3645, 3833, 4039, 4266, 4515, 4790, 5091, 5423, 5788, 6189, 6630, 7115, 7648, 8235, 8879,
            9589, 10368, 11226, 12169, 13206, 14346, 15600, 16979, 18496, 20163, 21997, 24014, 26231, 28669,
            31351, 34299, 37542, 41108, 45029, 49340, 54082, 59296, 65029, 71334, 78267, 85892, 94276, 103495,
            113634, 124782, 137042, 150523, 165348, 181651, 199578, 219291, 240969, 264807, 291021, 319847,
            351546, 386403, 424734, 466885, 513235, 564205, 620253, 681886, 749660, 824188, 906141, 996260,
            1095358, 1204329, 1324156, 1455922, 1600815, 1760142, 1935341, 2127991, 2339831, 2572770, 2828910,
            3110558, 3420253, 3760787, 4135227, 4546945, 4999649, 5497413, 6044718, 6646486, 7308128, 8035590,
            8835409, 9714763, 10681545, 10761361, 10761361,
        };

        /// <summary>Daily death threshold (out of 2^32) for women by age in years, 0 to 110.</summary>
        static readonly uint[] s_DailyDeathFemale =
        {
            32971, 2005, 2029, 2056, 2085, 2117, 2152, 2191, 2234, 2281, 2332, 2389, 2451, 2520, 2595, 2678,
            2769, 2870, 2980, 3101, 3234, 3381, 3542, 3719, 3914, 4129, 4364, 4624, 4909, 5222, 5567, 5946,
            6363, 6821, 7325, 7879, 8489, 9159, 9896, 10707, 11598, 12578, 13656, 14841, 16145, 17578, 19154,
            20887, 22793, 24889, 27193, 29727, 32514, 35579, 38949, 42655, 46730, 51211, 56139, 61558, 67517,
            74070, 81276, 89200, 97914, 107496, 118033, 129620, 142362, 156373, 171781, 188724, 207356, 227845,
            250375, 275151, 302396, 332355, 365300, 401528, 441366, 485174, 533347, 586320, 644572, 708629,
            779068, 856525, 941700, 1035362, 1138356, 1251611, 1376149, 1513095, 1663683, 1829273, 2011358,
            2211580, 2431746, 2673840, 2940045, 3232761, 3554625, 3908538, 4297688, 4725579, 5196064, 5713378,
            6282175, 6907570, 7595186,
        };

        /// <summary>Daily birth threshold (out of 2^32) for women aged 15 to 49.</summary>
        static readonly uint[] s_DailyBirth =
        {
            27650, 55301, 82952, 137464, 191976, 246487, 300999, 355511, 433723, 511936, 590148, 668361, 746573,
            822416, 898258, 974101, 1049943, 1125785, 1066534, 1007282, 948030, 888778, 829526, 708652, 587778,
            466904, 346031, 225157, 183680, 142204, 100728, 59251, 17775, 11850, 5925,
        };

        /// <summary>
        /// Burst reads the tables through these. Static readonly arrays of
        /// primitives are allowed in Burst code as constant data.
        /// </summary>
        public static uint DailyDeathThreshold(Sex sex, int age)
        {
            int a = math.clamp(age, 0, MaxAge);
            return sex == Sex.Male ? s_DailyDeathMale[a] : s_DailyDeathFemale[a];
        }

        public static uint DailyBirthThreshold(int age) =>
            age < FertileFrom || age > FertileTo ? 0u : s_DailyBirth[age - FertileFrom];

        /// <summary>Whole years between a birth day and a day, by the calendar (birthdays on the date).</summary>
        public static int AgeOn(int birthDay, int day)
        {
            if (day < birthDay)
            {
                return 0;
            }

            GameCalendar.CivilFromDays(birthDay, out int by, out int bm, out int bd);
            GameCalendar.CivilFromDays(day, out int y, out int m, out int d);
            int age = y - by;
            if (m < bm || (m == bm && d < bd))
            {
                age--;
            }

            return age;
        }

        /// <summary>A birth day for someone who is <paramref name="age"/> years old on <paramref name="today"/>, spread over the year.</summary>
        public static int BirthDayForAge(int today, int age, ref Random random) =>
            today - age * 365 - (age / 4) - random.NextInt(0, 365);

        /// <summary>
        /// How much a person's health changes their chance of dying, in percent:
        /// 100 at the health expected for their age, more when sicker.
        /// </summary>
        public static int HealthMortalityPercent(int health, int age)
        {
            int expected = ExpectedHealth(age);
            return math.clamp(100 + (expected - health) * 4, 40, 400);
        }

        /// <summary>Typical health for an age: high in youth, falling slowly after 50.</summary>
        public static int ExpectedHealth(int age) =>
            age < 50 ? 90 : math.max(30, 90 - (age - 50) * 3 / 2);

        /// <summary>Scales a threshold by a percentage without overflowing.</summary>
        public static uint Scale(uint threshold, int percent) =>
            (uint)math.min((ulong)threshold * (ulong)math.max(0, percent) / 100ul, uint.MaxValue);

        /// <summary>
        /// Health spreads people around the table's rates, and since health is
        /// capped at 100 the spread lowers deaths on average; this brings life
        /// expectancy back to the table's (checked by a test).
        /// </summary>
        public const int HealthSpreadCorrectionPercent = 118;

        /// <summary>Chance of dying today.</summary>
        public static uint DeathThreshold(in Person person, int age, int mortalityPercent) =>
            Scale(Scale(DailyDeathThreshold(person.Sex, age), HealthMortalityPercent(person.Health, age)),
                mortalityPercent * HealthSpreadCorrectionPercent / 100);

        /// <summary>
        /// Chance of giving birth today. The national rates average over all
        /// women, so a woman with a partner at home gets more and one without
        /// gets less, keeping the total near the national figure.
        /// </summary>
        public static uint BirthThreshold(int age, bool hasPartner, int childrenAtHome, int fertilityPercent)
        {
            int percent = hasPartner ? 135 : 30;
            if (childrenAtHome >= 2)
            {
                percent = percent * 60 / 100;
            }

            return Scale(DailyBirthThreshold(age), percent * fertilityPercent / 100);
        }

        /// <summary>
        /// Skill level (the economy's four, see <see cref="SkillLevel"/>) from
        /// education and years of work: a degree makes a professional and, with
        /// experience, an expert; secondary school and years on the job make a
        /// skilled worker.
        /// </summary>
        public static SkillLevel SkillFor(Education education, int daysWorked)
        {
            int years = daysWorked / 365;
            switch (education)
            {
                case Education.Tertiary: return years >= 8 ? SkillLevel.Expert : SkillLevel.Professional;
                case Education.Secondary: return years >= 3 ? SkillLevel.Skilled : SkillLevel.Basic;
                case Education.Basic: return years >= 12 ? SkillLevel.Skilled : SkillLevel.Basic;
                default: return SkillLevel.Basic;
            }
        }

        /// <summary>What someone of this age normally does, before jobs are found.</summary>
        public static Activity DefaultActivity(int age, Education education, int retirementAge)
        {
            if (age < SchoolAge) return Activity.Infant;
            if (age < AdultAge) return Activity.Pupil;
            if (age >= retirementAge) return Activity.Retired;
            return Activity.JobSeeking;
        }
    }

    /// <summary>What happened to a person on a day, reported by the life-cycle job.</summary>
    public enum LifeEventKind : byte
    {
        Death,
        Birth,
        FinishedSchool,
        Graduated,
        Retired,
    }

    /// <summary>One life event, queued by the daily job and handled on the main thread (jobs, homes, statistics).</summary>
    public struct LifeEvent
    {
        public LifeEventKind Kind;
        public uint HouseholdId;
        public ulong PersonId;

        /// <summary>The person's job when they died or retired, to give back to the job market.</summary>
        public int JobId;

        public int Age;
        public Sex Sex;

        /// <summary>Deaths: where the household lives (its home's position), for the hearse (issue #291).</summary>
        public float3 Home;
    }

    /// <summary>The daily step of one household, shared by the Burst job and the tests.</summary>
    public static class LifeCycle
    {
        /// <summary>Random stream of the daily life-cycle draws.</summary>
        public const uint StreamId = 0x50454F01u; // "PEO" 1

        /// <summary>
        /// Advances every person of a household by one day: death, birth, school,
        /// university and retirement. Returns the events in <paramref name="events"/>.
        /// People who died are removed from <paramref name="members"/>; babies are added.
        /// </summary>
        public static void StepDay(ref Household household, DynamicBuffer<Person> members, int today, uint worldSeed,
            in PeopleSettings settings, NativeQueue<LifeEvent>.ParallelWriter events)
        {
            // Partner present and children at home, for the birth rate.
            bool hasPartner = false;
            int children = 0;
            for (int i = 0; i < members.Length; i++)
            {
                Person p = members[i];
                if (p.Role == HouseholdRole.Partner) hasPartner = true;
                if (p.Role == HouseholdRole.Child && Demography.AgeOn(p.BirthDay, today) < Demography.AdultAge) children++;
            }

            int count = members.Length;
            for (int i = count - 1; i >= 0; i--)
            {
                Person p = members[i];
                int age = Demography.AgeOn(p.BirthDay, today);
                Random random = SimRandom.ForKey(worldSeed, StreamId, today, p.Id);

                if (random.NextUInt() < Demography.DeathThreshold(p, age, settings.MortalityPercent))
                {
                    events.Enqueue(new LifeEvent { Kind = LifeEventKind.Death, HouseholdId = household.Id, PersonId = p.Id, JobId = p.JobId, Age = age, Sex = p.Sex, Home = household.HomePosition });
                    members.RemoveAt(i);
                    continue;
                }

                if (p.Sex == Sex.Female && age >= Demography.FertileFrom && age <= Demography.FertileTo
                    && (p.Role == HouseholdRole.Head || p.Role == HouseholdRole.Partner)
                    && random.NextUInt() < Demography.BirthThreshold(age, hasPartner, children, settings.FertilityPercent))
                {
                    Person baby = NewBaby(ref household, p, today, ref random, members);
                    members.Add(baby);
                    events.Enqueue(new LifeEvent { Kind = LifeEventKind.Birth, HouseholdId = household.Id, PersonId = baby.Id, JobId = -1, Age = 0, Sex = baby.Sex });
                }

                // Birthdays move people through school, university and retirement.
                if (Demography.AgeOn(p.BirthDay, today - 1) != age || (p.Activity == Activity.Infant && age >= Demography.SchoolAge))
                {
                    Birthday(ref p, age, ref random, settings, household.Id, events);
                }

                if (p.Activity == Activity.Working)
                {
                    p.DaysWorked++;
                }

                members[i] = p;
            }
        }

        static Person NewBaby(ref Household household, in Person mother, int today, ref Random random, DynamicBuffer<Person> members)
        {
            household.NextMemberSerial++;
            bool religiousParent = mother.IsReligious;
            for (int i = 0; i < members.Length; i++)
            {
                if (members[i].Role == HouseholdRole.Head || members[i].Role == HouseholdRole.Partner)
                {
                    religiousParent |= members[i].IsReligious;
                }
            }

            return new Person
            {
                Id = PersonIds.Make(household.Id, household.NextMemberSerial),
                BirthDay = today,
                Sex = random.NextInt(0, 100 + Demography.BoysPer100Girls) < Demography.BoysPer100Girls ? Sex.Male : Sex.Female,
                Role = HouseholdRole.Child,
                Education = Education.None,
                Skill = SkillLevel.Basic,
                Activity = Activity.Infant,
                Health = (byte)random.NextInt(80, 101),
                Religious = (byte)(religiousParent && random.NextInt(0, 100) < 85 ? 1 : 0),
                JobId = -1,
            };
        }

        static void Birthday(ref Person p, int age, ref Random random, in PeopleSettings settings, uint householdId, NativeQueue<LifeEvent>.ParallelWriter events)
        {
            if (age >= Demography.SchoolAge && p.Activity == Activity.Infant)
            {
                p.Activity = Activity.Pupil;
            }

            // How good their schools were moves the chances of finishing (issue #292);
            // at the stand-in's quality (no school in the city) they are 97 % and 85 %.
            if (age == Demography.BasicSchoolEndAge && p.Activity == Activity.Pupil)
            {
                if (p.Education == Education.None)
                {
                    int quality = OpenSkylines.Core.Services.Schooling.QualityOf(p.SchoolMonths, p.SchoolQuality);
                    p.Education = random.NextInt(0, 100) < OpenSkylines.Core.Services.Schooling.BasicChancePercent(quality) ? Education.Basic : Education.None;
                }

                p.SchoolMonths = 0;
                p.SchoolQuality = 0;
            }

            if (age == Demography.AdultAge && p.Activity == Activity.Pupil)
            {
                int quality = OpenSkylines.Core.Services.Schooling.QualityOf(p.SchoolMonths, p.SchoolQuality);
                if (random.NextInt(0, 100) < OpenSkylines.Core.Services.Schooling.SecondaryChancePercent(quality))
                {
                    p.Education = Education.Secondary;
                }

                p.SchoolMonths = 0;
                p.SchoolQuality = 0;

                // About half of secondary graduates go to university.
                p.Activity = p.Education == Education.Secondary && random.NextInt(0, 100) < 50 ? Activity.Student : Activity.JobSeeking;
                p.School = p.Activity == Activity.Student ? p.School : PlaceRef.None;
                p.Skill = Demography.SkillFor(p.Education, p.DaysWorked);
                events.Enqueue(new LifeEvent { Kind = LifeEventKind.FinishedSchool, HouseholdId = householdId, PersonId = p.Id, JobId = -1, Age = age, Sex = p.Sex });
            }

            if (age == Demography.DegreeAge && p.Activity == Activity.Student)
            {
                // How good their university was moves the chance of a degree (issue #293); 80 % elsewhere.
                int studyQuality = OpenSkylines.Core.Services.Schooling.QualityOf(p.SchoolMonths, p.SchoolQuality);
                if (random.NextInt(0, 100) < OpenSkylines.Core.Services.HigherEducation.DegreeChancePercent(studyQuality))
                {
                    p.Education = Education.Tertiary;
                }

                p.SchoolMonths = 0;
                p.SchoolQuality = 0;
                p.Activity = Activity.JobSeeking;
                p.School = PlaceRef.None;
                p.Skill = Demography.SkillFor(p.Education, p.DaysWorked);
                events.Enqueue(new LifeEvent { Kind = LifeEventKind.Graduated, HouseholdId = householdId, PersonId = p.Id, JobId = -1, Age = age, Sex = p.Sex });
            }

            if (age >= settings.RetirementAge && (p.Activity == Activity.Working || p.Activity == Activity.JobSeeking))
            {
                events.Enqueue(new LifeEvent { Kind = LifeEventKind.Retired, HouseholdId = householdId, PersonId = p.Id, JobId = p.JobId, Age = age, Sex = p.Sex });
                p.Activity = Activity.Retired;
                p.JobId = -1;
                p.MonthlyWageCents = 0;
                p.Work = PlaceRef.None;
            }

            // Health drifts towards what is normal for the age, a little each year.
            int expected = Demography.ExpectedHealth(age);
            int health = p.Health + (expected - p.Health) / 4 + random.NextInt(-3, 4);
            p.Health = (byte)math.clamp(health, 1, 100);
        }
    }

    /// <summary>Person ids: the household that first had the person, and a serial within it.</summary>
    public static class PersonIds
    {
        public static ulong Make(uint householdId, ushort serial) => ((ulong)householdId << 16) | serial;
    }
}
