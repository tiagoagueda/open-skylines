using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Zoning;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Social housing (issue #267): buildings taken into the municipality's
    /// stock are let only to eligible households, at rents from their income,
    /// newcomers from outside are not let them, and saves keep the stock.
    /// </summary>
    public class SocialHousingTests
    {
        readonly List<World> m_Worlds = new List<World>();

        [SetUp]
        public void SetUp()
        {
            CommandQueue.Clear();
            CityMarkets.Reset();
            PeopleEconomy.Disconnect();
            SocialHousingRules.Current = null;
        }

        [TearDown]
        public void TearDown()
        {
            CommandQueue.Clear();
            CityMarkets.Reset();
            PeopleEconomy.Disconnect();
            SocialHousingRules.Current = null;
            foreach (World w in m_Worlds) w.Dispose();
            m_Worlds.Clear();
        }

        World NewWorld()
        {
            var world = new World("Social housing test " + m_Worlds.Count);
            m_Worlds.Add(world);
            world.CreateSystem<SimClockSystem>();
            return world;
        }

        static Entity Block(EntityManager em, float2 at, int homes, float housingArea)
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
            return e;
        }

        static int HomeOf(EntityManager em, Entity building) => HomeIds.ForBuilding(PersistentIds.Of(em, building));

        [Test]
        public void SocialHomesGoOnlyToEligibleHouseholds()
        {
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            Entity social = Block(em, new float2(0f, 0f), 2, 2 * 85f);
            Entity market = Block(em, new float2(200f, 0f), 2, 2 * 85f);
            ZonedHousingMarket housing = HousingMarketSystem.Install(em);

            var take = new TakeIntoSocialHousingCommand(new float2(0f, 0f), true);
            take.Apply(em, 0);
            Assert.That(take.Reason, Is.Null);
            Assert.That(take.HomeId, Is.EqualTo(HomeOf(em, social)));
            Assert.That(housing.SocialHomes, Is.EqualTo(2));
            Assert.That(housing.IsSocial(HomeOf(em, social)), Is.True);
            Assert.That(housing.VacantHomes, Is.EqualTo(2), "social homes are not offered to newcomers");

            var again = new TakeIntoSocialHousingCommand(new float2(0f, 0f), true);
            again.Apply(em, 0);
            Assert.That(again.Reason, Is.Not.Null, "already social housing");

            // A newcomer (no members said) and a household earning too much get market homes.
            Assert.That(housing.TryMoveIn(new HomeSearch { HouseholdId = 1, MaxRentCents = int.MaxValue, MinBedrooms = 1 }, out HomeOffer newcomer), Is.True);
            Assert.That(newcomer.Building, Is.EqualTo(market));
            Assert.That(housing.TryMoveIn(new HomeSearch { HouseholdId = 2, MaxRentCents = int.MaxValue, MinBedrooms = 1, IncomeCents = 10_000_00, Members = 1 }, out HomeOffer rich), Is.True);
            Assert.That(rich.Building, Is.EqualTo(market));

            // An eligible household gets a social home at a fifth of its income, before any market home.
            Assert.That(housing.TryMoveIn(new HomeSearch { HouseholdId = 3, MaxRentCents = 0, MinBedrooms = 1, IncomeCents = 600_00, Members = 2 }, out HomeOffer tenant), Is.True);
            Assert.That(tenant.Building, Is.EqualTo(social));
            Assert.That(tenant.RentCents, Is.EqualTo(120_00));
            Assert.That(housing.RentOf(tenant.HomeId, 600_00), Is.EqualTo(120_00));
            Assert.That(ZonedHousingMarket.MonthlyRent(housing, tenant.HomeId, 600_00, out bool collected), Is.EqualTo(120_00));
            Assert.That(collected, Is.True, "the municipality collects it");
            Assert.That(housing.SocialVacant, Is.EqualTo(1));

            // No market home left, and the last social home only for the eligible.
            Assert.That(housing.TryMoveIn(new HomeSearch { HouseholdId = 4, MaxRentCents = int.MaxValue, MinBedrooms = 1 }, out _), Is.False);

            housing.MoveOut(tenant.HomeId, 3);
            Assert.That(housing.SocialVacant, Is.EqualTo(2));

            // Given back to the market: its homes are anyone's at the market rent.
            var release = new ReleaseSocialHousingCommand(new float2(0f, 0f));
            release.Apply(em, 0);
            Assert.That(release.Reason, Is.Null);
            Assert.That(housing.SocialHomes, Is.Zero);
            Assert.That(housing.TryMoveIn(new HomeSearch { HouseholdId = 4, MaxRentCents = int.MaxValue, MinBedrooms = 1 }, out HomeOffer after), Is.True);
            Assert.That(after.Building, Is.EqualTo(social));
        }

        [Test]
        public void OnlyFinishedHomesCanBeTakenIn()
        {
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            Entity offices = Block(em, new float2(0f, 0f), 0, 0f);
            Entity site = Block(em, new float2(100f, 0f), 6, 500f);
            em.AddComponentData(site, new UnderConstruction { StartMs = 0, EndMs = long.MaxValue });

            var noHomes = new TakeIntoSocialHousingCommand(new float2(0f, 0f), true);
            noHomes.Apply(em, 0);
            Assert.That(noHomes.Reason, Is.Not.Null);
            var unfinished = new TakeIntoSocialHousingCommand(new float2(100f, 0f), true);
            unfinished.Apply(em, 0);
            Assert.That(unfinished.Reason, Is.Not.Null);
            var nothing = new TakeIntoSocialHousingCommand(new float2(900f, 900f), true);
            nothing.Apply(em, 0);
            Assert.That(nothing.Reason, Is.Not.Null);
            Assert.That(offices, Is.Not.EqualTo(Entity.Null));
        }

        [Test]
        public void ThePlayerCannotTakeInWhereTheRulesetSaysNot()
        {
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            Block(em, new float2(0f, 0f), 4, 4 * 85f);
            SocialHousingRules.Current = new SocialHousingRules { Owner = SocialHousingOwner.State };
            var take = new TakeIntoSocialHousingCommand(new float2(0f, 0f), false);
            take.Apply(em, 0);
            Assert.That(take.Reason, Is.Not.Null);
            Assert.That(take.HomeId, Is.EqualTo(-1));
        }

        [Test]
        public void SavesKeepTheStock()
        {
            SaveSection[] sections = { new BuildingSaveSection(), new SocialHousingSaveSection(), new HouseholdSaveSection() };
            World a = NewWorld();
            EntityManager ea = a.EntityManager;
            Entity first = Block(ea, new float2(0f, 0f), 4, 4 * 85f);
            Block(ea, new float2(150f, 0f), 4, 4 * 85f);
            Entity third = Block(ea, new float2(300f, 0f), 4, 4 * 85f);
            HousingMarketSystem.Install(ea).Refresh(force: true);
            new TakeIntoSocialHousingCommand(new float2(300f, 0f), true).Apply(ea, 0);
            new TakeIntoSocialHousingCommand(new float2(0f, 0f), true).Apply(ea, 0);
            ulong firstId = PersistentIds.Of(ea, first), thirdId = PersistentIds.Of(ea, third);

            var warnings = new List<string>();
            List<SaveChunk> saved = WorldSaver.Capture(ea, sections, warnings);
            Assert.That(warnings, Is.Empty);

            World b = NewWorld();
            EntityManager eb = b.EntityManager;
            WorldSaver.Restore(eb, saved, sections, warnings);
            Assert.That(warnings, Is.Empty);

            var stock = new List<int>();
            SocialHousingOps.HomeNumbers(eb, stock);
            Assert.That(stock, Is.EqualTo(new List<int> { HomeIds.ForBuilding(firstId), HomeIds.ForBuilding(thirdId) }));
            ZonedHousingMarket loaded = HousingMarketSystem.Install(eb);
            loaded.Refresh();
            Assert.That(loaded.SocialHomes, Is.EqualTo(8));

            List<SaveChunk> again = WorldSaver.Capture(eb, sections, warnings);
            Assert.That(again.Find(c => c.Id == "people.social-housing").Data, Is.EqualTo(saved.Find(c => c.Id == "people.social-housing").Data));
        }
    }
}
