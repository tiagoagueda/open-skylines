using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using NUnit.Framework;
using OpenSkylines.Core.Net;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Finding games on the local network (#449; docs/MULTIPLAYER.md): the
    /// announcement's bytes, hostile datagrams refused, and an announcer and a
    /// browser on 127.0.0.1 with a port the system picks, bounded and rate-limited.
    /// </summary>
    public class LanDiscoveryTests
    {
        static LanAnnouncement Sample(int port = 47625) => new LanAnnouncement
        {
            Kind = LanGameKind.Server, Port = port, Players = 3, MaxPlayers = 8, InProgress = true, GameVersion = "0.11.0", Name = "Ana's café",
        };

        [Test]
        public void AnAnnouncementRoundTrips()
        {
            byte[] bytes = Sample().ToBytes();
            Assert.That(bytes.Length, Is.LessThanOrEqualTo(LanAnnouncement.MaxBytes));
            Assert.That(LanAnnouncement.TryRead(bytes, bytes.Length, out LanAnnouncement a), Is.True);
            Assert.That(a.Kind, Is.EqualTo(LanGameKind.Server));
            Assert.That(a.Port, Is.EqualTo(47625));
            Assert.That(a.Players, Is.EqualTo(3));
            Assert.That(a.MaxPlayers, Is.EqualTo(8));
            Assert.That(a.InProgress, Is.True);
            Assert.That(a.GameVersion, Is.EqualTo("0.11.0"));
            Assert.That(a.Name, Is.EqualTo("Ana's café"));
        }

        [Test]
        public void LongTextIsCutOnACharacterAndStillReads()
        {
            var big = new LanAnnouncement { Name = new string('é', 200), GameVersion = new string('v', 500) };
            byte[] bytes = big.ToBytes();
            Assert.That(bytes.Length, Is.LessThanOrEqualTo(LanAnnouncement.MaxBytes));
            Assert.That(LanAnnouncement.TryRead(bytes, bytes.Length, out LanAnnouncement a), Is.True);
            Assert.That(a.Name.Length, Is.EqualTo(LanAnnouncement.MaxNameBytes / 2));
            Assert.That(a.GameVersion.Length, Is.EqualTo(LanAnnouncement.MaxVersionBytes));
        }

        [Test]
        public void MalformedBytesAreRefusedWithoutThrowing()
        {
            byte[] good = Sample().ToBytes();
            for (int n = 0; n < good.Length; n++)
            {
                Assert.That(LanAnnouncement.TryRead(good, n, out _), Is.False, "cut at " + n);
            }

            var longer = new byte[good.Length + 1];
            Array.Copy(good, longer, good.Length);
            Assert.That(LanAnnouncement.TryRead(longer, longer.Length, out _), Is.False, "bytes left over");
            Assert.That(LanAnnouncement.TryRead(good, good.Length + 5, out _), Is.False, "a length past the buffer");
            Assert.That(LanAnnouncement.TryRead(null, 0, out _), Is.False);
            Assert.That(LanAnnouncement.TryRead(new byte[4096], 4096, out _), Is.False, "too big");

            byte[] bad = (byte[])good.Clone();
            bad[0] = (byte)'X';
            Assert.That(LanAnnouncement.TryRead(bad, bad.Length, out _), Is.False, "magic");
            bad = (byte[])good.Clone();
            bad[4] = 9;
            Assert.That(LanAnnouncement.TryRead(bad, bad.Length, out _), Is.False, "format");
            bad = (byte[])good.Clone();
            bad[5] = 7;
            Assert.That(LanAnnouncement.TryRead(bad, bad.Length, out _), Is.False, "kind");
            bad = (byte[])good.Clone();
            bad[6] = 0;
            bad[7] = 0;
            Assert.That(LanAnnouncement.TryRead(bad, bad.Length, out _), Is.False, "port 0");
            bad = (byte[])good.Clone();
            bad[10] = 0x80;
            Assert.That(LanAnnouncement.TryRead(bad, bad.Length, out _), Is.False, "unknown flags");
            bad = (byte[])good.Clone();
            bad[12] = 0xFF;   // the version's first byte: not UTF-8
            Assert.That(LanAnnouncement.TryRead(bad, bad.Length, out _), Is.False, "bad UTF-8");
            bad = (byte[])good.Clone();
            bad[12] = 0x07;   // a control character
            Assert.That(LanAnnouncement.TryRead(bad, bad.Length, out _), Is.False, "control character");

            var rng = new Random(449);
            for (int i = 0; i < 2000; i++)
            {
                var junk = new byte[rng.Next(0, 300)];
                rng.NextBytes(junk);
                if (junk.Length > 4)
                {
                    junk[0] = (byte)'O';
                    junk[1] = (byte)'S';
                    junk[2] = (byte)'L';
                    junk[3] = (byte)'A';
                    junk[4] = 1;
                }

                LanAnnouncement.TryRead(junk, junk.Length, out _);   // never throws
            }
        }

        static void PollUntil(LanBrowser browser, Func<bool> done, long nowMs = 0)
        {
            var watch = Stopwatch.StartNew();
            while (!done())
            {
                Assert.That(watch.ElapsedMilliseconds, Is.LessThan(3000), "nothing arrived");
                browser.Poll(nowMs);
                System.Threading.Thread.Sleep(5);
            }
        }

        [Test]
        public void ABrowserHearsAnAnnouncerAndForgetsItWhenQuiet()
        {
            using (var browser = new LanBrowser(0))
            using (var announcer = new LanAnnouncer(new IPEndPoint(IPAddress.Loopback, browser.Port)))
            {
                Assert.That(announcer.Poll(Sample(5000), 0), Is.True);
                Assert.That(announcer.Poll(Sample(5000), 10), Is.False, "rate-limited");
                Assert.That(announcer.Poll(Sample(5000), announcer.IntervalMs), Is.True);
                PollUntil(browser, () => browser.Games.Count == 1);
                LanGame g = browser.Games[0];
                Assert.That(g.Host, Is.EqualTo("127.0.0.1"));
                Assert.That(g.Address, Is.EqualTo("127.0.0.1:5000"));
                Assert.That(g.Announcement.Name, Is.EqualTo("Ana's café"));

                Assert.That(browser.Poll(LanBrowser.ExpireMs + 1), Is.True);
                Assert.That(browser.Games, Is.Empty);
            }
        }

        [Test]
        public void JunkAndFloodsAreBounded()
        {
            using (var browser = new LanBrowser(0))
            using (var udp = new UdpClient(AddressFamily.InterNetwork))
            {
                var to = new IPEndPoint(IPAddress.Loopback, browser.Port);
                udp.Send(new byte[] { 1, 2, 3 }, 3, to);
                PollUntil(browser, () => browser.Ignored == 1);
                Assert.That(browser.Games, Is.Empty);

                // More games than it keeps, each on its own port: it keeps MaxGames.
                int sent = LanBrowser.MaxGames + 20;
                for (int i = 0; i < sent; i++)
                {
                    byte[] b = Sample(6000 + i).ToBytes();
                    udp.Send(b, b.Length, to);
                }

                var watch = Stopwatch.StartNew();
                while (browser.Games.Count + browser.Ignored - 1 < sent && watch.ElapsedMilliseconds < 3000)
                {
                    browser.Poll(0);
                    System.Threading.Thread.Sleep(5);
                }

                Assert.That(browser.Games.Count, Is.EqualTo(LanBrowser.MaxGames));
            }
        }

        [Test]
        public void OnePollReadsABoundedNumberOfDatagrams()
        {
            using (var browser = new LanBrowser(0))
            using (var udp = new UdpClient(AddressFamily.InterNetwork))
            {
                var to = new IPEndPoint(IPAddress.Loopback, browser.Port);
                int sent = LanBrowser.MaxDatagramsPerPoll * 2;
                for (int i = 0; i < sent; i++)
                {
                    udp.Send(new byte[] { 9 }, 1, to);
                }

                System.Threading.Thread.Sleep(200);
                browser.Poll(0);
                Assert.That(browser.Ignored, Is.LessThanOrEqualTo(LanBrowser.MaxDatagramsPerPoll));
                Assert.That(browser.Ignored, Is.GreaterThan(0));
            }
        }
    }
}
