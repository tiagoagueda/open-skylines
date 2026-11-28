using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using NUnit.Framework;
using OpenSkylines.Core.Multiplayer;
using OpenSkylines.Core.Net;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Bounds on what a hostile peer can make a session hold or do (code audit
    /// #492): hashes for far turns (#497), lobby leaves on someone else's
    /// behalf and NeedFull floods (#498), silent strangers and the TCP inbox
    /// (#502), one client's commands starving the others (#504), and others'
    /// rejoin tokens in a server game's Welcome (#505). Plain C#.
    /// </summary>
    public class NetBoundsTests
    {
        const int StepMs = 33;

        long m_Now;
        LoopbackNetwork m_Net;
        List<Node> m_Nodes;

        [SetUp]
        public void SetUp()
        {
            m_Now = 1000;
            m_Net = new LoopbackNetwork();
            m_Nodes = new List<Node>();
        }

        long Clock() => m_Now;

        static LocalIdentity Me(string name) => new LocalIdentity { PlayerName = name, GameVersion = "0.1.0", ModSetDigest = new byte[] { 7, 7 } };

        static SessionSettings Settings(SessionKind kind) => new SessionSettings { Kind = kind, TimeoutMs = 3000, HeartbeatMs = 250 };

        /// <summary>A stand-in game: sends saves when asked, loads them, runs ticks.</summary>
        sealed class Node
        {
            public LockstepSession S;
            public readonly List<(int player, long turn)> Hashes = new List<(int, long)>();

            public void Pump()
            {
                if (S.Phase == SessionPhase.Ended)
                {
                    return;
                }

                S.Poll();
                foreach (int p in S.SnapshotRequests.ToArray())
                {
                    S.SendSnapshot(p, new byte[] { 1, 2, 3 });
                }

                S.TryTakeSnapshot(out _, out _);
                int budget = 1 + (S.Phase == SessionPhase.CatchingUp || S.TurnsAhead() > S.Settings.InputDelayTurns + 1 ? 12 : 0);
                while (budget-- > 0 && S.TryRunTick(out _, out _))
                {
                }
            }
        }

        Node Add(LockstepSession s)
        {
            var n = new Node { S = s };
            s.HashReceived += (player, turn, hash) => n.Hashes.Add((player, turn));
            m_Nodes.Add(n);
            return n;
        }

        Node Server() => Add(LockstepSession.Create(Settings(SessionKind.Star), Me("S"), m_Net.Host("s").Listen(1), true, Clock));

        Node Client(string host) => Add(LockstepSession.Join("s:1", Me(host.ToUpperInvariant()), m_Net.Host(host), null, LockstepSession.NoPlayer, null, Clock));

        void Step(int steps = 1)
        {
            for (int i = 0; i < steps; i++)
            {
                m_Now += StepMs;
                foreach (Node n in m_Nodes.ToArray())
                {
                    n.Pump();
                }
            }
        }

        void StepUntil(Func<bool> done, int maxSteps = 3000)
        {
            for (int i = 0; i < maxSteps && !done(); i++)
            {
                Step();
            }

            Assert.That(done(), Is.True, "condition not reached in time");
        }

        /// <summary>A hand-made peer: dials, says Hello, and then sends whatever the test makes it.</summary>
        INetConnection Raw(string host, string address = "s:1", bool hello = true)
        {
            INetConnection c = m_Net.Host(host).Dial(address);
            if (hello)
            {
                c.Send(NetCodec.Encode(new HelloMessage { GameVersion = "0.1.0", PlayerName = host, ModSetDigest = new byte[] { 7, 7 } }));
            }

            return c;
        }

        static List<NetMessage> Drain(INetConnection c)
        {
            var list = new List<NetMessage>();
            while (c.TryReceive(out byte[] payload))
            {
                if (payload.Length > 0 && NetCodec.TryDecode(payload, out NetMessage m, out _))
                {
                    list.Add(m);
                }
            }

            return list;
        }

        // ---------------------------------------------------------------- #497

        [Test]
        public void TheHashWindowRunsFromKeepTurnsBehindToTheTurnsAhead()
        {
            Assert.That(HashLedger.InWindow(5000, 5000, 2048), Is.True);
            Assert.That(HashLedger.InWindow(5000 - HashLedger.KeepTurns, 5000, 2048), Is.True);
            Assert.That(HashLedger.InWindow(5000 - HashLedger.KeepTurns - 1, 5000, 2048), Is.False);
            Assert.That(HashLedger.InWindow(5000 + 2048, 5000, 2048), Is.True);
            Assert.That(HashLedger.InWindow(5000 + 2049, 5000, 2048), Is.False);
            Assert.That(HashLedger.InWindow(1L << 42, 5000, 2048), Is.False);
            Assert.That(HashLedger.InWindow(-1, 0, 2048), Is.False);
        }

        [Test]
        public void AServerNeitherKeepsNorPassesOnAHashForAFarTurn()
        {
            Node s = Server();
            Step(10);
            Node c1 = Client("c1");
            StepUntil(() => c1.S.Phase == SessionPhase.Active);
            INetConnection r = Raw("r");
            StepUntil(() => s.S.Players.Count == 3);
            int rPlayer = s.S.Players.Max(p => p.Player);
            Step(5);

            long now = s.S.NextTurn;
            r.Send(NetCodec.Encode(new HashMessage { Player = 0, Turn = now + 1_000_000, Hash = 1 }));
            r.Send(NetCodec.Encode(new HashMessage { Player = 0, Turn = 1L << 40, Hash = 2 }));
            r.Send(NetCodec.Encode(new HashMessage { Player = 0, Turn = now, Hash = 3 }));
            Step(5);

            Assert.That(s.Hashes, Has.Member((rPlayer, now)), "a hash for a near turn counts");
            Assert.That(s.Hashes.Any(h => h.turn > now + 10), Is.False, "far turns are dropped by the server");
            Assert.That(c1.Hashes, Has.Member((rPlayer, now)), "and passed on");
            Assert.That(c1.Hashes.Any(h => h.turn > now + 10), Is.False, "far ones are not passed on");
            Assert.That(r.State, Is.EqualTo(NetConnectionState.Open));
        }

        static SectionHashSet Set(long turn, ulong clock, ulong people) =>
            new SectionHashSet(turn, new[] { new NetSectionHash("core.clock", clock), new NetSectionHash("people.households", people) });

        [Test]
        public void HashesForFarTurnsDoNotBlindTheDesyncTracker()
        {
            var t = new DesyncTracker(() => m_Now) { LocalPlayer = 0, Coordinator = 0, Members = () => new[] { 0, 1, 2 } };
            var found = new List<DesyncFinding>();
            t.Found += found.Add;

            SectionHashSet good = Set(9, 1, 2), bad = Set(9, 1, 3);
            t.OwnHash(good);

            // Player 2 floods hashes for turns far ahead, more than the tracker keeps.
            for (int k = 0; k < DesyncTracker.KeptTurns * 2; k++)
            {
                t.PeerHash(2, 1000 + 10 * k, 42);
            }

            t.PeerHash(1, 9, good.Combined);
            t.PeerHash(2, 9, bad.Combined);
            t.PeerSections(2, 9, bad.Sections);
            t.Update();
            Assert.That(found.Count, Is.EqualTo(1), "the real desync is still found");
            Assert.That(found[0].Turn, Is.EqualTo(9));
            Assert.That(found[0].NewlyDiverged, Is.EqualTo(new[] { 2 }));
        }

        // ---------------------------------------------------------------- #505

        [Test]
        public void AServerGamesWelcomeCarriesNoOtherPlayersTokens()
        {
            Node s = Server();
            Step(10);
            Node c1 = Client("c1");
            StepUntil(() => c1.S.Phase == SessionPhase.Active);
            Node c2 = Client("c2");
            StepUntil(() => c2.S.Phase == SessionPhase.Active);

            INetConnection r = Raw("r");
            Step(3);
            WelcomeMessage w = Drain(r).OfType<WelcomeMessage>().Single();
            Assert.That(w.Token.Length, Is.GreaterThan(0), "its own token");
            Assert.That(w.Peers.Count, Is.GreaterThanOrEqualTo(3), "it still learns who plays");
            Assert.That(w.Peers.All(p => p.Token.Length == 0), Is.True, "but nobody else's token");
        }

        // ---------------------------------------------------------------- #502

        [Test]
        public void AStrangerThatNeverSaysHelloIsClosed()
        {
            Server();
            Step(10);
            INetConnection silent = Raw("x", hello: false);
            Step(3000 / StepMs);
            Assert.That(silent.State, Is.EqualTo(NetConnectionState.Open), "a few seconds to say Hello");
            Step((LockstepSession.HelloWaitMs + 500) / StepMs);
            Assert.That(silent.State, Is.EqualTo(NetConnectionState.Closed), "however alive the link, it goes");
        }

        [Test]
        public void SilentStrangersAreCappedAndAJoinerGetsInAfterThem()
        {
            Node s = Server();
            Step(10);
            var silent = new List<INetConnection>();
            for (int i = 0; i < LockstepSession.MaxUnidentifiedLinks + 2; i++)
            {
                silent.Add(Raw("x" + i, hello: false));
            }

            Node c = Client("c");
            Step(1000 / StepMs);
            Assert.That(c.S.Phase, Is.EqualTo(SessionPhase.Joining), "the joiner waits behind the strangers");
            StepUntil(() => c.S.Phase == SessionPhase.Active, 1000);
            StepUntil(() => silent.All(x => x.State == NetConnectionState.Closed), 1000);
            Assert.That(s.S.Phase, Is.EqualTo(SessionPhase.Active));
        }

        [Test]
        public void ATcpInboxStopsReadingWhileTheGameIsBehindAndLosesNothing()
        {
            const int cap = 256 * 1024;
            const int frames = 64;
            const int frameBytes = 32 * 1024;
            using (var listener = new TcpNetListener(0, IPAddress.Loopback, maxInboxBytes: cap))
            using (TcpNetConnection sender = TcpNetConnection.Connect("127.0.0.1", listener.Port))
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                INetConnection accepted = null;
                while (watch.ElapsedMilliseconds < 5000 && !listener.TryAccept(out accepted))
                {
                    System.Threading.Thread.Sleep(5);
                }

                Assert.That(accepted, Is.Not.Null, "accepted");
                var receiver = (TcpNetConnection)accepted;
                for (int i = 0; i < frames; i++)
                {
                    var f = new byte[frameBytes];
                    f[0] = (byte)i;
                    sender.Send(f);
                }

                // The game reads nothing for a while.
                long most = 0;
                while (watch.ElapsedMilliseconds < 2000)
                {
                    most = Math.Max(most, receiver.InboxBytes);
                    System.Threading.Thread.Sleep(10);
                }

                Assert.That(most, Is.GreaterThan(0), "frames arrived");
                Assert.That(most, Is.LessThanOrEqualTo(cap + 64 * 1024 + 2 * frameBytes), "bounded");

                var got = new List<byte>();
                while (watch.ElapsedMilliseconds < 15_000 && got.Count < frames)
                {
                    while (receiver.TryReceive(out byte[] payload))
                    {
                        if (payload.Length > 0)
                        {
                            Assert.That(payload.Length, Is.EqualTo(frameBytes));
                            got.Add(payload[0]);
                        }
                    }

                    System.Threading.Thread.Sleep(2);
                }

                Assert.That(got, Is.EqualTo(Enumerable.Range(0, frames).Select(i => (byte)i).ToList()), "everything, in order, once the game reads again");
                Assert.That(receiver.State, Is.EqualTo(NetConnectionState.Open));
                receiver.Dispose();
            }
        }

        // ---------------------------------------------------------------- #504

        static SortedDictionary<int, Queue<LockstepSession.PendingCommand>> Pending(params (int issuer, int count, int bytes)[] spec)
        {
            var d = new SortedDictionary<int, Queue<LockstepSession.PendingCommand>>();
            long seq = 0;
            foreach ((int issuer, int count, int bytes) in spec)
            {
                var q = new Queue<LockstepSession.PendingCommand>();
                for (int i = 0; i < count; i++)
                {
                    q.Enqueue(new LockstepSession.PendingCommand(issuer, seq++, new byte[bytes]));
                }

                d[issuer] = q;
            }

            return d;
        }

        [Test]
        public void ATurnIsSharedRoundRobinNotLowestIssuerFirst()
        {
            // Player 1 keeps its queue full; player 2 sent a few.
            SortedDictionary<int, Queue<LockstepSession.PendingCommand>> pending = Pending((1, 3000, 1), (2, 5, 1));
            List<LockstepSession.PendingCommand> turn = LockstepSession.ShareTurn(pending, 0, NetLimits.MaxCommandsPerMessage, NetLimits.MaxCommandBytesPerMessage);
            Assert.That(turn.Count, Is.EqualTo(NetLimits.MaxCommandsPerMessage));
            Assert.That(turn.Count(p => p.Issuer == 2), Is.EqualTo(5), "player 2's commands all go in this turn");
            Assert.That(pending.ContainsKey(2), Is.False, "and nothing of it waits");
            Assert.That(turn.Select(p => p.Issuer), Is.Ordered, "listed by issuer");
            Assert.That(turn.Where(p => p.Issuer == 1).Select(p => p.Sequence), Is.Ordered, "each issuer's as they came");

            // Bytes: player 1's big commands do not keep player 2's out either.
            pending = Pending((1, 10, NetLimits.MaxCommandBytes), (2, 1, 100 * 1024));
            turn = LockstepSession.ShareTurn(pending, 0, NetLimits.MaxCommandsPerMessage, NetLimits.MaxCommandBytesPerMessage);
            Assert.That(turn.Any(p => p.Issuer == 2), Is.True);
            Assert.That(turn.Sum(p => p.Bytes.Length), Is.LessThanOrEqualTo(NetLimits.MaxCommandBytesPerMessage));

            // A command that does not fit after someone else's gets its turn: the start moves on.
            pending = Pending((1, 10, NetLimits.MaxCommandBytes), (2, 10, NetLimits.MaxCommandBytes));
            var issuers = new List<int>();
            for (long t = 0; t < 4; t++)
            {
                issuers.AddRange(LockstepSession.ShareTurn(pending, t, NetLimits.MaxCommandsPerMessage, NetLimits.MaxCommandBytesPerMessage).Select(p => p.Issuer));
            }

            Assert.That(issuers.Count(i => i == 1), Is.EqualTo(2));
            Assert.That(issuers.Count(i => i == 2), Is.EqualTo(2));
        }

        [Test]
        public void AClientWithTooManyCommandBytesWaitingIsCutOff()
        {
            Node s = Server();
            Step(10);
            INetConnection r = Raw("r");
            Step(3);
            Assert.That(Drain(r).OfType<SnapshotEndMessage>().Count(), Is.EqualTo(1), "the save came");
            r.Send(NetCodec.Encode(new SignalMessage(NetMessageKind.Ready)));
            Step(10);
            Assert.That(r.State, Is.EqualTo(NetConnectionState.Open));

            // Few commands, but big ones: more bytes than a client may have waiting.
            int count = (int)(LockstepSession.MaxPendingBytesPerClient / NetLimits.MaxCommandBytes) + 1;
            for (int i = 0; i < count; i++)
            {
                var m = new ClientCommandsMessage();
                m.Commands.Add(new NetCommand(0, new byte[NetLimits.MaxCommandBytes]));
                r.Send(NetCodec.Encode(m));
            }

            Step(2);
            Assert.That(r.State, Is.EqualTo(NetConnectionState.Closed), "cut off");
            Assert.That(s.S.Phase, Is.EqualTo(SessionPhase.Active));
        }

        // ---------------------------------------------------------------- #498

        sealed class OneLink : ILobbyLink
        {
            public LobbySessionKind Kind => LobbySessionKind.Mesh;
            public int LocalPlayer => 0;
            public int Coordinator => 0;
            public IReadOnlyList<LobbyMember> Members => new[] { new LobbyMember { Number = 0, Name = "Ana", Connected = true }, new LobbyMember { Number = 1, Name = "Rui", Connected = true } };
            public readonly List<byte[]> Sent = new List<byte[]>();
            public event Action<int, byte[]> Received;

            public void Send(byte[] data) => Sent.Add(data);

            public void From(int player, byte[] data) => Received?.Invoke(player, data);

            public int SentOf(LobbyEnvelopeKind kind) => Sent.Count(d => d.Length > 0 && d[0] == (byte)kind);
        }

        [Test]
        public void APlayerCannotSayTheCoordinatorLeft()
        {
            var link = new OneLink();
            var a = new LobbyController(link, LobbyState.Create(LobbySessionKind.Mesh, "Ana", new[] { (LobbyState.GovernedMunicipality, "Lisboa") }), () => m_Now);
            a.Poll();
            Assert.That(a.State.Player(1)?.Connected, Is.True, "player 1 admitted");
            int applied = link.SentOf(LobbyEnvelopeKind.Applied);

            link.From(1, LobbyEnvelope.Change(LobbyEnvelopeKind.Request, LobbyChange.Leave(1, 0)));
            Assert.That(a.State.Player(0).Connected, Is.True, "player 0 is still in its lobby");
            Assert.That(link.SentOf(LobbyEnvelopeKind.Applied), Is.EqualTo(applied), "nothing sequenced");

            Assert.That(a.Request(LobbyChange.Leave(0, 1)), Is.Not.Null, "nor does the local player speak for others");

            link.From(1, LobbyEnvelope.Change(LobbyEnvelopeKind.Request, LobbyChange.Leave(1, 1)));
            Assert.That(a.State.Player(1).Connected, Is.False, "a player still says they left");
        }

        [Test]
        public void NeedFullIsAnsweredAtMostOnceASecond()
        {
            var link = new OneLink();
            var a = new LobbyController(link, LobbyState.Create(LobbySessionKind.Mesh, "Ana", new[] { (LobbyState.GovernedMunicipality, "Lisboa") }), () => m_Now);
            a.Poll();
            m_Now += 5000;
            int before = link.SentOf(LobbyEnvelopeKind.Full);
            for (int i = 0; i < 50; i++)
            {
                link.From(1, LobbyEnvelope.Empty(LobbyEnvelopeKind.NeedFull));
            }

            a.Poll();
            Assert.That(link.SentOf(LobbyEnvelopeKind.Full) - before, Is.EqualTo(1), "one answer for the flood");
            m_Now += LobbyController.FullAnswerEveryMs / 2;
            link.From(1, LobbyEnvelope.Empty(LobbyEnvelopeKind.NeedFull));
            a.Poll();
            Assert.That(link.SentOf(LobbyEnvelopeKind.Full) - before, Is.EqualTo(1), "not yet");
            m_Now += LobbyController.FullAnswerEveryMs;
            a.Poll();
            Assert.That(link.SentOf(LobbyEnvelopeKind.Full) - before, Is.EqualTo(2), "the ask waited, then was answered");
            a.Poll();
            Assert.That(link.SentOf(LobbyEnvelopeKind.Full) - before, Is.EqualTo(2), "once");
        }

        [Test]
        public void AStarServerPassesOnOnlySoMuchOfAClientsLobbyBytes()
        {
            Node s = Server();
            Step(10);
            Node c1 = Client("c1");
            StepUntil(() => c1.S.Phase == SessionPhase.Active);
            int heard = 0;
            c1.S.LobbyReceived += (p, d) => heard++;
            INetConnection r = Raw("r");
            Step(5);

            for (int i = 0; i < 5000; i++)
            {
                r.Send(NetCodec.Encode(new LobbyMessage { Data = new byte[] { 6 } }));
            }

            Step(2);
            Assert.That(heard, Is.GreaterThan(0), "some pass");
            Assert.That(heard, Is.LessThanOrEqualTo(LockstepSession.LobbyRelayBurstBytes / NetRateBudget.MinCost + 100), "a flood does not");
        }
    }
}
