using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Roads;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Roads take time to build and roadworks close lanes, all or half at a time (#152).</summary>
    public class RoadWorksTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2027, 3, 1, 8);

        World m_World;
        GameSetup m_Setup;
        EntityManager Em => m_World.EntityManager;

        [SetUp]
        public void SetUp()
        {
            m_Setup = GameSetup.Current;
            GameSetup.Current = new GameSetup();
            m_World = new World("Road Works Test World");
            Entity clock = Em.CreateEntity(typeof(SimClock));
            Em.SetComponentData(clock, SimClock.Create(7, Start));
        }

        [TearDown]
        public void TearDown()
        {
            m_World.Dispose();
            GameSetup.Current = m_Setup;
        }

        Entity Street(TerraformContext context, string preset = null)
        {
            CrossSection section = RoadPresets.Get(preset ?? RoadPresets.LocalStreet);
            RoadNetworkEditor.BuildRoad(Em, Bezier3.Line(new float3(-150, 0, 0), new float3(150, 0, 0)), section,
                RoadVerticalMode.FollowTerrain, context, out _, out _);
            return RoadNetworkEditor.FindSegment(Em, float3.zero, 5f, out _);
        }

        /// <summary>How many lanes of a type the segment has in the lane network now.</summary>
        int Lanes(Entity segment, LaneType type)
        {
            LaneNetworkSingleton lanes = LaneNetworkSystem.Rebuild(Em);
            int index = System.Array.IndexOf(lanes.Segments, segment), n = 0;
            foreach (NetLane lane in lanes.Network.Lanes)
            {
                if (lane.Segment == index && lane.Type == type) n++;
            }

            return n;
        }

        [Test]
        public void ANewRoadIsClosedUntilItIsBuilt()
        {
            Entity road = Street(TerraformContext.Game);
            Assert.That(Em.HasComponent<RoadWorks>(road), Is.True);
            RoadWorks works = Em.GetComponentData<RoadWorks>(road);
            Assert.That(works.Kind, Is.EqualTo(RoadWorksKind.Construction));
            Assert.That(works.StartMs, Is.EqualTo(Start));
            var q = new RoadBuildQuantities { Class = RoadPresets.Get(RoadPresets.LocalStreet).Class, Length = Em.GetComponentData<RoadSegment>(road).Length, Width = RoadPresets.Get(RoadPresets.LocalStreet).TotalWidth, DigCostBp = 10_000 };
            Assert.That(works.Days, Is.EqualTo(RoadWorksRules.Current.BuildDays(q)), "by its length and kind");
            Assert.That(works.Phased, Is.False);
            Assert.That(RoadWorksSystem.Closures(Em).ContainsKey(road), Is.True);
            Assert.That(Lanes(road, LaneType.Driving), Is.EqualTo(0), "no traffic while it is built");
            Assert.That(Lanes(road, LaneType.Construction), Is.GreaterThan(0));

            Assert.That(RoadWorksSystem.Run(Em, works.EndMs - 1), Is.EqualTo(0));
            uint version = RoadNetworkEditor.GetVersion(Em);
            Assert.That(RoadWorksSystem.Run(Em, works.EndMs), Is.EqualTo(1));
            Assert.That(RoadNetworkEditor.GetVersion(Em), Is.GreaterThan(version), "the lanes are rebuilt");
            Assert.That(Em.HasComponent<RoadWorks>(road), Is.False);
            Assert.That(RoadWorksSystem.Closures(Em), Is.Empty);
            Assert.That(Lanes(road, LaneType.Driving), Is.GreaterThan(0));
        }

        [Test]
        public void TheScenarioEditorAndTheCheatBuildAtOnce()
        {
            Assert.That(Em.HasComponent<RoadWorks>(Street(TerraformContext.ScenarioEditor)), Is.False);
            GameSetup.Current = new GameSetup { Cheats = Cheats.InstantConstruction };
            RoadNetworkEditor.BuildRoad(Em, Bezier3.Line(new float3(-150, 0, 300), new float3(150, 0, 300)), null,
                RoadVerticalMode.FollowTerrain, TerraformContext.Game, out _, out _);
            Assert.That(Em.HasComponent<RoadWorks>(RoadNetworkEditor.FindSegment(Em, new float3(0, 0, 300), 5f, out _)), Is.False);
        }

        [Test]
        public void TheConstructionSpeedShortensWorksAndCanBeChangedMidway()
        {
            GameSetup.Current = new GameSetup { ConstructionSpeed = ConstructionSpeed.Fast };
            Entity road = Street(TerraformContext.Game);
            int fast = Em.GetComponentData<RoadWorks>(road).Days;
            Assert.That(fast, Is.EqualTo(1), "a short street takes under 50 realistic days");

            // A building site a quarter done, then back to realistic time (#714).
            long day = GameCalendar.MsPerDay;
            Entity site = Em.CreateEntity(typeof(Core.Zoning.UnderConstruction));
            Em.SetComponentData(site, new Core.Zoning.UnderConstruction { StartMs = Start - day, EndMs = Start + 3 * day });
            new Commands.SetConstructionSpeedCommand(ConstructionSpeed.Realistic).Apply(Em, 0);

            Assert.That(GameSetup.Current.ConstructionSpeed, Is.EqualTo(ConstructionSpeed.Realistic));
            Core.Zoning.UnderConstruction after = Em.GetComponentData<Core.Zoning.UnderConstruction>(site);
            Assert.That(after.StartMs, Is.EqualTo(Start - 50 * day));
            Assert.That(after.EndMs, Is.EqualTo(Start + 150 * day));
            Assert.That(Em.GetComponentData<RoadWorks>(road).Days, Is.EqualTo(50 * fast));
            Assert.That(new Commands.SetConstructionSpeedCommand((ConstructionSpeed)9).Validate(), Is.Not.Null);
        }

        [Test]
        public void TheConstructionSpeedIsSavedAndOlderSavesAreRealistic()
        {
            GameSetup.Current = new GameSetup { ConstructionSpeed = ConstructionSpeed.Brisk };
            var sections = new SaveSection[] { new GameSaveSection() };
            List<SaveChunk> chunks = WorldSaver.Capture(Em, sections, new List<string>());
            GameSetup.Current = new GameSetup();
            WorldSaver.Restore(Em, chunks, sections, new List<string>());
            Assert.That(GameSetup.Current.ConstructionSpeed, Is.EqualTo(ConstructionSpeed.Brisk));

            // Version 3 ended before the speed's byte and what came after it (version 5: the empty city name, one byte; version 6: the difficulty's three integers).
            int at = chunks.FindIndex(c => c.Id == sections[0].Id);
            SaveChunk game = chunks[at];
            byte[] old = new byte[game.Data.Length - 14];
            System.Array.Copy(game.Data, old, old.Length);
            var older = new List<SaveChunk>(chunks);
            older[at] = new SaveChunk(game.Id, 3, old);
            WorldSaver.Restore(Em, older, sections, new List<string>());
            Assert.That(GameSetup.Current.ConstructionSpeed, Is.EqualTo(ConstructionSpeed.Realistic));
        }

        [Test]
        public void TheDifficultyIsSavedAndOlderSavesAreUsual()
        {
            GameSetup.Current = new GameSetup { StartMoneyPercent = 50, DemandPercent = 75, UpkeepPercent = 125 };
            var sections = new SaveSection[] { new GameSaveSection() };
            List<SaveChunk> chunks = WorldSaver.Capture(Em, sections, new List<string>());
            GameSetup.Current = new GameSetup();
            WorldSaver.Restore(Em, chunks, sections, new List<string>());
            Assert.That(GameSetup.Current.StartMoneyPercent, Is.EqualTo(50));
            Assert.That(GameSetup.Current.DemandPercent, Is.EqualTo(75));
            Assert.That(GameSetup.Current.UpkeepPercent, Is.EqualTo(125));

            // Version 5 ended before the difficulty's three integers.
            int at = chunks.FindIndex(c => c.Id == sections[0].Id);
            SaveChunk game = chunks[at];
            byte[] old = new byte[game.Data.Length - 12];
            System.Array.Copy(game.Data, old, old.Length);
            var older = new List<SaveChunk>(chunks);
            older[at] = new SaveChunk(game.Id, 5, old);
            WorldSaver.Restore(Em, older, sections, new List<string>());
            Assert.That(GameSetup.Current.StartMoneyPercent, Is.EqualTo(100));
            Assert.That(GameSetup.Current.UpkeepPercent, Is.EqualTo(100));
        }

        [Test]
        public void ARoadSplitByAJunctionKeepsItsWorks()
        {
            Entity road = Street(TerraformContext.Game);
            RoadWorks works = Em.GetComponentData<RoadWorks>(road);
            RoadNetworkEditor.BuildRoad(Em, Bezier3.Line(new float3(0, 0, -100), new float3(0, 0, 100)));
            using EntityQuery q = Em.CreateEntityQuery(typeof(RoadSegment), typeof(RoadWorks));
            using NativeArray<RoadWorks> after = q.ToComponentDataArray<RoadWorks>(Allocator.Temp);
            Assert.That(after.Length, Is.EqualTo(2), "both halves of the street, not the side road built at once");
            foreach (RoadWorks w in after)
            {
                Assert.That(w.EndMs, Is.EqualTo(works.EndMs));
            }
        }

        [Test]
        public void RebuildingARoadClosesHalfOfItAtATime()
        {
            Entity road = Street(TerraformContext.ScenarioEditor, RoadPresets.LocalStreetParking);
            int driving = Lanes(road, LaneType.Driving);
            CrossSection wider = SegmentCrossSection.Read(Em, road).WithBikeLanes(RoadSide.Both, true);
            Assert.That(RoadNetworkEditor.SetCrossSection(Em, road, wider, TerraformContext.Game, out _), Is.True);
            RoadWorks works = Em.GetComponentData<RoadWorks>(road);
            Assert.That(works.Kind, Is.EqualTo(RoadWorksKind.Rebuild));
            Assert.That(works.Phased, Is.True);

            Dictionary<Entity, bool[]> closures = RoadWorksSystem.Closures(Em);
            Assert.That(closures[road], Is.Not.Null, "phased: some strips only");
            int open = Lanes(road, LaneType.Driving);
            Assert.That(open, Is.GreaterThan(0), "a lane stays open");
            Assert.That(open, Is.LessThan(driving), "and the others are closed");
            Assert.That(Lanes(road, LaneType.Construction), Is.GreaterThan(0));

            // Halfway the works move to the other half; the lanes are rebuilt.
            long half = works.StartMs + (works.Days * GameCalendar.MsPerDay + 1) / 2;
            uint version = RoadNetworkEditor.GetVersion(Em);
            Assert.That(RoadWorksSystem.Run(Em, half), Is.EqualTo(0));
            Assert.That(Em.GetComponentData<RoadWorks>(road).Phase, Is.EqualTo(1));
            Assert.That(RoadNetworkEditor.GetVersion(Em), Is.GreaterThan(version));
            Assert.That(RoadWorksSystem.Closures(Em)[road], Is.Not.EqualTo(closures[road]));

            // Changing only the speed limit takes no works.
            Entity other = RoadNetworkEditor.FindSegment(Em, float3.zero, 5f, out _);
            RoadWorksSystem.FinishAll(Em);
            CrossSection slower = SegmentCrossSection.Read(Em, other).WithSpeedLimit(30f / 3.6f);
            Assert.That(RoadNetworkEditor.SetCrossSection(Em, other, slower, TerraformContext.Game, out _), Is.True);
            Assert.That(Em.HasComponent<RoadWorks>(other), Is.False);
        }

        [Test]
        public void WorksUnderWaySurviveSaveAndLoad()
        {
            Entity road = Street(TerraformContext.Game);
            RoadWorks works = Em.GetComponentData<RoadWorks>(road);
            var sections = new SaveSection[] { new RoadSaveSection(), new RoadWorksSaveSection() };
            List<SaveChunk> chunks = WorldSaver.Capture(Em, sections, new List<string>());
            using var other = new World("Road Works Load World");
            var warnings = new List<string>();
            WorldSaver.Restore(other.EntityManager, chunks, sections, warnings);
            Assert.That(warnings, Is.Empty);
            using EntityQuery loaded = other.EntityManager.CreateEntityQuery(typeof(RoadSegment), typeof(RoadWorks));
            using NativeArray<RoadWorks> after = loaded.ToComponentDataArray<RoadWorks>(Allocator.Temp);
            Assert.That(after.Length, Is.EqualTo(1));
            Assert.That(after[0].Kind, Is.EqualTo(works.Kind));
            Assert.That(after[0].StartMs, Is.EqualTo(works.StartMs));
            Assert.That(after[0].Days, Is.EqualTo(works.Days));
            Assert.That(after[0].Phased, Is.EqualTo(works.Phased));
        }
    }
}
