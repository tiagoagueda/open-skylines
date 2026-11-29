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
using Disasters = OpenSkylines.Simulation.Disasters;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Buildings age, are renovated and abandoned in the world (issue #269,
    /// <see cref="BuildingAgeingSystem"/>): finished buildings get a condition,
    /// an abandoned one empties (its households are evicted, it offers no
    /// homes), and saves keep the condition.
    /// </summary>
    public class BuildingAgeingSystemTests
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
            var world = new World("Building ageing test " + m_Worlds.Count);
            m_Worlds.Add(world);
            world.CreateSystem<SimClockSystem>();
            return world;
        }

        static Entity Block(EntityManager em, float2 at, int homes, short builtYear)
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
                HousingArea = homes * 85f,
                Homes = homes,
                BuiltYear = builtYear,
            });
            return e;
        }

        static SimClock Clock(int year) => SimClock.Create(1234u, GameCalendar.ToMilliseconds(year, 1, 1));

        [Test]
        public void FinishedBuildingsGetAConditionFromTheirAge()
        {
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            Entity fresh = Block(em, new float2(0f, 0f), 4, 2030);
            Entity old = Block(em, new float2(100f, 0f), 4, 2000);
            Entity site = Block(em, new float2(200f, 0f), 4, 2030);
            em.AddComponentData(site, new UnderConstruction { StartMs = 0, EndMs = long.MaxValue });

            BuildingAgeingSystem.Run(em, Clock(2030));
            Assert.That(em.HasComponent<BuildingCondition>(fresh), Is.True);
            Assert.That(em.HasComponent<BuildingCondition>(site), Is.False, "a building site has no condition yet");
            Assert.That(em.GetComponentData<BuildingCondition>(fresh).Percent, Is.GreaterThan(em.GetComponentData<BuildingCondition>(old).Percent));
            Assert.That(em.GetComponentData<BuildingCondition>(old).Abandoned, Is.False);
        }

        [Test]
        public void AnAbandonedBuildingEmpties()
        {
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            new AddStubHomesAndJobsCommand(0, 100).Apply(em, 0);
            Entity doomed = Block(em, new float2(0f, 0f), 8, 2000);
            Block(em, new float2(200f, 0f), 8, 2000);
            ZonedHousingMarket market = HousingMarketSystem.Install(em);
            market.Refresh(force: true);
            var settle = new SettleHouseholdsCommand(6);
            settle.Apply(em, 0);
            Assert.That(settle.HouseholdsSettled, Is.GreaterThan(0));

            // At the very bottom, on land nobody would bring it back on: it goes this month.
            em.AddComponentData(doomed, new BuildingCondition { ConditionPermille = BuildingAgeing.AbandonBelow });
            uint before = BuildingPlacement.Version(em);
            BuildingAgeingSystem.MonthResult result = BuildingAgeingSystem.Run(em, Clock(2030));
            Assert.That(result.Abandoned, Is.EqualTo(1));
            Assert.That(em.GetComponentData<BuildingCondition>(doomed).Abandoned, Is.True);
            Assert.That(BuildingPlacement.Version(em), Is.Not.EqualTo(before), "the market recounts");

            market.Refresh();
            Assert.That(market.ZonedHomes, Is.EqualTo(8), "an abandoned building offers no homes");
            using NativeArray<Entity> households = HouseholdOps.SortedHouseholds(em, Allocator.Temp);
            foreach (Entity e in households)
            {
                Assert.That(em.GetComponentData<Household>(e).HomeBuilding, Is.Not.EqualTo(doomed));
            }
        }

        [Test]
        public void RuinsStartComingDownAndTheRestStand()
        {
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            using (EntityQuery q = em.CreateEntityQuery(typeof(SimClock))) q.SetSingleton(Clock(2030));
            Entity ruin = Block(em, new float2(0f, 0f), 4, 2000);
            Entity kept = Block(em, new float2(100f, 0f), 4, 2000);
            Entity site = Block(em, new float2(200f, 0f), 4, 2030);
            em.AddComponentData(ruin, new BuildingCondition { ConditionPermille = 0, Abandoned = true });
            em.AddComponentData(kept, new BuildingCondition { ConditionPermille = BuildingAgeing.Full });
            em.AddComponentData(site, new UnderConstruction { StartMs = 0, EndMs = long.MaxValue });

            Assert.That(RuinClearanceSystem.Run(em), Is.EqualTo(1));
            Assert.That(em.HasComponent<UnderDemolition>(ruin), Is.True);
            Assert.That(em.HasComponent<UnderDemolition>(kept), Is.False);
            Assert.That(em.HasComponent<UnderDemolition>(site), Is.False);
            Assert.That(RuinClearanceSystem.Run(em), Is.EqualTo(0), "already coming down");
        }

        /// <summary>A building a gale put out of use (emptied, with a damage record).</summary>
        static Entity Damaged(EntityManager em, float2 at)
        {
            Entity e = Block(em, at, 4, 2020);
            Disasters.DisasterDamage.Hit(em, e, 600, Core.Disasters.DisasterHazard.Wind);
            Assert.That(Disasters.DisasterDamage.RecordOf(em, e), Is.Not.Null);
            Assert.That(em.GetComponentData<BuildingCondition>(e).Abandoned, Is.True);
            return e;
        }

        [Test]
        public void DemolishingADamagedBuildingDropsItsRepair()
        {
            Disasters.DisasterDamage.Reset();
            try
            {
                World w = NewWorld();
                EntityManager em = w.EntityManager;
                using (EntityQuery q = em.CreateEntityQuery(typeof(SimClock))) q.SetSingleton(Clock(2030));
                Entity byPoint = Damaged(em, new float2(0f, 0f));
                Entity redeveloped = Damaged(em, new float2(100f, 0f));

                Assert.That(BuildingPlacement.Demolish(em, new float2(0f, 0f)), Is.True);
                RedevelopmentSystem.Start(em, redeveloped, 1, 100f, Clock(2030));

                Assert.That(Disasters.DisasterDamage.City.Count, Is.EqualTo(0));
                Assert.That(em.HasComponent<Disasters.DamageMark>(byPoint), Is.False);
                Assert.That(em.HasComponent<Disasters.DamageMark>(redeveloped), Is.False);
                var hit = Disasters.DisasterDamage.Hit(em, byPoint, 600, Core.Disasters.DisasterHazard.Wind);
                Assert.That(hit.Worse, Is.False, "nothing coming down is damaged anew");
            }
            finally
            {
                Disasters.DisasterDamage.Reset();
            }
        }

        [Test]
        public void ARepairNeverChangesABuildingComingDownNotEvenFromAnOlderSave()
        {
            Disasters.DisasterDamage.Reset();
            try
            {
                SaveSection[] sections = { new BuildingSaveSection(), new Disasters.DamageSaveSection() };
                World a = NewWorld();
                EntityManager ea = a.EntityManager;
                Entity doomed = Damaged(ea, new float2(0f, 0f));
                // As an older game saved it: coming down, its record still there.
                ea.AddComponentData(doomed, new UnderDemolition { StartMs = 0, EndMs = long.MaxValue });
                short left = ea.GetComponentData<BuildingCondition>(doomed).ConditionPermille;

                // A day of repairs settles it before anything is paid or restored.
                a.CreateSystemManaged<Disasters.DamageSystem>().Run(ea, Clock(2030));
                Assert.That(Disasters.DisasterDamage.City.Count, Is.EqualTo(0));
                Assert.That(ea.GetComponentData<BuildingCondition>(doomed).Abandoned, Is.True);
                Assert.That(ea.GetComponentData<BuildingCondition>(doomed).ConditionPermille, Is.EqualTo(left));

                // And so does loading one.
                Disasters.DisasterDamage.Reset();
                Entity second = Damaged(ea, new float2(100f, 0f));
                ea.AddComponentData(second, new UnderDemolition { StartMs = 0, EndMs = long.MaxValue });
                var warnings = new List<string>();
                List<SaveChunk> saved = WorldSaver.Capture(ea, sections, warnings);
                World b = NewWorld();
                WorldSaver.Restore(b.EntityManager, saved, sections, warnings);
                Assert.That(warnings, Is.Empty);
                Assert.That(Disasters.DisasterDamage.City.Count, Is.EqualTo(0));
            }
            finally
            {
                Disasters.DisasterDamage.Reset();
            }
        }

        [Test]
        public void ClearingRuinsIsAGameChoiceMadeByCommand()
        {
            World w = NewWorld();
            bool before = Core.Setup.GameSetup.Current.ClearRuins;
            try
            {
                new SetClearRuinsCommand(true).Apply(w.EntityManager, 0);
                Assert.That(Core.Setup.GameSetup.Current.ClearRuins, Is.True);
                new SetClearRuinsCommand(false).Apply(w.EntityManager, 0);
                Assert.That(Core.Setup.GameSetup.Current.ClearRuins, Is.False);
            }
            finally
            {
                Core.Setup.GameSetup.Current.ClearRuins = before;
            }
        }

        [Test]
        public void DerelictHomesAreLessAttractive()
        {
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            Entity good = Block(em, new float2(0f, 0f), 2, 2030);
            Entity derelict = Block(em, new float2(100f, 0f), 2, 2030);
            em.AddComponentData(good, new BuildingCondition { ConditionPermille = BuildingAgeing.Full });
            em.AddComponentData(derelict, new BuildingCondition { ConditionPermille = 200 });
            ZonedHousingMarket market = HousingMarketSystem.Install(em);
            market.Refresh(force: true);
            int goodHome = HomeIds.ForBuilding(PersistentIds.Of(em, good));
            int derelictHome = HomeIds.ForBuilding(PersistentIds.Of(em, derelict));
            Assert.That(market.Get(derelictHome).Quality, Is.LessThan(market.Get(goodHome).Quality));
        }

        [Test]
        public void SavesKeepTheCondition()
        {
            SaveSection[] sections = { new BuildingSaveSection() };
            World a = NewWorld();
            EntityManager ea = a.EntityManager;
            Entity e = Block(ea, new float2(0f, 0f), 4, 2000);
            ea.AddComponentData(e, new BuildingCondition { ConditionPermille = 345, RenovatedYear = 2021, Abandoned = true });
            ulong id = PersistentIds.Of(ea, e);

            var warnings = new List<string>();
            List<SaveChunk> saved = WorldSaver.Capture(ea, sections, warnings);
            World b = NewWorld();
            EntityManager eb = b.EntityManager;
            WorldSaver.Restore(eb, saved, sections, warnings);
            Assert.That(warnings, Is.Empty);

            using EntityQuery query = eb.CreateEntityQuery(ComponentType.ReadOnly<BuildingCondition>(), ComponentType.ReadOnly<PersistentId>());
            using NativeArray<Entity> loaded = query.ToEntityArray(Allocator.Temp);
            Assert.That(loaded.Length, Is.EqualTo(1));
            Assert.That(PersistentIds.Of(eb, loaded[0]), Is.EqualTo(id));
            BuildingCondition c = eb.GetComponentData<BuildingCondition>(loaded[0]);
            Assert.That(c.ConditionPermille, Is.EqualTo(345));
            Assert.That(c.RenovatedYear, Is.EqualTo(2021));
            Assert.That(c.Abandoned, Is.True);
        }
    }
}
