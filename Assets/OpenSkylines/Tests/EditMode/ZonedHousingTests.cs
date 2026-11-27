using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Homes in zoned buildings are the housing market (issue #257): households
    /// move into real buildings, lose their homes when the building comes down,
    /// the stand-in flats are only a fallback, and saves keep who lives where.
    /// </summary>
    public class ZonedHousingTests
    {
        readonly List<World> m_Worlds = new List<World>();

        [SetUp]
        public void SetUp()
        {
            CommandQueue.Clear();
            CityMarkets.Reset();
            PeopleEconomy.Disconnect();
        }

        [TearDown]
        public void TearDown()
        {
            CommandQueue.Clear();
            CityMarkets.Reset();
            PeopleEconomy.Disconnect();
            foreach (World w in m_Worlds) w.Dispose();
            m_Worlds.Clear();
        }

        World NewWorld()
        {
            var world = new World("Zoned housing test " + m_Worlds.Count);
            m_Worlds.Add(world);
            world.CreateSystem<SimClockSystem>();
            return world;
        }

        /// <summary>A finished block of homes at <paramref name="at"/>, with a persistent id as the game gives one.</summary>
        static Entity Block(EntityManager em, float2 at, int homes, float housingArea, bool finished = true)
        {
            Entity e = em.CreateEntity(typeof(Building));
            PersistentIds.Assign(em, e);
            em.SetComponentData(e, new Building
            {
                Plot = new Rect2(at, new float2(0f, -1f), new float2(10f, 10f)),
                Footprint = new Rect2(at, new float2(0f, -1f), new float2(8f, 8f)),
                GroundLevel = 2f,
                Floors = 4,
                GroundFloorHeight = 3f,
                UpperFloorHeight = 3f,
                HousingArea = housingArea,
                Homes = homes,
            });
            if (!finished)
            {
                em.AddComponentData(e, new UnderConstruction { StartMs = 0, EndMs = long.MaxValue });
            }

            return e;
        }

        static int Settle(EntityManager em, int households)
        {
            var settle = new SettleHouseholdsCommand(households);
            settle.Apply(em, 0);
            return settle.HouseholdsSettled;
        }

        static List<Household> Households(EntityManager em)
        {
            var list = new List<Household>();
            using NativeArray<Entity> entities = HouseholdOps.SortedHouseholds(em, Allocator.Temp);
            foreach (Entity e in entities) list.Add(em.GetComponentData<Household>(e));
            return list;
        }

        [Test]
        public void BedroomsFollowTheFloorAreaPerHome()
        {
            Assert.That(ZonedHousingMarket.BedroomsFor(new Building { Homes = 10, HousingArea = 850f }), Is.EqualTo(2));
            Assert.That(ZonedHousingMarket.BedroomsFor(new Building { Homes = 1, HousingArea = 250f }), Is.EqualTo(4));
            Assert.That(ZonedHousingMarket.BedroomsFor(new Building { Homes = 4, HousingArea = 180f }), Is.EqualTo(1));
            Assert.That(ZonedHousingMarket.BedroomsFor(new Building { Homes = 0, HousingArea = 0f }), Is.EqualTo(0));
        }

        [Test]
        public void HomeNumbersNameBuildingsAboveTheStandInFlats()
        {
            int id = HomeIds.ForBuilding(42);
            Assert.That(HomeIds.IsZoned(id), Is.True);
            Assert.That(HomeIds.IsZoned(41), Is.False);
            Assert.That(HomeIds.ForBuilding(0), Is.EqualTo(-1));
        }

        [Test]
        public void HouseholdsMoveIntoFinishedBuildings()
        {
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            new AddStubHomesAndJobsCommand(50, 200).Apply(em, 0);
            Entity flats = Block(em, new float2(100f, 40f), 12, 12 * 85f);
            Entity house = Block(em, new float2(-60f, 10f), 1, 200f);
            Block(em, new float2(300f, 300f), 30, 30 * 85f, finished: false);

            ZonedHousingMarket market = HousingMarketSystem.Install(em);
            market.Refresh(force: true);
            Assert.That(market.ZonedHomes, Is.EqualTo(13), "the building site has no homes to offer yet");
            Assert.That(CityMarkets.Housing.VacantHomes, Is.EqualTo(13), "the stand-in flats are not offered while zoned homes exist");

            int settled = Settle(em, 10);
            Assert.That(settled, Is.GreaterThan(0));
            Assert.That(market.ZonedVacant, Is.EqualTo(13 - settled));
            Assert.That(market.Fallback.VacantHomes, Is.EqualTo(50), "nobody went to a stand-in flat");

            foreach (Household h in Households(em))
            {
                Assert.That(HomeIds.IsZoned(h.HomeId), Is.True);
                Assert.That(h.HomeBuilding == flats || h.HomeBuilding == house, Is.True);
                Building b = em.GetComponentData<Building>(h.HomeBuilding);
                Assert.That(h.HomePosition.xz, Is.EqualTo(b.Footprint.Centre));
                Assert.That(h.HomePosition.y, Is.EqualTo(b.GroundLevel));
                Assert.That(h.MonthlyRentCents, Is.EqualTo(CityMarkets.Housing.Get(h.HomeId).RentCents));
            }

            // Recounting from the households gives the same.
            market.Refresh(force: true);
            Assert.That(market.ZonedVacant, Is.EqualTo(13 - settled));
        }

        [Test]
        public void LeavingTheCityFreesTheHome()
        {
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            new AddStubHomesAndJobsCommand(0, 100).Apply(em, 0);
            Block(em, new float2(0f, 0f), 6, 6 * 85f);
            ZonedHousingMarket market = HousingMarketSystem.Install(em);
            market.Refresh(force: true);
            int settled = Settle(em, 3);
            Assert.That(settled, Is.GreaterThan(0));

            using NativeArray<Entity> households = HouseholdOps.SortedHouseholds(em, Allocator.Temp);
            HouseholdOps.Remove(em, households[0]);
            Assert.That(market.ZonedVacant, Is.EqualTo(6 - settled + 1));
        }

        [Test]
        public void DemolishingABuildingTakesItsHomesAway()
        {
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            new AddStubHomesAndJobsCommand(0, 100).Apply(em, 0);
            Entity doomed = Block(em, new float2(0f, 0f), 8, 8 * 85f);
            Entity kept = Block(em, new float2(200f, 0f), 8, 8 * 85f);
            ZonedHousingMarket market = HousingMarketSystem.Install(em);
            market.Refresh(force: true);
            // Homes of the same size go by number: the first building fills first.
            Assert.That(Settle(em, 12), Is.GreaterThan(0));

            int inKept = 0;
            foreach (Household h in Households(em))
            {
                if (h.HomeBuilding == kept) inKept++;
            }

            Assert.That(BuildingPlacement.Demolish(em, new float2(0f, 0f)), Is.True);
            market.Refresh();
            Assert.That(market.ZonedHomes, Is.EqualTo(8), "nobody lives in a building coming down");
            int homeless = 0, inKeptAfter = 0;
            foreach (Household h in Households(em))
            {
                Assert.That(h.HomeBuilding, Is.Not.EqualTo(doomed));
                if (h.HomeBuilding == kept) inKeptAfter++;
                if (h.IsHomeless)
                {
                    homeless++;
                    Assert.That(h.HomeBuilding, Is.EqualTo(Entity.Null));
                    Assert.That(h.MonthlyRentCents, Is.Zero);
                    Assert.That(h.NoticeMonths, Is.EqualTo(HomeMoving.EvictionNoticeMonths), "evicted with notice (#266)");
                }
            }

            // Evicted households looked for the vacant homes left in the other building first (#266).
            int count = Households(em).Count;
            Assert.That(inKeptAfter, Is.GreaterThanOrEqualTo(inKept));
            Assert.That(homeless, Is.EqualTo(count - inKeptAfter));
            if (count > 8) Assert.That(homeless, Is.GreaterThan(0), "more households than homes left");
            Assert.That(market.ZonedVacant, Is.EqualTo(8 - inKeptAfter));
        }

        [Test]
        public void TheStandInFlatsAreOnlyAFallback()
        {
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            new AddStubHomesAndJobsCommand(20, 100).Apply(em, 0);
            ZonedHousingMarket market = HousingMarketSystem.Install(em);
            market.Refresh(force: true);
            Assert.That(CityMarkets.Housing.VacantHomes, Is.EqualTo(20), "without zoned homes the flats are offered");
            int settled = Settle(em, 4);
            Assert.That(settled, Is.GreaterThan(0));
            foreach (Household h in Households(em))
            {
                Assert.That(HomeIds.IsZoned(h.HomeId), Is.False);
                Assert.That(h.HomeBuilding, Is.EqualTo(Entity.Null));
            }

            // The first homes go up: the flats are no longer offered, but whoever lives in one keeps it.
            Block(em, new float2(0f, 0f), 5, 5 * 85f);
            market.Refresh(force: true);
            Assert.That(CityMarkets.Housing.VacantHomes, Is.EqualTo(5));
            foreach (Household h in Households(em))
            {
                Assert.That(h.IsHomeless, Is.False);
                Assert.That(CityMarkets.Housing.Get(h.HomeId).RentCents, Is.GreaterThan(0));
            }

            using NativeArray<Entity> households = HouseholdOps.SortedHouseholds(em, Allocator.Temp);
            HouseholdOps.Remove(em, households[0]);
            Assert.That(market.Fallback.VacantHomes, Is.EqualTo(20 - settled + 1), "a flat given back goes back to the stand-in");
        }

        [Test]
        public void SavesKeepWhoLivesInWhichBuilding()
        {
            SaveSection[] sections = { new BuildingSaveSection(), new HouseholdSaveSection() };
            World a = NewWorld();
            EntityManager ea = a.EntityManager;
            new AddStubHomesAndJobsCommand(0, 100).Apply(ea, 0);
            Block(ea, new float2(0f, 0f), 10, 10 * 85f);
            Block(ea, new float2(150f, 0f), 4, 4 * 85f);
            ZonedHousingMarket market = HousingMarketSystem.Install(ea);
            market.Refresh(force: true);
            Assert.That(Settle(ea, 8), Is.GreaterThan(0));
            int vacant = market.ZonedVacant;

            var homesBefore = new Dictionary<uint, ulong>();
            foreach (Household h in Households(ea)) homesBefore[h.Id] = PersistentIds.Of(ea, h.HomeBuilding);

            var warnings = new List<string>();
            List<SaveChunk> saved = WorldSaver.Capture(ea, sections, warnings);
            Assert.That(warnings, Is.Empty);

            World b = NewWorld();
            EntityManager eb = b.EntityManager;
            WorldSaver.Restore(eb, saved, sections, warnings);
            Assert.That(warnings, Is.Empty);

            foreach (Household h in Households(eb))
            {
                Assert.That(h.HomeBuilding, Is.Not.EqualTo(Entity.Null));
                Assert.That(PersistentIds.Of(eb, h.HomeBuilding), Is.EqualTo(homesBefore[h.Id]));
                Assert.That(h.HomeId, Is.EqualTo(HomeIds.ForBuilding(homesBefore[h.Id])));
            }

            ZonedHousingMarket loaded = HousingMarketSystem.Install(eb);
            Assert.That(loaded, Is.Not.SameAs(market));
            loaded.Refresh();
            Assert.That(loaded.ZonedVacant, Is.EqualTo(vacant), "the market recounts who lives where from the households");

            List<SaveChunk> again = WorldSaver.Capture(eb, sections, warnings);
            Assert.That(again.Find(c => c.Id == "people.households").Data, Is.EqualTo(saved.Find(c => c.Id == "people.households").Data));
        }
        // ---- Moving within the city and eviction (issue #266) ----

        static SimClock Clock(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(SimClock));
            return q.GetSingleton<SimClock>();
        }

        /// <summary>Gives every household plenty of savings, so it can afford any home it needs.</summary>
        static void MakeWealthy(EntityManager em)
        {
            using NativeArray<Entity> households = HouseholdOps.SortedHouseholds(em, Allocator.Temp);
            foreach (Entity e in households)
            {
                Household h = em.GetComponentData<Household>(e);
                h.CashCents = 100_000_000;
                em.SetComponentData(e, h);
            }
        }

        [Test]
        public void EvictedHouseholdsFindAnotherHomeInTheCity()
        {
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            new AddStubHomesAndJobsCommand(0, 100).Apply(em, 0);
            Entity doomed = Block(em, new float2(0f, 0f), 4, 4 * 85f);
            Entity other = Block(em, new float2(200f, 0f), 8, 8 * 85f);
            ZonedHousingMarket market = HousingMarketSystem.Install(em);
            market.Refresh(force: true);
            int settled = Settle(em, 3);
            Assert.That(settled, Is.GreaterThan(0));
            foreach (Household h in Households(em)) Assert.That(h.HomeBuilding, Is.EqualTo(doomed), "the lower number fills first");
            MakeWealthy(em);

            Assert.That(BuildingPlacement.Demolish(em, new float2(0f, 0f)), Is.True);
            market.Refresh();
            int count = Households(em).Count;
            Building b = em.GetComponentData<Building>(other);
            foreach (Household h in Households(em))
            {
                Assert.That(h.IsHomeless, Is.False, "there were homes to go to: nobody is left on the street");
                Assert.That(h.HomeBuilding, Is.EqualTo(other));
                Assert.That(h.NoticeMonths, Is.Zero);
                Assert.That(h.HomePosition.xz, Is.EqualTo(b.Footprint.Centre));
                Assert.That(h.MonthlyRentCents, Is.EqualTo(market.Get(h.HomeId).RentCents));
            }

            Assert.That(market.ZonedVacant, Is.EqualTo(8 - count));
            market.Refresh(force: true);
            Assert.That(market.ZonedVacant, Is.EqualTo(8 - count), "recounting agrees with the moves");
        }

        [Test]
        public void EvictedHouseholdsStayOnNoticeAndLookAgain()
        {
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            new AddStubHomesAndJobsCommand(0, 100).Apply(em, 0);
            Block(em, new float2(0f, 0f), 4, 4 * 85f);
            ZonedHousingMarket market = HousingMarketSystem.Install(em);
            market.Refresh(force: true);
            Assert.That(Settle(em, 3), Is.GreaterThan(0));
            MakeWealthy(em);

            Assert.That(BuildingPlacement.Demolish(em, new float2(0f, 0f)), Is.True);
            market.Refresh();
            foreach (Household h in Households(em))
            {
                Assert.That(h.IsHomeless, Is.True, "no other home in the city");
                Assert.That(h.OnNotice, Is.True);
            }

            SimClock clock = Clock(em);
            long start = clock.CalendarMs;
            HouseholdMonthSystem.RunMonth(em, SimClock.Create(clock.WorldSeed, start + 31L * GameCalendar.MsPerDay));
            Assert.That(HouseholdMonthSystem.LastMonth.HouseholdsLeft, Is.Zero, "households on notice do not leave");
            Assert.That(HouseholdMonthSystem.LastMonth.Rehoused, Is.Zero);
            foreach (Household h in Households(em))
            {
                if (h.IsHomeless) Assert.That(h.NoticeMonths, Is.EqualTo(HomeMoving.EvictionNoticeMonths - 1));
            }

            // New homes go up: the households still here find one at the next month.
            Entity built = Block(em, new float2(400f, 0f), 8, 8 * 85f);
            // Block() adds the building directly, without bumping BuildingRegistry.Version, so the market must be told.
            market.Refresh(force: true);
            int homeless = 0;
            foreach (Household h in Households(em)) if (h.IsHomeless) homeless++;
            HouseholdMonthSystem.RunMonth(em, SimClock.Create(clock.WorldSeed, start + 62L * GameCalendar.MsPerDay));
            Assert.That(HouseholdMonthSystem.LastMonth.HouseholdsLeft, Is.Zero, "still on notice");
            Assert.That(homeless, Is.GreaterThan(0));
            Assert.That(HouseholdMonthSystem.LastMonth.Rehoused, Is.GreaterThan(0));
            foreach (Household h in Households(em))
            {
                Assert.That(h.IsHomeless, Is.False);
                Assert.That(h.HomeBuilding, Is.EqualTo(built));
                Assert.That(h.NoticeMonths, Is.Zero);
            }
        }

        [Test]
        public void CrowdedHouseholdsMoveToABiggerHome()
        {
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            new AddStubHomesAndJobsCommand(0, 100).Apply(em, 0);
            Entity small = Block(em, new float2(0f, 0f), 4, 4 * 50f);
            Entity large = Block(em, new float2(100f, 0f), 2, 2 * 200f);
            ZonedHousingMarket market = HousingMarketSystem.Install(em);
            market.Refresh(force: true);

            // A parent with four young children needs three bedrooms but lives in a one-bedroom flat.
            SimClock clock = Clock(em);
            int today = (int)clock.DayNumber;
            Entity singleton = PeopleWorld.Ensure(em);
            PeopleSettings settings = em.GetComponentData<PeopleSettings>(singleton);
            uint id = HouseholdOps.NextHouseholdId(em);
            var people = new List<Person>
            {
                new Person { Id = ((ulong)id << 16) | 0, BirthDay = today - 40 * 365, Role = HouseholdRole.Head, Activity = Activity.Retired, Health = 80, JobId = -1 },
            };
            for (ushort n = 1; n <= 4; n++)
            {
                people.Add(new Person { Id = ((ulong)id << 16) | n, BirthDay = today - 6 * 365, Role = HouseholdRole.Child, Activity = Activity.Pupil, Health = 90, JobId = -1 });
            }

            Assert.That(market.TryMoveIn(new HomeSearch { HouseholdId = id, MaxRentCents = int.MaxValue, MinBedrooms = 1 }, out HomeOffer flat), Is.True);
            Assert.That(flat.Building, Is.EqualTo(small));
            Entity e = HouseholdOps.Spawn(em, id, people, flat, 100_000_000, today - 400, false, 5, settings);
            Assert.That(HouseholdRules.BedroomsNeeded(em.GetBuffer<Person>(e).AsNativeArray(), today), Is.EqualTo(3));

            int movedTotal = 0;
            for (int m = 1; m <= 60 && movedTotal == 0; m++)
            {
                HouseholdMonthSystem.MoveHomes(em, today + m * 30, clock.WorldSeed, m, out int moved, out int rehoused);
                Assert.That(rehoused, Is.Zero);
                movedTotal += moved;
            }

            Assert.That(movedTotal, Is.EqualTo(1), "a crowded household finds a bigger home sooner or later");
            Household after = em.GetComponentData<Household>(e);
            Assert.That(after.HomeBuilding, Is.EqualTo(large));
            Assert.That(market.Get(after.HomeId).Bedrooms, Is.EqualTo(4));
            Assert.That(after.MovedInDay, Is.GreaterThan(today));
            Assert.That(market.TryGetBuilding(HomeIds.ForBuilding(PersistentIds.Of(em, small)), out _, out int inSmall), Is.True);
            Assert.That(inSmall, Is.Zero, "the old flat is vacant again");

            // Settled in a home big enough: no reason to move again.
            for (int m = 61; m <= 120; m++)
            {
                HouseholdMonthSystem.MoveHomes(em, today + m * 30 + 400, clock.WorldSeed, m, out int moved, out _);
                Assert.That(moved, Is.Zero);
            }
        }

        [Test]
        public void SavesKeepTheNotice()
        {
            SaveSection[] sections = { new BuildingSaveSection(), new HouseholdSaveSection() };
            World a = NewWorld();
            EntityManager ea = a.EntityManager;
            new AddStubHomesAndJobsCommand(0, 100).Apply(ea, 0);
            Block(ea, new float2(0f, 0f), 4, 4 * 85f);
            ZonedHousingMarket market = HousingMarketSystem.Install(ea);
            market.Refresh(force: true);
            Assert.That(Settle(ea, 2), Is.GreaterThan(0));
            Assert.That(BuildingPlacement.Demolish(ea, new float2(0f, 0f)), Is.True);
            market.Refresh();

            var warnings = new List<string>();
            List<SaveChunk> saved = WorldSaver.Capture(ea, sections, warnings);
            World b = NewWorld();
            WorldSaver.Restore(b.EntityManager, saved, sections, warnings);
            List<Household> loaded = Households(b.EntityManager);
            Assert.That(loaded.Count, Is.EqualTo(Households(ea).Count));
            foreach (Household h in loaded)
            {
                Assert.That(h.IsHomeless, Is.True);
                Assert.That(h.NoticeMonths, Is.EqualTo(HomeMoving.EvictionNoticeMonths));
            }
        }

        // ---- Homelessness as a lasting state (issue #268) ----

        [Test]
        public void HomelessHouseholdsStayInSheltersAndAreSaved()
        {
            SaveSection[] sections = { new BuildingSaveSection(), new HouseholdSaveSection() };
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            new AddStubHomesAndJobsCommand(0, 100, 1000).Apply(em, 0);
            Assert.That(CityMarkets.Shelters.Beds, Is.EqualTo(1000));
            Block(em, new float2(0f, 0f), 4, 4 * 85f);
            ZonedHousingMarket market = HousingMarketSystem.Install(em);
            market.Refresh(force: true);
            Assert.That(Settle(em, 3), Is.GreaterThan(0));
            Assert.That(BuildingPlacement.Demolish(em, new float2(0f, 0f)), Is.True);
            market.Refresh();
            int evicted = Households(em).Count;

            // Past the notice: before #268 a quarter of them left every month; in shelters few do.
            SimClock clock = Clock(em);
            long start = clock.CalendarMs;
            for (int m = 1; m <= HomeMoving.EvictionNoticeMonths + 3; m++)
            {
                HouseholdMonthSystem.RunMonth(em, SimClock.Create(clock.WorldSeed, start + m * 31L * GameCalendar.MsPerDay));
            }

            List<Household> still = Households(em);
            Assert.That(still.Count, Is.GreaterThan(0));
            foreach (Household h in still)
            {
                Assert.That(h.IsHomeless, Is.True, "no home in the city");
                Assert.That(h.Sheltered, Is.True, "beds for everyone");
                Assert.That(h.HomelessMonths, Is.EqualTo(HomeMoving.EvictionNoticeMonths + 3));
                Assert.That(h.Satisfaction, Is.EqualTo(Homelessness.ShelteredSatisfaction));
            }

            Assert.That(still.Count, Is.GreaterThanOrEqualTo(evicted / 2));

            var warnings = new List<string>();
            List<SaveChunk> saved = WorldSaver.Capture(em, sections, warnings);
            CityMarkets.Reset();
            World b = NewWorld();
            WorldSaver.Restore(b.EntityManager, saved, sections, warnings);
            Assert.That(CityMarkets.Shelters.Beds, Is.EqualTo(1000), "the stand-in shelters are saved");
            foreach (Household h in Households(b.EntityManager))
            {
                Assert.That(h.Sheltered, Is.True);
                Assert.That(h.HomelessMonths, Is.EqualTo(HomeMoving.EvictionNoticeMonths + 3));
            }
        }

        [Test]
        public void WithoutShelterBedsHomelessHouseholdsSleepRough()
        {
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            new AddStubHomesAndJobsCommand(0, 100).Apply(em, 0);
            Block(em, new float2(0f, 0f), 4, 4 * 85f);
            ZonedHousingMarket market = HousingMarketSystem.Install(em);
            market.Refresh(force: true);
            Assert.That(Settle(em, 3), Is.GreaterThan(0));
            Assert.That(BuildingPlacement.Demolish(em, new float2(0f, 0f)), Is.True);
            market.Refresh();

            SimClock clock = Clock(em);
            HouseholdMonthSystem.RunMonth(em, SimClock.Create(clock.WorldSeed, clock.CalendarMs + 31L * GameCalendar.MsPerDay));
            foreach (Household h in Households(em))
            {
                Assert.That(h.Sheltered, Is.False);
                Assert.That(h.HomelessState, Is.EqualTo(Homelessness.State.RoughSleeping));
                Assert.That(h.HomelessMonths, Is.EqualTo(1));
                Assert.That(h.Satisfaction, Is.EqualTo(Homelessness.RoughSleepingSatisfaction));
            }
        }
    }
}
