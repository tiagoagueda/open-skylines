using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Multiplayer;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The lobby over the network (docs/MULTIPLAYER.md, "Lobby"): requests
    /// sequenced by the coordinator, every copy alike, the roster followed,
    /// a mesh hand-over, a dedicated server, the start, forged messages, and
    /// the plan the game takes. Uses an in-memory stand-in for the session.
    /// </summary>
    public class LobbyControllerTests
    {
        const byte Home = LobbyState.GovernedMunicipality;

        /// <summary>Everyone hears everyone (a mesh, or a star whose server passes everything on); messages wait for <see cref="Pump"/>.</summary>
        sealed class Hub
        {
            public readonly List<FakeLink> Links = new List<FakeLink>();
            public readonly Queue<(FakeLink from, byte[] data)> Wire = new Queue<(FakeLink, byte[])>();
            public LobbySessionKind Kind = LobbySessionKind.Mesh;
            public FakeLink Server;

            public FakeLink Add(int number, string name)
            {
                var l = new FakeLink(this, number, name);
                Links.Add(l);
                return l;
            }

            public void Pump(params LobbyController[] controllers)
            {
                for (int round = 0; round < 50; round++)
                {
                    foreach (LobbyController c in controllers) c.Poll();
                    if (Wire.Count == 0) return;
                    while (Wire.Count > 0)
                    {
                        (FakeLink from, byte[] data) = Wire.Dequeue();
                        foreach (FakeLink to in Links.Where(l => l != from && l.Alive && from.Alive))
                        {
                            to.Deliver(from.LocalPlayer, data);
                        }
                    }
                }

                Assert.Fail("the lobby never settled");
            }
        }

        sealed class FakeLink : ILobbyLink
        {
            readonly Hub m_Hub;
            public bool Alive = true;
            public string Name;

            public FakeLink(Hub hub, int number, string name)
            {
                m_Hub = hub;
                LocalPlayer = number;
                Name = name;
            }

            public LobbySessionKind Kind => m_Hub.Kind;
            public int LocalPlayer { get; }

            public int Coordinator => m_Hub.Server != null
                ? m_Hub.Server.LocalPlayer
                : m_Hub.Links.Where(l => l.Alive && l.LocalPlayer >= 0).Select(l => l.LocalPlayer).DefaultIfEmpty(LobbyState.NoCoordinator).Min();

            public IReadOnlyList<LobbyMember> Members =>
                m_Hub.Links.Where(l => l.LocalPlayer >= 0).Select(l => new LobbyMember { Number = l.LocalPlayer, Name = l.Name, Connected = l.Alive }).ToList();

            public event Action<int, byte[]> Received;

            public void Send(byte[] data)
            {
                if (Alive) m_Hub.Wire.Enqueue((this, data));
            }

            public void Deliver(int from, byte[] data) => Received?.Invoke(from, data);

            /// <summary>Bytes as if sent by <paramref name="from"/>, straight to this machine.</summary>
            public void Inject(int from, byte[] data) => Received?.Invoke(from, data);
        }

        static LobbyState NewLobby(int creator = 0) =>
            LobbyState.Create(LobbySessionKind.Mesh, "Ana", new[] { (Home, "Lisboa") }, creatorNumber: creator);

        static void SameEverywhere(params LobbyController[] cs)
        {
            byte[] first = cs[0].State.ToBytes();
            foreach (LobbyController c in cs.Skip(1))
            {
                Assert.That(c.State, Is.Not.Null);
                Assert.That(c.State.ToBytes(), Is.EqualTo(first), c.State.ToString() + " vs " + cs[0].State);
            }
        }

        [Test]
        public void JoinersGetTheLobbyAndEveryCopyStaysAlike()
        {
            var hub = new Hub();
            var a = new LobbyController(hub.Add(0, "Ana"), NewLobby());
            var b = new LobbyController(hub.Add(1, "Rui"));
            var c = new LobbyController(hub.Add(2, "Eva"));
            Assert.That(b.State, Is.Null);
            hub.Pump(a, b, c);
            SameEverywhere(a, b, c);
            Assert.That(b.State.Player(2).Name, Is.EqualTo("Eva"));

            Assert.That(b.Request(LobbyChange.SetReady(1, true)), Is.Null);
            hub.Pump(a, b, c);
            Assert.That(a.State.Player(1).Ready, Is.True);
            SameEverywhere(a, b, c);

            Assert.That(b.Request(LobbyChange.Seat(1, 2, Home, "treasurer")), Is.Not.Null, "only the coordinator assigns");
            Assert.That(a.Request(LobbyChange.Seat(0, 2, Home, "treasurer")), Is.Null);
            hub.Pump(a, b, c);
            SameEverywhere(a, b, c);
            Assert.That(c.State.SeatOf(2).Office, Is.EqualTo("treasurer"));
            Assert.That(c.State.Player(1).Ready, Is.False, "assignments changed");
        }

        [Test]
        public void TheIssuerIsWhoSentItNotWhatTheBytesSay()
        {
            var hub = new Hub();
            FakeLink la = hub.Add(0, "Ana");
            var a = new LobbyController(la, NewLobby());
            var b = new LobbyController(hub.Add(1, "Rui"));
            hub.Pump(a, b);

            LobbyChange forged = LobbyChange.Seat(0, 1, Home, "treasurer");
            la.Inject(1, LobbyEnvelope.Change(LobbyEnvelopeKind.Request, forged));
            Assert.That(a.State.SeatOf(1), Is.Null);

            // Only the coordinator's word counts.
            LobbyState fake = NewLobby();
            var lb = (FakeLink)b.Link;
            uint revision = b.State.Revision;
            lb.Inject(5, LobbyEnvelope.State(LobbyEnvelopeKind.Full, fake));
            lb.Inject(5, LobbyEnvelope.State(LobbyEnvelopeKind.Start, fake));
            Assert.That(b.State.Revision, Is.EqualTo(revision));
            Assert.That(b.Started, Is.False);

            lb.Inject(0, new byte[] { 99, 1, 2 });
            lb.Inject(0, new byte[0]);
            byte[] trailing = LobbyEnvelope.Empty(LobbyEnvelopeKind.Reopen).Concat(new byte[] { 0 }).ToArray();
            Assert.That(LobbyEnvelope.TryRead(trailing, out _, out _, out _), Is.False);
            Assert.That(LobbyEnvelope.TryRead(LobbyEnvelope.State(LobbyEnvelopeKind.Full, fake).Take(10).ToArray(), out _, out _, out _), Is.False);
        }

        [Test]
        public void AMeshCoordinatorThatLeavesHandsOver()
        {
            var hub = new Hub();
            FakeLink la = hub.Add(0, "Ana");
            var a = new LobbyController(la, NewLobby());
            var b = new LobbyController(hub.Add(1, "Rui"));
            var c = new LobbyController(hub.Add(2, "Eva"));
            hub.Pump(a, b, c);

            la.Alive = false;
            hub.Pump(b, c);
            Assert.That(b.IsCoordinator, Is.True);
            Assert.That(b.State.Player(0).Connected, Is.False);
            Assert.That(b.State.Coordinator, Is.EqualTo(1));
            SameEverywhere(b, c);

            Assert.That(b.Request(LobbyChange.Seat(1, 1, Home, "transport")), Is.Null);
            hub.Pump(b, c);
            SameEverywhere(b, c);
            Assert.That(c.State.SeatOf(1).Office, Is.EqualTo("transport"));
        }

        [Test]
        public void AStartReachesEveryoneOnceAndLatecomersToo()
        {
            var hub = new Hub();
            var a = new LobbyController(hub.Add(0, "Ana"), NewLobby());
            var b = new LobbyController(hub.Add(1, "Rui"));
            hub.Pump(a, b);
            var starts = new List<int>();
            a.GameStarting += s => starts.Add(0);
            b.GameStarting += s => starts.Add(1);

            Assert.That(a.StartGame(), Is.Not.Null, "Rui is not ready");
            b.Request(LobbyChange.SetReady(1, true));
            hub.Pump(a, b);
            Assert.That(b.StartGame(), Is.Not.Null, "only the coordinator starts");
            Assert.That(a.StartGame(), Is.Null);
            hub.Pump(a, b);
            Assert.That(starts, Is.EqualTo(new[] { 0, 1 }));
            Assert.That(b.Started, Is.True);
            Assert.That(a.Request(LobbyChange.Seat(0, 1, Home, "treasurer")), Is.Not.Null, "frozen once started");

            var late = new LobbyController(hub.Add(2, "Eva"));
            late.GameStarting += s => starts.Add(2);
            hub.Pump(a, b, late);
            Assert.That(starts, Is.EqualTo(new[] { 0, 1, 2 }), "the latecomer starts, the others do not again");
            SameEverywhere(a, b, late);
            Assert.That(late.State.SeatOf(2), Is.Null, "a latecomer watches until someone appoints them in the game");

            a.Reopen();
            hub.Pump(a, b, late);
            Assert.That(b.Started || late.Started, Is.False);
        }

        [Test]
        public void ADedicatedServerRunsTheLobbyWithoutASeat()
        {
            var hub = new Hub { Kind = LobbySessionKind.Server };
            FakeLink server = hub.Add(LobbyState.DedicatedServer, "server");
            hub.Server = server;
            var s = new LobbyController(server, LobbyState.Create(LobbySessionKind.Server, null, new[] { (Home, "") }, dedicated: true));
            var p1 = new LobbyController(hub.Add(1, "Rui"));
            var p2 = new LobbyController(hub.Add(2, "Eva"));
            hub.Pump(s, p1, p2);
            SameEverywhere(s, p1, p2);
            Assert.That(s.IsCoordinator, Is.True);
            Assert.That(p1.State.Coordinator, Is.EqualTo(LobbyState.DedicatedServer));

            Assert.That(s.Request(LobbyChange.Seat(0, 1, Home)), Is.Null);
            hub.Pump(s, p1, p2);
            p1.Request(LobbyChange.SetReady(1, true));
            p2.Request(LobbyChange.SetReady(2, true));
            hub.Pump(s, p1, p2);
            Assert.That(s.StartGame(), Is.Null);
            hub.Pump(s, p1, p2);
            Assert.That(p2.Started, Is.True);
            Assert.That(LobbyStart.Plan(p2.State, 2).Head, Is.EqualTo(1));
        }

        [Test]
        public void ADedicatedServerSeatsTheFirstPlayerAndStartsItsRunningGame()
        {
            var hub = new Hub { Kind = LobbySessionKind.Server };
            FakeLink server = hub.Add(LobbyState.DedicatedServer, "server");
            hub.Server = server;
            FakeLink l1 = hub.Add(1, "Rui");
            FakeLink l2 = hub.Add(2, "Eva");
            var p1 = new LobbyController(l1);
            var p2 = new LobbyController(l2);
            var takenOver = new List<LobbyStartPlan>();
            try
            {
                // The server's game already runs (it started from -osload or -osnewmap) before anyone is seated.
                GovernanceState running = GovernanceSession.Start(GovernanceDefaults.Minimal(), VacancyPolicy.AppointerActs);
                LobbySession.TakeOverNeighbours = plan => takenOver.Add(plan);
                LobbyController s = LobbySession.Open(server, LobbyState.Create(LobbySessionKind.Server, null, new[] { (Home, "") }, dedicated: true));
                hub.Pump(s, p1, p2);
                SameEverywhere(s, p1, p2);
                Assert.That(s.State.HeadOf(Home), Is.EqualTo(1), "the first to come is mayor");
                Assert.That(s.State.SeatOf(2), Is.Null, "the next one watches");
                Assert.That(s.State.StartProblems(GovernanceDefaults.Minimal()), Is.Empty, "no ready flags on a dedicated server");

                // The mayor leaves before the start: the next player takes over.
                l1.Alive = false;
                hub.Pump(s, p2);
                Assert.That(s.State.HeadOf(Home), Is.EqualTo(2));
                l1.Alive = true;
                hub.Pump(s, p1, p2);
                Assert.That(s.State.HeadOf(Home), Is.EqualTo(2), "coming back does not take the job back");
                Assert.That(s.State.SeatOf(1), Is.Null);

                Assert.That(s.StartGame(GovernanceDefaults.Minimal()), Is.Null);
                hub.Pump(s, p1, p2);
                Assert.That(p1.Started && p2.Started, Is.True);
                Assert.That(running.Head, Is.EqualTo(2), "the running game is seated at once");
                Assert.That(running.Host, Is.EqualTo(2), "the mayor sets the pace: the server plays no one");
                Assert.That(takenOver.Count, Is.EqualTo(1), "and its neighbours are taken over");
                Assert.That(LobbyStart.IsArmed, Is.False, "nothing waits for another game");
            }
            finally
            {
                LobbySession.End();
                LobbySession.TakeOverNeighbours = null;
                GovernanceSession.EndGame();
            }
        }

        [Test]
        public void ThePlanGovernsTheMapsNeighboursTheLobbyLeftToItsDefault()
        {
            LobbyState s = LobbyState.Create(LobbySessionKind.Mesh, "Ana", new[] { (Home, ""), ((byte)5, "Listed") });
            Assert.That(LobbyStart.Plan(s, 0).NeighboursToGovern(new byte[] { 3, 4, 5 }), Is.Empty, "static by default, as in single player");
            Assert.That(s.Sequence(LobbyChange.SetFallback(0, 0, MunicipalityRunner.AiMayor)), Is.Null);
            Assert.That(s.RunnerOf(3), Is.EqualTo(MunicipalityRunner.AiMayor));
            Assert.That(LobbyStart.Plan(s, 0).NeighboursToGovern(new byte[] { 4, 3, 5, 1 }), Is.EqualTo(new byte[] { 3, 4 }), "the listed one stays static; 1 is no neighbour");
            Assert.That(s.Sequence(LobbyChange.SetFallback(0, 5, MunicipalityRunner.AiMayor)), Is.Null);
            Assert.That(LobbyStart.Plan(s, 0).NeighboursToGovern(new byte[] { 5 }), Is.EqualTo(new byte[] { 5 }));
            LobbyState back = LobbyState.TryRead(s.ToBytes(), out string error);
            Assert.That(error, Is.Null);
            Assert.That(back.NeighbourFallback, Is.EqualTo(MunicipalityRunner.AiMayor));
        }

        [Test]
        public void TheSessionTakesThePlanAndGoesBackToSinglePlayer()
        {
            var hub = new Hub();
            var a = new LobbyController(hub.Add(0, "Ana"), NewLobby());
            hub.Pump(a);
            try
            {
                Assert.That(LobbySession.ElectionPlayer(GovernanceActors.LocalPlayer), Is.EqualTo(GovernanceActors.LocalPlayer), "single player");
                LobbyState s = a.State.Clone();
                Assert.That(s.Sequence(LobbyChange.Unseat(0, 0)), Is.Null);
                Assert.That(s.Sequence(LobbyChange.Seat(0, 0, Home, "treasurer")), Is.Null);
                LobbySession.Begin(s, 0);
                Assert.That(LobbySession.ElectionPlayer(0), Is.EqualTo(GovernanceActors.Ai), "the AI is mayor: elections move no person");
                Assert.That(LobbySession.GodModePlayer(0), Is.EqualTo(0), "the coordinator");
                Assert.That(PlayerNames.Of(0), Is.EqualTo("Ana"));
                Assert.That(GovernanceSession.NextVacancies, Is.EqualTo(VacancyPolicy.Ai));
            }
            finally
            {
                LobbySession.End();
            }

            Assert.That(LobbySession.Plan, Is.Null);
            Assert.That(GovernanceSession.NextVacancies, Is.EqualTo(VacancyPolicy.AppointerActs));
            Assert.That(GovernanceSession.LocalPlayer, Is.EqualTo(GovernanceActors.LocalPlayer));
        }
    }
}
