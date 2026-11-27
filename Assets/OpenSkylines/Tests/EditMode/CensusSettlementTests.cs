using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.People;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>A real place starts with households from its census, in the homes standing on the map (issue #265).</summary>
    public class CensusSettlementTests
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

        EntityManager NewCity()
        {
            var world = new World("Census test " + m_Worlds.Count);
            m_Worlds.Add(world);
            world.CreateSystem<SimClockSystem>();
            EntityManager em = world.EntityManager;
            Block(em, new float2(0f, 0f), 1, 150f);
            Block(em, new float2(40f, 0f), 1, 150f);
            Block(em, new float2(80f, 0f), 24, 24 * 85f);
            Block(em, new float2(120f, 0f), 60, 60 * 70f);
            Block(em, new float2(160f, 0f), 0, 0f);
            return em;
        }

        static void Block(EntityManager em, float2 at, int homes, float housingArea)
        {
            Entity e = em.CreateEntity(typeof(Building));
            PersistentIds.Assign(em, e);
            em.SetComponentData(e, new Building
            {
                Plot = new Rect2(at, new float2(0f, -1f), new float2(10f, 10f)),
                Footprint = new Rect2(at, new float2(0f, -1f), new float2(8f, 8f)),
                Floors = 4, GroundFloorHeight = 3f, UpperFloorHeight = 3f,
                HousingArea = housingArea,
                Homes = homes,
            });
        }

        static List<(uint, int, int, int)> Summary(EntityManager em)
        {
            var list = new List<(uint, int, int, int)>();
            using NativeArray<Entity> entities = HouseholdOps.SortedHouseholds(em, Allocator.Temp);
            foreach (Entity e in entities)
            {
                Household h = em.GetComponentData<Household>(e);
                DynamicBuffer<Person> members = em.GetBuffer<Person>(e);
                list.Add((h.Id, h.HomeId, members.Length, members[0].BirthDay));
            }

            return list;
        }

        [Test]
        public void HouseholdsFillTheOccupiedShareOfHomes()
        {
            EntityManager em = NewCity();
            var settle = new SettleCensusCommand(CensusCatalog.Portugal);
            settle.Apply(em, 0);

            Assert.That(settle.HouseholdsSettled, Is.EqualTo((int)System.Math.Round(86 * 0.69)));
            Assert.That(settle.PeopleSettled, Is.GreaterThan(settle.HouseholdsSettled));
            ZonedHousingMarket market = HousingMarketSystem.Install(em);
            Assert.That(market.ZonedVacant, Is.EqualTo(86 - settle.HouseholdsSettled));
            foreach (var (_, homeId, size, _) in Summary(em))
            {
                Assert.That(HomeIds.IsZoned(homeId), Is.True);
                Assert.That(size, Is.InRange(1, 6));
            }

            // Recounting from the households agrees with the market.
            market.Refresh(force: true);
            Assert.That(market.ZonedVacant, Is.EqualTo(86 - settle.HouseholdsSettled));
        }

        [Test]
        public void TheSameMapAndSeedGiveTheSamePeople()
        {
            EntityManager a = NewCity();
            new SettleCensusCommand(CensusCatalog.Portugal).Apply(a, 0);
            List<(uint, int, int, int)> first = Summary(a);
            CityMarkets.Reset();

            EntityManager b = NewCity();
            new SettleCensusCommand(CensusCatalog.Portugal).Apply(b, 0);
            Assert.That(Summary(b), Is.EqualTo(first));
        }

        [Test]
        public void TheCensusCapsTheHouseholds()
        {
            EntityManager em = NewCity();
            CensusProfile small = CensusCatalog.Portugal;
            small.Households = 7;
            var settle = new SettleCensusCommand(small);
            settle.Apply(em, 0);
            Assert.That(settle.HouseholdsSettled, Is.EqualTo(7));
        }
    }
}
