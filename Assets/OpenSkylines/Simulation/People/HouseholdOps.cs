using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Transport;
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
        /// jobs for those looking. Returns the new entity. A household that
        /// <paramref name="bringsCars"/> arrives with the cars it wants (see
        /// <see cref="CarOwnership"/>); one that does not (someone leaving home)
        /// buys them later.
        /// </summary>
        public static Entity Spawn(EntityManager em, uint id, List<Person> people, in HomeOffer home, long wealth, int today,
            bool bringsCars, ushort nextSerial, in PeopleSettings settings)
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
                HomeBuilding = home.Building,
                HomePosition = home.Position,
                MovedInDay = today,
                NextMemberSerial = nextSerial,
                MonthlyRentCents = home.RentCents,
                CashCents = wealth,
                Satisfaction = 60,
            };

            NativeArray<Person> array = members.AsNativeArray();
            household.Kind = HouseholdRules.Classify(array, today);
            UsePlaces(ref household, members, today);
            FindJobs(ref household, members, today);
            household.MonthlyIncomeCents = HouseholdRules.MonthlyIncome(members.AsNativeArray(), settings, false);
            if (bringsCars)
            {
                GameCalendar.CivilFromDays(today, out int year, out _, out _);
                SetCars(ref household, CarOwnership.Arriving(CarTarget(household, members.AsNativeArray(), today), year, CarOwnership.HouseholdSeed(id)));
            }

            em.SetComponentData(e, household);
            return e;
        }

        /// <summary>
        /// Cars the household wants now (see <see cref="CarOwnership.Target"/>):
        /// by its income, adults and children, and how near its shops are.
        /// </summary>
        public static int CarTarget(in Household household, NativeArray<Person> members, int today)
        {
            int adults = 0;
            for (int i = 0; i < members.Length; i++)
            {
                if (HouseholdRules.IsAdult(members[i], today)) adults++;
            }

            int shopsMetres = household.Shops.IsSet ? (int)math.distance(household.HomePosition.xz, household.Shops.Position.xz) : -1;
            int target = CarOwnership.Target(household.MonthlyIncomeCents, adults, members.Length - adults, CarOwnership.DensityFrom(shopsMetres), CarOwnership.HouseholdSeed(household.Id));
            // Shared cars near home (#424): some households keep one car fewer.
            return Core.Transit.CarShareOwnership.TargetAt(target, household.HomePosition.x, household.HomePosition.z, CarOwnership.HouseholdSeed(household.Id));
        }

        public static void SetCars(ref Household household, CarOwnership.Fleet fleet)
        {
            household.Cars = (byte)math.clamp(fleet.Cars, 0, 255);
            household.ElectricCars = (byte)math.clamp(fleet.Electric, 0, household.Cars);
        }

        /// <summary>
        /// Cars parked at each home, by the housing market's home number: for
        /// zoned homes one number per building (<see cref="HomeIds"/>), so this
        /// is the cars at each residential building, as owned: the cars out on a
        /// trip or left where their drivers went are not subtracted. Where each
        /// car actually stands (a bay of the home building, a kerb nearby, or
        /// away) is <c>HouseholdTraffic.CarsOf</c>.
        /// </summary>
        public static Dictionary<int, int> CarsAtHomes(EntityManager em)
        {
            var homes = new Dictionary<int, int>();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Household>());
            using NativeArray<Household> data = query.ToComponentDataArray<Household>(Allocator.Temp);
            foreach (Household h in data)
            {
                if (h.HomeId >= 0 && h.Cars > 0)
                {
                    homes.TryGetValue(h.HomeId, out int n);
                    homes[h.HomeId] = n + h.Cars;
                }
            }

            return homes;
        }

        /// <summary>For <see cref="UsePlaces"/> called without the date: schools are not chosen by age.</summary>
        public const int NoDay = int.MinValue;

        /// <summary>
        /// Points the household at its shops, leisure and schools from
        /// <see cref="CityMarkets.Life"/>. Given <paramref name="today"/>, each
        /// child gets the place for their level (issue #292,
        /// <see cref="ISchoolPlaces"/>): day care for infants, a primary or a
        /// secondary school for pupils by age, a university for students. With
        /// <paramref name="attend"/> (once a month) pupils and students (#293) also count a month at
        /// that place towards their school quality (<see cref="Core.Services.Schooling.Attend"/>).
        /// </summary>
        public static void UsePlaces(ref Household household, DynamicBuffer<Person> members, int today = NoDay, bool attend = false)
        {
            ICityLife life = CityMarkets.Life;
            household.Shops = life.Shops(household.HomePosition);
            household.Leisure = life.Leisure(household.HomePosition);
            ISchoolPlaces schools = life as ISchoolPlaces;
            for (int i = 0; i < members.Length; i++)
            {
                Person p = members[i];
                // Infants' day care: a day care service where the city has one, else the stand-in's school place.
                bool studies = p.Activity == Activity.Pupil || p.Activity == Activity.Student || p.Activity == Activity.Infant;
                int quality = Core.Services.Schooling.StandInQuality;
                if (!studies)
                {
                    p.School = PlaceRef.None;
                }
                else if (schools != null && today != NoDay)
                {
                    Core.Services.SchoolLevel level = Core.Services.Schooling.LevelOf(p.Activity == Activity.Infant, p.Activity == Activity.Pupil,
                        p.Activity == Activity.Student, Demography.AgeOn(p.BirthDay, today));
                    p.School = schools.SchoolFor(household.HomePosition, level, out quality);
                }
                else
                {
                    p.School = life.School(household.HomePosition, p.Activity == Activity.Student);
                }

                // Students count their university the same way (issue #293, HigherEducation.DegreeChancePercent).
                if (attend && (p.Activity == Activity.Pupil || p.Activity == Activity.Student))
                {
                    // A pupil at a private school the household pays for (issue #298) learns at its quality, if better.
                    if (p.Activity == Activity.Pupil) quality = Core.Economy.PrivateServices.SchoolQualityFor((int)household.Id, quality);
                    Core.Services.Schooling.Attend(ref p.SchoolMonths, ref p.SchoolQuality, quality);
                }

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

        /// <summary>
        /// The household's home is gone: its building is being demolished, was
        /// removed or can no longer be lived in (<see cref="ZonedHousingMarket"/>
        /// finds these when the buildings change, in household id order).
        /// Eviction (issue #266): the household gets
        /// <see cref="HomeMoving.EvictionNoticeMonths"/> months of notice and
        /// looks for another home in the city at once; if there is none it stays
        /// homeless where it was, looks again every month
        /// (<see cref="TryRehouse"/>) and does not leave while on notice. Returns
        /// whether it found a home.
        /// </summary>
        public static bool LoseHome(EntityManager em, Entity e) => LoseHome(em, e, CityMarkets.Housing);

        /// <inheritdoc cref="LoseHome(EntityManager, Entity)"/>
        public static bool LoseHome(EntityManager em, Entity e, IHousingMarket market)
        {
            Household h = em.GetComponentData<Household>(e);
            if (!h.IsHomeless) DisplacementLog.Record(em, Today(em, h.MovedInDay), h.HomePosition, DisplacementKind.LostHome); // issue #754
            // A home it owned goes with the building; its value and mortgage are settled outside the city (issue #275).
            Zoning.HomeSalesOps.EndDeed(ref h, Core.Zoning.HomeTenure.Tenant);
            h.HomeId = -1;
            h.HomeBuilding = Entity.Null;
            h.MonthlyRentCents = 0;
            h.NoticeMonths = (byte)HomeMoving.EvictionNoticeMonths;
            // Newly homeless (issue #268): no months yet, and a shelter bed only at the month's end.
            h.HomelessMonths = 0;
            h.Sheltered = false;
            em.SetComponentData(e, h);
            return market != null && TryRehouse(em, e, market, Today(em, h.MovedInDay));
        }

        /// <summary>
        /// A homeless household looks for a home in the city: the smallest it
        /// needs that its income (or its savings, a year's rent) can pay, near
        /// where it works. Returns whether it moved in.
        /// </summary>
        public static bool TryRehouse(EntityManager em, Entity e, IHousingMarket market, int today)
        {
            Household h = em.GetComponentData<Household>(e);
            if (!h.IsHomeless)
            {
                return false;
            }

            DynamicBuffer<Person> members = em.GetBuffer<Person>(e);
            if (members.Length == 0)
            {
                return false;
            }

            var search = new HomeSearch
            {
                HouseholdId = h.Id,
                MaxRentCents = HomeMoving.AffordableRent(h.MonthlyIncomeCents, h.CashCents),
                MinBedrooms = HouseholdRules.BedroomsNeeded(members.AsNativeArray(), today),
                IncomeCents = h.MonthlyIncomeCents,
                Members = members.Length,
            };
            search.HasNearPosition = TryWorkPosition(members, out search.NearPosition);
            if (!market.TryMoveIn(search, out HomeOffer home))
            {
                return false;
            }

            MoveInto(ref h, members, home, today, market);
            em.SetComponentData(e, h);
            return true;
        }

        /// <summary>
        /// The household moves into <paramref name="home"/> (already reserved
        /// from the housing market; the old home, if any, given back by the
        /// caller): its home, building, position, rent and moving day, and the
        /// shops, leisure and schools near the new home. A home it owned is
        /// sold and the new one bought if it is for sale and the household can
        /// (issue #275, <see cref="Zoning.HomeSalesOps"/>), in
        /// <paramref name="market"/> (the city's by default).
        /// </summary>
        public static void MoveInto(ref Household h, DynamicBuffer<Person> members, in HomeOffer home, int today, IHousingMarket market = null)
        {
            market ??= CityMarkets.Housing;
            Zoning.HomeSalesOps.Sell(market, ref h, true);
            h.HomeId = home.HomeId;
            h.HomeBuilding = home.Building;
            h.HomePosition = home.Position;
            h.MonthlyRentCents = home.RentCents;
            h.MovedInDay = today;
            h.NoticeMonths = 0;
            h.HomelessMonths = 0;
            h.Sheltered = false;
            Zoning.HomeSalesOps.Buy(market, ref h);
            UsePlaces(ref h, members, today);
        }

        /// <summary>Where the household works: the workplace of its first member with a job.</summary>
        public static bool TryWorkPosition(DynamicBuffer<Person> members, out float3 position)
        {
            for (int i = 0; i < members.Length; i++)
            {
                if (members[i].Activity == Activity.Working && members[i].Work.IsSet)
                {
                    position = members[i].Work.Position;
                    return true;
                }
            }

            position = default;
            return false;
        }

        /// <summary>Today's day number from the clock, or <paramref name="fallback"/> in a world without one.</summary>
        static int Today(EntityManager em, int fallback)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return query.CalculateEntityCount() == 1 ? (int)query.GetSingleton<SimClock>().DayNumber : fallback;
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
                Entity settled = Spawn(em, id, people, home, wealth, today, true, (ushort)people.Count, settings);
                // Newcomers buy a home for sale if they can; a starting population bought before the game (issue #275).
                Zoning.HomeSalesOps.Settled(em, settled, CityMarkets.Housing, migrants);
                arrived += people.Count;
                households++;
            }

            return arrived;
        }
    }
}
