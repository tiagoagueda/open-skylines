using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.People;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    public class DemographyTests
    {
        [Test]
        public void AgeCountsWholeYearsByTheCalendar()
        {
            int born = (int)GameCalendar.DaysFromCivil(2000, 3, 15);
            Assert.That(Demography.AgeOn(born, (int)GameCalendar.DaysFromCivil(2026, 3, 14)), Is.EqualTo(25));
            Assert.That(Demography.AgeOn(born, (int)GameCalendar.DaysFromCivil(2026, 3, 15)), Is.EqualTo(26));
            Assert.That(Demography.AgeOn(born, born - 5), Is.EqualTo(0));
        }

        /// <summary>Life expectancy straight from the daily thresholds, at the health expected for each age.</summary>
        static double LifeExpectancy(Sex sex)
        {
            double alive = 1.0, years = 0.0;
            for (int age = 0; age <= Demography.MaxAge; age++)
            {
                var p = new Person { Sex = sex, Health = (byte)Demography.ExpectedHealth(age) };
                double q = Demography.DeathThreshold(p, age, 100) / 4294967296.0;
                double survive = math.pow(1.0 - q, 365.2425);
                years += alive * (1.0 + survive) / 2.0;
                alive *= survive;
            }

            return years;
        }

        [Test]
        public void LifeExpectancyIsCloseToPortugal()
        {
            // Without the spread of health the table gives a little less than
            // the national figures (78.0 and 83.5); with it, people live about
            // that long (78.6 and 84.0 in a 6 000-person simulation).
            Assert.That(LifeExpectancy(Sex.Male), Is.InRange(75.0, 80.0));
            Assert.That(LifeExpectancy(Sex.Female), Is.InRange(80.5, 85.5));
            Assert.That(LifeExpectancy(Sex.Female), Is.GreaterThan(LifeExpectancy(Sex.Male) + 4.0));
        }

        [Test]
        public void FertilityAddsUpToAboutOnePointFourChildrenPerWoman()
        {
            double children = 0;
            for (int age = Demography.FertileFrom; age <= Demography.FertileTo; age++)
            {
                children += Demography.DailyBirthThreshold(age) / 4294967296.0 * 365.2425;
            }

            Assert.That(children, Is.EqualTo(1.43).Within(0.03));
            Assert.That(Demography.DailyBirthThreshold(14), Is.EqualTo(0u));
            Assert.That(Demography.DailyBirthThreshold(50), Is.EqualTo(0u));
        }

        [Test]
        public void SkillComesFromEducationAndExperience()
        {
            Assert.That(Demography.SkillFor(Education.Tertiary, 0), Is.EqualTo(SkillLevel.Professional));
            Assert.That(Demography.SkillFor(Education.Tertiary, 365 * 10), Is.EqualTo(SkillLevel.Expert));
            Assert.That(Demography.SkillFor(Education.Secondary, 0), Is.EqualTo(SkillLevel.Basic));
            Assert.That(Demography.SkillFor(Education.Secondary, 365 * 5), Is.EqualTo(SkillLevel.Skilled));
            Assert.That(Demography.SkillFor(Education.None, 365 * 40), Is.EqualTo(SkillLevel.Basic));
        }

        [Test]
        public void GeneratedHouseholdsHaveRealisticPeople()
        {
            var people = new List<Person>();
            int today = (int)GameCalendar.DaysFromCivil(2026, 1, 1);
            int total = 0, children = 0, religious = 0;
            for (uint id = 1; id <= 500; id++)
            {
                var random = SimRandom.ForKey(1u, HouseholdGenerator.StreamId, 0, id);
                long savings = HouseholdGenerator.Generate(id, today, false, PeopleSettings.Default, ref random, people);
                Assert.That(people.Count, Is.InRange(1, 6));
                Assert.That(savings, Is.GreaterThan(0));
                var ids = new HashSet<ulong>();
                foreach (Person p in people)
                {
                    Assert.That(ids.Add(p.Id), Is.True, "person ids are unique");
                    Assert.That(p.JobId, Is.EqualTo(-1));
                    int age = Demography.AgeOn(p.BirthDay, today);
                    if (p.Role == HouseholdRole.Child)
                    {
                        children++;
                        Assert.That(age, Is.LessThan(18));
                    }
                    else
                    {
                        Assert.That(age, Is.GreaterThanOrEqualTo(18));
                    }

                    if (p.IsReligious) religious++;
                    total++;
                }
            }

            // Portugal: about 2.4 people per household, about one in six a child.
            Assert.That(total / 500.0, Is.InRange(2.0, 2.8));
            Assert.That(children / (double)total, Is.InRange(0.10, 0.30));
            Assert.That(religious / (double)total, Is.InRange(0.3, 0.9));
        }
    }

    public class DayPlannerTests
    {
        static readonly int Monday = (int)GameCalendar.DaysFromCivil(2026, 2, 16);

        static Household Home() => new Household
        {
            Id = 9, HomeId = 3, Cars = 1,
            Shops = new PlaceRef(PlaceKind.Shops, 0, new float3(300, 0, 0)),
            Leisure = new PlaceRef(PlaceKind.Leisure, 0, new float3(-400, 0, 0)),
        };

        static Person Worker(int day) => new Person
        {
            Id = 1, BirthDay = day - 40 * 366, Activity = Activity.Working, JobId = 5, ShiftStartMinute = 9 * 60,
            Work = new PlaceRef(PlaceKind.Work, 5, new float3(5000, 0, 0)),
        };

        static List<TripRequest> Plan(int day, int sampleEvery, params Person[] members)
        {
            var queue = new NativeQueue<TripRequest>(Allocator.Temp);
            var array = new NativeArray<Person>(members, Allocator.Temp);
            DayPlanner.Plan(Entity.Null, Home(), array, day, 7u, sampleEvery, queue.AsParallelWriter());
            var list = new List<TripRequest>();
            while (queue.TryDequeue(out TripRequest t)) list.Add(t);
            list.Sort(new DayPlanner.DepartureOrder());
            array.Dispose();
            queue.Dispose();
            return list;
        }

        [Test]
        public void MondayIsDayZeroOfTheWeek() => Assert.That(DayPlanner.DayOfWeek(Monday), Is.EqualTo(0));

        [Test]
        public void TwoPeopleLeavingTogetherAreOrderedByPerson()
        {
            // Same household, same minute, same purpose: the plan's parallel queue may hand them over in either order.
            var first = new TripRequest { HouseholdId = 3, PersonId = 7, DepartCalendarMs = 1000, Purpose = TripPurpose.Shopping };
            TripRequest second = first;
            second.PersonId = 8;
            var order = new DayPlanner.DepartureOrder();
            Assert.That(order.Compare(first, second), Is.LessThan(0));
            Assert.That(order.Compare(second, first), Is.GreaterThan(0));
        }

        [Test]
        public void AWorkerCommutesOnWeekdaysAndArrivesBeforeTheShift()
        {
            List<TripRequest> trips = Plan(Monday, 1, Worker(Monday));
            TripRequest work = trips.Find(t => t.Purpose == TripPurpose.Work);
            TripRequest back = trips.Find(t => t.Purpose == TripPurpose.Home && t.From.Kind == PlaceKind.Work);
            long dayStart = Monday * GameCalendar.MsPerDay;
            long shift = dayStart + 9 * GameCalendar.MsPerHour;
            long travel = DayPlanner.EstimateTravelSeconds(5000f, true) * GameCalendar.MsPerSecond;
            Assert.That(work.DepartCalendarMs + travel, Is.LessThanOrEqualTo(shift));
            Assert.That(back.DepartCalendarMs, Is.GreaterThan(shift + 8 * GameCalendar.MsPerHour));
            Assert.That(work.To.Position.x, Is.EqualTo(5000f));
            Assert.That(work.Weight, Is.EqualTo(1));
        }

        [Test]
        public void YoungAdultsGoOutOnFridayNightsAndComeHomeAfterMidnight()
        {
            int friday = Monday + 4;
            long nextDay = (friday + 1) * GameCalendar.MsPerDay;
            int late = 0, monday = 0;
            for (ulong id = 1; id <= 400; id++)
            {
                var young = new Person { Id = id, BirthDay = friday - 24 * 366, Activity = Activity.JobSeeking, JobId = -1 };
                foreach (TripRequest t in Plan(friday, 1, young))
                {
                    Assert.That(t.DepartCalendarMs, Is.LessThanOrEqualTo(friday * GameCalendar.MsPerDay + DayPlanner.LatestReturnMinute * GameCalendar.MsPerMinute));
                    if (t.Purpose == TripPurpose.Home && t.From.Kind == PlaceKind.Leisure && t.DepartCalendarMs >= nextDay) late++;
                    if (t.Purpose == TripPurpose.Shopping)
                    {
                        long minute = (t.DepartCalendarMs - friday * GameCalendar.MsPerDay) / GameCalendar.MsPerMinute;
                        Assert.That(minute, Is.InRange(DayPlanner.ShopsOpenMinute, DayPlanner.ShopsCloseMinute), "shops are open");
                    }
                }

                young.BirthDay = Monday - 24 * 366;
                foreach (TripRequest t in Plan(Monday, 1, young))
                {
                    if (t.Purpose == TripPurpose.Home && t.From.Kind == PlaceKind.Leisure && t.DepartCalendarMs >= (Monday + 1) * GameCalendar.MsPerDay) monday++;
                }
            }

            Assert.That(late, Is.InRange(40, 120), "about a fifth go out on Friday night");
            Assert.That(monday, Is.LessThan(late / 3), "far fewer on Monday night");
            Assert.That(DayPlanner.NightOutPermille(70, 5), Is.LessThan(DayPlanner.NightOutPermille(25, 5)));
            Assert.That(DayPlanner.NightOutPermille(12, 5), Is.Zero);
        }

        [Test]
        public void PupilsStayHomeInAugustAndOnSundays()
        {
            var pupil = new Person
            {
                Id = 2, BirthDay = Monday - 9 * 366, Role = HouseholdRole.Child, Activity = Activity.Pupil,
                School = new PlaceRef(PlaceKind.School, 0, new float3(800, 0, 0)),
            };
            int august = (int)GameCalendar.DaysFromCivil(2026, 8, 10);
            Assert.That(Plan(Monday, 1, pupil).Exists(t => t.Purpose == TripPurpose.School), Is.True);
            Assert.That(Plan(august, 1, pupil).Exists(t => t.Purpose == TripPurpose.School), Is.False);
            Assert.That(Plan(Monday + 6, 1, pupil).Exists(t => t.Purpose == TripPurpose.School), Is.False);
        }

        static readonly PlaceRef SchoolPlace = new PlaceRef(PlaceKind.School, 0, new float3(800, 0, 0));

        static Person Child(ulong id, int years, Activity activity) => new Person
        {
            Id = id, BirthDay = Monday - years * 366 - 30, Role = HouseholdRole.Child, Activity = activity, School = SchoolPlace,
        };

        static Person Grandparent() => new Person { Id = 3, BirthDay = Monday - 70 * 366, Activity = Activity.Retired, JobId = -1 };

        [Test]
        public void AYoungPupilIsTakenToSchoolByAnAdultAtHome()
        {
            int checkedDays = 0;
            for (int w = 0; w < 10; w++)
            {
                int day = Monday + w * 7;
                List<TripRequest> trips = Plan(day, 1, Grandparent(), Child(2, 7, Activity.Pupil));
                Assert.That(trips.Exists(t => t.PersonId == 2), Is.False, "the child rides along");
                List<TripRequest> escort = trips.FindAll(t => t.PersonId == 3 && (t.Purpose == TripPurpose.Escort || t.From.Kind == PlaceKind.School));
                if (escort.Count == 0)
                {
                    continue; // the child stayed home
                }

                // Home to school and back in the morning, and again in the afternoon.
                checkedDays++;
                Assert.That(escort.Count, Is.EqualTo(4));
                Assert.That(escort[0].Purpose, Is.EqualTo(TripPurpose.Escort));
                Assert.That(escort[0].To.Kind, Is.EqualTo(PlaceKind.School));
                Assert.That(escort[1].Purpose, Is.EqualTo(TripPurpose.Home));
                Assert.That(escort[2].Purpose, Is.EqualTo(TripPurpose.Escort));
                Assert.That(escort[3].To.Kind, Is.EqualTo(PlaceKind.Home));
                Assert.That(escort[2].DepartCalendarMs, Is.GreaterThan(day * GameCalendar.MsPerDay + 15 * GameCalendar.MsPerHour));
            }

            Assert.That(checkedDays, Is.GreaterThan(5));
        }

        [Test]
        public void AnOlderPupilGoesAlone()
        {
            List<TripRequest> trips = Plan(Monday, 1, Grandparent(), Child(2, 12, Activity.Pupil));
            Assert.That(trips.Exists(t => t.PersonId == 2 && t.Purpose == TripPurpose.School), Is.True);
            Assert.That(trips.Exists(t => t.Purpose == TripPurpose.Escort), Is.False);
        }

        [Test]
        public void ACommuterDropsTheChildOffOnTheWayToWork()
        {
            int checkedDays = 0;
            for (int w = 0; w < 10; w++)
            {
                int day = Monday + w * 7 + 1;
                List<TripRequest> trips = Plan(day, 1, Worker(day), Child(2, 7, Activity.Pupil));
                if (!trips.Exists(t => t.Purpose == TripPurpose.Escort))
                {
                    continue;
                }

                checkedDays++;
                List<TripRequest> mine = trips.FindAll(t => t.PersonId == 1 && (t.Purpose == TripPurpose.Escort || t.Purpose == TripPurpose.Work
                    || t.From.Kind == PlaceKind.Work || t.From.Kind == PlaceKind.School));
                Assert.That(mine.Count, Is.EqualTo(4));
                Assert.That(mine[0].Purpose, Is.EqualTo(TripPurpose.Escort));
                Assert.That(mine[1].Purpose, Is.EqualTo(TripPurpose.Work));
                Assert.That(mine[1].From.Kind, Is.EqualTo(PlaceKind.School));
                Assert.That(mine[2].Purpose, Is.EqualTo(TripPurpose.Escort));
                Assert.That(mine[2].From.Kind, Is.EqualTo(PlaceKind.Work));
                Assert.That(mine[3].From.Kind, Is.EqualTo(PlaceKind.School));
                Assert.That(mine[3].To.Kind, Is.EqualTo(PlaceKind.Home));
                Assert.That(trips.Exists(t => t.PersonId == 2), Is.False);
            }

            Assert.That(checkedDays, Is.GreaterThan(5));
        }

        [Test]
        public void InfantsGoToDayCareThroughTheSchoolSummerButNotInEarlyAugust()
        {
            int july = Monday + 21 * 7;     // 13 July 2026
            int august = Monday + 24 * 7;   // 3 August 2026
            Assert.That(DayPlanner.DayOfWeek(july), Is.EqualTo(0));
            int enrolled = 0;
            for (ulong id = 10; id < 40; id++)
            {
                Person infant = Child(id, 4, Activity.Infant);
                bool term = Plan(Monday, 1, Grandparent(), infant).Exists(t => t.Purpose == TripPurpose.Escort);
                bool summer = Plan(july, 1, Grandparent(), infant).Exists(t => t.Purpose == TripPurpose.Escort);
                Assert.That(Plan(august, 1, Grandparent(), infant).Exists(t => t.Purpose == TripPurpose.Escort), Is.False);
                Assert.That(Plan(july, 1, Grandparent(), infant).Exists(t => t.PersonId == id), Is.False);
                if (term && summer) enrolled++;
            }

            // About nine in ten four-year-olds, less the odd day off.
            Assert.That(enrolled, Is.InRange(18, 30));
        }

        [Test]
        public void TheRulesetCalendarClosesSchoolsAroundEaster()
        {
            Assert.That(SchoolCalendar.EasterSunday(2026), Is.EqualTo((int)GameCalendar.DaysFromCivil(2026, 4, 5)));
            Assert.That(SchoolCalendar.EasterSunday(2024), Is.EqualTo((int)GameCalendar.DaysFromCivil(2024, 3, 31)));
            Assert.That(SchoolCalendar.EasterSunday(2000), Is.EqualTo((int)GameCalendar.DaysFromCivil(2000, 4, 23)));

            var calendar = new SchoolCalendar();
            calendar.School.Add(HolidayPeriod.FromEaster(-6, 12));
            calendar.School.Add(HolidayPeriod.Dates(12, 20, 1, 2));
            Assert.That(calendar.IsSchoolHoliday((int)GameCalendar.DaysFromCivil(2026, 3, 30)), Is.True);
            Assert.That(calendar.IsSchoolHoliday((int)GameCalendar.DaysFromCivil(2026, 4, 10)), Is.True);
            Assert.That(calendar.IsSchoolHoliday((int)GameCalendar.DaysFromCivil(2026, 4, 13)), Is.False);
            Assert.That(calendar.IsSchoolHoliday((int)GameCalendar.DaysFromCivil(2026, 12, 31)), Is.True);
            Assert.That(calendar.IsSchoolHoliday((int)GameCalendar.DaysFromCivil(2027, 1, 2)), Is.True);
            Assert.That(calendar.IsSchoolHoliday((int)GameCalendar.DaysFromCivil(2027, 1, 4)), Is.False);

            int easterMonday = (int)GameCalendar.DaysFromCivil(2026, 4, 6);
            var queue = new NativeQueue<TripRequest>(Allocator.Temp);
            var array = new NativeArray<Person>(new[] { Child(2, 12, Activity.Pupil), Child(4, 13, Activity.Pupil), Child(5, 14, Activity.Pupil) }, Allocator.Temp);
            DayPlanner.Plan(Entity.Null, Home(), array, easterMonday, 7u, 1, calendar, queue.AsParallelWriter());
            Assert.That(queue.Count, Is.EqualTo(0));
            DayPlanner.Plan(Entity.Null, Home(), array, easterMonday, 7u, 1, queue.AsParallelWriter());
            Assert.That(queue.Count, Is.GreaterThan(0), "the default calendar has no Easter break");
            array.Dispose();
            queue.Dispose();
        }

        [Test]
        public void APublicHolidayIsADayOff()
        {
            // The same households over many Mondays, each as an ordinary day and as a holiday (issue #760).
            int work = 0, workOnHoliday = 0, schoolOnHoliday = 0;
            var queue = new NativeQueue<TripRequest>(Allocator.Temp);
            for (int w = 0; w < 100; w++)
            {
                int day = Monday + w * 7;
                var members = new NativeArray<Person>(new[] { Worker(day), Child(2, 12, Activity.Pupil) }, Allocator.Temp);
                foreach (bool holiday in new[] { false, true })
                {
                    DayPlanner.Plan(Entity.Null, Home(), members, day, 7u, 1, default(SchoolCalendar),
                        new HolidayDay { Holiday = (byte)(holiday ? 1 : 0) }, queue.AsParallelWriter());
                    while (queue.TryDequeue(out TripRequest t))
                    {
                        if (t.Purpose == TripPurpose.Work && holiday) workOnHoliday++;
                        else if (t.Purpose == TripPurpose.Work) work++;
                        if (t.Purpose == TripPurpose.School && holiday) schoolOnHoliday++;
                    }
                }

                members.Dispose();
            }

            queue.Dispose();
            Assert.That(work, Is.GreaterThan(80));
            Assert.That(workOnHoliday, Is.InRange(1, 30), "as few as at a weekend");
            Assert.That(schoolOnHoliday, Is.EqualTo(0));
        }

        [Test]
        public void AnEscortRoundIsSampledWhole()
        {
            for (int w = 0; w < 60; w++)
            {
                List<TripRequest> escort = Plan(Monday + w * 7, 7, Grandparent(), Child(2, 7, Activity.Pupil)).FindAll(t => t.PersonId == 3 && (t.Purpose == TripPurpose.Escort || t.From.Kind == PlaceKind.School));
                Assert.That(escort.Count == 0 || escort.Count == 4, Is.True);
                foreach (TripRequest t in escort) Assert.That(t.Weight, Is.EqualTo(7));
            }
        }

        [Test]
        public void FastPacesDriveASampleWeightedUp()
        {
            int all = 0, sampled = 0;
            for (int d = 0; d < 300; d++)
            {
                all += Plan(Monday + d * 7, 1, Worker(Monday)).Count;
                foreach (TripRequest t in Plan(Monday + d * 7, 30, Worker(Monday)))
                {
                    Assert.That(t.Weight, Is.EqualTo(30));
                    sampled++;
                }
            }

            Assert.That(sampled, Is.GreaterThan(0));
            Assert.That(sampled * 30.0 / all, Is.InRange(0.5, 1.6));
        }

        [Test]
        public void OneCarGoesToTheCommuterWithTheLongerTrip()
        {
            Person far = Worker(Monday);
            Person near = Worker(Monday);
            near.Id = 2;
            near.Work = new PlaceRef(PlaceKind.Work, 6, new float3(1200, 0, 0));
            int both = 0;
            for (int w = 0; w < 20; w++)
            {
                List<TripRequest> trips = Plan(Monday + w * 7, 1, far, near);
                List<TripRequest> work = trips.FindAll(t => t.Purpose == TripPurpose.Work);
                if (work.Count != 2)
                {
                    continue;
                }

                both++;
                Assert.That(work.Find(t => t.PersonId == 1).CarAvailable, Is.EqualTo(1));
                Assert.That(work.Find(t => t.PersonId == 2).CarAvailable, Is.EqualTo(0));
            }

            Assert.That(both, Is.GreaterThan(0));
        }

        [Test]
        public void AHouseholdWithoutCarsNeverHasOne()
        {
            Household home = Home();
            home.Cars = 0;
            var queue = new NativeQueue<TripRequest>(Allocator.Temp);
            var array = new NativeArray<Person>(new[] { Worker(Monday) }, Allocator.Temp);
            for (int w = 0; w < 5; w++)
            {
                DayPlanner.Plan(Entity.Null, home, array, Monday + w * 7, 7u, 1, queue.AsParallelWriter());
            }

            int trips = 0;
            while (queue.TryDequeue(out TripRequest t))
            {
                Assert.That(t.CarAvailable, Is.EqualTo(0));
                trips++;
            }

            array.Dispose();
            queue.Dispose();
            Assert.That(trips, Is.GreaterThan(0));
        }
    }

    public class PeopleSimulationTests
    {
        World m_World;

        [SetUp]
        public void SetUp()
        {
            m_World = new World("People Test World");
            CommandQueue.Clear();
            CityMarkets.Reset();
            PeopleEconomy.Disconnect();
            m_World.CreateSystem<SimClockSystem>();
        }

        [TearDown]
        public void TearDown()
        {
            CommandQueue.Clear();
            CityMarkets.Reset();
            PeopleEconomy.Disconnect();
            m_World.Dispose();
        }

        EntityManager Em => m_World.EntityManager;

        SimClock Clock()
        {
            using EntityQuery q = Em.CreateEntityQuery(typeof(SimClock));
            return q.GetSingleton<SimClock>();
        }

        void SetClock(long calendarMs, CalendarPace pace = CalendarPace.DayPerHour)
        {
            using EntityQuery q = Em.CreateEntityQuery(typeof(SimClock));
            Entity e = q.GetSingletonEntity();
            SimClock c = SimClock.Create(Clock().WorldSeed, calendarMs, pace);
            Em.SetComponentData(e, c);
        }

        /// <summary>Runs the people systems and the clock for one tick, in tick order.</summary>
        void Tick()
        {
            m_World.GetOrCreateSystem<PeopleCalendarSystem>().Update(m_World.Unmanaged);
            m_World.GetOrCreateSystemManaged<LifeCycleSystem>().Update();
            m_World.GetOrCreateSystemManaged<HouseholdMonthSystem>().Update();
            m_World.GetOrCreateSystemManaged<DayPlanSystem>().Update();
            m_World.GetOrCreateSystemManaged<PopulationStatsSystem>().Update();
            m_World.GetOrCreateSystem<TripDispatchSystem>().Update(m_World.Unmanaged);
            m_World.GetOrCreateSystem<TripStandInSystem>().Update(m_World.Unmanaged);
            m_World.GetOrCreateSystem<TripOutcomeSystem>().Update(m_World.Unmanaged);
            m_World.GetOrCreateSystem<SimClockSystem>().Update(m_World.Unmanaged);
        }

        /// <summary>Puts the clock just before <paramref name="ms"/> and ticks across it, so the next tick's systems see the new day.</summary>
        void CrossInto(long ms)
        {
            SetClock(ms - 400);
            Tick();
        }

        Entity People()
        {
            using EntityQuery q = Em.CreateEntityQuery(typeof(PeopleSingleton));
            return q.GetSingletonEntity();
        }

        int CountResidents()
        {
            using EntityQuery q = Em.CreateEntityQuery(typeof(Household), typeof(Person));
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            int n = 0;
            foreach (Entity e in entities) n += Em.GetBuffer<Person>(e, true).Length;
            return n;
        }

        void Settle(int homes, int jobs, int households)
        {
            new AddStubHomesAndJobsCommand(homes, jobs).Apply(Em, 0);
            PeopleWorld.Ensure(Em);
            var settle = new SettleHouseholdsCommand(households);
            settle.Apply(Em, 0);
            Assert.That(settle.HouseholdsSettled, Is.EqualTo(households));
        }

        [Test]
        public void SettledHouseholdsGetHomesJobsAndSchools()
        {
            Settle(400, 300, 150);
            using EntityQuery q = Em.CreateEntityQuery(typeof(Household), typeof(Person));
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            int workers = 0;
            foreach (Entity e in entities)
            {
                Household h = Em.GetComponentData<Household>(e);
                Assert.That(h.HomeId, Is.GreaterThanOrEqualTo(0));
                foreach (Person p in Em.GetBuffer<Person>(e, true))
                {
                    if (p.Activity == Activity.Working) { workers++; Assert.That(p.Work.IsSet, Is.True); }
                    if (p.Activity == Activity.Pupil) Assert.That(p.School.IsSet, Is.True);
                }
            }

            Assert.That(workers, Is.GreaterThan(50));
            Assert.That(CityMarkets.Housing.VacantHomes, Is.EqualTo(250));
        }

        [Test]
        public void StatisticsCountEveryResident()
        {
            Settle(300, 200, 100);
            PopulationStatsSystem.RecountNow = true;
            Tick();
            PopulationStats s = Em.GetComponentData<PopulationStats>(People());
            Assert.That(s.Residents, Is.EqualTo(CountResidents()));
            Assert.That(s.Households, Is.EqualTo(100));
            Assert.That(s.Infants + s.Pupils + s.Students + s.Workers + s.JobSeekers + s.Retired, Is.EqualTo(s.Residents));
            int pyramid = 0;
            foreach (AgePyramidBand b in Em.GetBuffer<AgePyramidBand>(People())) pyramid += b.Male + b.Female;
            Assert.That(pyramid, Is.EqualTo(s.Residents));
        }

        [Test]
        public void NewcomersArriveWhenHomesAndJobsAreFree()
        {
            Settle(600, 600, 50);
            int before = CountResidents();
            CrossInto(GameCalendar.ToMilliseconds(2026, 2, 1));
            Tick();
            Assert.That(HouseholdMonthSystem.LastMonth.HouseholdsArrived, Is.GreaterThan(0));
            Assert.That(CountResidents(), Is.GreaterThan(before));
            PopulationStats s = Em.GetComponentData<PopulationStats>(People());
            Assert.That(s.ArrivalsThisMonth, Is.EqualTo(HouseholdMonthSystem.LastMonth.Arrived));
            Assert.That(Em.GetBuffer<PopulationMonth>(People()).Length, Is.EqualTo(1));
        }

        [Test]
        public void NobodyArrivesWithoutHomes()
        {
            PeopleWorld.Ensure(Em);
            CrossInto(GameCalendar.ToMilliseconds(2026, 2, 1));
            Tick();
            Assert.That(CountResidents(), Is.EqualTo(0));
        }

        [Test]
        public void TripsGoToTrafficAtTheirTimeAndComeBack()
        {
            Settle(300, 300, 120);
            CrossInto(GameCalendar.ToMilliseconds(2026, 2, 16)); // a Monday
            Tick();
            Entity people = People();
            Assert.That(Em.GetBuffer<ScheduledTrip>(people).Length, Is.GreaterThan(100));

            // Traffic takes over: requests stay in the buffer for it.
            TripExchange exchange = Em.GetComponentData<TripExchange>(people);
            exchange.ExternalTraffic = 1;
            Em.SetComponentData(people, exchange);
            SetClock(GameCalendar.ToMilliseconds(2026, 2, 16, 9, 0));
            Tick();
            DynamicBuffer<TripRequest> requests = Em.GetBuffer<TripRequest>(people);
            Assert.That(requests.Length, Is.GreaterThan(10));
            foreach (TripRequest t in requests)
            {
                Assert.That(t.DepartCalendarMs, Is.LessThanOrEqualTo(GameCalendar.ToMilliseconds(2026, 2, 16, 9, 0)));
                Assert.That(t.Weight, Is.EqualTo(1));
            }

            // Without traffic the stand-in finishes them and commutes are recorded.
            requests.Clear();
            exchange = Em.GetComponentData<TripExchange>(people);
            exchange.ExternalTraffic = 0;
            Em.SetComponentData(people, exchange);
            SetClock(GameCalendar.ToMilliseconds(2026, 2, 16, 20, 0));
            Tick();
            Assert.That(Em.GetComponentData<TripExchange>(people).CompletedToday, Is.GreaterThan(10));
            Assert.That(Em.GetBuffer<TripRequest>(people).Length, Is.EqualTo(0));
        }

        [Test]
        public void FastPaceStatisticsCountTheTripsEachSampleStandsFor()
        {
            Settle(300, 300, 120);
            SetClock(GameCalendar.ToMilliseconds(2026, 2, 16) - 400, CalendarPace.MonthPerHour); // a Monday
            Tick();
            Tick();
            Entity people = People();
            Assert.That(Em.GetComponentData<TripExchange>(people).SampleEvery, Is.EqualTo(30));

            SetClock(GameCalendar.ToMilliseconds(2026, 2, 16, 23, 59), CalendarPace.MonthPerHour);
            Tick();
            TripExchange exchange = Em.GetComponentData<TripExchange>(people);
            Assert.That(exchange.RequestedToday, Is.GreaterThan(0));
            Assert.That(exchange.CompletedToday, Is.EqualTo(exchange.RequestedToday * 30), "each sampled trip counts as the 30 it stands for");
            Assert.That(exchange.TravelSecondsToday % 30, Is.EqualTo(0), "travel time weighted the same way");
            Assert.That(exchange.PlannedToday, Is.GreaterThan(exchange.RequestedToday), "planned trips are counted in full");
        }

        [Test]
        public void TheSameSeedGivesTheSameYear()
        {
            ulong Run()
            {
                CityMarkets.Reset();
                using (EntityQuery old = Em.CreateEntityQuery(new EntityQueryDesc { Any = new ComponentType[] { typeof(Household), typeof(PeopleSingleton) } }))
                {
                    Em.DestroyEntity(old);
                }

                Settle(400, 300, 150);
                long ms = GameCalendar.ToMilliseconds(2026, 1, 2);
                for (int day = 0; day < 120; day++)
                {
                    CrossInto(ms + day * GameCalendar.MsPerDay);
                    Tick();
                }

                ulong hash = 17;
                using EntityQuery q = Em.CreateEntityQuery(typeof(Household), typeof(Person));
                using NativeArray<Household> hs = q.ToComponentDataArray<Household>(Allocator.Temp);
                var ids = new List<uint>();
                foreach (Household h in hs) ids.Add(h.Id);
                ids.Sort();
                foreach (uint id in ids) hash = hash * 31 + id;
                return hash * 31 + (ulong)CountResidents();
            }

            ulong first = Run();
            ulong second = Run();
            Assert.That(second, Is.EqualTo(first));
        }

        [Test]
        public void TheEconomySeesHouseholdsAndHires()
        {
            Settle(300, 0, 80);
            HouseholdDirectory directory = PeopleEconomy.Connect(m_World);
            var households = new List<HouseholdView>();
            directory.GetHouseholds(households);
            Assert.That(households.Count, Is.EqualTo(80));
            for (int i = 1; i < households.Count; i++) Assert.That(households[i].Id, Is.GreaterThan(households[i - 1].Id));

            var seekers = new List<JobSeeker>();
            directory.GetJobSeekers(seekers);
            Assert.That(seekers.Count, Is.GreaterThan(0));
            JobSeeker first = seekers[0];
            directory.SetEmployment(first.PersonId, 42, new MapPoint(1000, 200), 1500_00);
            directory.Credit(first.HouseholdId, 1500_00, MoneyReason.Wage);
            Assert.That(directory.TryDebit(first.HouseholdId, long.MaxValue, MoneyReason.Purchase), Is.False);

            var after = new List<JobSeeker>();
            directory.GetJobSeekers(after);
            Assert.That(after.Count, Is.EqualTo(seekers.Count - 1));

            // When the worker leaves the job, the economy hears about it.
            directory.SetEmployment(first.PersonId, 42, new MapPoint(1000, 200), 1500_00);
            using EntityQuery q = Em.CreateEntityQuery(typeof(Household), typeof(Person));
            foreach (Entity e in q.ToEntityArray(Allocator.Temp))
            {
                if (Em.GetComponentData<Household>(e).Id == (uint)first.HouseholdId)
                {
                    HouseholdOps.Remove(Em, e);
                }
            }

            var leavers = new List<JobLeaver>();
            directory.TakeLeavers(leavers);
            Assert.That(leavers.Exists(l => l.PersonId == first.PersonId && l.FirmId == 42), Is.True);
            leavers.Clear();
            directory.TakeLeavers(leavers);
            Assert.That(leavers, Is.Empty, "each leaver is reported once");
        }

        /// <summary>
        /// Issue #552: a household that moved away keeps being looked up for the
        /// rest of the day (its shopping, its wages); the index is rebuilt once
        /// for it, not at every lookup, until households come or go again.
        /// </summary>
        [Test]
        public void LookingUpAHouseholdThatLeftRebuildsTheIndexOnce()
        {
            Settle(300, 0, 80);
            HouseholdDirectory directory = PeopleEconomy.Connect(m_World);
            var households = new List<HouseholdView>();
            directory.GetHouseholds(households);
            int gone = households[0].Id, stays = households[1].Id, leavesLater = households[2].Id;
            Assert.That(directory.TryDebit(stays, 0, MoneyReason.Purchase), "found");

            using (EntityQuery q = Em.CreateEntityQuery(typeof(Household), typeof(Person)))
            {
                foreach (Entity e in q.ToEntityArray(Allocator.Temp))
                {
                    if (Em.GetComponentData<Household>(e).Id == (uint)gone) HouseholdOps.Remove(Em, e);
                }
            }

            int before = directory.Reindexes;
            for (int k = 0; k < 10; k++)
            {
                Assert.That(directory.TryDebit(gone, 1, MoneyReason.Purchase), Is.False, "gone");
                directory.Credit(gone, 1, MoneyReason.Wage);
            }

            Assert.That(directory.Reindexes, Is.EqualTo(before + 1), "one rebuild for twenty lookups of a household that left");
            Assert.That(directory.TryDebit(stays, 0, MoneyReason.Purchase), "the others are still found");

            // Households change again: a miss is looked for afresh, once.
            using (EntityQuery q = Em.CreateEntityQuery(typeof(Household), typeof(Person)))
            {
                foreach (Entity e in q.ToEntityArray(Allocator.Temp))
                {
                    if (Em.GetComponentData<Household>(e).Id == (uint)leavesLater) HouseholdOps.Remove(Em, e);
                }
            }

            before = directory.Reindexes;
            Assert.That(directory.TryDebit(gone, 1, MoneyReason.Purchase), Is.False);
            Assert.That(directory.TryDebit(leavesLater, 1, MoneyReason.Purchase), Is.False);
            Assert.That(directory.TryDebit(gone, 1, MoneyReason.Purchase), Is.False);
            Assert.That(directory.Reindexes, Is.EqualTo(before + 1), "one rebuild after the change");
        }
    }
}
