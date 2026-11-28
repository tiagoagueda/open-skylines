using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using NUnit.Framework;
using OpenSkylines.Core.Net;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Lockstep sessions of both kinds (issue #371): a serverless mesh and a
    /// server game, on the in-memory network with a test clock, and once each
    /// over real TCP on 127.0.0.1. Each machine runs a stand-in game whose
    /// state is a hash of every entry applied at every tick. Plain C#.
    /// </summary>
    public class LockstepSessionTests
    {
        const int StepMs = 33;

        long m_Now;
        LoopbackNetwork m_Net;
        List<Machine> m_Machines;

        [SetUp]
        public void SetUp()
        {
            m_Now = 1000;
            m_Net = new LoopbackNetwork();
            m_Machines = new List<Machine>();
        }

        long Clock() => m_Now;

        static SessionSettings Settings(SessionKind kind) => new SessionSettings { Kind = kind, TimeoutMs = 3000, HeartbeatMs = 250 };

        static LocalIdentity Me(string name) => new LocalIdentity { PlayerName = name, GameVersion = "0.1.0", ModSetDigest = new byte[] { 7, 7 } };

        /// <summary>A stand-in for the game on one machine.</summary>
        sealed class Machine
        {
            public string Name;
            public LockstepSession S;
            public bool Frozen;
            public ulong State = 14695981039346656037UL;
            public ulong StartTick;
            public bool Loaded;

            /// <summary>Entries applied, as "tick kind player bytes".</summary>
            public readonly List<(ulong tick, string entry)> Log = new List<(ulong, string)>();
            public readonly Dictionary<ulong, ulong> StateAt = new Dictionary<ulong, ulong>();
            public readonly List<string> Desyncs = new List<string>();
            public int Sent;
            public ulong Corrupt;

            public void Pump(int maxTicks = 1)
            {
                if (Frozen || S.Phase == SessionPhase.Ended)
                {
                    return;
                }

                S.Poll();
                foreach (int p in S.SnapshotRequests.ToArray())
                {
                    S.SendSnapshot(p, BitConverter.GetBytes(State));
                }

                if (S.TryTakeSnapshot(out ulong tick, out byte[] save))
                {
                    State = BitConverter.ToUInt64(save, 0);
                    StartTick = tick;
                    Loaded = true;
                }

                int budget = maxTicks + (S.Phase == SessionPhase.CatchingUp || S.TurnsAhead() > S.Settings.InputDelayTurns + 1 ? 12 : 0);
                while (budget-- > 0 && S.TryRunTick(out ulong t, out IReadOnlyList<TurnEntry> entries))
                {
                    foreach (TurnEntry e in entries)
                    {
                        Log.Add((t, e.ToString()));
                        foreach (char c in e.ToString())
                        {
                            State = (State ^ c) * 1099511628211UL;
                        }
                    }

                    State = (State ^ t) * 1099511628211UL ^ Corrupt;
                    StateAt[t] = State;
                    if (S.IsTurnStart(t + 1))
                    {
                        long turn = S.TurnOf(t);
                        if (S.IsHashTurn(turn))
                        {
                            S.ReportHash(turn, State);
                        }
                    }
                }
            }

            public void Command()
            {
                Sent++;
                S.QueueCommand(new byte[] { (byte)(S.LocalPlayer + 1), (byte)Sent, (byte)(Sent >> 8) });
            }

            public IEnumerable<string> From(ulong tick) => Log.Where(x => x.tick >= tick).Select(x => x.tick + " " + x.entry);
        }

        Machine Add(string name, LockstepSession s)
        {
            var m = new Machine { Name = name, S = s, Loaded = s.Phase == SessionPhase.Active };
            s.DesyncDetected += (p, t, a, b) => m.Desyncs.Add($"{p}@{t}");
            m_Machines.Add(m);
            return m;
        }

        Machine Create(string host, SessionKind kind, bool serverPlays = true)
        {
            LoopbackListener l = m_Net.Host(host).Listen(1);
            return Add(host, LockstepSession.Create(Settings(kind), Me(host.ToUpperInvariant()), l, serverPlays, Clock));
        }

        Machine JoinMesh(string host, string address, int returning = LockstepSession.NoPlayer, byte[] token = null)
        {
            LoopbackHost h = m_Net.Host(host);
            LoopbackListener l = h.Listen(0);
            return Add(host, LockstepSession.Join(address, Me(host.ToUpperInvariant()), h, l, returning, token, Clock));
        }

        Machine JoinStar(string host, string address)
        {
            LoopbackHost h = m_Net.Host(host);
            return Add(host, LockstepSession.Join(address, Me(host.ToUpperInvariant()), h, null, LockstepSession.NoPlayer, null, Clock));
        }

        /// <summary>Advances the test clock one tick's time and lets every machine run.</summary>
        void Step(int steps = 1, Action each = null)
        {
            for (int i = 0; i < steps; i++)
            {
                m_Now += StepMs;
                foreach (Machine m in m_Machines.ToArray())
                {
                    m.Pump();
                }

                each?.Invoke();
            }
        }

        void StepUntil(Func<bool> done, int maxSteps = 3000, Action each = null)
        {
            for (int i = 0; i < maxSteps && !done(); i++)
            {
                Step(1, each);
            }

            Assert.That(done(), Is.True, "condition not reached in time");
        }

        /// <summary>Every live machine, now and then, queues a command.</summary>
        Action Chatter(int every = 7)
        {
            int n = 0;
            return () =>
            {
                n++;
                foreach (Machine m in m_Machines)
                {
                    if (!m.Frozen && m.S.Phase == SessionPhase.Active && m.S.LocalPlayer >= 0 && (n + m.S.LocalPlayer * 3) % every == 0)
                    {
                        m.Command();
                    }
                }
            };
        }

        /// <summary>All the given machines applied the same entries at the same ticks, from the last one to start.</summary>
        static void AssertSameStreams(params Machine[] ms)
        {
            ulong from = ms.Max(m => m.StartTick);
            ulong to = ms.Min(m => m.S.NextTick);
            Assert.That(to, Is.GreaterThan(from + 30), "they ran together for a while");
            List<string> first = ms[0].From(from).Where(x => ulong.Parse(x.Split(' ')[0]) < to).ToList();
            foreach (Machine m in ms.Skip(1))
            {
                List<string> other = m.From(from).Where(x => ulong.Parse(x.Split(' ')[0]) < to).ToList();
                Assert.That(other, Is.EqualTo(first), $"{m.Name} applied what {ms[0].Name} applied");
                Assert.That(m.StateAt[to - 1], Is.EqualTo(ms[0].StateAt[to - 1]), $"{m.Name} has {ms[0].Name}'s state");
            }

            Assert.That(first.Count(x => x.Contains(":")), Is.GreaterThan(0), "commands really went through");
        }

        static int CommandsFrom(Machine m, int player) => m.Log.Count(x => x.entry.StartsWith(player + ":", StringComparison.Ordinal));

        // ---------------------------------------------------------------- mesh

        Machine[] ThreeMeshPeers()
        {
            Machine a = Create("a", SessionKind.Mesh);
            Step(20, Chatter());
            Machine b = JoinMesh("b", "a:1");
            StepUntil(() => b.S.Phase == SessionPhase.Active, each: Chatter());
            Machine c = JoinMesh("c", "a:1");
            StepUntil(() => c.S.Phase == SessionPhase.Active, each: Chatter());
            return new[] { a, b, c };
        }

        [Test]
        public void MeshPeersRunIdenticalTurnStreams()
        {
            Machine[] p = ThreeMeshPeers();
            Assert.That(p.Select(m => m.S.LocalPlayer), Is.EqualTo(new[] { 0, 1, 2 }));
            Step(300, Chatter());
            AssertSameStreams(p);
            foreach (Machine m in p)
            {
                Assert.That(m.Desyncs, Is.Empty);
                Assert.That(m.S.IsCoordinator, Is.EqualTo(m.S.LocalPlayer == 0));
            }

            // Every command player 2 sent before the last few turns arrived, once, everywhere.
            Assert.That(CommandsFrom(p[0], 2), Is.GreaterThan(p[2].Sent - 5));
            Assert.That(p[0].Log.Any(x => x.entry == "PlayerJoined(2)"), Is.True);
            Assert.That(p[2].Log.Any(x => x.entry == "PlayerJoined(2)"), Is.True, "the joiner sees its own join");
        }

        [Test]
        public void MeshCommandsWaitForTheInputDelay()
        {
            Machine a = Create("a", SessionKind.Mesh);
            Step(10);
            long queuedAt = a.S.NextTurn;
            a.Command();
            Step(30);
            (ulong tick, string entry) hit = a.Log.First(x => x.entry.StartsWith("0:", StringComparison.Ordinal));
            long ranIn = a.S.TurnOf(hit.tick);
            Assert.That(ranIn, Is.GreaterThanOrEqualTo(queuedAt + a.S.Settings.InputDelayTurns));
            Assert.That(ranIn, Is.LessThanOrEqualTo(queuedAt + a.S.Settings.InputDelayTurns + 1));
        }

        /// <summary>The process dies (or the network to it): its links go silent, keepalives too.</summary>
        void Kill(Machine m)
        {
            m.Frozen = true;
            m_Net.Kill(m.Name);
        }

        /// <summary>Steps for <paramref name="ms"/> of test time.</summary>
        void StepFor(int ms, Action each = null) => Step(ms / StepMs + 1, each);

        [Test]
        public void ABusyMeshPeerIsWaitedForNotDropped()
        {
            Machine[] p = ThreeMeshPeers();
            Step(30, Chatter());

            // C's game stops polling for 15 s (five times the timeout), its network alive.
            p[2].Frozen = true;
            Step(40);
            ulong a1 = p[0].S.NextTick;
            StepFor(15_000);
            Assert.That(p[0].S.NextTick, Is.EqualTo(a1), "A waits");
            Assert.That(p[0].S.WaitingFor, Is.EqualTo(new[] { 2 }), "and says for whom");
            Assert.That(p[1].S.WaitingFor, Is.EqualTo(new[] { 2 }));
            Assert.That(p.Any(m => m.Log.Any(x => x.entry.StartsWith("PlayerDropped", StringComparison.Ordinal))), Is.False, "nobody is dropped");
            p[2].Frozen = false;
            Step(120, Chatter());
            Assert.That(p.All(m => m.S.Phase == SessionPhase.Active), Is.True);
            Assert.That(p[0].S.NextTick, Is.GreaterThan(a1 + 20), "all go on together");
            Assert.That(p.Any(m => m.Log.Any(x => x.entry.StartsWith("PlayerDropped", StringComparison.Ordinal))), Is.False);
            AssertSameStreams(p);
        }

        [Test]
        public void AMachineThatStallsItselfDropsNobody()
        {
            Machine[] p = ThreeMeshPeers();
            Step(30, Chatter());

            // The coordinator's own frame takes 15 s; the others wait for it meanwhile.
            p[0].Frozen = true;
            StepFor(15_000);
            p[0].Frozen = false;
            Step(150, Chatter());
            Assert.That(p.All(m => m.S.Phase == SessionPhase.Active), Is.True);
            Assert.That(p.Any(m => m.Log.Any(x => x.entry.StartsWith("PlayerDropped", StringComparison.Ordinal))), Is.False, "nobody is dropped");
            Assert.That(p[0].S.IsCoordinator, Is.True);
            AssertSameStreams(p);
        }

        [Test]
        public void ABusyStarClientIsWaitedForNotDropped()
        {
            Machine[] p = ServerAndThreeClients(true);
            Step(30, Chatter());
            p[2].Frozen = true;
            StepFor(15_000);
            Assert.That(p[0].S.WaitingFor, Is.EqualTo(new[] { 2 }), "the server waits for it");
            p[2].Frozen = false;
            Step(150, Chatter());
            Assert.That(p.Any(m => m.Log.Any(x => x.entry.StartsWith("PlayerDropped", StringComparison.Ordinal))), Is.False);
            AssertSameStreams(p);
        }

        [Test]
        public void ADeadMeshPeerIsDroppedAtTheSameTurnEverywhere()
        {
            Machine[] p = ThreeMeshPeers();
            Step(30, Chatter());
            Kill(p[2]);
            StepUntil(() => p[0].Log.Any(x => x.entry == "PlayerDropped(2)"), each: Chatter());
            Step(60, Chatter());
            ulong at0 = p[0].Log.First(x => x.entry == "PlayerDropped(2)").tick;
            ulong at1 = p[1].Log.First(x => x.entry == "PlayerDropped(2)").tick;
            Assert.That(at1, Is.EqualTo(at0));
            AssertSameStreams(p[0], p[1]);
            Assert.That(p[0].S.Players.First(i => i.Player == 2).Member, Is.False);

            // Back from the dead: its links stay silent, so it finds itself alone and out.
            p[2].Frozen = false;
            StepUntil(() => p[2].S.Phase == SessionPhase.Ended);
            Assert.That(p[2].S.Phase, Is.EqualTo(SessionPhase.Ended));
            Assert.That(p[2].S.EndReason, Is.EqualTo(SessionEndReason.Dropped));
        }

        [Test]
        public void ADroppedMeshPlayerReturnsWithTheSameNumber()
        {
            Machine[] p = ThreeMeshPeers();
            Step(20, Chatter());
            byte[] token = p[2].S.RejoinToken;
            p[2].S.Leave();
            m_Machines.Remove(p[2]);
            StepUntil(() => p[0].Log.Any(x => x.entry == "PlayerDropped(2)"), each: Chatter());
            Machine back = JoinMesh("c2", "a:1", 2, token);
            StepUntil(() => back.S.Phase == SessionPhase.Active, each: Chatter());
            Assert.That(back.S.LocalPlayer, Is.EqualTo(2));
            Step(100, Chatter());
            Assert.That(p[0].Log.Any(x => x.entry == "PlayerReturned(2)"), Is.True);
            AssertSameStreams(p[0], p[1], back);
        }

        [Test]
        public void TheCoordinatorRoleMovesOnWhenItsHolderGoes()
        {
            Machine[] p = ThreeMeshPeers();
            Step(30, Chatter());
            Kill(p[0]);
            StepUntil(() => p[1].Log.Any(x => x.entry == "PlayerDropped(0)") && p[2].Log.Any(x => x.entry == "PlayerDropped(0)"), each: Chatter());
            Assert.That(p[1].S.IsCoordinator, Is.True);
            Assert.That(p[2].S.Coordinator, Is.EqualTo(1));
            Assert.That(p[1].Log.First(x => x.entry == "PlayerDropped(0)").tick, Is.EqualTo(p[2].Log.First(x => x.entry == "PlayerDropped(0)").tick));

            // A newcomer knocking at C's door is sent on to B, the coordinator now.
            Machine d = JoinMesh("d", "c:1");
            StepUntil(() => d.S.Phase == SessionPhase.Active, each: Chatter());
            Assert.That(d.S.LocalPlayer, Is.EqualTo(3));
            Step(100, Chatter());
            AssertSameStreams(p[1], p[2], d);
        }

        [Test]
        public void InASplitOnlyTheSideWithTheQuorumGoesOn()
        {
            Machine[] p = ThreeMeshPeers();
            Step(30, Chatter());
            m_Net.Cut("a", "b");
            m_Net.Cut("a", "c");
            StepUntil(() => p[1].Log.Any(x => x.entry == "PlayerDropped(0)"), each: Chatter());
            ulong aStuck = p[0].S.NextTick;
            Step(100, Chatter());
            Assert.That(p[0].S.NextTick, Is.EqualTo(aStuck), "A, alone, stops");
            Assert.That(p[0].S.HasQuorum, Is.False, "and says why");
            Assert.That(p[0].Log.Any(x => x.entry.StartsWith("PlayerDropped", StringComparison.Ordinal)), Is.False, "A dropped nobody");
            Assert.That(p[1].S.HasQuorum && p[2].S.HasQuorum, Is.True);
            AssertSameStreams(p[1], p[2]);
        }

        [Test]
        public void MeshPeersCompareHashesAndNoticeADesync()
        {
            Machine[] p = ThreeMeshPeers();
            Step(60, Chatter());
            Assert.That(p.All(m => m.Desyncs.Count == 0), Is.True);
            p[1].Corrupt = 1;
            Step(60, Chatter());
            Assert.That(p[0].Desyncs.Any(x => x.StartsWith("1@", StringComparison.Ordinal)), Is.True, "A sees B differ");
            Assert.That(p[2].Desyncs.Any(x => x.StartsWith("1@", StringComparison.Ordinal)), Is.True, "so does C");
            Assert.That(p[1].Desyncs.Count, Is.GreaterThan(0), "and B sees both others differ");
        }

        [Test]
        public void JoinersWithAnotherVersionOrModSetAreRefused()
        {
            Create("a", SessionKind.Mesh);
            LoopbackHost h = m_Net.Host("x");
            var wrongVersion = Add("x", LockstepSession.Join("a:1", new LocalIdentity { PlayerName = "X", GameVersion = "9.9.9", ModSetDigest = new byte[] { 7, 7 } }, h, h.Listen(0), clock: Clock));
            var wrongMods = Add("y", LockstepSession.Join("a:1", new LocalIdentity { PlayerName = "Y", GameVersion = "0.1.0", ModSetDigest = new byte[] { 1 } }, h, h.Listen(0), clock: Clock));
            var noListener = Add("z", LockstepSession.Join("a:1", Me("Z"), h, null, clock: Clock));
            Step(10);
            Assert.That(wrongVersion.S.EndReason, Is.EqualTo(SessionEndReason.Refused));
            Assert.That(wrongVersion.S.EndText, Does.Contain("GameVersionMismatch"));
            Assert.That(wrongMods.S.EndText, Does.Contain("ModSetMismatch"));
            Assert.That(noListener.S.EndText, Does.Contain("NoListener"));
        }

        [Test]
        public void MalformedInputClosesOnlyThatConnection()
        {
            Machine a = Create("a", SessionKind.Mesh);
            INetConnection junk = m_Net.Host("x").Dial("a:1");
            junk.Send(new byte[] { 0xFF, 1, 2, 3 });
            INetConnection lie = m_Net.Host("y").Dial("a:1");
            lie.Send(NetCodec.Encode(new InputMessage { Player = 5, Turn = 1 })); // not a Hello
            INetConnection big = m_Net.Host("z").Dial("a:1");
            var w = new NetWriter();
            w.U8((byte)NetMessageKind.Hello);
            w.U32(HelloMessage.Magic);
            w.U16(NetCodec.ProtocolVersion);
            w.U16(60_000); // a version string far over its bound
            big.Send(w.ToArray());
            Step(5);
            Assert.That(junk.State, Is.EqualTo(NetConnectionState.Closed));
            Assert.That(lie.State, Is.EqualTo(NetConnectionState.Closed));
            Assert.That(big.State, Is.EqualTo(NetConnectionState.Closed));
            Assert.That(a.S.Phase, Is.EqualTo(SessionPhase.Active));
            Machine b = JoinMesh("b", "a:1");
            StepUntil(() => b.S.Phase == SessionPhase.Active);
        }

        // ---------------------------------------------------------------- star

        Machine[] ServerAndThreeClients(bool serverPlays)
        {
            Machine s = Create("s", SessionKind.Star, serverPlays);
            Step(10, Chatter());
            var all = new List<Machine> { s };
            foreach (string c in new[] { "c1", "c2", "c3" })
            {
                Machine m = JoinStar(c, "s:1");
                StepUntil(() => m.S.Phase == SessionPhase.Active, each: Chatter());
                all.Add(m);
            }

            return all.ToArray();
        }

        [Test]
        public void StarClientsAndServerRunIdenticalTurnStreams()
        {
            Machine[] p = ServerAndThreeClients(true);
            Assert.That(p.Select(m => m.S.LocalPlayer), Is.EqualTo(new[] { 0, 1, 2, 3 }));
            Assert.That(p[2].S.Kind, Is.EqualTo(SessionKind.Star), "the joiner follows the game's kind");
            Assert.That(p[0].S.IsServer && p[0].S.IsCoordinator, Is.True);
            Step(300, Chatter());
            AssertSameStreams(p);
            Assert.That(CommandsFrom(p[0], 3), Is.GreaterThan(p[3].Sent - 10));
            Assert.That(p.All(m => m.Desyncs.Count == 0), Is.True);
        }

        [Test]
        public void ADedicatedServerHasNoPlayerOfItsOwn()
        {
            Machine[] p = ServerAndThreeClients(false);
            Assert.That(p[0].S.LocalPlayer, Is.EqualTo(LockstepSession.NoPlayer));
            Assert.That(p.Skip(1).Select(m => m.S.LocalPlayer), Is.EqualTo(new[] { 0, 1, 2 }), "the lobby's numbers, from 0");
            Step(200, Chatter());
            AssertSameStreams(p);
        }

        [Test]
        public void AGameHoldsSixteenPlayersAtMost()
        {
            LoopbackListener l = m_Net.Host("s").Listen(1);
            SessionSettings settings = Settings(SessionKind.Star);
            settings.MaxPlayers = 16;
            Add("s", LockstepSession.Create(settings, Me("S"), l, true, Clock));
            var joiners = new List<Machine>();
            for (int i = 0; i < 16; i++)
            {
                joiners.Add(JoinStar("c" + i, "s:1"));
            }

            Step(20);
            List<int> numbers = joiners.Where(m => m.S.Phase != SessionPhase.Ended).Select(m => m.S.LocalPlayer).ToList();
            Assert.That(numbers.Count, Is.EqualTo(15), "the server's player and 15 more");
            Assert.That(numbers.Distinct().Count(), Is.EqualTo(15));
            Assert.That(numbers.All(n => n >= 1 && n <= 15), Is.True, "the lobby's numbers");
            Machine refused = joiners.Single(m => m.S.Phase == SessionPhase.Ended);
            Assert.That(refused.S.EndText, Does.Contain("Full"));
        }

        [Test]
        public void StarCommandsWaitForTheInputDelay()
        {
            Machine s = Create("s", SessionKind.Star);
            Step(10);
            long queuedAt = s.S.NextTurn;
            s.Command();
            Step(30);
            long ranIn = s.S.TurnOf(s.Log.First(x => x.entry.StartsWith("0:", StringComparison.Ordinal)).tick);
            Assert.That(ranIn, Is.GreaterThanOrEqualTo(queuedAt + s.S.Settings.InputDelayTurns));
            Assert.That(ranIn, Is.LessThanOrEqualTo(queuedAt + s.S.Settings.InputDelayTurns + 1));
        }

        [Test]
        public void ADeadStarClientIsDroppedAtTheSameTurnEverywhere()
        {
            Machine[] p = ServerAndThreeClients(true);
            Step(30, Chatter());
            Kill(p[2]);
            StepUntil(() => p[0].Log.Any(x => x.entry == "PlayerDropped(2)"), each: Chatter());
            Step(60, Chatter());
            ulong at = p[0].Log.First(x => x.entry == "PlayerDropped(2)").tick;
            Assert.That(p[1].Log.First(x => x.entry == "PlayerDropped(2)").tick, Is.EqualTo(at));
            Assert.That(p[3].Log.First(x => x.entry == "PlayerDropped(2)").tick, Is.EqualTo(at));
            AssertSameStreams(p[0], p[1], p[3]);
        }

        [Test]
        public void StarClientsEndWhenTheServerGoes()
        {
            Machine[] p = ServerAndThreeClients(true);
            p[0].S.Leave();
            Step(5);
            Assert.That(p[1].S.Phase, Is.EqualTo(SessionPhase.Ended));
            Assert.That(p[1].S.EndReason, Is.EqualTo(SessionEndReason.ServerLost));
        }

        // ---------------------------------------------------------------- real TCP

        [Test]
        public void MeshOverTcp()
        {
            RealTcp(SessionKind.Mesh);
        }

        [Test]
        public void StarOverTcp()
        {
            RealTcp(SessionKind.Star);
        }

        void RealTcp(SessionKind kind)
        {
            var settings = new SessionSettings { Kind = kind, TimeoutMs = 5000, HeartbeatMs = 200 };
            var listeners = new List<TcpNetListener>();
            TcpNetListener NewListener()
            {
                var l = new TcpNetListener(0, IPAddress.Loopback);
                listeners.Add(l);
                return l;
            }

            try
            {
                var dialer = new TcpNetDialer();
                TcpNetListener hostListener = NewListener();
                Machine host = Add("host", LockstepSession.Create(settings, Me("Host"), hostListener));
                string address = "127.0.0.1:" + hostListener.Port;
                Machine one = Add("one", LockstepSession.Join(address, Me("One"), dialer, kind == SessionKind.Mesh ? NewListener() : null));
                Machine two = Add("two", LockstepSession.Join(address, Me("Two"), dialer, kind == SessionKind.Mesh ? NewListener() : null));
                Action chatter = Chatter(5);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (watch.ElapsedMilliseconds < 20_000 && !(one.S.Phase == SessionPhase.Active && two.S.Phase == SessionPhase.Active && one.S.NextTick > one.StartTick + 60 && two.S.NextTick > two.StartTick + 60))
                {
                    foreach (Machine m in m_Machines)
                    {
                        m.Pump(3);
                    }

                    chatter();
                    System.Threading.Thread.Sleep(5);
                }

                Assert.That(one.S.Phase, Is.EqualTo(SessionPhase.Active), one.S.EndText);
                Assert.That(two.S.Phase, Is.EqualTo(SessionPhase.Active), two.S.EndText);

                // Let everyone reach the same tick, then compare.
                ulong target = m_Machines.Max(m => m.S.NextTick) + 30;
                while (watch.ElapsedMilliseconds < 25_000 && m_Machines.Any(m => m.S.NextTick < target))
                {
                    foreach (Machine m in m_Machines)
                    {
                        if (m.S.NextTick < target)
                        {
                            m.Pump(3);
                        }
                        else
                        {
                            m.S.Poll();
                        }
                    }

                    System.Threading.Thread.Sleep(2);
                }

                AssertSameStreams(host, one, two);
                foreach (Machine m in m_Machines)
                {
                    m.S.Dispose();
                }
            }
            finally
            {
                foreach (TcpNetListener l in listeners)
                {
                    l.Dispose();
                }
            }
        }
    }
}
