using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Scripting;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Buildings level up by redevelopment (RedevelopmentSystem, issue #259).</summary>
    public class RedevelopmentSystemTests
    {
        static ZoneRules Houses(float maxHeight, float floorAreaRatio, float coverage) => new ZoneRules
        {
            Index = 0,
            Id = "houses",
            Name = "Houses",
            Group = "residential",
            PlanClasses = new[] { LandUse.Residential },
            MaxHeight = maxHeight,
            MaxFloorAreaRatio = floorAreaRatio,
            MaxSiteCoverage = coverage,
            FrontSetback = 5f,
            SideSetback = 3f,
            RearSetback = 6f,
            MinFrontage = 12f,
            MaxFrontage = 20f,
            MinDepth = 25f,
            MaxDepth = 40f,
            Uses = new[] { new UseShare(BuildingUse.Housing, 1000, 1000) },
        };

        GameSetup m_Setup;

        [SetUp]
        public void SetUp()
        {
            m_Setup = GameSetup.Current;
            GameSetup.Current = new GameSetup();
            RedevelopmentSystem.ChanceScale = 1f;
        }

        [TearDown]
        public void TearDown()
        {
            GameSetup.Current = m_Setup;
            RedevelopmentSystem.ChanceScale = 1f;
            ZoneCatalog.Clear();
            PlotService.Clear();
            Rules.Clear();
            CommandQueue.Clear();
            MapSession.Close();
        }

        /// <summary>A finished, full house on the first plot of a zoned street, built long ago.</summary>
        static Entity OldHouse(EntityManager em, out EntityQuery clockQuery, int households)
        {
            ZoneCatalog.Set(new[] { Houses(7f, 0.3f, 0.3f) }, new ConstructionRules());
            var map = new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new FlatHeightSource(10f));
            map.LandUsePlan.Paint(float2.zero, 600f, (byte)LandUse.Residential);
            ZoningMap.Paint(map, float2.zero, 600f, ZoneCatalog.Zones[0]);
            MapSession.Open(map, "test");
            var roads = new RoadEdgeList();
            roads.AddStraight(new float3(-200f, 10f, 0f), new float3(200f, 10f, 0f));
            PlotService.RoadsOverride = roads;
            em.World.CreateSystem<SimClockSystem>();
            clockQuery = em.CreateEntityQuery(typeof(SimClock));
            SimClock clock = clockQuery.GetSingleton<SimClock>();

            PlotLayout layout = PlotService.Get(em, MapSession.Current);
            Entity e = Entity.Null;
            for (int i = 0; i < layout.Plots.Count && e == Entity.Null; i++) e = BuildingPlacement.Place(em, layout.Plots[i], clock, MapSession.Current);
            Assert.That(e, Is.Not.EqualTo(Entity.Null));
            UnderConstruction site = em.GetComponentData<UnderConstruction>(e);
            clock.CalendarMs = site.EndMs;
            ConstructionSystem.Run(em, clock, MapSession.Current);
            Assert.That(em.HasComponent<UnderConstruction>(e), Is.False, "finished");

            Building b = em.GetComponentData<Building>(e);
            b.BuiltYear = (short)(GameCalendar.YearOf(clock.CalendarMs) - 40);
            em.SetComponentData(e, b);
            for (int i = 0; i < households; i++)
            {
                Entity h = em.CreateEntity(typeof(Household));
                em.SetComponentData(h, new Household { Id = (uint)(i + 1), HomeId = 1, HomeBuilding = e });
            }

            return e;
        }

        static SimClock NextDay(ref SimClock clock)
        {
            clock.Tick += 1000;
            clock.CalendarMs += GameCalendar.MsPerDay;
            return clock;
        }

        [Test]
        public void NothingHappensWhileTheZoneAllowsNothingBigger()
        {
            using var world = new World("Redevelopment test");
            EntityManager em = world.EntityManager;
            Entity e = OldHouse(em, out EntityQuery clockQuery, 4);
            SimClock clock = clockQuery.GetSingleton<SimClock>();
            // As big as anything the zone would let replace it.
            Building b = em.GetComponentData<Building>(e);
            b.HousingArea = 100000f;
            em.SetComponentData(e, b);
            RedevelopmentSystem.ChanceScale = 1e6f;
            int started = 0;
            for (int day = 0; day < 10; day++) started += RedevelopmentSystem.Run(em, NextDay(ref clock), MapSession.Current);
            Assert.That(started, Is.Zero);
            Assert.That(em.HasComponent<UnderDemolition>(e), Is.False);
        }

        [Test]
        public void AnUpzonedOldHouseIsPulledDownAndABiggerBuildingGoesUpOnItsPlot()
        {
            using var world = new World("Redevelopment test");
            EntityManager em = world.EntityManager;
            Entity e = OldHouse(em, out EntityQuery clockQuery, 4);
            SimClock clock = clockQuery.GetSingleton<SimClock>();
            Building old = em.GetComponentData<Building>(e);

            // The zone is raised: taller and denser on the same plots.
            ZoneCatalog.Set(new[] { Houses(30f, 2.5f, 0.5f) }, new ConstructionRules());
            RedevelopmentSystem.ChanceScale = 1e6f;
            Assert.That(RedevelopmentSystem.Run(em, NextDay(ref clock), MapSession.Current), Is.EqualTo(1));
            UnderDemolition work = em.GetComponentData<UnderDemolition>(e);
            Assert.That(work.RedevelopZone, Is.EqualTo(old.Zone));
            Assert.That(work.RedevelopFromFloorArea, Is.EqualTo(old.FloorArea));
            Assert.That(work.EndMs, Is.GreaterThan(work.StartMs), "it comes down over real time");

            clock.CalendarMs = work.EndMs;
            ConstructionSystem.Run(em, clock, MapSession.Current);
            Assert.That(em.Exists(e), Is.False, "the old building is gone");
            using EntityQuery buildings = em.CreateEntityQuery(typeof(Building));
            using NativeArray<Building> all = buildings.ToComponentDataArray<Building>(Allocator.Temp);
            using NativeArray<Entity> entities = buildings.ToEntityArray(Allocator.Temp);
            Assert.That(all.Length, Is.EqualTo(1));
            Assert.That(all[0].PlotKey, Is.EqualTo(old.PlotKey), "on the same plot");
            Assert.That(all[0].FloorArea, Is.GreaterThan(old.FloorArea * Redevelopment.MinGain - 1f), "bigger");
            Assert.That(em.HasComponent<UnderConstruction>(entities[0]), Is.True, "a new building site");
        }

        [Test]
        public void EmptyHomesOrAYoungBuildingKeepDevelopersAway()
        {
            using var world = new World("Redevelopment test");
            EntityManager em = world.EntityManager;
            Entity e = OldHouse(em, out EntityQuery clockQuery, 0);
            SimClock clock = clockQuery.GetSingleton<SimClock>();
            ZoneCatalog.Set(new[] { Houses(30f, 2.5f, 0.5f) }, new ConstructionRules());
            RedevelopmentSystem.ChanceScale = 1e6f;
            Assert.That(RedevelopmentSystem.Run(em, NextDay(ref clock), MapSession.Current), Is.Zero, "nobody wants more homes while these stand empty");

            for (int i = 0; i < em.GetComponentData<Building>(e).Homes; i++)
            {
                Entity h = em.CreateEntity(typeof(Household));
                em.SetComponentData(h, new Household { Id = (uint)(i + 1), HomeId = 1, HomeBuilding = e });
            }

            Building b = em.GetComponentData<Building>(e);
            b.BuiltYear = (short)GameCalendar.YearOf(clock.CalendarMs);
            em.SetComponentData(e, b);
            Assert.That(RedevelopmentSystem.Run(em, NextDay(ref clock), MapSession.Current), Is.Zero, "too new to pull down");
        }

        [Test]
        public void RedevelopmentIsTheSameEveryTime()
        {
            long Once()
            {
                using var world = new World("Redevelopment test");
                EntityManager em = world.EntityManager;
                Entity e = OldHouse(em, out EntityQuery clockQuery, 4);
                SimClock clock = clockQuery.GetSingleton<SimClock>();
                ZoneCatalog.Set(new[] { Houses(30f, 2.5f, 0.5f) }, new ConstructionRules());
                RedevelopmentSystem.ChanceScale = 300f; // about one chance in four a day: likely within days, not certain on the first
                for (int day = 0; day < 400; day++)
                {
                    if (RedevelopmentSystem.Run(em, NextDay(ref clock), MapSession.Current) > 0) return (long)clock.Tick;
                }

                return -1;
            }

            long first = Once();
            PlotService.Clear();
            long second = Once();
            Assert.That(first, Is.GreaterThan(0));
            Assert.That(second, Is.EqualTo(first));
        }
    }
}
