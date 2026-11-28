using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Heritage protection in the world (issue #277): listing and delisting a
    /// building, what counts as protected (listed, or in a heritage area), real
    /// places' listed buildings, and saves keeping the listings (Unity).
    /// </summary>
    public class HeritageProtectionTests
    {
        readonly List<World> m_Worlds = new List<World>();

        [SetUp]
        public void SetUp()
        {
            CommandQueue.Clear();
            PoliticsSession.EndGame();
        }

        [TearDown]
        public void TearDown()
        {
            CommandQueue.Clear();
            PoliticsSession.EndGame();
            foreach (World w in m_Worlds) w.Dispose();
            m_Worlds.Clear();
        }

        World NewWorld(int year = 2030)
        {
            var world = new World("Heritage test " + m_Worlds.Count);
            m_Worlds.Add(world);
            Entity clock = world.EntityManager.CreateEntity(typeof(SimClock));
            world.EntityManager.SetComponentData(clock, SimClock.Create(77u, GameCalendar.ToMilliseconds(year, 1, 1)));
            return world;
        }

        static Building Block(float2 at, short builtYear) => new Building
        {
            Plot = new Rect2(at, new float2(0f, -1f), new float2(10f, 10f)),
            Footprint = new Rect2(at, new float2(0f, -1f), new float2(8f, 8f)),
            Floors = 3,
            GroundFloorHeight = 3f,
            UpperFloorHeight = 3f,
            HousingArea = 300f,
            Homes = 4,
            BuiltYear = builtYear,
        };

        static Entity Add(EntityManager em, float2 at, short builtYear = 1890)
        {
            Entity e = em.CreateEntity(typeof(Building));
            PersistentIds.Assign(em, e);
            em.SetComponentData(e, Block(at, builtYear));
            return e;
        }

        [Test]
        public void TheScenarioEditorListsAndDelistsFreely()
        {
            EntityManager em = NewWorld().EntityManager;
            Entity e = Add(em, new float2(0f, 0f));
            Add(em, new float2(100f, 0f));

            var list = new SetHeritageListingCommand(new float2(1f, 1f), true, editor: true);
            list.Apply(em, 0);
            Assert.That(list.Reason, Is.Null);
            Assert.That(list.Changed, Is.True);
            Assert.That(HeritageProtection.IsListed(em, e), Is.True);
            Assert.That(em.GetComponentData<HeritageListed>(e).ListedYear, Is.EqualTo(0), "the editor's listings stand before the game: no year");
            Assert.That(HeritageProtection.ListedCount(em), Is.EqualTo(1));

            var again = new SetHeritageListingCommand(new float2(1f, 1f), true, editor: true);
            again.Apply(em, 0);
            Assert.That(again.Reason, Is.Not.Null, "already listed");
            Assert.That(again.Changed, Is.False);

            var nothing = new SetHeritageListingCommand(new float2(500f, 500f), true, editor: true);
            nothing.Apply(em, 0);
            Assert.That(nothing.Reason, Is.Not.Null, "no building there");

            var delist = new SetHeritageListingCommand(new float2(1f, 1f), false, editor: true);
            delist.Apply(em, 0);
            Assert.That(delist.Changed, Is.True);
            Assert.That(HeritageProtection.IsListed(em, e), Is.False);
        }

        [Test]
        public void WithoutPoliticsAGameListsAtOnceInTheCurrentYear()
        {
            EntityManager em = NewWorld(2031).EntityManager;
            Entity e = Add(em, new float2(0f, 0f));
            var list = new SetHeritageListingCommand(new float2(0f, 0f), true, editor: false);
            list.Apply(em, 0);
            Assert.That(list.Proposed, Is.False, "nothing to decide it: the mayor's own decision");
            Assert.That(list.Changed, Is.True);
            Assert.That(em.GetComponentData<HeritageListed>(e).ListedYear, Is.EqualTo(2031));
        }

        [Test]
        public void ABuildingComingDownCannotBeListed()
        {
            EntityManager em = NewWorld().EntityManager;
            Entity e = Add(em, new float2(0f, 0f));
            em.AddComponentData(e, new UnderDemolition { StartMs = 0, EndMs = long.MaxValue });
            var list = new SetHeritageListingCommand(new float2(0f, 0f), true, editor: true);
            list.Apply(em, 0);
            Assert.That(list.Reason, Is.Not.Null);
            Assert.That(HeritageProtection.IsListed(em, e), Is.False);
        }

        [Test]
        public void AHeritageAreaProtectsWhatStandsInIt()
        {
            using var map = new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new FlatHeightSource(10f));
            EntityManager em = NewWorld().EntityManager;
            Entity inArea = Add(em, new float2(0f, 0f));
            Entity outside = Add(em, new float2(400f, 0f));
            Entity listed = Add(em, new float2(-400f, 0f));
            HeritageProtection.SetListed(em, listed, true, 2020);
            Assert.That(ProtectedAreas.Paint(map, float2.zero, 60f, ProtectedKind.Heritage, true, inScenarioEditor: true), Is.GreaterThan(0));

            Assert.That(HeritageProtection.IsProtected(em, inArea, map), Is.True);
            Assert.That(HeritageProtection.IsListed(em, inArea), Is.False, "protected by the area, not listed");
            Assert.That(HeritageProtection.IsProtected(em, outside, map), Is.False);
            Assert.That(HeritageProtection.IsProtected(em, listed, map), Is.True);
            Assert.That(HeritageProtection.IsProtected(em, listed, null), Is.True, "a listing needs no map");
            Assert.That(HeritageProtection.IsProtected(em, Entity.Null, map), Is.False);
        }

        [Test]
        public void RealListedBuildingsStandListed()
        {
            EntityManager em = NewWorld().EntityManager;
            var buildings = new[] { Block(new float2(0f, 0f), 1755), Block(new float2(100f, 0f), 1960) };
            BuildingPlacement.AddStanding(em, buildings, new[] { false, false }, null, new[] { true, false });
            Assert.That(HeritageProtection.ListedCount(em), Is.EqualTo(1));
            Assert.That(HeritageProtection.IsListed(em, HeritageProtection.BuildingAt(em, new float2(0f, 0f))), Is.True);
            Assert.That(HeritageProtection.IsListed(em, HeritageProtection.BuildingAt(em, new float2(100f, 0f))), Is.False);
        }

        [Test]
        public void SavesKeepTheListings()
        {
            SaveSection[] sections = { new BuildingSaveSection(), new HeritageSaveSection() };
            EntityManager ea = NewWorld().EntityManager;
            Entity listed = Add(ea, new float2(0f, 0f));
            Add(ea, new float2(100f, 0f));
            HeritageProtection.SetListed(ea, listed, true, 1999);
            ulong id = PersistentIds.Of(ea, listed);

            var warnings = new List<string>();
            List<SaveChunk> saved = WorldSaver.Capture(ea, sections, warnings);
            EntityManager eb = NewWorld().EntityManager;
            WorldSaver.Restore(eb, saved, sections, warnings);
            Assert.That(warnings, Is.Empty);

            using EntityQuery query = eb.CreateEntityQuery(ComponentType.ReadOnly<HeritageListed>(), ComponentType.ReadOnly<PersistentId>());
            using NativeArray<Entity> loaded = query.ToEntityArray(Allocator.Temp);
            Assert.That(loaded.Length, Is.EqualTo(1));
            Assert.That(PersistentIds.Of(eb, loaded[0]), Is.EqualTo(id));
            Assert.That(eb.GetComponentData<HeritageListed>(loaded[0]).ListedYear, Is.EqualTo(1999));
            Assert.That(eb.HasComponent<Building>(loaded[0]), Is.True);
        }
    }
}
