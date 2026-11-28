using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Commands.Net;
using OpenSkylines.Core;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.Multiplayer;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Zoning;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Join in progress (issue #373): the coordinator's city saved to bytes at
    /// a tick boundary and loaded into a fresh world is the same state, and
    /// both go on alike with the same commands, applied as every machine
    /// applies them in a session (the decoded copy, docs/MULTIPLAYER.md).
    /// </summary>
    public class MultiplayerSnapshotTests
    {
        const ulong SnapshotTick = 10;
        const ulong End = 40;
        const int Player = 0;

        readonly List<World> m_Worlds = new List<World>();
        System.Func<EntityManager, List<string>, SaveFile> m_CaptureFile;
        MultiplayerSnapshots.OpenSaveHandler m_OpenFile;
        System.Func<int> m_PendingCommands;

        [SetUp]
        public void SetUp()
        {
            // The UI installs these in a player; here the bare capture and no load flow.
            m_CaptureFile = MultiplayerSnapshots.CaptureFile;
            m_OpenFile = MultiplayerSnapshots.OpenFile;
            m_PendingCommands = MultiplayerSnapshots.PendingCommands;
            MultiplayerSnapshots.CaptureFile = null;
            MultiplayerSnapshots.OpenFile = null;
            MultiplayerSnapshots.PendingCommands = null;

            CommandQueue.Clear();
            GameSetup.Current = new GameSetup();
            GameSession.IsScenarioEditor = false;
            GameSession.TerraformSpent = 0;
            OpenSkylines.Core.People.CityMarkets.Reset();
            MapDefinition definition = MapDefinition.Create(2048f, 2048f, 8f);
            MapSession.Open(new TerrainMap(definition, new ProceduralHeightSource(ProceduralSettings.Default(3))), "Test hills");
            PlotService.Clear();
            PoliticsSession.Reset();
            GovernanceSession.EndGame();
            TransportRules.Current = null;
        }

        [TearDown]
        public void TearDown()
        {
            CommandQueue.Clear();
            MapSession.Close();
            foreach (World w in m_Worlds) w.Dispose();
            m_Worlds.Clear();
            GameSetup.Current = new GameSetup();
            PlotService.Clear();
            PoliticsSession.Reset();
            GovernanceSession.EndGame();
            TransportRules.Current = null;
            MultiplayerSnapshots.CaptureFile = m_CaptureFile;
            MultiplayerSnapshots.OpenFile = m_OpenFile;
            MultiplayerSnapshots.PendingCommands = m_PendingCommands;
        }

        sealed class Sim
        {
            public World World;
            public SystemHandle Clock;
            public ApplyCommandsSystem Apply;
            public LaneNetworkSystem Lanes;
            public TrafficSystem Traffic;
            public EntityManager Em => World.EntityManager;

            public void Tick()
            {
                Apply.Update();
                RoadWorksSystem.FinishAll(Em);
                Lanes.Update();
                Traffic.Update();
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
            var world = new World("Snapshot test " + m_Worlds.Count);
            m_Worlds.Add(world);
            return new Sim
            {
                World = world,
                Clock = world.CreateSystem<SimClockSystem>(),
                Apply = world.CreateSystemManaged<ApplyCommandsSystem>(),
                Lanes = world.CreateSystemManaged<LaneNetworkSystem>(),
                Traffic = world.CreateSystemManaged<TrafficSystem>(),
            };
        }

        /// <summary>As a session applies a command: the copy decoded from its bytes, with its issuer.</summary>
        static void FromTurn(ISimCommand command) => CommandQueue.Enqueue(CommandCodec.Decode(CommandCodec.Encode(command)), Player);

        /// <summary>The players' commands by tick, the same on every machine; some before the snapshot, some after.</summary>
        static void Turns(ulong tick)
        {
            switch (tick)
            {
                case 2:
                    FromTurn(BuildRoadCommand.Straight(new float3(-300, 0, 0), new float3(300, 0, 0)));
                    break;
                case 3:
                    FromTurn(new AddStubHomesAndJobsCommand(60, 30));
                    break;
                case 4:
                    FromTurn(new SettleHouseholdsCommand(8));
                    break;
                case 6:
                    FromTurn(BuildRoadCommand.Straight(new float3(0, 0, -300), new float3(0, 0, 300)));
                    break;
                case 8:
                    FromTurn(new AddRandomTripsCommand(150));
                    break;
                // After the snapshot.
                case 12:
                    FromTurn(new SettleHouseholdsCommand(4));
                    break;
                case 15:
                    FromTurn(new AddRandomTripsCommand(100));
                    break;
                case 18:
                    FromTurn(new BuildRoadCommand(new Bezier3(
                        new float3(-200, 0, 150), new float3(-50, 0, 260), new float3(100, 0, 260), new float3(250, 0, 150))));
                    break;
                case 21:
                    FromTurn(new BulldozeRoadCommand(new float3(150, 0, 0)));
                    break;
            }
        }

        static void Run(Sim sim, ulong untilTick)
        {
            while (sim.CurrentTick < untilTick)
            {
                Turns(sim.CurrentTick);
                sim.Tick();
            }
        }

        static int Count<T>(EntityManager em) where T : unmanaged, IComponentData
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(T));
            return q.CalculateEntityCount();
        }

        [Test]
        public void ASnapshotLoadedIntoAFreshWorldIsTheSameStateAndGoesOnAlike()
        {
            // The coordinator: plays to the tick boundary, sends its snapshot, plays on.
            Sim a = NewSim();
            Run(a, SnapshotTick);
            Assert.That(MultiplayerSnapshots.TryCapture(a.Em, out byte[] snapshot, out string notReady), Is.True, notReady);
            Assert.That(snapshot.Length, Is.EqualTo(MultiplayerSnapshots.LastSnapshotBytes));
            UnityEngine.Debug.Log($"Snapshot of a small test city: {snapshot.Length} bytes in {MultiplayerSnapshots.LastCaptureMs:0.0} ms");
            ulong atSnapshot = WorldSaver.StateHash(a.Em);
            Assert.That(TrafficSystem.Of(a.World).Agents.Count, Is.GreaterThan(0), "traffic on the roads at the snapshot");
            Assert.That(Count<OpenSkylines.Core.People.Household>(a.Em), Is.GreaterThan(0), "households at the snapshot");

            Run(a, End);
            ulong expected = WorldSaver.StateHash(a.Em);
            int roads = Count<RoadSegment>(a.Em);
            int households = Count<OpenSkylines.Core.People.Household>(a.Em);

            // The joiner: a fresh world loads the bytes as player 3.
            Sim b = NewSim();
            var errors = new List<string>();
            var warnings = new List<string>();
            Assert.That(MultiplayerSnapshots.RestoreInto(b.Em, snapshot, 3, errors, warnings), Is.True, string.Join(" ", errors));
            Assert.That(warnings, Is.Empty, string.Join(" ", warnings));
            Assert.That(b.CurrentTick, Is.EqualTo(SnapshotTick), "the joiner runs the snapshot's tick next");
            Assert.That(GovernanceSession.LocalPlayer, Is.EqualTo(3), "the joiner's own player");
            Assert.That(WorldSaver.StateHash(b.Em), Is.EqualTo(atSnapshot), "the joiner holds the coordinator's state");

            // The same turns on the joiner.
            Run(b, End);
            Assert.That(WorldSaver.StateHash(b.Em), Is.EqualTo(expected), "and goes on exactly as the coordinator did");
            Assert.That(Count<RoadSegment>(b.Em), Is.EqualTo(roads));
            Assert.That(Count<OpenSkylines.Core.People.Household>(b.Em), Is.EqualTo(households));
        }

        [Test]
        public void NoSnapshotIsTakenWithoutACityOrWhileCommandsTheSaveWouldNotHoldWait()
        {
            var empty = new World("Snapshot test, no city"); // no clock: nothing to send
            m_Worlds.Add(empty);
            Assert.That(MultiplayerSnapshots.TryCapture(empty.EntityManager, out byte[] none, out string nothing), Is.False);
            Assert.That(none, Is.Null);
            Assert.That(nothing, Is.Not.Null);

            Sim a = NewSim();
            Run(a, 3);

            // A command the simulation queued for the next tick: no turn carries it, so the save would lose it.
            MultiplayerSnapshots.PendingCommands = () => CommandQueue.PendingCount;
            CommandQueue.Enqueue(new SettleHouseholdsCommand(2), GovernanceActors.Rules);
            Assert.That(MultiplayerSnapshots.TryCapture(a.Em, out none, out string waiting), Is.False);
            Assert.That(waiting, Does.Contain("commands"));
            Assert.That(MultiplayerSnapshots.NotReady, Is.EqualTo(waiting));

            a.Tick(); // applied
            Assert.That(MultiplayerSnapshots.TryCapture(a.Em, out byte[] snapshot, out string notReady), Is.True, notReady);
            Assert.That(MultiplayerSnapshots.NotReady, Is.Null);

            // Damaged on the way: refused, the world untouched.
            snapshot[snapshot.Length / 2] ^= 0x5A;
            var errors = new List<string>();
            Assert.That(MultiplayerSnapshots.RestoreInto(NewSim().Em, snapshot, 1, errors, new List<string>()), Is.False);
            Assert.That(errors, Is.Not.Empty);
        }

        [Test]
        public void TheLoaderReportsFailuresAndIsLoadingOnlyUntilTheFlowAnswers()
        {
            Sim a = NewSim();
            Run(a, 3);
            Assert.That(MultiplayerSnapshots.TryCapture(a.Em, out byte[] snapshot, out string notReady), Is.True, notReady);

            // No load flow installed: refused at once.
            SnapshotLoadResult result = null;
            MultiplayerSnapshots.Load(snapshot, 3, 1, r => result = r);
            Assert.That(result, Is.Not.Null);
            Assert.That(result.Ok, Is.False);
            Assert.That(MultiplayerSnapshots.IsLoading, Is.False);

            // Damaged bytes: refused before the flow is asked.
            bool asked = false;
            MultiplayerSnapshots.OpenFile = (file, errors, opened, failed) => { asked = true; return true; };
            result = null;
            MultiplayerSnapshots.Load(new byte[] { 1, 2, 3 }, 3, 1, r => result = r);
            Assert.That(result.Ok, Is.False);
            Assert.That(asked, Is.False);

            // The flow fails later (leaving a city first): loading until it says so.
            System.Action<List<string>> fail = null;
            MultiplayerSnapshots.OpenFile = (file, errors, opened, failed) =>
            {
                Assert.That(file.Header.Tick, Is.EqualTo(3UL));
                fail = failed;
                return true;
            };
            result = null;
            MultiplayerSnapshots.Load(snapshot, 3, 1, r => result = r);
            Assert.That(MultiplayerSnapshots.IsLoading, Is.True, "the runtime runs no tick meanwhile");
            Assert.That(result, Is.Null);
            fail(new List<string> { "The map is missing." });
            Assert.That(MultiplayerSnapshots.IsLoading, Is.False);
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Errors, Has.Member("The map is missing."));
        }
    }
}
