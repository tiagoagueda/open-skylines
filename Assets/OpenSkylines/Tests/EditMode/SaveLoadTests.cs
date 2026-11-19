using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.Roads;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    public class SaveLoadTests
    {
        readonly List<World> m_Worlds = new List<World>();

        [SetUp]
        public void SetUp()
        {
            CommandQueue.Clear();
            GameSetup.Current = new GameSetup();
            GameSession.IsScenarioEditor = false;
            GameSession.TerraformSpent = 0;
            MapDefinition definition = MapDefinition.Create(2048f, 2048f, 8f);
            MapSession.Open(new TerrainMap(definition, new ProceduralHeightSource(ProceduralSettings.Default(3))), "Test hills");
        }

        [TearDown]
        public void TearDown()
        {
            CommandQueue.Clear();
            MapSession.Close();
            foreach (World w in m_Worlds) w.Dispose();
            m_Worlds.Clear();
            GameSetup.Current = new GameSetup();
            GameSession.TerraformSpent = 0;
        }

        /// <summary>A world with the clock and the command systems, ticked by hand.</summary>
        sealed class Sim
        {
            public World World;
            public SystemHandle Clock;
            public ApplyCommandsSystem Apply;
            public EntityManager Em => World.EntityManager;

            public void Tick()
            {
                Apply.Update();
                Clock.Update(World.Unmanaged);
            }

            public ulong CurrentTick
            {
                get
                {
                    using EntityQuery q = Em.CreateEntityQuery(typeof(SimClock));
                    return q.GetSingleton<SimClock>().Tick;
                }
            }
        }

        Sim NewSim()
        {
            var world = new World("Save test " + m_Worlds.Count);
            m_Worlds.Add(world);
            return new Sim
            {
                World = world,
                Clock = world.CreateSystem<SimClockSystem>(),
                Apply = world.CreateSystemManaged<ApplyCommandsSystem>(),
            };
        }

        /// <summary>Player actions keyed by the tick they are given on, the same for every run.</summary>
        static void PlayerActions(ulong tick)
        {
            switch (tick)
            {
                case 2:
                    CommandQueue.Enqueue(BuildRoadCommand.Straight(new float3(-300, 0, 0), new float3(300, 0, 0)));
                    break;
                case 5:
                    CommandQueue.Enqueue(BuildRoadCommand.Straight(new float3(0, 0, -300), new float3(0, 0, 300)));
                    break;
                case 9:
                    CommandQueue.Enqueue(new SetCalendarPaceCommand(CalendarPace.WeekPerHour));
                    break;
                case 14:
                    CommandQueue.Enqueue(new TerraformCommand(new TerraformBrush
                    {
                        Centre = new float2(200, 200), Radius = 40, Strength = 2, Operation = TerraformOperation.Raise,
                    }, TerraformContext.ScenarioEditor));
                    break;
                case 21:
                    CommandQueue.Enqueue(new BulldozeRoadCommand(new float3(150, 0, 0)));
                    break;
                case 26:
                    CommandQueue.Enqueue(new BuildRoadCommand(new Bezier3(
                        new float3(-200, 0, 150), new float3(-50, 0, 260), new float3(100, 0, 260), new float3(250, 0, 150))));
                    break;
            }
        }

        static void Run(Sim sim, ulong untilTick)
        {
            while (sim.CurrentTick < untilTick)
            {
                PlayerActions(sim.CurrentTick);
                sim.Tick();
            }
        }

        static byte[] ToBytes(SaveFile file)
        {
            using var stream = new MemoryStream();
            file.Write(stream);
            return stream.ToArray();
        }

        static SaveFile FromBytes(byte[] bytes) => SaveFile.Read(new MemoryStream(bytes));

        static SaveFile Capture(Sim sim)
        {
            var warnings = new List<string>();
            var file = new SaveFile { Header = new SaveHeader { Title = "Test" } };
            file.Chunks = WorldSaver.Capture(sim.Em, SaveRegistry.Sections, warnings);
            Assert.That(warnings, Is.Empty);
            return file;
        }

        [Test]
        public void TheBuiltInSectionsAreFound()
        {
            var ids = new List<string>();
            foreach (SaveSection s in SaveRegistry.Sections) ids.Add(s.Id);
            Assert.That(ids, Is.SupersetOf(new[] { "core.map", "core.clock", "core.game", "core.roads" }));
            Assert.That(ids.IndexOf("core.map"), Is.LessThan(ids.IndexOf("core.roads")), "the map is read before the networks");
        }

        [Test]
        public void SaveLoadAndRunGivesTheSameStateAsRunningOn()
        {
            const ulong saveAt = 12, end = 60;

            // The reference run: play to the end without stopping.
            Sim a = NewSim();
            Run(a, saveAt);
            byte[] saved = ToBytes(Capture(a));
            ulong hashAtSave = WorldSaver.StateHash(a.Em);
            Run(a, end);
            ulong expected = WorldSaver.StateHash(a.Em);
            int roads = Count<RoadSegment>(a.Em);
            Assert.That(roads, Is.GreaterThan(2), "the scripted actions built roads");
            Assert.That(MapSession.Current.DeltaTileCount, Is.GreaterThan(0), "and changed layer 1");

            // Load the save into a fresh world and play the same actions on.
            Sim b = NewSim();
            var warnings = new List<string>();
            SaveFile file = FromBytes(saved);
            WorldSaver.Restore(b.Em, file.Chunks, SaveRegistry.Sections, warnings);
            Assert.That(warnings, Is.Empty);
            Assert.That(b.CurrentTick, Is.EqualTo(saveAt));
            Assert.That(WorldSaver.StateHash(b.Em), Is.EqualTo(hashAtSave), "the loaded world is the saved one");

            Run(b, end);
            Assert.That(WorldSaver.StateHash(b.Em), Is.EqualTo(expected), "the loaded game went on exactly like the original");
            Assert.That(Count<RoadSegment>(b.Em), Is.EqualTo(roads));
        }

        [Test]
        public void SavingALoadedGameGivesTheSameBytes()
        {
            Sim a = NewSim();
            Run(a, 40);
            SaveFile first = Capture(a);

            Sim b = NewSim();
            WorldSaver.Restore(b.Em, FromBytes(ToBytes(first)).Chunks, SaveRegistry.Sections, new List<string>());
            SaveFile second = Capture(b);

            Assert.That(second.Chunks.Count, Is.EqualTo(first.Chunks.Count));
            for (int i = 0; i < first.Chunks.Count; i++)
            {
                Assert.That(second.Chunks[i].Id, Is.EqualTo(first.Chunks[i].Id));
                Assert.That(second.Chunks[i].Data, Is.EqualTo(first.Chunks[i].Data), first.Chunks[i].Id);
            }
        }

        [Test]
        public void ClockSeedPaceAndSetupComeBack()
        {
            Sim a = NewSim();
            GameSetup.Current.Cheats = Cheats.UnlimitedMoney;
            GameSetup.Current.Seed = 77;
            GameSetup.Current.EnabledMods = new[] { "someone.props" };
            Run(a, 20);
            GameSession.TerraformSpent = 1234.5; // after the run: building roads spends on grading
            using EntityQuery qa = a.Em.CreateEntityQuery(typeof(SimClock));
            SimClock before = qa.GetSingleton<SimClock>();
            SaveFile file = Capture(a);

            GameSetup.Current = new GameSetup();
            GameSession.TerraformSpent = 0;
            Sim b = NewSim();
            WorldSaver.Restore(b.Em, file.Chunks, SaveRegistry.Sections, new List<string>());
            using EntityQuery qb = b.Em.CreateEntityQuery(typeof(SimClock));
            SimClock after = qb.GetSingleton<SimClock>();

            Assert.That(after.Tick, Is.EqualTo(before.Tick));
            Assert.That(after.CalendarMs, Is.EqualTo(before.CalendarMs));
            Assert.That(after.PreviousCalendarMs, Is.EqualTo(before.PreviousCalendarMs));
            Assert.That(after.Pace, Is.EqualTo(CalendarPace.WeekPerHour));
            Assert.That(after.WorldSeed, Is.EqualTo(before.WorldSeed));
            // The random streams are derived from the seed and the tick, so they continue unchanged.
            Assert.That(SimRandom.ForTick(after.WorldSeed, 5, after.Tick).NextUInt(),
                Is.EqualTo(SimRandom.ForTick(before.WorldSeed, 5, before.Tick).NextUInt()));
            Assert.That(GameSetup.Current.Cheats, Is.EqualTo(Cheats.UnlimitedMoney));
            Assert.That(GameSetup.Current.Seed, Is.EqualTo(77u));
            Assert.That(GameSetup.Current.EnabledMods, Is.EqualTo(new[] { "someone.props" }));
            Assert.That(GameSession.TerraformSpent, Is.EqualTo(1234.5));
        }

        [Test]
        public void RoadReferencesSurviveALoad()
        {
            Sim a = NewSim();
            Run(a, 10);
            SaveFile file = Capture(a);
            Sim b = NewSim();
            WorldSaver.Restore(b.Em, file.Chunks, SaveRegistry.Sections, new List<string>());

            using EntityQuery q = b.Em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> segments = q.ToEntityArray(Allocator.Temp);
            Assert.That(segments.Length, Is.GreaterThan(0));
            foreach (Entity s in segments)
            {
                RoadSegment seg = b.Em.GetComponentData<RoadSegment>(s);
                Assert.That(b.Em.HasComponent<RoadNode>(seg.Start) && b.Em.HasComponent<RoadNode>(seg.End));
                Assert.That(math.distance(b.Em.GetComponentData<RoadNode>(seg.Start).Position, seg.Curve.A), Is.LessThan(0.01f));
                bool listed = false;
                foreach (NodeSegment ns in b.Em.GetBuffer<NodeSegment>(seg.Start)) listed |= ns.Segment == s;
                Assert.That(listed, "the start node lists the segment");
            }
        }

        [Test]
        public void LayerOneIsSavedAsADeltaAndLayerZeroIsReferenced()
        {
            Sim a = NewSim();
            Run(a, 16);
            float2 p = new float2(200, 200);
            float raised = MapSession.Current.HeightAt(p);
            float original = MapSession.Current.BaseHeightAt(p);
            Assert.That(raised - original, Is.GreaterThan(0.5f));
            SaveFile file = Capture(a);
            int mapBytes = file.Find("core.map").Data.Length;
            Assert.That(mapBytes, Is.LessThan(MapSession.Current.DeltaTileCount * 256 * 256 * 4 + 8192),
                "only the edited layer 1 tiles and a reference to layer 0");

            // Open the map again from the save alone: same ground.
            MapSession.Close();
            Sim b = NewSim();
            WorldSaver.Restore(b.Em, file.Chunks, SaveRegistry.Sections, new List<string>());
            Assert.That(MapSession.HasMap);
            Assert.That(MapSession.Current.HeightAt(p), Is.EqualTo(raised).Within(1e-4f));
            Assert.That(MapSession.Current.BaseHeightAt(p), Is.EqualTo(original).Within(1e-4f));
        }

        [Test]
        public void AMissingTileMapIsReportedAndAMovedOneIsFound()
        {
            string root = Path.Combine(Path.GetTempPath(), "os-save-map-" + System.Guid.NewGuid().ToString("N"));
            try
            {
                string folder = Path.Combine(root, "Flatland");
                MapDefinition definition = MapDefinition.Create(512f, 512f, 8f);
                MapStorage.WriteTiles(folder, "Flatland", definition, new FlatHeightSource(12f));
                MapSession.Open(MapStorage.Load(folder, out string name), name, folder);
                Sim a = NewSim();
                Run(a, 3);
                SaveFile file = Capture(a);

                var errors = new List<string>();
                Assert.That(MapSaveSection.Resolve(file, errors)?.Folder, Is.EqualTo(folder));

                Directory.Delete(folder, true);
                Assert.That(MapSaveSection.Resolve(file, errors), Is.Null);
                StringAssert.Contains("Flatland", string.Join(" ", errors));
            }
            finally
            {
                MapSession.Close();
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        [Test]
        public void TheFileRoundTripsAndDamageIsCaught()
        {
            var file = new SaveFile
            {
                Header = new SaveHeader { Title = "Lisboa", MapName = "Lisbon", Tick = 99, CalendarMs = 123456, ModSet = "core.rules 1.0.0", RulesetId = "core.rules/default" },
            };
            file.Chunks.Add(new SaveChunk("a.one", 3, new byte[] { 1, 2, 3 }));
            file.Chunks.Add(new SaveChunk("b.two", 1, new byte[1000]));
            byte[] bytes = ToBytes(file);

            SaveFile back = FromBytes(bytes);
            Assert.That(back.Header.Title, Is.EqualTo("Lisboa"));
            Assert.That(back.Header.Tick, Is.EqualTo(99ul));
            Assert.That(back.Header.RulesetId, Is.EqualTo("core.rules/default"));
            Assert.That(back.Find("a.one").Version, Is.EqualTo(3));
            Assert.That(back.ContentHash(), Is.EqualTo(file.ContentHash()));

            string path = Path.Combine(Path.GetTempPath(), "os-header-test" + SaveFile.Extension);
            try
            {
                file.WriteFile(path);
                Assert.That(SaveFile.ReadHeader(path, out int format).MapName, Is.EqualTo("Lisbon"));
                Assert.That(format, Is.EqualTo(SaveFile.CurrentFormatVersion));
            }
            finally
            {
                File.Delete(path);
            }

            Assert.Throws<InvalidDataException>(() => FromBytes(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }));
            byte[] cut = new byte[bytes.Length - 20];
            System.Array.Copy(bytes, cut, cut.Length);
            Assert.Throws<InvalidDataException>(() => FromBytes(cut));
        }

        sealed class Counter : SaveSection
        {
            public int Value;
            public int Layout = 2;
            public override string Id => "test.counter";
            public override int Version => Layout;

            public override void Write(SaveWriter w)
            {
                if (Layout == 1) w.Out.Write((short)Value);
                else w.Out.Write(Value);
            }

            public override void Read(SaveReader r) => Value = r.Version == 1 ? r.In.ReadInt16() : r.In.ReadInt32();
            public override void ReadMissing(SaveReader r) => Value = -1;
        }

        [Test]
        public void SectionsAreMigratedOrReadTheirOldLayout()
        {
            Sim a = NewSim();
            var old = new Counter { Value = 300, Layout = 1 };
            List<SaveChunk> chunks = WorldSaver.Capture(a.Em, new SaveSection[] { old }, new List<string>());

            // Without a step, the section reads version 1 itself.
            var current = new Counter();
            WorldSaver.Restore(NewSim().Em, chunks, new SaveSection[] { current }, new List<string>());
            Assert.That(current.Value, Is.EqualTo(300));

            // With a step, the bytes are upgraded first and the section sees version 2.
            using (SaveMigrations.RegisterSection("test.counter", 1, bytes =>
                   {
                       int v = System.BitConverter.ToInt16(bytes, 0) * 2;
                       return System.BitConverter.GetBytes(v);
                   }))
            {
                current = new Counter();
                WorldSaver.Restore(NewSim().Em, chunks, new SaveSection[] { current }, new List<string>());
                Assert.That(current.Value, Is.EqualTo(600));
            }

            // A save without the section: the section starts fresh.
            current = new Counter();
            WorldSaver.Restore(NewSim().Em, new List<SaveChunk>(), new SaveSection[] { current }, new List<string>());
            Assert.That(current.Value, Is.EqualTo(-1));

            // A section newer than the game is refused, and nothing is touched.
            var newer = new List<SaveChunk> { new SaveChunk("test.counter", 9, new byte[4]) };
            Assert.Throws<InvalidDataException>(() => WorldSaver.Restore(NewSim().Em, newer, new SaveSection[] { new Counter() }, new List<string>()));

            // Data for a section this game does not have is left out with a warning.
            var warnings = new List<string>();
            WorldSaver.Restore(NewSim().Em, chunks, new SaveSection[0], warnings);
            Assert.That(warnings.Count, Is.EqualTo(1));
        }

        [Test]
        public void FileFormatsAreUpgradedStepByStep()
        {
            var file = new SaveFile { FormatVersion = SaveFile.CurrentFormatVersion - 1 };
            file.Chunks.Add(new SaveChunk("old.name", 1, new byte[] { 7 }));
            using (SaveMigrations.RegisterFile(SaveFile.CurrentFormatVersion - 1, f => f.Find("old.name").Id = "new.name"))
            {
                SaveMigrations.UpgradeFile(file);
            }

            Assert.That(file.FormatVersion, Is.EqualTo(SaveFile.CurrentFormatVersion));
            Assert.That(file.Find("new.name"), Is.Not.Null);

            var future = new SaveFile { FormatVersion = SaveFile.CurrentFormatVersion + 1 };
            Assert.Throws<InvalidDataException>(() => SaveMigrations.UpgradeFile(future));
        }

        [Test]
        public void AnEntityNoSectionOwnsIsDroppedWithAWarning()
        {
            Sim a = NewSim();
            Run(a, 4);
            Entity stray = a.Em.CreateEntity(typeof(RoadSegment));
            a.Em.SetComponentData(a.Em.CreateEntity(typeof(RoadSegment)), new RoadSegment { Start = a.Em.CreateEntity() });
            var warnings = new List<string>();
            WorldSaver.Capture(a.Em, SaveRegistry.Sections, warnings);
            Assert.That(warnings.Count, Is.EqualTo(1), "the reference to an unowned entity");
            Assert.That(a.Em.HasComponent<PersistentId>(stray), "owned entities without an id get one");
        }

        static int Count<T>(EntityManager em) where T : unmanaged, IComponentData
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(T));
            return q.CalculateEntityCount();
        }
    }
}
