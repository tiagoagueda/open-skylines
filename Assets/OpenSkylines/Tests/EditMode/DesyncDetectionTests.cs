using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Multiplayer;
using OpenSkylines.Core.Net;
using NetKind = OpenSkylines.Core.Net.SessionKind;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Desync detection (issue #372): which sections each hash round covers,
    /// who is right when hashes differ, the tracker that asks for section
    /// hashes and names the sections that differ, repeated desyncs, the
    /// report file's format and the SectionHashes message; then the whole
    /// exchange over in-memory sessions of both kinds. Plain C#; runs in Unity
    /// and with <c>dotnet test DotNet/OpenSkylines.Pure.sln</c>.
    /// </summary>
    public class DesyncDetectionTests
    {
        // ---------------------------------------------------------------- the plan

        static readonly string[] Ids =
        {
            "core.clock", "core.map", "core.roads", "core.notifications", "camera.bookmarks", "zoning.buildings",
            "people.households", "traffic.agents", "economy.world", "politics", "sky.weather", "utilities.networks",
        };

        [Test]
        public void EveryRoundHashesTheClockAndACycleCoversEverySimulationSectionOnce()
        {
            int perRound = 3;
            var rotating = Ids.Where(id => id != "core.clock" && !DesyncHashPlan.LocalOnly.Contains(id)).ToList();
            int cycle = DesyncHashPlan.Cycle(rotating.Count, perRound);
            Assert.That(cycle, Is.EqualTo(3), "9 sections, 3 a round");

            var seen = new List<string>();
            for (long round = 0; round < cycle; round++)
            {
                List<string> w = DesyncHashPlan.Window(Ids, round, perRound);
                Assert.That(w, Has.Member("core.clock"));
                Assert.That(w, Has.No.Member("core.notifications"));
                Assert.That(w, Has.No.Member("camera.bookmarks"));
                Assert.That(w.Count, Is.LessThanOrEqualTo(perRound + 1));
                seen.AddRange(w.Where(id => id != "core.clock"));
            }

            Assert.That(seen, Is.EquivalentTo(rotating), "each once");
            Assert.That(DesyncHashPlan.Window(Ids, cycle, perRound), Is.EqualTo(DesyncHashPlan.Window(Ids, 0, perRound)), "and round again");
            Assert.That(DesyncHashPlan.Window(Ids.Reverse(), 1, perRound), Is.EqualTo(DesyncHashPlan.Window(Ids, 1, perRound)), "whatever order the sections came in");
            Assert.That(DesyncHashPlan.Window(Ids, 5, 0).Count, Is.EqualTo(rotating.Count + 1), "0 a round: everything");
        }

        [Test]
        public void TheRoundFollowsTheSessionsHashTurns()
        {
            Assert.That(DesyncHashPlan.RoundOf(9, 10), Is.EqualTo(1));
            Assert.That(DesyncHashPlan.RoundOf(19, 10), Is.EqualTo(2));
            Assert.That(DesyncHashPlan.RoundOf(29, 10), Is.EqualTo(3));
        }

        [Test]
        public void SectionSetsHashTheirContentAndOrderDoesNotMatter()
        {
            var a = new SectionHashSet(9, new[] { new NetSectionHash("b", 2), new NetSectionHash("a", 1) });
            var b = new SectionHashSet(9, new[] { new NetSectionHash("a", 1), new NetSectionHash("b", 2) });
            var c = new SectionHashSet(9, new[] { new NetSectionHash("a", 1), new NetSectionHash("b", 3) });
            Assert.That(a.Combined, Is.EqualTo(b.Combined));
            Assert.That(a.Combined, Is.Not.EqualTo(c.Combined));
            Assert.That(a.Sections.Select(s => s.Id), Is.EqualTo(new[] { "a", "b" }));
            Assert.That(SectionHashSet.HashSection("x", 1, new byte[] { 1, 2, 3 }), Is.Not.EqualTo(SectionHashSet.HashSection("x", 2, new byte[] { 1, 2, 3 })), "the layout version counts");
            Assert.That(SectionHashSet.HashSection("x", 1, new byte[] { 1, 2, 3 }), Is.Not.EqualTo(SectionHashSet.HashSection("x", 1, new byte[] { 1, 2, 4 })));
        }

        [Test]
        public void TheDigestIsStableAndSeesEveryByte()
        {
            var data = new byte[1001];
            for (int i = 0; i < data.Length; i++) data[i] = (byte)(i * 31);
            ulong h = StateDigest.Hash(data);
            Assert.That(StateDigest.Hash((byte[])data.Clone()), Is.EqualTo(h));
            for (int i = 0; i < data.Length; i += 97)
            {
                var other = (byte[])data.Clone();
                other[i] ^= 1;
                Assert.That(StateDigest.Hash(other), Is.Not.EqualTo(h), "byte " + i);
            }

            Assert.That(StateDigest.Hash(data.Take(1000).ToArray()), Is.Not.EqualTo(h), "and the length");
            Assert.That(StateDigest.Hash(new byte[0]), Is.Not.EqualTo(StateDigest.Hash(new byte[1])));
        }

        // ---------------------------------------------------------------- who is right

        static Dictionary<int, ulong> H(params (int player, ulong hash)[] hs) => hs.ToDictionary(x => x.player, x => x.hash);

        [Test]
        public void TheMajorityIsRightInAMesh()
        {
            DesyncVerdict v = DesyncJudge.Judge(9, H((0, 5), (1, 6), (2, 5)), 0, false);
            Assert.That(v.InSync, Is.False);
            Assert.That(v.Reference, Is.EqualTo(5UL));
            Assert.That(v.ReferencePlayers, Is.EqualTo(new[] { 0, 2 }));
            Assert.That(v.Diverged, Is.EqualTo(new[] { 1 }));

            v = DesyncJudge.Judge(9, H((0, 6), (1, 5), (2, 5)), 0, false);
            Assert.That(v.Diverged, Is.EqualTo(new[] { 0 }), "the coordinator too, when it is alone");
        }

        [Test]
        public void ATieGoesToTheCoordinatorSoInATwoPlayerGameTheCoordinatorWins()
        {
            Assert.That(DesyncJudge.Judge(9, H((0, 5), (1, 6)), 0, false).Diverged, Is.EqualTo(new[] { 1 }));
            Assert.That(DesyncJudge.Judge(9, H((0, 5), (1, 6)), 1, false).Diverged, Is.EqualTo(new[] { 0 }), "whoever coordinates");
            Assert.That(DesyncJudge.Judge(9, H((0, 5), (1, 5), (2, 6), (3, 6)), 2, false).Diverged, Is.EqualTo(new[] { 0, 1 }));
            Assert.That(DesyncJudge.Judge(9, H((0, 7), (1, 5), (2, 6)), -1, false).Diverged, Is.EqualTo(new[] { 1, 2 }), "no coordinator heard: the lowest player's group");
        }

        [Test]
        public void InAServerGameTheServerIsAlwaysRight()
        {
            DesyncVerdict v = DesyncJudge.Judge(9, H((0, 6), (1, 5), (2, 5)), 0, true);
            Assert.That(v.Diverged, Is.EqualTo(new[] { 1, 2 }));
            v = DesyncJudge.Judge(9, H((-1, 6), (0, 5), (1, 6)), -1, true);
            Assert.That(v.Diverged, Is.EqualTo(new[] { 0 }), "a dedicated server too");
        }

        [Test]
        public void EqualHashesAreInSync()
        {
            DesyncVerdict v = DesyncJudge.Judge(9, H((0, 5), (1, 5), (2, 5)), 0, false);
            Assert.That(v.InSync, Is.True);
            Assert.That(v.ReferencePlayers.Count, Is.EqualTo(3));
        }

        [Test]
        public void DifferingSectionsAreThoseWithAnotherHashOrOnlyOnOneSide()
        {
            var a = new[] { new NetSectionHash("core.clock", 1), new NetSectionHash("people", 2), new NetSectionHash("roads", 3) };
            var b = new[] { new NetSectionHash("core.clock", 1), new NetSectionHash("people", 9), new NetSectionHash("mod.extra", 4) };
            Assert.That(DesyncJudge.DifferingSections(a, b), Is.EqualTo(new[] { "mod.extra", "people", "roads" }));
            Assert.That(DesyncJudge.DifferingSections(a, a), Is.Empty);
        }

        [Test]
        public void AMachineThatKeepsDivergingIsBroken()
        {
            var s = new DesyncStrikes();
            Assert.That(s.Record(1, 0), Is.EqualTo(1));
            Assert.That(s.Record(1, 60_000), Is.EqualTo(2));
            Assert.That(s.IsBroken(1, 60_000), Is.False);
            Assert.That(s.Record(1, 9 * 60_000), Is.EqualTo(3));
            Assert.That(s.IsBroken(1, 9 * 60_000), Is.True, "3 times in 10 minutes");
            Assert.That(s.IsBroken(2, 9 * 60_000), Is.False, "per player");
            Assert.That(s.Count(1, 10 * 60_000 + 1), Is.EqualTo(2), "the first falls out of the window");
            Assert.That(s.Record(1, 30 * 60_000), Is.EqualTo(1), "much later it starts again");
        }

        // ---------------------------------------------------------------- the tracker

        long m_Now;

        static SectionHashSet Set(long turn, ulong clock, ulong people) =>
            new SectionHashSet(turn, new[] { new NetSectionHash("core.clock", clock), new NetSectionHash("people.households", people) });

        DesyncTracker Tracker(int local, int coordinator, params int[] members)
        {
            return new DesyncTracker(() => m_Now) { LocalPlayer = local, Coordinator = coordinator, Members = () => members };
        }

        [Test]
        public void TheTrackerAsksForSectionsThenNamesTheOneThatDiffers()
        {
            DesyncTracker t = Tracker(0, 0, 0, 1, 2);
            var shared = new List<long>();
            var found = new List<DesyncFinding>();
            t.ShareSections += (turn, s) => shared.Add(turn);
            t.Found += found.Add;

            SectionHashSet good = Set(9, 1, 2), bad = Set(9, 1, 3);
            t.OwnHash(good);
            t.PeerHash(1, 9, good.Combined);
            t.Update();
            Assert.That(shared, Is.Empty, "waits for everyone");
            t.PeerHash(2, 9, bad.Combined);
            t.Update();
            Assert.That(shared, Is.EqualTo(new[] { 9L }), "shares its own sections once out of sync");
            Assert.That(found, Is.Empty, "and waits for the diverged player's");

            t.PeerSections(2, 9, bad.Sections);
            t.Update();
            Assert.That(found.Count, Is.EqualTo(1));
            DesyncFinding f = found[0];
            Assert.That(f.Turn, Is.EqualTo(9));
            Assert.That(f.NewlyDiverged, Is.EqualTo(new[] { 2 }));
            Assert.That(f.SectionReference, Is.EqualTo(0), "compared with the coordinator");
            Assert.That(f.DifferingByPlayer[2], Is.EqualTo(new[] { "people.households" }));
            Assert.That(f.LocalDiverged, Is.False);
            Assert.That(f.StrikeCounts[2], Is.EqualTo(1));

            // The next round still differs: not reported again while player 2 reloads.
            SectionHashSet good2 = Set(19, 4, 5), bad2 = Set(19, 4, 6);
            t.OwnHash(good2);
            t.PeerHash(1, 19, good2.Combined);
            t.PeerHash(2, 19, bad2.Combined);
            t.Update();
            Assert.That(found.Count, Is.EqualTo(1));
            Assert.That(shared.Count, Is.EqualTo(1));

            // Back in sync, then out again: reported again, a second strike.
            SectionHashSet g3 = Set(29, 7, 8);
            t.OwnHash(g3);
            t.PeerHash(1, 29, g3.Combined);
            t.PeerHash(2, 29, g3.Combined);
            t.Update();
            Assert.That(t.Reported, Is.Empty);
            SectionHashSet g4 = Set(39, 9, 9), b4 = Set(39, 10, 9);
            t.OwnHash(g4);
            t.PeerHash(1, 39, g4.Combined);
            t.PeerHash(2, 39, b4.Combined);
            t.PeerSections(2, 39, b4.Sections);
            t.Update();
            Assert.That(found.Count, Is.EqualTo(2));
            Assert.That(found[1].DifferingByPlayer[2], Is.EqualTo(new[] { "core.clock" }));
            Assert.That(found[1].StrikeCounts[2], Is.EqualTo(2));
        }

        [Test]
        public void TheDivergedMachineKnowsItIsTheOne()
        {
            DesyncTracker t = Tracker(1, 0, 0, 1);
            var found = new List<DesyncFinding>();
            t.Found += found.Add;
            SectionHashSet coordinator = Set(9, 1, 2), mine = Set(9, 1, 3);
            t.OwnHash(mine);
            t.PeerHash(0, 9, coordinator.Combined);
            t.PeerSections(0, 9, coordinator.Sections);
            t.Update();
            Assert.That(found.Count, Is.EqualTo(1));
            Assert.That(found[0].LocalDiverged, Is.True, "two players: the coordinator wins");
            Assert.That(found[0].DifferingByPlayer[1], Is.EqualTo(new[] { "people.households" }));
        }

        [Test]
        public void ASilentPlayerDoesNotHoldTheVerdictForeverNorDoMissingSections()
        {
            DesyncTracker t = Tracker(0, 0, 0, 1, 2);
            t.DecideAfterMs = 1000;
            t.SectionsWaitMs = 1000;
            var found = new List<DesyncFinding>();
            t.Found += found.Add;
            m_Now = 0;
            t.OwnHash(Set(9, 1, 2));
            t.PeerHash(1, 9, Set(9, 1, 3).Combined);
            t.Update();
            Assert.That(found, Is.Empty);
            m_Now = 1000;
            t.Update();
            Assert.That(found, Is.Empty, "decided (a tie: the coordinator), now waiting for sections");
            m_Now = 2000;
            t.Update();
            Assert.That(found.Count, Is.EqualTo(1), "player 2 never reported, player 1 never sent sections");
            Assert.That(found[0].NewlyDiverged, Is.EqualTo(new[] { 1 }));
            Assert.That(found[0].DifferingByPlayer.ContainsKey(1), Is.False, "unknown sections");
        }

        [Test]
        public void ThirdStrikeMarksTheMachineBroken()
        {
            DesyncTracker t = Tracker(0, 0, 0, 1);
            var found = new List<DesyncFinding>();
            t.Found += found.Add;
            for (int k = 0; k < 3; k++)
            {
                long bad = 10 * (2 * k) + 9, good = bad + 10;
                SectionHashSet ok = Set(bad, 1, (ulong)k), wrong = Set(bad, 2, (ulong)k);
                t.OwnHash(ok);
                t.PeerHash(1, bad, wrong.Combined);
                t.PeerSections(1, bad, wrong.Sections);
                t.Update();
                SectionHashSet again = Set(good, 3, (ulong)k);
                t.OwnHash(again);
                t.PeerHash(1, good, again.Combined);
                t.Update();
                m_Now += 60_000;
            }

            Assert.That(found.Count, Is.EqualTo(3));
            Assert.That(found[1].Broken, Is.Empty);
            Assert.That(found[2].Broken, Is.EqualTo(new[] { 1 }));
        }

        // ---------------------------------------------------------------- the report

        static DesyncReport Report()
        {
            DesyncTracker t = new DesyncTracker(() => 0) { LocalPlayer = 0, Coordinator = 0, Members = () => new[] { 0, 1 } };
            DesyncFinding f = null;
            t.Found += x => f = x;
            SectionHashSet a = Set(1229, 0x11, 0x22), b = Set(1229, 0x11, 0x33);
            t.OwnHash(a);
            t.PeerHash(1, 1229, b.Combined);
            t.PeerSections(1, 1229, b.Sections);
            t.Update();
            var r = new DesyncReport
            {
                Finding = f,
                TimeUtc = new DateTime(2026, 11, 28, 15, 30, 12, DateTimeKind.Utc),
                GameVersion = "0.1.0",
                Kind = NetKind.Mesh,
                Tick = 3690,
                HashCostMs = 3.5,
                CommandTurns = 50,
            };
            r.Names[0] = "Ana";
            r.Names[1] = "Rui\n\u0007";
            r.Commands.Add(new DesyncCommandEntry(3600, 0, "OpenSkylines.Commands.BuildRoadCommand"));
            r.Commands.Add(new DesyncCommandEntry(3633, -2, "OpenSkylines.Commands.PlayerDroppedCommand\r\nforged line"));
            return r;
        }

        [Test]
        public void TheReportNamesTheTurnPlayersSectionsAndCommands()
        {
            DesyncReport r = Report();
            string text = r.Format();
            string[] lines = text.Split('\n');
            Assert.That(lines[0], Is.EqualTo("OpenSkylines desync report 1"));
            Assert.That(lines, Has.Member("time: 2026-11-28T15:30:12Z"));
            Assert.That(lines, Has.Member("game: 0.1.0"));
            Assert.That(lines, Has.Member("protocol: " + NetCodec.ProtocolVersion));
            Assert.That(lines, Has.Member("session: mesh"));
            Assert.That(lines, Has.Member("turn: 1229"));
            Assert.That(lines, Has.Member("tick: 3690"));
            Assert.That(lines, Has.Member("diverged: player 1 (Rui  )"), "control characters cleaned");
            Assert.That(lines, Has.Member("sections that differ: people.households"));
            Assert.That(lines, Has.Member("hash cost: 3.5 ms"));
            Assert.That(lines, Has.Member("[hashes]"));
            Assert.That(lines, Has.Member("player 0 (Ana): " + StateDigest.Hex(Set(1229, 0x11, 0x22).Combined) + " reference"));
            Assert.That(lines, Has.Member("player 1 (Rui  ): " + StateDigest.Hex(Set(1229, 0x11, 0x33).Combined) + " diverged"));
            Assert.That(lines, Has.Member("core.clock: 0=0000000000000011 1=0000000000000011"));
            Assert.That(lines, Has.Member("people.households: 0=0000000000000022 1=0000000000000033 differs"));
            Assert.That(lines, Has.Member("[commands] last 50 turns"));
            Assert.That(lines, Has.Member("tick 3600 player 0 (Ana) OpenSkylines.Commands.BuildRoadCommand"));
            Assert.That(lines, Has.Member("tick 3633 rules OpenSkylines.Commands.PlayerDroppedCommand  forged line"), "a type name cannot add a line");
            Assert.That(lines, Has.Member("[mod set]"));
            Assert.That(text, Does.Contain("digest: "));
        }

        [Test]
        public void TheReportFileNameComesFromTheTimeAndTurnOnly()
        {
            Assert.That(DesyncReport.FileName(new DateTime(2026, 11, 28, 15, 30, 12, DateTimeKind.Utc), 1229), Is.EqualTo("desync-20261128-153012-turn1229.txt"));
        }

        // ---------------------------------------------------------------- the message

        [Test]
        public void SectionHashesTravelAndAreBounded()
        {
            var m = new SectionHashesMessage { Player = 2, Turn = 1229 };
            m.Sections.Add(new NetSectionHash("people.households", 0x1234));
            m.Sections.Add(new NetSectionHash("core.clock", ulong.MaxValue));
            var back = (SectionHashesMessage)NetCodec.Decode(NetCodec.Encode(m));
            Assert.That(back.Player, Is.EqualTo(2));
            Assert.That(back.Turn, Is.EqualTo(1229));
            Assert.That(back.Sections.Select(s => s.Id), Is.EqualTo(new[] { "people.households", "core.clock" }));
            Assert.That(back.Sections[1].Hash, Is.EqualTo(ulong.MaxValue));

            var w = new NetWriter();
            w.U8((byte)NetMessageKind.SectionHashes);
            w.I32(1);
            w.I64(9);
            w.U16(SectionHashesMessage.MaxSections + 1);
            Assert.Throws<NetProtocolException>(() => NetCodec.Decode(w.ToArray()), "too many sections");

            var w2 = new NetWriter();
            w2.U8((byte)NetMessageKind.SectionHashes);
            w2.I32(1);
            w2.I64(9);
            w2.U16(1);
            w2.U16(SectionHashesMessage.MaxIdBytes + 1);
            Assert.Throws<NetProtocolException>(() => NetCodec.Decode(w2.ToArray()), "an id too long");
        }

        // ---------------------------------------------------------------- whole sessions

        const int StepMs = 33;
        LoopbackNetwork m_Net;
        List<Peer> m_Peers;

        [SetUp]
        public void SetUp()
        {
            m_Now = 1000;
            m_Net = new LoopbackNetwork();
            m_Peers = new List<Peer>();
        }

        long Clock() => m_Now;

        /// <summary>A stand-in game whose state is two sections, both a hash of every tick run; one can be corrupted.</summary>
        sealed class Peer
        {
            public LockstepSession S;
            public DesyncTracker T;
            public ulong Clock = 1, People = 2;
            public bool CorruptPeople;
            public readonly List<DesyncFinding> Found = new List<DesyncFinding>();

            public void Pump()
            {
                if (S.Phase == SessionPhase.Ended)
                {
                    return;
                }

                S.Poll();
                foreach (int p in S.SnapshotRequests.ToArray())
                {
                    S.SendSnapshot(p, BitConverter.GetBytes(Clock).Concat(BitConverter.GetBytes(People)).ToArray());
                }

                if (S.TryTakeSnapshot(out _, out byte[] save))
                {
                    Clock = BitConverter.ToUInt64(save, 0);
                    People = BitConverter.ToUInt64(save, 8);
                }

                int budget = 1 + (S.Phase == SessionPhase.CatchingUp || S.TurnsAhead() > S.Settings.InputDelayTurns + 1 ? 12 : 0);
                while (budget-- > 0 && S.TryRunTick(out ulong t, out _))
                {
                    Clock = (Clock ^ t) * 1099511628211UL;
                    People = (People ^ t) * 1099511628211UL + (CorruptPeople ? 1UL : 0UL);
                    if (S.IsTurnStart(t + 1) && S.IsHashTurn(S.TurnOf(t)))
                    {
                        long turn = S.TurnOf(t);
                        var set = new SectionHashSet(turn, new[] { new NetSectionHash("core.clock", Clock), new NetSectionHash("people.households", People) });
                        S.ReportHash(turn, set.Combined);
                        Sync();
                        T.OwnHash(set);
                        T.Update();
                    }
                }
            }

            public void Sync()
            {
                T.LocalPlayer = S.LocalPlayer;
                T.Coordinator = S.Coordinator;
                T.CoordinatorDecides = S.Kind == NetKind.Star;
            }
        }

        Peer Add(LockstepSession s)
        {
            var p = new Peer { S = s };
            p.T = new DesyncTracker(Clock)
            {
                Members = () => p.S.Players.Where(x => x.Member).Select(x => x.Player).Concat(p.S.Kind == NetKind.Star ? new[] { p.S.Coordinator } : new int[0]).Distinct(),
            };
            p.T.ShareSections += (turn, sections) => p.S.ReportSectionHashes(turn, sections);
            p.T.Found += p.Found.Add;
            s.HashReceived += (player, turn, hash) => { p.Sync(); p.T.PeerHash(player, turn, hash); p.T.Update(); };
            s.SectionHashesReceived += (player, turn, sections) => { p.Sync(); p.T.PeerSections(player, turn, sections); p.T.Update(); };
            m_Peers.Add(p);
            return p;
        }

        static LocalIdentity Me(string name) => new LocalIdentity { PlayerName = name, GameVersion = "0.1.0", ModSetDigest = new byte[] { 7 } };

        static SessionSettings Settings(NetKind kind) => new SessionSettings { Kind = kind, TimeoutMs = 3000, HeartbeatMs = 250 };

        void Step(int steps)
        {
            for (int i = 0; i < steps; i++)
            {
                m_Now += StepMs;
                foreach (Peer p in m_Peers.ToArray())
                {
                    p.Pump();
                }
            }
        }

        void StepUntil(Func<bool> done, int max = 3000)
        {
            for (int i = 0; i < max && !done(); i++)
            {
                Step(1);
            }

            Assert.That(done(), Is.True, "condition not reached in time");
        }

        Peer[] Mesh(int count)
        {
            Peer a = Add(LockstepSession.Create(Settings(NetKind.Mesh), Me("A"), m_Net.Host("a").Listen(1), true, Clock));
            var all = new List<Peer> { a };
            for (int i = 1; i < count; i++)
            {
                LoopbackHost h = m_Net.Host("p" + i);
                Peer p = Add(LockstepSession.Join("a:1", Me("P" + i), h, h.Listen(0), LockstepSession.NoPlayer, null, Clock));
                StepUntil(() => p.S.Phase == SessionPhase.Active);
                all.Add(p);
            }

            return all.ToArray();
        }

        Peer[] Star(int clients)
        {
            Peer s = Add(LockstepSession.Create(Settings(NetKind.Star), Me("S"), m_Net.Host("s").Listen(1), true, Clock));
            var all = new List<Peer> { s };
            for (int i = 1; i <= clients; i++)
            {
                LoopbackHost h = m_Net.Host("c" + i);
                Peer p = Add(LockstepSession.Join("s:1", Me("C" + i), h, null, LockstepSession.NoPlayer, null, Clock));
                StepUntil(() => p.S.Phase == SessionPhase.Active);
                all.Add(p);
            }

            return all.ToArray();
        }

        [Test]
        public void InAMeshEveryPeerNamesTheDivergedPeerAndTheSection()
        {
            Peer[] p = Mesh(3);
            Step(200);
            Assert.That(p.All(x => x.Found.Count == 0), Is.True, "in sync");

            p[1].CorruptPeople = true;
            StepUntil(() => p.All(x => x.Found.Count > 0), 600);
            foreach (Peer x in p)
            {
                DesyncFinding f = x.Found[0];
                Assert.That(f.NewlyDiverged, Is.EqualTo(new[] { 1 }), "player " + x.S.LocalPlayer);
                Assert.That(f.DifferingByPlayer[1], Is.EqualTo(new[] { "people.households" }), "player " + x.S.LocalPlayer);
                Assert.That(f.LocalDiverged, Is.EqualTo(x == p[1]));
            }

            Assert.That(p.Select(x => x.Found[0].Turn).Distinct().Count(), Is.EqualTo(1), "the same turn everywhere");
            Step(200);
            Assert.That(p.All(x => x.Found.Count == 1), Is.True, "reported once while it stays diverged");
        }

        [Test]
        public void InAServerGameTheClientsThatDifferFromTheServerAreTheDivergedOnes()
        {
            Peer[] p = Star(2);
            Step(200);
            Assert.That(p.All(x => x.Found.Count == 0), Is.True, "in sync");

            p[0].CorruptPeople = true; // the server: the two clients agree, but the server is right
            StepUntil(() => p.All(x => x.Found.Count > 0), 600);
            foreach (Peer x in p)
            {
                Assert.That(x.Found[0].NewlyDiverged, Is.EqualTo(new[] { 1, 2 }), "player " + x.S.LocalPlayer);
                Assert.That(x.Found[0].DifferingByPlayer.Values.All(d => d.SequenceEqual(new[] { "people.households" })), Is.True);
            }

            Assert.That(p[1].Found[0].LocalDiverged && p[2].Found[0].LocalDiverged && !p[0].Found[0].LocalDiverged, Is.True);
        }
    }
}
