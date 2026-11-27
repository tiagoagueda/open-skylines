using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.People
{
    /// <summary>
    /// Creating, moving and removing households, on the main thread. Every
    /// change that touches homes or jobs goes through <see cref="CityMarkets"/>
    /// here, so homes and jobs are always given back.
    /// </summary>
    public static class HouseholdOps
    {
        /// <summary>Takes a household id from the people singleton.</summary>
        public static uint NextHouseholdId(EntityManager em)
        {
            Entity singleton = PeopleWorld.Ensure(em);
            PeopleIds ids = em.GetComponentData<PeopleIds>(singleton);
            uint id = ids.NextHouseholdId++;
            em.SetComponentData(singleton, ids);
            return id;
        }

        /// <summary>
        /// Creates a household that has a home: its people, places it uses, and
        /// jobs for those looking. Returns the new entity.
        /// </summary>
        public static Entity Spawn(EntityManager em, uint id, List<Person> people, in HomeOffer home, long wealth, int today,
            bool hasCar, ushort nextSerial, in PeopleSettings settings)
        {
            Entity e = em.CreateEntity(typeof(Household));
            // Saved games refer to households by persistent id; given here, in household order, so replays agree.
            PersistentIds.Assign(em, e);
            DynamicBuffer<Person> members = em.AddBuffer<Person>(e);
            foreach (Person p in people)
            {
                members.Add(p);
            }

            var household = new Household
            {
                Id = id,
                HomeId = home.HomeId,
                HomePosition = home.Position,
                MovedInDay = today,
                NextMemberSerial = nextSerial,
                MonthlyRentCents = home.RentCents,
                CashCents = wealth,
                Satisfaction = 60,
                HasCar = (byte)(hasCar ? 1 : 0),
            };

            NativeArray<Person> array = members.AsNativeArray();
            household.Kind = HouseholdRules.Classify(array, today);
            UsePlaces(ref household, members);
            FindJobs(ref household, members, today);
            household.MonthlyIncomeCents = HouseholdRules.MonthlyIncome(members.AsNativeArray(), settings, false);
            em.SetComponentData(e, household);
            return e;
        }

        /// <summary>Points the household at its shops, leisure and schools from <see cref="CityMarkets.Life"/>.</summary>
        public static void UsePlaces(ref Household household, DynamicBuffer<Person> members)
        {
            ICityLife life = CityMarkets.Life;
            household.Shops = life.Shops(household.HomePosition);
            household.Leisure = life.Leisure(household.HomePosition);
            for (int i = 0; i < members.Length; i++)
            {
                Person p = members[i];
                bool studies = p.Activity == Activity.Pupil || p.Activity == Activity.Student;
                p.School = studies ? life.School(household.HomePosition, p.Activity == Activity.Student) : PlaceRef.None;
                members[i] = p;
            }
        }

        /// <summary>Hires everyone looking for work, if the job market has something for them.</summary>
        public static int FindJobs(ref Household household, DynamicBuffer<Person> members, int today)
        {
            int hired = 0;
            for (int i = 0; i < members.Length; i++)
            {
                Person p = members[i];
                if (p.Activity != Activity.JobSeeking)
                {
                    continue;
                }

                if (!CityMarkets.Jobs.TryHire(p.Skill, household.HomePosition, out JobOffer job))
                {
                    p.MonthsSeeking = (byte)math.min(255, p.MonthsSeeking + 1);
                    members[i] = p;
                    continue;
                }

                p.Activity = Activity.Working;
                p.JobId = job.JobId;
                p.MonthlyWageCents = job.WageCents;
                p.ShiftStartMinute = (short)job.ShiftStartMinute;
                p.Work = new PlaceRef(job.Outside ? PlaceKind.Outside : PlaceKind.Work, job.JobId, job.Position);
                p.MonthsSeeking = 0;
                members[i] = p;
                hired++;
            }

            return hired;
        }

        /// <summary>Gives a person's job back and makes them a job seeker (or keeps them retired).</summary>
        public static void LoseJob(ref Person p)
        {
            if (p.JobId >= 0)
            {
                CityMarkets.Jobs.Release(p.JobId, p.Id);
            }

            p.JobId = -1;
            p.MonthlyWageCents = 0;
            p.Work = PlaceRef.None;
            if (p.Activity == Activity.Working)
            {
                p.Activity = Activity.JobSeeking;
            }
        }

        /// <summary>The whole household leaves the city (or disappears): its jobs and its home are given back.</summary>
        public static void Remove(EntityManager em, Entity e)
        {
            Household h = em.GetComponentData<Household>(e);
            DynamicBuffer<Person> members = em.GetBuffer<Person>(e);
            for (int i = 0; i < members.Length; i++)
            {
                if (members[i].JobId >= 0)
                {
                    CityMarkets.Jobs.Release(members[i].JobId, members[i].Id);
                }
            }

            if (h.HomeId >= 0)
            {
                CityMarkets.Housing.MoveOut(h.HomeId, h.Id);
            }

            em.DestroyEntity(e);
        }

        /// <summary>Removes households nobody is left in (after deaths or moves), giving their homes back.</summary>
        public static int RemoveEmptyHouseholds(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(Household), typeof(Person));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            var empty = new List<(uint id, Entity e)>();
            foreach (Entity e in entities)
            {
                if (em.GetBuffer<Person>(e, true).Length == 0)
                {
                    empty.Add((em.GetComponentData<Household>(e).Id, e));
                }
            }

            empty.Sort((a, b) => a.id.CompareTo(b.id));
            foreach ((uint _, Entity e) in empty)
            {
                Remove(em, e);
            }

            return empty.Count;
        }

        /// <summary>
        /// Households, sorted by id so main-thread passes always visit them in
        /// the same order (entity order can differ after loading a save).
        /// </summary>
        public static NativeArray<Entity> SortedHouseholds(EntityManager em, Allocator allocator)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(Household), typeof(Person));
            NativeArray<Entity> entities = query.ToEntityArray(allocator);
            using NativeArray<Household> data = query.ToComponentDataArray<Household>(Allocator.Temp);
            var keys = new NativeArray<ulong>(entities.Length, Allocator.Temp);
            var byIndex = new NativeArray<Entity>(entities.Length, Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                keys[i] = ((ulong)data[i].Id << 32) | (uint)i;
                byIndex[i] = entities[i];
            }

            keys.Sort();
            for (int i = 0; i < keys.Length; i++)
            {
                entities[i] = byIndex[(int)(keys[i] & 0xFFFFFFFFu)];
            }

            keys.Dispose();
            byIndex.Dispose();
            return entities;
        }

        /// <summary>
        /// Makes and settles <paramref name="count"/> new households (newcomers,
        /// or a starting population), each only if the housing market has a
        /// home it can afford. Returns the people who moved in.
        /// </summary>
        public static int Settle(EntityManager em, int count, bool migrants, int today, uint worldSeed, long period, out int households)
        {
            households = 0;
            if (count <= 0)
            {
                return 0;
            }

            Entity singleton = PeopleWorld.Ensure(em);
            PeopleSettings settings = em.GetComponentData<PeopleSettings>(singleton);
            var people = new List<Person>();
            int arrived = 0;
            int failures = 0;
            for (int n = 0; households < count && failures < 25; n++)
            {
                PeopleIds ids = em.GetComponentData<PeopleIds>(singleton);
                uint id = ids.NextHouseholdId;
                Random random = SimRandom.ForKey(worldSeed, HouseholdGenerator.StreamId, period, ((ulong)id << 32) | (uint)n);
                long wealth = HouseholdGenerator.Generate(id, today, migrants, settings, ref random, people);

                var array = new NativeArray<Person>(people.ToArray(), Allocator.Temp);
                int expected = HouseholdRules.MonthlyIncome(array, settings, true);
                var search = new HomeSearch
                {
                    HouseholdId = id,
                    MaxRentCents = math.max(HouseholdRules.AffordableRent(expected), (int)math.min(wealth / 12, int.MaxValue)),
                    MinBedrooms = HouseholdRules.BedroomsNeeded(array, today),
                };
                array.Dispose();

                if (!CityMarkets.Housing.TryMoveIn(search, out HomeOffer home))
                {
                    failures++;
                    continue;
                }

                failures = 0;
                ids.NextHouseholdId++;
                em.SetComponentData(singleton, ids);
                bool car = random.NextInt(0, 100) < 75;
                Spawn(em, id, people, home, wealth, today, car, (ushort)people.Count, settings);
                arrived += people.Count;
                households++;
            }

            return arrived;
        }
    }
}
