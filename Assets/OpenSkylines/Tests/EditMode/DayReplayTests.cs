using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Sky;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The before and after replay (<see cref="DayReplay"/>, issue #104): a
    /// snapshot replayed in a second world is deterministic, with and
    /// without the player's actions, finds the entities actions name by
    /// persistent id, and keeps the game's command queue out of it.
    /// </summary>
    public class DayReplayTests
    {
        /// <summary>The systems of <see cref="SaveLoadTests"/>' hand-ticked world: commands, lanes, traffic, transit, weather, the clock.</summary>
        static readonly Type[] Systems =
        {
            typeof(ApplyCommandsSystem), typeof(LaneNetworkSystem), typeof(TrafficSystem), typeof(TransportSystem), typeof(WeatherSystem), typeof(SimClockSystem),
        };

        readonly List<IDisposable> m_Disposables = new List<IDisposable>();
        readonly List<World> m_Worlds = new List<World>();

        [SetUp]
        public void SetUp()
        {
            CommandQueue.Clear();
            GameSetup.Current = new GameSetup();
            GameSession.IsScenarioEditor = false;
            GameSession.TerraformSpent = 0;
            ResetSessions();
            MapDefinition definition = MapDefinition.Create(2048f, 2048f, 8f);
            MapSession.Open(new TerrainMap(definition, new ProceduralHeightSource(ProceduralSettings.Default(3))), "Replay hills");
            PoliticsSession.Reset();
            NoteEntityCommand.Seen.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (IDisposable d in m_Disposables) d.Dispose();
            m_Disposables.Clear();
            foreach (World w in m_Worlds) if (w.IsCreated) w.Dispose();
            m_Worlds.Clear();
            CommandQueue.Clear();
            MapSession.Close();
            GameSetup.Current = new GameSetup();
            ResetSessions();
        }

        /// <summary>
        /// The static sessions a snapshot saves and a replay loads. Left over
        /// from another test (an economy whose budget cannot pay for roads),
        /// they would go into the empty city's save and from there into every
        /// replay.
        /// </summary>
        static void ResetSessions()
        {
            OpenSkylines.Core.Economy.EconomySession.Reset();
            OpenSkylines.Core.People.CityMarkets.Reset();
            PoliticsSession.Reset();
            OpenSkylines.Core.Transport.TransportRules.Current = null;
            OpenSkylines.Core.Notifications.NotificationFeed.Clear();
        }

        static ReplayAction Action(ulong tick, ISimCommand command, IReadOnlyDictionary<Entity, ulong> ids = null) =>
            ReplayAction.From(new CommandQueue.Entry(tick, command, GovernanceActors.Rules), ids ?? new Dictionary<Entity, ulong>());

        DayReplay Replay(IReadOnlyList<SaveChunk> snapshot, IEnumerable<ReplayAction> actions, long ticks)
        {
            var replay = new DayReplay(snapshot, actions, ticks, Systems);
            m_Disposables.Add(replay);
            return replay;
        }

        static void RunToEnd(DayReplay replay)
        {
            while (!replay.Step(64))
            {
            }
        }

        /// <summary>The save of a world with nothing but a clock.</summary>
        List<SaveChunk> EmptyCity()
        {
            var world = new World("Empty city");
            m_Worlds.Add(world);
            Entity clock = world.EntityManager.CreateEntity(typeof(SimClock));
            world.EntityManager.SetComponentData(clock, SimClock.Create(1234, 0));
            return WorldSaver.Capture(world.EntityManager, SaveRegistry.Sections, new List<string>());
        }

        /// <summary>
        /// The city every test starts from: two crossing roads, homes and
        /// jobs, and traffic on its way, 60 ticks in. Returns the replay that
        /// built it (still running, as the game would) and its snapshot.
        /// </summary>
        (DayReplay game, List<SaveChunk> snapshot) City()
        {
            DayReplay game = Replay(EmptyCity(), new[]
            {
                Action(0, BuildRoadCommand.Straight(new float3(-300, 0, 0), new float3(300, 0, 0))),
                Action(1, BuildRoadCommand.Straight(new float3(0, 0, -300), new float3(0, 0, 300))),
                Action(2, new AddStubHomesAndJobsCommand(80, 40)),
                Action(6, new AddRandomTripsCommand(300)),
            }, 1_000_000);
            // Roads take days to build in a game with a clock (issue #152): open them at once,
            // as the other tests' helpers do, so the trips have lanes to drive on.
            game.Step(3);
            RoadWorksSystem.FinishAll(game.EntityManager);
            game.Step(57);
            TrafficSim traffic = TrafficSystem.Of(game.EntityManager.World);
            Assert.That(traffic, Is.Not.Null, "the roads were built");
            Assert.That(traffic.Network.Lanes.Count, Is.GreaterThan(0), "the roads have lanes");
            Assert.That(traffic.Stats.TripsAdded, Is.GreaterThan(0), "the city's trips were added");
            List<SaveChunk> snapshot = WorldSaver.Capture(game.EntityManager, SaveRegistry.Sections, new List<string>());
            return (game, snapshot);
        }

        [Test]
        public void ReplaysOfTheSameSnapshotEndTheSame()
        {
            (_, List<SaveChunk> snapshot) = City();
            // One at a time, as the comparison runs them: a replay's load sets the static sessions it then runs on.
            DayReplay a = Replay(snapshot, null, 600);
            Assert.That(a.StartTick, Is.EqualTo(60));
            RunToEnd(a);
            ulong hashA = a.StateHash();
            DayReplay b = Replay(snapshot, null, 600);
            RunToEnd(b);

            Assert.That(a.Tick, Is.EqualTo(660));
            Assert.That(b.StateHash(), Is.EqualTo(hashA));
            List<ComparisonRow> rows = BeforeAfter.Compare(a.Measures(), b.Measures());
            Assert.That(rows, Is.Not.Empty);
            Assert.That(rows.All(r => r.Verdict == Verdict.Same), Is.True, string.Join(", ", rows.Select(r => r.Measure.Id + " " + r.Before + "/" + r.After)));
            Assert.That(a.Measures().Values[BeforeAfter.TripsStarted.Id], Is.GreaterThanOrEqualTo(0));
        }

        [Test]
        public void ActionsChangeTheReplayTheSameWayEveryTime()
        {
            (_, List<SaveChunk> snapshot) = City();
            ReplayAction[] change = new[]
            {
                Action(70, BuildRoadCommand.Straight(new float3(-300, 0, 150), new float3(300, 0, 150))),
                Action(75, new AddRandomTripsCommand(200)),
                Action(10, new AddRandomTripsCommand(5000)), // before the snapshot: left out
            }.OrderBy(a => a.Tick).ToArray();

            DayReplay without = Replay(snapshot, null, 400);
            RunToEnd(without);
            ulong hashWithout = without.StateHash();
            double startedWithout = without.Measures().Values[BeforeAfter.TripsStarted.Id];
            DayReplay with1 = Replay(snapshot, change, 400);
            RunToEnd(with1);
            ulong hashWith = with1.StateHash();
            double startedWith = with1.Measures().Values[BeforeAfter.TripsStarted.Id];
            DayReplay with2 = Replay(snapshot, change, 400);
            RunToEnd(with2);

            Assert.That(with1.Applied, Is.EqualTo(2));
            Assert.That(with1.Skipped, Is.EqualTo(0));
            Assert.That(with2.StateHash(), Is.EqualTo(hashWith), "deterministic with the actions");
            Assert.That(hashWith, Is.Not.EqualTo(hashWithout), "the actions changed the city");
            Assert.That(startedWith, Is.GreaterThan(startedWithout), "the 200 trips added at tick 75 are counted as started");
        }

        [Test]
        public void ActionsFindTheirEntitiesByPersistentId()
        {
            (DayReplay game, List<SaveChunk> snapshot) = City();
            Dictionary<Entity, ulong> ids = ReplayAction.IdsOf(game.EntityManager);
            Assert.That(ids, Is.Not.Empty, "the capture gave the city's entities ids");
            KeyValuePair<Entity, ulong> target = ids.OrderBy(p => p.Value).First();
            KeyValuePair<Entity, ulong> other = ids.OrderBy(p => p.Value).Last();

            ReplayAction action = Action(61, new NoteEntityCommand { Target = target.Key, Others = new[] { Entity.Null, other.Key } }, ids);
            Assert.That(action, Is.Not.Null);

            DayReplay replay = Replay(snapshot, new[] { action }, 5);
            RunToEnd(replay);

            Assert.That(NoteEntityCommand.Seen, Has.Count.EqualTo(1));
            (ulong targetId, ulong[] otherIds) = NoteEntityCommand.Seen[0];
            Assert.That(targetId, Is.EqualTo(target.Value));
            Assert.That(otherIds, Is.EqualTo(new[] { 0ul, other.Value }));

            // An entity with no id (made after the snapshot) cannot be replayed.
            Entity fresh = game.EntityManager.CreateEntity();
            Assert.That(Action(62, new NoteEntityCommand { Target = fresh }, ids), Is.Null);
        }

        [Test]
        public void TheGamesQueueAndHistoryStayOutOfTheReplay()
        {
            (_, List<SaveChunk> snapshot) = City();
            CommandQueue.Clear();
            var players = new AddRandomTripsCommand(100);
            CommandQueue.Enqueue(players);

            DayReplay replay = Replay(snapshot, new[] { Action(61, new AddRandomTripsCommand(50)) }, 30);
            RunToEnd(replay);

            Assert.That(replay.Applied, Is.EqualTo(1));
            Assert.That(CommandQueue.PendingCount, Is.EqualTo(1), "the player's command waits for the game");
            Assert.That(CommandQueue.History, Is.Empty, "the replay's commands are not the game's history");
            Assert.That(players.Added, Is.EqualTo(0));
        }

        /// <summary>Writes down the persistent ids of the entities it names.</summary>
        sealed class NoteEntityCommand : ISimCommand
        {
            public static readonly List<(ulong, ulong[])> Seen = new List<(ulong, ulong[])>();

            public Entity Target;
            public Entity[] Others = Array.Empty<Entity>();

            public void Apply(EntityManager em, ulong tick)
            {
                Seen.Add((Id(em, Target), Others.Select(e => Id(em, e)).ToArray()));
            }

            static ulong Id(EntityManager em, Entity e) =>
                e == Entity.Null ? 0 : em.GetComponentData<PersistentId>(e).Value;
        }
    }
}
