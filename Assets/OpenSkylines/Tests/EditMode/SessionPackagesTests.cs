using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using NUnit.Framework;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Net;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// A joiner sees the packages it lacks before joining (#587): the game's
    /// package list (<see cref="SessionPackages"/>), bounded and read as
    /// untrusted bytes; sent beside the local network's announcement
    /// (<see cref="LanPackages"/>, which older games ignore) and in answer to
    /// a probe (<see cref="SessionProbe"/>, which older games close); and
    /// checked against what is installed. Plain .NET, loopback only.
    /// </summary>
    public class SessionPackagesTests
    {
        static readonly byte[] Hash = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

        static ModSetEntry Entry(string id, string version) => new ModSetEntry(id, SemVersion.Parse(version), Hash);

        static byte[] Digest(params ModSetEntry[] community)
        {
            var entries = new List<ModSetEntry> { Entry("core.economy", "1.0.0"), Entry("core.transport", "1.0.0") };
            entries.AddRange(community);
            return new ModSetDigest(SemVersion.Parse("0.1.0"), new[] { "1.0" }, entries).ToBytes();
        }

        [Test]
        public void TheGameListsItsCommunityPackagesAtTheirVersions()
        {
            byte[] digest = Digest(Entry("a.metro", "2.1.0"), Entry("b.trams", "0.3.0"));
            SessionPackages p = SessionPackages.FromDigest(digest);
            Assert.That(p.Packages.Select(x => x.ToString()), Is.EqualTo(new[] { "a.metro =2.1.0", "b.trams =0.3.0" }), "core.* comes with the game: not listed");
            Assert.That(p.Total, Is.EqualTo(2));
            Assert.That(p.NotListed, Is.Zero);
            Assert.That(p.Matches(digest), Is.True);
            Assert.That(p.Matches(Digest(Entry("a.metro", "2.1.0"))), Is.False);

            Assert.That(SessionPackages.TryRead(p.ToBytes(), out SessionPackages read), Is.True);
            Assert.That(read.Packages.Select(x => x.ToString()), Is.EqualTo(p.Packages.Select(x => x.ToString())));
            Assert.That(read.DigestHash, Is.EqualTo(p.DigestHash));
            Assert.That(read.Matches(digest), Is.True);

            SessionPackages none = SessionPackages.FromDigest(null);
            Assert.That(none.Packages, Is.Empty);
            Assert.That(SessionPackages.TryRead(none.ToBytes(), out _), Is.True);
        }

        [Test]
        public void AListTooLongForTheDatagramIsCutAndSaysHowManyMore()
        {
            ModSetEntry[] many = Enumerable.Range(0, 300).Select(i => Entry("author" + i.ToString("D3") + ".some-long-package-name-" + i, "1." + i + ".0")).ToArray();
            SessionPackages p = SessionPackages.FromDigest(Digest(many), LanPackages.MaxBody);
            Assert.That(p.Total, Is.EqualTo(300));
            Assert.That(p.Packages.Count, Is.InRange(1, SessionPackages.MaxListed));
            Assert.That(p.NotListed, Is.EqualTo(300 - p.Packages.Count));
            byte[] datagram = LanPackages.ToBytes(47625, p);
            Assert.That(datagram.Length, Is.LessThanOrEqualTo(LanPackages.MaxBytes));
            Assert.That(LanPackages.TryRead(datagram, datagram.Length, out int port, out SessionPackages read), Is.True);
            Assert.That(port, Is.EqualTo(47625));
            Assert.That(read.NotListed, Is.EqualTo(p.NotListed));
            Assert.That(SessionPackages.FromDigest(Digest(many)).ToBytes().Length, Is.LessThanOrEqualTo(SessionPackages.MaxBytes));
        }

        [Test]
        public void HostileBytesAreRefusedAndNeverThrow()
        {
            byte[] good = SessionPackages.FromDigest(Digest(Entry("a.metro", "2.1.0"))).ToBytes();
            Assert.That(SessionPackages.TryRead(good, out _), Is.True);

            byte[] Patched(Action<byte[]> change)
            {
                byte[] b = (byte[])good.Clone();
                change(b);
                return b;
            }

            int listedAt = 4 + 1 + 32 + 2;
            Assert.That(SessionPackages.TryRead(Patched(b => b[4] = 9), out _), Is.False, "a format this game does not know");
            Assert.That(SessionPackages.TryRead(Patched(b => b[listedAt] = 2), out _), Is.False, "more listed than the total");
            Assert.That(SessionPackages.TryRead(Patched(b => b[listedAt - 2] = 0), out _), Is.False, "listed but a total of none");
            Assert.That(SessionPackages.TryRead(good.Concat(new byte[] { 0 }).ToArray(), out _), Is.False, "bytes after the end");
            Assert.That(SessionPackages.TryRead(good.Take(good.Length - 1).ToArray(), out _), Is.False, "cut short");
            Assert.That(SessionPackages.TryRead(new byte[SessionPackages.MaxBytes + 1], out _), Is.False, "too big");
            Assert.That(SessionPackages.TryRead(null, out _), Is.False);

            // An id that is no package id, a core one, a range that is no range, one listed twice.
            Assert.That(SessionPackages.TryRead(Hand(("../etc", "=1.0.0")), out _), Is.False);
            Assert.That(SessionPackages.TryRead(Hand(("core.economy", "=1.0.0")), out _), Is.False);
            Assert.That(SessionPackages.TryRead(Hand(("a.metro", "not a range")), out _), Is.False);
            Assert.That(SessionPackages.TryRead(Hand(("a.metro", "=1.0.0"), ("a.metro", "=1.0.0")), out _), Is.False);
            Assert.That(SessionPackages.TryRead(Hand(("a.metro", ">=1.0.0, <2.0.0")), out SessionPackages ranged), Is.True, "a later host may send a range");
            Assert.That(ranged.Packages[0].Range.Matches(SemVersion.Parse("1.5.0")), Is.True);

            var random = new Random(587);
            for (int i = 0; i < 3000; i++)
            {
                byte[] junk = Patched(b => b[random.Next(b.Length)] = (byte)random.Next(256));
                if (random.Next(4) == 0) junk = junk.Take(random.Next(junk.Length)).ToArray();
                SessionPackages.TryRead(junk, out _);
                LanPackages.TryRead(junk, junk.Length, out _, out _);
            }
        }

        /// <summary>Bytes of a list written by hand, bypassing <see cref="SessionPackages.FromDigest"/>'s checks.</summary>
        static byte[] Hand(params (string id, string range)[] packages)
        {
            var b = new List<byte> { (byte)'O', (byte)'S', (byte)'P', (byte)'K', 1 };
            b.AddRange(new byte[32]);
            b.Add((byte)packages.Length);
            b.Add(0);
            b.Add((byte)packages.Length);
            foreach ((string id, string range) in packages)
            {
                byte[] i = System.Text.Encoding.UTF8.GetBytes(id), r = System.Text.Encoding.UTF8.GetBytes(range);
                b.Add((byte)i.Length);
                b.AddRange(i);
                b.Add((byte)r.Length);
                b.AddRange(r);
            }

            return b.ToArray();
        }

        [Test]
        public void AJoinerSeesWhatItLacksAndWhatItCanGet()
        {
            SessionPackages game = SessionPackages.FromDigest(Digest(Entry("a.metro", "2.1.0"), Entry("b.trams", "0.3.0"), Entry("c.parks", "1.0.0"), Entry("d.signs", "4.0.0")));
            var installed = new[] { ("a.metro", SemVersion.Parse("2.1.0")), ("b.trams", SemVersion.Parse("0.2.0")), ("c.parks", SemVersion.Parse("1.0.0")), ("x.extra", SemVersion.Parse("1.0.0")) };
            var asked = new List<string>();
            SessionPackageCheck check = game.Check(installed, new[] { "a.metro", "x.extra" }, (id, range) =>
            {
                asked.Add(id + " " + range);
                return id == "d.signs";
            });

            Assert.That(check.Packages.Select(p => p.Package.Id + ":" + p.State), Is.EqualTo(new[] { "a.metro:Ready", "b.trams:OtherVersion", "c.parks:Off", "d.signs:Missing" }));
            Assert.That(check.Lacking.Select(p => p.Package.Id), Is.EqualTo(new[] { "b.trams", "d.signs" }));
            Assert.That(check.Packages.Single(p => p.Package.Id == "d.signs").CanGet, Is.True, "a repository has it");
            Assert.That(check.Packages.Single(p => p.Package.Id == "b.trams").CanGet, Is.False);
            Assert.That(asked, Is.EquivalentTo(new[] { "b.trams =0.3.0", "d.signs =4.0.0" }), "asked only about what is lacking, in its range");
            Assert.That(check.Extra, Is.EqualTo(new[] { "x.extra" }), "the game does not run it");
            Assert.That(check.LooksReady, Is.False);

            SessionPackageCheck ready = game.Check(new[] { ("a.metro", SemVersion.Parse("2.1.0")), ("b.trams", SemVersion.Parse("0.3.0")), ("c.parks", SemVersion.Parse("1.0.0")), ("d.signs", SemVersion.Parse("4.0.0")) },
                new[] { "a.metro", "b.trams", "c.parks", "d.signs" });
            Assert.That(ready.LooksReady, Is.True);
        }

        // ---------------------------------------------------------------- the local network

        static void PollUntil(LanBrowser browser, Func<bool> done)
        {
            var watch = Stopwatch.StartNew();
            while (!done())
            {
                Assert.That(watch.ElapsedMilliseconds, Is.LessThan(3000), "nothing arrived");
                browser.Poll(0);
                System.Threading.Thread.Sleep(5);
            }
        }

        static LanAnnouncement Announcement(int port) => new LanAnnouncement { Kind = LanGameKind.Serverless, Port = port, Players = 1, MaxPlayers = 8, GameVersion = "0.1.0", Name = "Ana" };

        [Test]
        public void TheLocalNetworkHearsTheGamesPackagesBesideItsAnnouncement()
        {
            SessionPackages packages = SessionPackages.FromDigest(Digest(Entry("a.metro", "2.1.0")), LanPackages.MaxBody);
            using (var browser = new LanBrowser(0))
            using (var announcer = new LanAnnouncer(new IPEndPoint(IPAddress.Loopback, browser.Port)))
            using (var old = new UdpClient(AddressFamily.InterNetwork))
            {
                LanAnnouncement a = Announcement(5100);
                a.Packages = packages;
                Assert.That(announcer.Poll(a, 0), Is.True);
                PollUntil(browser, () => browser.Games.Count == 1 && browser.Games[0].Packages != null);
                Assert.That(browser.Games[0].Packages.Packages.Single().Id, Is.EqualTo("a.metro"));

                // An older game sends only the announcement: no packages, and the game is listed as before.
                byte[] plain = Announcement(5200).ToBytes();
                var to = new IPEndPoint(IPAddress.Loopback, browser.Port);
                old.Send(plain, plain.Length, to);
                PollUntil(browser, () => browser.Games.Count == 2);
                Assert.That(browser.Games.Single(g => g.Announcement.Port == 5200).Packages, Is.Null);

                // A package datagram for a game nobody announced is ignored.
                int ignored = browser.Ignored;
                byte[] stray = LanPackages.ToBytes(5300, packages);
                old.Send(stray, stray.Length, to);
                PollUntil(browser, () => browser.Ignored == ignored + 1);
                Assert.That(browser.Games.Count, Is.EqualTo(2));
            }
        }

        // ---------------------------------------------------------------- a probe at an address

        long m_Now;

        LockstepSession Host(LoopbackNetwork net, byte[] digest) =>
            LockstepSession.Create(new SessionSettings { Kind = SessionKind.Mesh, TimeoutMs = 3000, HeartbeatMs = 250 },
                new LocalIdentity { PlayerName = "Ana", GameVersion = "0.1.0", ModSetDigest = digest }, net.Host("a").Listen(1), true, () => m_Now);

        [Test]
        public void AProbeAsksAGameWhatItRunsWithoutJoining()
        {
            var net = new LoopbackNetwork();
            byte[] digest = Digest(Entry("a.metro", "2.1.0"), Entry("b.trams", "0.3.0"));
            LockstepSession host = Host(net, digest);
            var probe = new SessionProbe(net.Host("x"), "a:1", 0);
            for (int i = 0; i < 50 && !probe.Done; i++)
            {
                m_Now += 33;
                host.Poll();
                probe.Poll(m_Now);
            }

            Assert.That(probe.Done && probe.Answered, Is.True);
            Assert.That(probe.Info.GameVersion, Is.EqualTo("0.1.0"));
            Assert.That(probe.Info.SessionKind, Is.EqualTo(SessionKind.Mesh));
            Assert.That(probe.Info.Players, Is.EqualTo(1));
            Assert.That(probe.Packages.Packages.Select(p => p.Id), Is.EqualTo(new[] { "a.metro", "b.trams" }));
            Assert.That(probe.Packages.Matches(digest), Is.True);
            Assert.That(host.Players.Count, Is.EqualTo(1), "the probe joined nobody");
            Assert.That(host.Phase, Is.EqualTo(SessionPhase.Active));
        }

        [Test]
        public void AProbeOfAnOlderGameOrNobodyEndsWithoutAnAnswer()
        {
            var net = new LoopbackNetwork();

            // An older game does not know the message: it closes the connection.
            LoopbackListener old = net.Host("old").Listen(1);
            var probe = new SessionProbe(net.Host("x"), "old:1", 0);
            Assert.That(old.TryAccept(out INetConnection c), Is.True);
            c.Send(NetCodec.Encode(new LeaveMessage { Reason = NetLeaveReason.ProtocolError, Text = "unknown message kind 25" }));
            c.Close();
            Assert.That(probe.Poll(10), Is.True);
            Assert.That(probe.Answered, Is.False);

            // Nobody there.
            var none = new SessionProbe(net.Host("x"), "nobody:1", 0);
            Assert.That(none.Poll(10), Is.True);
            Assert.That(none.Answered, Is.False);

            // Someone there who never answers: it gives up.
            net.Host("mute").Listen(1);
            var mute = new SessionProbe(net.Host("x"), "mute:1", 0);
            Assert.That(mute.Poll(100), Is.False);
            Assert.That(mute.Poll(SessionProbe.TimeoutMs + 1), Is.True);
            Assert.That(mute.Answered, Is.False);

            // A hostile answer: packages bytes that are junk are no packages, and nothing throws.
            LoopbackListener liar = net.Host("liar").Listen(1);
            var lied = new SessionProbe(net.Host("x"), "liar:1", 0);
            Assert.That(liar.TryAccept(out INetConnection l), Is.True);
            l.Send(NetCodec.Encode(new SessionInfoMessage { GameVersion = "0.1.0", Packages = new byte[] { 1, 2, 3 } }));
            Assert.That(lied.Poll(10), Is.True);
            Assert.That(lied.Answered, Is.True);
            Assert.That(lied.Packages, Is.Null);
        }
    }
}
