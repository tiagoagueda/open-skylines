using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Commands.Net;
using OpenSkylines.Core;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.Multiplayer;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Sky;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using OpenSkylines.Simulation.Utilities;
using OpenSkylines.Simulation.Zoning;
using Unity.Core;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// A joined machine must save every section exactly as the machine it joined
    /// (#373, #372). A city runs to a tick and is captured with
    /// <see cref="MultiplayerSnapshots"/>; the original (A) runs on alone and every
    /// save section's bytes are recorded each tick; A is then thrown away (as on
    /// another machine), the session statics are reset as a load resets them, and a
    /// fresh world (B) loads the snapshot and runs the same ticks, compared section
    /// by section. The report lists, tick by tick, the sections that differ and
    /// where. A second pass runs everything again and dumps, at the first
    /// differing tick, every field of the systems and static sessions of the
    /// first differing section's namespace, in both worlds.
    ///
    /// <para>Every game system runs (those of the simulation, command and
    /// scripting assemblies), or with <c>everySystem</c> false a small set:
    /// commands, lanes, traffic, transport, weather and utilities.</para>
    /// </summary>
    public class SnapshotDeterminismTests
    {
        public enum Scene
        {
            EmptyMap,
            City,
            CityWithUtilities,

            /// <summary>
            /// The demo town of <c>-osdemo -oszoningdemo -ospropdemo</c> (Presentation/Debugging/DevCommandLine.cs):
            /// its road grid, planned, zoned and built up, the props along its street and the traffic demo grid
            /// with 600 trips beside it. Needs the game's content.
            /// </summary>
            DemoTown,

            /// <summary>
            /// <see cref="CityWithUtilities"/> fed by a feeder too small for it (issue #538): a rolling blackout,
            /// whose shed buildings must be the same after a load (they followed the ECS's chunk order).
            /// </summary>
            CityWithShortage,

            /// <summary>
            /// <see cref="City"/> with a VEI 3 eruption under way across the load (issues #536, #537): the clock is
            /// moved on to the eruption before the snapshot, and a calendar hour (the volcano's step) turns after it.
            /// </summary>
            Eruption,
        }

        static bool HasUtilities(Scene scene) => scene == Scene.CityWithUtilities || scene == Scene.CityWithShortage;

        // The run's shape, set by each case: the snapshot's tick, the last tick, and every how many ticks the sections are compared.
        ulong SnapshotTick = 290;
        ulong End = 590;
        ulong Stride = 1;
        const int Player = 0;

        readonly List<World> m_Worlds = new List<World>();
        readonly List<string> m_Logged = new List<string>();
        bool m_IgnoreFailing;

        [SetUp]
        public void SetUp()
        {
            // One fixture object runs every case: the run's shape back to the short cases'.
            SnapshotTick = 290;
            End = 590;
            Stride = 1;
            m_IgnoreFailing = LogAssert.ignoreFailingMessages;
            Application.logMessageReceived += OnLog;
            MultiplayerSnapshots.CaptureFile = null;
            MultiplayerSnapshots.OpenFile = null;
            MultiplayerSnapshots.PendingCommands = null;
            ResetSession();
            GameSetup.Current = new GameSetup();
            OpenMap();
            TransportRules.Current = null;
            UtilityRules.Current = null;
        }

        [TearDown]
        public void TearDown()
        {
            Application.logMessageReceived -= OnLog;
            LogAssert.ignoreFailingMessages = m_IgnoreFailing;
            foreach (World w in m_Worlds)
            {
                if (w.IsCreated) w.Dispose();
            }

            m_Worlds.Clear();
            ResetSession();
            MapSession.Close();
            GameSetup.Current = new GameSetup();
            TransportRules.Current = null;
            SanitationSession.Reset();
        }

        void OnLog(string message, string stack, LogType type)
        {
            if ((type == LogType.Exception || type == LogType.Error) && m_Logged.Count < 400)
            {
                string first = (stack ?? "").Split('\n').FirstOrDefault(l => l.Contains("OpenSkylines")) ?? "";
                m_Logged.Add(message.Split('\n')[0] + " @ " + first.Trim());
            }
        }

        /// <summary>The test map, opened afresh, as a new game and a load (GameFlow.Restore) open theirs: nothing of another world's run stays on it.</summary>
        static void OpenMap()
        {
            MapDefinition definition = MapDefinition.Create(2048f, 2048f, 8f);
            MapSession.Open(new TerrainMap(definition, new ProceduralHeightSource(ProceduralSettings.Default(3))), "Test hills");
        }

        /// <summary>What GameFlow resets before it restores a save (and leaving a city tears down), so B starts as a joining machine does.</summary>
        static void ResetSession()
        {
            CommandQueue.Clear();
            NotificationFeed.Clear();
            GameSession.IsScenarioEditor = false;
            GameSession.TerraformSpent = 0;
            Core.Rules.ScenarioDraft.Current = null;
            Core.Economy.EconomySession.Reset();
            Core.People.CityMarkets.Reset();
            Core.Territory.NeighbourSession.Clear();
            Core.Politics.NationalAssets.Reset();
            UtilityStatus.Clear(); // as GameFlow: the last solve was another world's (#445)
            PoliticsSession.Reset();
            GovernanceSession.EndGame();
            PlotService.Clear();
        }

        // ---------------------------------------------------------------- worlds

        sealed class Sim
        {
            public World World;
            public ComponentSystemGroup Group;     // every system: the simulation group, one tick per update
            public Action Step;                    // or the small set, by hand
            public double Elapsed;
            public EntityManager Em => World.EntityManager;

            public void Tick()
            {
                RoadWorksSystem.FinishAll(Em); // roads open as they are built, for the traffic on them
                Elapsed += SimConstants.TickSeconds;
                World.SetTime(new TimeData(Elapsed, SimConstants.TickSeconds));
                if (Group != null) Group.Update();
                else Step();
            }

            public ulong CurrentTick
            {
                get
                {
                    using EntityQuery q = Em.CreateEntityQuery(typeof(SimClock));
                    return q.IsEmpty ? 0 : q.GetSingleton<SimClock>().Tick;
                }
            }
        }

        static readonly string[] GameAssemblies = { "OpenSkylines.Simulation", "OpenSkylines.Commands", "OpenSkylines.Scripting" };

        Sim NewSim(string name, bool everySystem)
        {
            var world = new World("Snapshot determinism " + name);
            m_Worlds.Add(world);
            var sim = new Sim { World = world };
            if (everySystem)
            {
                List<Type> systems = DefaultWorldInitialization.GetAllSystems(WorldSystemFilterFlags.Default)
                    .Where(t => GameAssemblies.Contains(t.Assembly.GetName().Name)).ToList();
                DefaultWorldInitialization.AddSystemsToRootLevelSystemGroups(world, systems);
                SimulationTickGroup tickGroup = world.GetExistingSystemManaged<SimulationTickGroup>();
                tickGroup.RateManager = null; // one tick per update of the group
                sim.Group = world.GetExistingSystemManaged<SimulationSystemGroup>();
                world.GetExistingSystemManaged<SimulationSystemGroup>().SortSystems();
            }
            else
            {
                SystemHandle clock = world.CreateSystem<SimClockSystem>();
                var apply = world.CreateSystemManaged<ApplyCommandsSystem>();
                var lanes = world.CreateSystemManaged<LaneNetworkSystem>();
                var traffic = world.CreateSystemManaged<TrafficSystem>();
                var transport = world.CreateSystemManaged<TransportSystem>();
                var weather = world.CreateSystemManaged<WeatherSystem>();
                var utilities = world.CreateSystemManaged<UtilitySystem>();
                var concessions = world.CreateSystemManaged<UtilityConcessionSystem>();
                sim.Step = () =>
                {
                    apply.Update();
                    lanes.Update();
                    traffic.Update();
                    transport.Update();
                    weather.Update();
                    utilities.Update();
                    concessions.Update();
                    clock.Update(world.Unmanaged);
                };
            }

            // The clock, as a new game has it (its system makes one in the small set).
            using (EntityQuery q = world.EntityManager.CreateEntityQuery(typeof(SimClock)))
            {
                if (q.IsEmpty)
                {
                    Entity c = world.EntityManager.CreateEntity(typeof(SimClock));
                    world.EntityManager.SetComponentData(c, SimClock.Create(SimClockSystem.DefaultWorldSeed, Core.Calendar.GameCalendar.DefaultStartMs));
                }
            }

            return sim;
        }

        // ---------------------------------------------------------------- the city

        static void FromTurn(ISimCommand command) => CommandQueue.Enqueue(CommandCodec.Decode(CommandCodec.Encode(command)), Player);

        static void Turns(ulong tick, Scene scene)
        {
            if (scene == Scene.EmptyMap)
            {
                return;
            }

            switch (tick)
            {
                case 2:
                    FromTurn(BuildRoadCommand.Straight(new float3(-400, 0, 0), new float3(400, 0, 0)));
                    FromTurn(BuildRoadCommand.Straight(new float3(-400, 0, 200), new float3(400, 0, 200)));
                    break;
                case 3:
                    FromTurn(BuildRoadCommand.Straight(new float3(-200, 0, -100), new float3(-200, 0, 300)));
                    FromTurn(BuildRoadCommand.Straight(new float3(200, 0, -100), new float3(200, 0, 300)));
                    break;
                case 4:
                    FromTurn(new AddStubHomesAndJobsCommand(120, 60));
                    break;
                case 5:
                    FromTurn(new SettleHouseholdsCommand(20));
                    break;
                case 6 when HasUtilities(scene):
                    // Cables and mains under the streets, fed from a grid connection and a bulk water connection in the west.
                    foreach (float3 p in new[]
                             {
                                 new float3(-300, 0, 0), new float3(0, 0, 0), new float3(300, 0, 0),
                                 new float3(-300, 0, 200), new float3(0, 0, 200), new float3(300, 0, 200),
                                 new float3(-200, 0, 100), new float3(200, 0, 100),
                             })
                    {
                        FromTurn(new LayRoadUtilityCommand(p, UtilityKind.Power, 4));
                        FromTurn(new LayRoadUtilityCommand(p, UtilityKind.Water, 150));
                    }

                    break;
                case 7 when HasUtilities(scene):
                    Send(new PlaceUtilityFacilityCommand("power.transformer", new float3(-410, 0, -10), 0f, editor: true));
                    // The shortage: a feeder of 20 kW for a few hundred homes, so some are shed in turn.
                    Send(new PlaceUtilityFacilityCommand("power.grid_mv", new float3(-600, 0, -100), 0f, editor: true,
                        capacityOverride: scene == Scene.CityWithShortage ? 20_000 : 0));
                    Send(new PlaceUtilityFacilityCommand("water.bulk_connection", new float3(-600, 0, 200), 0f, editor: true));
                    break;
                case 8 when HasUtilities(scene):
                    Send(new BuildUtilityLineCommand("power.mv_overhead", new float3(-600, 0, -100), new float3(-411.2f, 0, -10), editor: true));
                    Send(new BuildUtilityLineCommand("water.pipe_300", new float3(-600, 0, 200), new float3(-400, 0, 200), editor: true));
                    Send(new PlaceUtilityFacilityCommand("demand.homes", new float3(0, 0, 100), 0f, editor: true));
                    Send(new PlaceUtilityFacilityCommand("demand.homes", new float3(-300, 0, 100), 0f, editor: true));
                    if (scene == Scene.CityWithShortage)
                    {
                        // The two blocks above stand 100 m from the streets' cables, out of a building's 80 m reach, so they are
                        // never on the grid: these four stand beside the cabled streets and are what the feeder is short for.
                        foreach (float3 p in new[] { new float3(-100, 0, 40), new float3(100, 0, 40), new float3(-100, 0, 160), new float3(100, 0, 160) })
                        {
                            Send(new PlaceUtilityFacilityCommand("demand.homes", p, 0f, editor: true));
                        }
                    }

                    break;
            }

            // The shortage scene's utilities go straight in, as the scenario editor would place them: through the wire the
            // rules-only fields (the editor flag and the feeder's capacity override, issue #499) would be dropped.
            void Send(ISimCommand command)
            {
                if (scene == Scene.CityWithShortage) CommandQueue.Enqueue(command, Player);
                else FromTurn(command);
            }

            if (tick >= 9 && tick % 40 == 9)
            {
                FromTurn(new AddRandomTripsCommand(60));
            }
        }

        static void Step(Sim sim, Scene scene)
        {
            if (scene == Scene.DemoTown) DemoTurns(sim);
            else if (scene == Scene.Eruption) EruptionTurns(sim);
            else Turns(sim.CurrentTick, scene);
            sim.Tick();
            if (scene == Scene.CityWithShortage) NoteShortage();
        }

        /// <summary>The calendar hour the eruption scene's clock is moved on to turn at this tick, after the snapshot.</summary>
        const ulong EruptionHourTick = 390;

        /// <summary>
        /// The eruption scene (<see cref="Scene.Eruption"/>): the small city, a VEI 3 eruption set off at tick 10 away
        /// from it, and at tick 12 the clock moved on (in A only: before the snapshot) past the days of unrest to two
        /// hours into the eruption, so that a calendar hour turns at <see cref="EruptionHourTick"/>.
        /// </summary>
        static void EruptionTurns(Sim sim)
        {
            ulong tick = sim.CurrentTick;
            Turns(tick, Scene.City);
            if (tick == 10)
            {
                CommandQueue.Enqueue(new TriggerDisasterCommand(Core.Disasters.DisasterIds.Volcano, Core.Disasters.VolcanoScale.SeverityOf(3),
                    new float2(650f, -650f)) { Scripted = true }, Player);
            }
            else if (tick == 12)
            {
                Core.Disasters.Disaster eruption = Simulation.Disasters.VolcanoSession.Active().FirstOrDefault();
                Assert.That(eruption, Is.Not.Null, "The eruption was not set off.");
                using EntityQuery q = sim.Em.CreateEntityQuery(typeof(SimClock));
                Entity e = q.GetSingletonEntity();
                SimClock clock = sim.Em.GetComponentData<SimClock>(e);
                long hour = Core.Calendar.GameCalendar.MsPerHour;
                long turn = (eruption.ImpactMs / hour + 3) * hour;
                clock.PreviousCalendarMs = clock.CalendarMs;
                clock.CalendarMs = turn - (long)(EruptionHourTick - 12) * clock.CalendarMsPerTick;
                sim.Em.SetComponentData(e, clock);
            }
        }

        /// <summary>
        /// The demo switches' commands, tick by tick, as DevCommandLine queues them a few frames apart
        /// (its coroutines read the default world; here the world being built).
        /// </summary>
        static void DemoTurns(Sim sim)
        {
            ulong tick = sim.CurrentTick;
            float3 centre = new float3(0f, MapSession.HasMap ? MapSession.GroundHeight(0f, 0f) : 0f, 0f);
            switch (tick)
            {
                case 2:
                    Presentation.Debugging.DevCommandLine.EnqueueDemoTown(centre);
                    break;
                case 4:
                {
                    void Plan(float2 offset, float radius, Core.Terrain.Layers.LandUse use) =>
                        CommandQueue.Enqueue(new ChangeLandUsePlanCommand(centre.xz + offset, radius, use, Core.Zoning.PlanAuthority.ScenarioEditor, inScenarioEditor: true));
                    void Zone(float2 offset, float radius, string id) => CommandQueue.Enqueue(new PaintZoneCommand(centre.xz + offset, radius, id));
                    Plan(float2.zero, 600f, Core.Terrain.Layers.LandUse.Residential);
                    Plan(new float2(240f, 0f), 160f, Core.Terrain.Layers.LandUse.Commercial);
                    Plan(new float2(0f, -260f), 150f, Core.Terrain.Layers.LandUse.IndustrialLight);
                    Zone(new float2(-250f, 0f), 200f, "residential_low");
                    Zone(new float2(0f, 250f), 180f, "residential_medium");
                    Zone(new float2(60f, 180f), 70f, "residential_high");
                    Zone(new float2(240f, 0f), 160f, "commercial");
                    Zone(new float2(0f, -260f), 150f, "industrial_light");
                    Zone(float2.zero, 130f, "mixed_centre");
                    break;
                }

                case 6:
                {
                    var layout = PlotService.Get(sim.Em, MapSession.Current);
                    if (layout != null)
                    {
                        for (int i = PlotService.OccupiedCount; i < layout.Plots.Count; i++)
                        {
                            CommandQueue.Enqueue(new PlaceBuildingCommand(layout.Plots[i].Area.Centre));
                        }
                    }

                    break;
                }

                case 7:
                    CommandQueue.Enqueue(new AdvanceConstructionCommand(730));
                    break;
                case 8:
                    // The props along the street and the traffic demo grid with 600 trips (-ospropdemo).
                    typeof(Presentation.Debugging.DevCommandLine)
                        .GetMethod("PropDemo", BindingFlags.NonPublic | BindingFlags.Static)
                        .Invoke(null, new object[] { centre });
                    break;
            }
        }

        // ---------------------------------------------------------------- the test

        [TestCase(Scene.EmptyMap, true, TestName = "EverySection_EmptyMap_EverySystem")]
        [TestCase(Scene.City, true, TestName = "EverySection_City_EverySystem")]
        [TestCase(Scene.CityWithUtilities, true, TestName = "EverySection_CityWithUtilities_EverySystem")]
        [TestCase(Scene.CityWithUtilities, false, TestName = "EverySection_CityWithUtilities_SmallSet")]
        [Timeout(TestTimeouts.Slow)]
        public void EverySectionGoesOnAlikeAfterASnapshot(Scene scene, bool everySystem) => Run(scene, everySystem);

        /// <summary>
        /// A rolling blackout across a load (issue #538): which buildings are shed followed the ECS's chunk order and
        /// entity indices, which a load changes. Long enough for the scheduled solve after the load's repeat of the last.
        /// </summary>
        [TestCase(true, TestName = "EverySection_CityWithShortage_EverySystem")]
        [TestCase(false, TestName = "EverySection_CityWithShortage_SmallSet")]
        public void AShortageGoesOnAlikeAfterASnapshot(bool everySystem)
        {
            End = SnapshotTick + 900;
            Stride = 10;
            UtilityStatus.Shed = 0;
            s_ShedSeen = 0;
            s_PowerSeen = default;
            Run(Scene.CityWithShortage, everySystem);
            // Some buildings were shed at some solve of the run (A's or B's), or the case tests nothing. Not only at the end:
            // with every system on, the last solve need not be in a shortage. The power totals say why, when none was.
            UtilityTotals p = s_PowerSeen;
            Assert.That(s_ShedSeen, Is.GreaterThan(0),
                $"No rolling blackout in the shortage scene: at the busiest solve {p.Consumers} consumers, {p.NotConnected} not connected, " +
                $"{p.Ok} powered, {p.Demand} W asked of {p.Capacity} W available, {p.Served} W served; {UtilityStatus.Tripped} tripped.");
        }

        // The shortage scene's rolling blackout as seen over the run: the most buildings shed at a solve, and the power totals of the solve that asked most.
        static int s_ShedSeen;
        static UtilityTotals s_PowerSeen;

        static void NoteShortage()
        {
            s_ShedSeen = Math.Max(s_ShedSeen, UtilityStatus.Shed);
            if (UtilityStatus.Power.Demand >= s_PowerSeen.Demand) s_PowerSeen = UtilityStatus.Power;
        }

        /// <summary>
        /// An eruption across a load (issues #536, #537): the airports shut by ash and the disaster site are saved, and
        /// the volcano's hourly step after the load goes on as the original's.
        /// </summary>
        [Test]
        [Timeout(TestTimeouts.Slow)]
        public void AnEruptionGoesOnAlikeAfterASnapshot() => Run(Scene.Eruption, everySystem: true);

        /// <summary>
        /// The smoke test's shape: the game's own packages and ruleset loaded (the economy's goods and rules
        /// as in a real game), a join at tick 837 and 4200 ticks after it, past the first calendar hour (the
        /// economy's first hourly step; 4500 ticks an hour at a day an hour). Compared every 30 ticks, as
        /// the session hashes, and at every tick of the hour's turn.
        /// </summary>
        [TestCase(Scene.EmptyMap, TestName = "EverySection_EmptyMap_RealContent_PastTheFirstHour")]
        [TestCase(Scene.City, TestName = "EverySection_City_RealContent_PastTheFirstHour")]
        [Timeout(TestTimeouts.Slow)]
        public void EverySectionGoesOnAlikeWithTheGamesContent(Scene scene)
        {
            SnapshotTick = 837;
            End = 837 + 4200;
            Stride = 30;
            var errors = new List<string>();
            try
            {
                Assert.That(Scripting.GameContent.StartGame(null, null, null, errors), Is.True, string.Join("; ", errors));
                Run(scene, everySystem: true);
            }
            finally
            {
                Scripting.Rules.Clear();
                Core.Economy.EconomySession.Prepare(null, null);
            }
        }

        /// <summary>
        /// Two runs of the same city from scratch in one process make the same snapshot, byte for byte (#445):
        /// nothing static carries over from one world to the next (the last utility solve did: billing, costs,
        /// firms and growth read the previous world's until the new one solved). A load runs between the two,
        /// as when the determinism check runs its second pass. On a difference, the sections that differ are named.
        /// </summary>
        [TestCase(Scene.City, TestName = "TwoFreshRuns_City")]
        [TestCase(Scene.CityWithUtilities, TestName = "TwoFreshRuns_CityWithUtilities")]
        [Timeout(TestTimeouts.Slow)]
        public void TwoFreshRunsMakeTheSameSnapshot(Scene scene)
        {
            LogAssert.ignoreFailingMessages = true;
            byte[] first = RunOriginal(scene, true, out Dictionary<ulong, Dictionary<string, byte[]>> ranOn, null, null);
            RunLoaded(scene, true, first, ranOn, new StringBuilder(), null, null);
            byte[] second = RunOriginal(scene, true, out _, null, null);
            if (first.SequenceEqual(second)) return;

            var errors = new List<string>();
            Assert.That(MultiplayerSnapshots.TryRead(first, out SaveFile a, errors), Is.True, string.Join(" ", errors));
            Assert.That(MultiplayerSnapshots.TryRead(second, out SaveFile b, errors), Is.True, string.Join(" ", errors));
            List<string> differ = a.Chunks.Select(c => c.Id).Union(b.Chunks.Select(c => c.Id))
                .Where(id => !(a.Find(id)?.Data is byte[] x && b.Find(id)?.Data is byte[] y && x.SequenceEqual(y)))
                .ToList();
            Assert.Fail("The second run from scratch made another snapshot; sections that differ: " + string.Join(", ", differ));
        }

        /// <summary>Whether the sections are compared at a tick: every <see cref="Stride"/>th, and every tick around the calendar hours.</summary>
        bool Compared(ulong tick) =>
            Stride <= 1 || tick == SnapshotTick || tick == End || tick % Stride == 0 || tick < SnapshotTick + 30 || (tick % 4500 >= 4490 || tick % 4500 <= 10);

        /// <summary>
        /// The demo town of the smoke test (<see cref="Scene.DemoTown"/>), with the game's content, joined while
        /// it is still being set up (tick 60) and once it runs (tick 600); every section compared for 300 ticks.
        /// </summary>
        [TestCase(60UL, TestName = "EverySection_DemoTown_JoinedAt60")]
        [TestCase(600UL, TestName = "EverySection_DemoTown_JoinedAt600")]
        [Timeout(TestTimeouts.Slow)]
        public void TheDemoTownGoesOnAlikeAfterASnapshot(ulong joinAt)
        {
            SnapshotTick = joinAt;
            End = joinAt + 300;
            Stride = 5;
            var errors = new List<string>();
            try
            {
                Assert.That(Scripting.GameContent.StartGame(null, null, null, errors), Is.True, string.Join("; ", errors));
                Run(Scene.DemoTown, everySystem: true);
            }
            finally
            {
                Scripting.Rules.Clear();
                Core.Economy.EconomySession.Prepare(null, null);
            }
        }

        void Run(Scene scene, bool everySystem)
        {
            // Systems may log errors in a bare world (no ruleset, no packages): they are reported, not failures.
            LogAssert.ignoreFailingMessages = true;
            var report = new StringBuilder();

            // Pass 1: A runs on and is recorded, then B loads and is compared.
            byte[] snapshot = RunOriginal(scene, everySystem, out Dictionary<ulong, Dictionary<string, byte[]>> ranOn, null, null);
            report.AppendLine($"{scene}, {(everySystem ? "every system" : "the small set")}: snapshot at tick {SnapshotTick}, {snapshot.Length} bytes; " +
                              $"{SaveRegistry.Sections.Count} sections.");
            AppendLogs(report, "while A ran");

            List<(ulong tick, List<string> sections)> differing = RunLoaded(scene, everySystem, snapshot, ranOn, report, null, null);
            AppendLogs(report, "while B ran");

            // Logged now as well, so pass 2 failing cannot lose what pass 1 found.
            Debug.Log("Snapshot determinism, pass 1:\n" + report);

            if (differing.Count > 0)
            {
                // Pass 2: everything again, dumping the first differing section's systems and sessions around the first differing tick.
                (ulong first, List<string> sections) = differing[0];
                SaveSection section = SaveRegistry.Sections.First(s => s.Id == sections[0]);
                string ns = section.GetType().Namespace;
                var ticks = new HashSet<ulong> { first - Stride, first - 1, first, first + 1 };
                ticks.RemoveWhere(t => t < SnapshotTick);
                report.AppendLine($"Pass 2: dumping the systems and static sessions of {ns} (and {CoreNamespace(ns)}) at ticks {string.Join(", ", ticks.OrderBy(t => t))}, " +
                                  $"for '{section.Id}' ({section.GetType().Name}).");
                var dumpsA = new Dictionary<ulong, List<(string, string)>>();
                byte[] again = RunOriginal(scene, everySystem, out Dictionary<ulong, Dictionary<string, byte[]>> ranOnAgain, ticks, (t, s) => dumpsA[t] = DumpNamespace(s, ns));
                if (!again.SequenceEqual(snapshot))
                {
                    report.AppendLine("   NOTE: the second run of A made another snapshot than the first: the run from scratch is not deterministic either.");
                }

                var dumpsB = new Dictionary<ulong, List<(string, string)>>();
                RunLoaded(scene, everySystem, again, ranOnAgain, new StringBuilder(), ticks, (t, s) => dumpsB[t] = DumpNamespace(s, ns));
                foreach (ulong t in ticks.OrderBy(t => t))
                {
                    if (!dumpsA.TryGetValue(t, out var da) || !dumpsB.TryGetValue(t, out var db)) continue;
                    List<string> diffs = Differences(da, db, out List<string> orderOnly);
                    report.AppendLine($"   at clock tick {t}: {diffs.Count} fields differ (A | B){(orderOnly.Count > 0 ? $", {orderOnly.Count} only in order" : "")}:");
                    foreach (string d in diffs.Take(40)) report.AppendLine("     " + d);
                }
            }

            string text = report.ToString();
            Debug.Log("Snapshot determinism:\n" + text);
            Assert.That(differing, Is.Empty, text);
        }

        /// <summary>Runs A from a new game to the snapshot (returned) and on to the end, recording every section each tick; then throws A away.</summary>
        byte[] RunOriginal(Scene scene, bool everySystem, out Dictionary<ulong, Dictionary<string, byte[]>> recorded, HashSet<ulong> dumpAt,
            Action<ulong, Sim> dump)
        {
            ResetSession();
            OpenMap();
            Sim a = NewSim("A", everySystem);
            while (a.CurrentTick < SnapshotTick)
            {
                Step(a, scene);
            }

            Assert.That(MultiplayerSnapshots.TryCapture(a.Em, out byte[] snapshot, out string notReady), Is.True, notReady);
            recorded = new Dictionary<ulong, Dictionary<string, byte[]>>();
            while (true)
            {
                ulong tick = a.CurrentTick;
                if (Compared(tick)) recorded[tick] = Sections(a);
                if (dumpAt != null && dumpAt.Contains(tick)) dump(tick, a);
                if (tick >= End) break;
                Step(a, scene);
            }

            Dispose(a);
            return snapshot;
        }

        /// <summary>
        /// Loads the snapshot into a fresh world after resetting the session as a load does, runs
        /// it to the end and compares every section with A's each tick. Returns the ticks where any
        /// differ, with the differing sections in save order.
        /// </summary>
        List<(ulong, List<string>)> RunLoaded(Scene scene, bool everySystem, byte[] snapshot, Dictionary<ulong, Dictionary<string, byte[]>> reference,
            StringBuilder report, HashSet<ulong> dumpAt, Action<ulong, Sim> dump)
        {
            ResetSession();
            OpenMap(); // as GameFlow.Restore opens the save's map afresh
            Sim b = NewSim("B", everySystem);
            var errors = new List<string>();
            var warnings = new List<string>();
            Assert.That(MultiplayerSnapshots.RestoreInto(b.Em, snapshot, Player, errors, warnings), Is.True, string.Join(" ", errors));
            if (warnings.Count > 0) report.AppendLine("B's load warnings: " + string.Join(" | ", warnings));

            var differing = new List<(ulong, List<string>)>();
            var reported = new HashSet<string>();
            var reportedLocal = new HashSet<string>();
            int lines = 0;
            while (true)
            {
                ulong tick = b.CurrentTick;
                if (dumpAt != null && dumpAt.Contains(tick)) dump(tick, b);
                if (reference.TryGetValue(tick, out Dictionary<string, byte[]> theirs))
                {
                    Dictionary<string, byte[]> ours = Sections(b);
                    List<string> all = SaveRegistry.Sections.Select(s => s.Id).Prepend(WorldSaver.EntitiesChunk)
                        .Where(id => !(theirs.TryGetValue(id, out byte[] x) && ours.TryGetValue(id, out byte[] y) && x.SequenceEqual(y)))
                        .ToList();

                    // What the desync check leaves out (each machine's own, such as the timeline) is not judged,
                    // but what it says is reported once: a post on one machine only can be the symptom of a difference elsewhere.
                    foreach (string local in all.Where(id => Core.Multiplayer.DesyncHashPlan.LocalOnly.Contains(id) && reportedLocal.Add(id)))
                    {
                        report.AppendLine($"-- clock tick {tick}: '{local}' (machine-local, not judged) differs: {Where(theirs, ours, local)}");
                        report.AppendLine($"     A's text: {Printable(theirs, local)}");
                        report.AppendLine($"     B's text: {Printable(ours, local)}");
                    }

                    List<string> diff = all.Where(id => !Core.Multiplayer.DesyncHashPlan.LocalOnly.Contains(id)).ToList();
                    if (diff.Count > 0)
                    {
                        differing.Add((tick, diff));
                        if (lines < 60)
                        {
                            lines++;
                            string fresh = string.Join(", ", diff.Where(d => !reported.Contains(d)));
                            report.AppendLine($"== clock tick {tick}: {diff.Count} sections differ, first '{diff[0]}' ({Where(theirs, ours, diff[0])})" +
                                              (fresh.Length > 0 ? $"; newly: {fresh}" : ""));
                            foreach (string d in diff.Where(d => !reported.Contains(d)).Skip(1).Take(5))
                            {
                                report.AppendLine($"     '{d}': {Where(theirs, ours, d)}");
                            }

                            foreach (string d in diff) reported.Add(d);
                        }
                    }
                }

                if (tick >= End) break;
                Step(b, scene);
            }

            if (differing.Count == 0) report.AppendLine($"Every section equal at every tick from {SnapshotTick} to {End}.");
            else report.AppendLine($"{differing.Count} of the ticks compared differ (from {SnapshotTick} to {End}, every {Stride}); sections that ever differed: {string.Join(", ", reported)}.");
            Dispose(b);
            return differing;
        }

        void Dispose(Sim s)
        {
            if (s.World.IsCreated) s.World.Dispose(); // as leaving a city: systems' OnDestroy end their sessions
            m_Worlds.Remove(s.World);
        }

        static Dictionary<string, byte[]> Sections(Sim s)
        {
            var result = new Dictionary<string, byte[]>();
            foreach (SaveChunk c in WorldSaver.Capture(s.Em, SaveRegistry.Sections, new List<string>()))
            {
                result[c.Id] = c.Data;
            }

            return result;
        }

        static string Where(Dictionary<string, byte[]> theirs, Dictionary<string, byte[]> ours, string id)
        {
            theirs.TryGetValue(id, out byte[] x);
            ours.TryGetValue(id, out byte[] y);
            if (x == null || y == null) return x == null ? "only B has it" : "only A has it";
            int n = Math.Min(x.Length, y.Length), at = 0;
            while (at < n && x[at] == y[at]) at++;
            return $"{x.Length} against {y.Length} bytes, first at byte {at}: {Hex(x, at)} | {Hex(y, at)}";
        }

        /// <summary>The runs of readable text in a section (the timeline's titles and bodies), shortened.</summary>
        static string Printable(Dictionary<string, byte[]> sections, string id)
        {
            if (!sections.TryGetValue(id, out byte[] data)) return "(none)";
            string text = Encoding.UTF8.GetString(data);
            var sb = new StringBuilder();
            var run = new StringBuilder();
            foreach (char ch in text)
            {
                if (!char.IsControl(ch) && ch != '�') run.Append(ch);
                else
                {
                    if (run.Length >= 4) sb.Append(run).Append(" | ");
                    run.Clear();
                }
            }

            if (run.Length >= 4) sb.Append(run);
            string s = sb.ToString();
            return s.Length > 600 ? s.Substring(0, 600) + "..." : s.Length == 0 ? "(no text)" : s;
        }

        static string Hex(byte[] data, int at)
        {
            int from = Math.Max(0, at - 4), to = Math.Min(data.Length, at + 12);
            var sb = new StringBuilder();
            for (int i = from; i < to; i++) sb.Append(i == at ? "[" : "").Append(data[i].ToString("x2")).Append(i == at ? "]" : " ");
            return sb.ToString();
        }

        void AppendLogs(StringBuilder report, string when)
        {
            if (m_Logged.Count == 0) return;
            report.AppendLine($"Errors logged {when} ({m_Logged.Count}, distinct shown):");
            foreach (string l in m_Logged.Distinct().Take(12)) report.AppendLine("   " + l);
            m_Logged.Clear();
        }

        // ---------------------------------------------------------------- dumps

        static string CoreNamespace(string ns) => ns != null && ns.StartsWith("OpenSkylines.Simulation", StringComparison.Ordinal)
            ? "OpenSkylines.Core" + ns.Substring("OpenSkylines.Simulation".Length)
            : ns;

        /// <summary>Every managed system of the namespace in the world, and every static field of the namespace's types (and of the Core namespace of the same name).</summary>
        static List<(string, string)> DumpNamespace(Sim s, string ns)
        {
            var roots = new List<(string, object)>();
            foreach (ComponentSystemBase system in s.World.Systems)
            {
                if (system.GetType().Namespace == ns) roots.Add(("system." + system.GetType().Name, system));
            }

            string core = CoreNamespace(ns);
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name.StartsWith("OpenSkylines.", StringComparison.Ordinal)))
            {
                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    types = e.Types.Where(t => t != null).ToArray();
                }

                foreach (Type t in types.Where(t => (t.Namespace == ns || t.Namespace == core) && !t.ContainsGenericParameters).OrderBy(t => t.FullName, StringComparer.Ordinal))
                {
                    foreach (FieldInfo f in t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    {
                        if (f.IsLiteral || f.FieldType.IsPointer) continue;
                        object v;
                        try
                        {
                            v = f.GetValue(null);
                        }
                        catch (Exception)
                        {
                            continue;
                        }

                        roots.Add(("static." + t.Name + "." + f.Name, v));
                    }
                }
            }

            // One root at a time, so a field the dumper cannot read loses that root only.
            var failed = new List<(string, string)>();
            var dumper = new StateDump(); // its lines build up over the calls
            foreach ((string name, object root) in roots)
            {
                try
                {
                    dumper.Of((name, root));
                }
                catch (Exception e)
                {
                    failed.Add((name + ".(failed)", e.GetType().Name + " " + e.Message));
                }
            }

            List<(string, string)> lines = dumper.Of();
            lines.AddRange(failed);
            return lines;
        }

        static List<string> Differences(List<(string label, string value)> x, List<(string label, string value)> y, out List<string> orderOnly)
        {
            orderOnly = new List<string>();
            var ys = new Dictionary<string, string>();
            foreach ((string label, string value) in y) ys[label] = value;
            var xs = new HashSet<string>();
            var diffs = new List<string>();
            foreach ((string label, string value) in x)
            {
                xs.Add(label);
                if (!ys.TryGetValue(label, out string other)) diffs.Add($"{label} = {value} | (missing)");
                else if (other != value)
                {
                    if (label.EndsWith(".order", StringComparison.Ordinal)) orderOnly.Add(label);
                    else diffs.Add($"{label} = {value} | {other}");
                }
            }

            foreach ((string label, string value) in y)
            {
                if (!xs.Contains(label)) diffs.Add($"{label} = (missing) | {value}");
            }

            return diffs;
        }
    }
}
