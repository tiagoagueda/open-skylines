using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using NUnit.Framework;
using OpenSkylines.Core.Net;

namespace OpenSkylines.Tests
{
    /// <summary>Framing, the message codec's bounds, and the TCP and loopback transports (issue #371). Plain C#.</summary>
    public class NetTransportTests
    {
        [Test]
        public void FramesSurviveAnySplitOfTheStream()
        {
            byte[] a = NetFrames.Encode(new byte[] { 1, 2, 3 });
            byte[] b = NetFrames.Encode(new byte[300]);
            var stream = new List<byte>(a);
            stream.AddRange(b);
            var got = new List<byte[]>();
            var reader = new NetFrameReader();
            foreach (byte x in stream)
            {
                Assert.That(reader.Push(new[] { x }, 0, 1, got.Add), Is.True);
            }

            Assert.That(got.Count, Is.EqualTo(2));
            Assert.That(got[0], Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(got[1].Length, Is.EqualTo(300));
        }

        [Test]
        public void OversizedAndEmptyFramesAreRefused()
        {
            var reader = new NetFrameReader(1000);
            byte[] header = { 0xE9, 0x03, 0, 0 }; // 1001
            Assert.That(reader.Push(header, 0, 4, _ => Assert.Fail("no frame expected")), Is.False);
            Assert.That(reader.Error, Does.Contain("refused"));
            Assert.That(reader.Push(new byte[] { 1 }, 0, 1, _ => { }), Is.False, "stays refused");

            // A zero length is a keepalive: accepted, never delivered.
            var keepalive = new NetFrameReader();
            Assert.That(keepalive.Push(new byte[4], 0, 4, _ => Assert.Fail("a keepalive is not a frame")), Is.True);
            Assert.That(keepalive.Error, Is.Null);
            Assert.Throws<ArgumentException>(() => NetFrames.Encode(new byte[0]));
            Assert.Throws<ArgumentException>(() => NetFrames.Encode(new byte[NetFrames.DefaultMaxFrameBytes + 1]));
        }

        [Test]
        public void MessagesRoundTrip()
        {
            var input = new InputMessage { Player = 3, Turn = 1234 };
            input.Commands.Add(new NetCommand(3, new byte[] { 9, 8, 7 }));
            input.Commands.Add(new NetCommand(LockstepSession.NoPlayer, new byte[] { 1 }));
            input.Controls.Add(new NetControl(NetControlKind.Joined, 4));
            var back = (InputMessage)NetCodec.Decode(NetCodec.Encode(input));
            Assert.That(back.Player, Is.EqualTo(3));
            Assert.That(back.Turn, Is.EqualTo(1234));
            Assert.That(back.Commands.Count, Is.EqualTo(2));
            Assert.That(back.Commands[1].Issuer, Is.EqualTo(LockstepSession.NoPlayer));
            Assert.That(back.Commands[0].Bytes, Is.EqualTo(new byte[] { 9, 8, 7 }));
            Assert.That(back.Controls[0].Player, Is.EqualTo(4));

            var w = new WelcomeMessage { Player = 2, Token = new byte[] { 5 }, Coordinator = 0 };
            w.Settings.Kind = SessionKind.Star;
            w.Settings.GameSettings = new byte[] { 42 };
            w.Peers.Add(new NetPeerEntry { Player = 0, Name = "Ana", Address = "", Dial = true });
            var wb = (WelcomeMessage)NetCodec.Decode(NetCodec.Encode(w));
            Assert.That(wb.Settings.Kind, Is.EqualTo(SessionKind.Star));
            Assert.That(wb.Settings.GameSettings, Is.EqualTo(new byte[] { 42 }));
            Assert.That(wb.Peers[0].Name, Is.EqualTo("Ana"));
            Assert.That(wb.Peers[0].Dial, Is.True);

            var hello = new HelloMessage { GameVersion = "0.1.0", PlayerName = "Bea", ModSetDigest = new byte[] { 1, 2 }, ListenPort = 5000 };
            var hb = (HelloMessage)NetCodec.Decode(NetCodec.Encode(hello));
            Assert.That(hb.PlayerName, Is.EqualTo("Bea"));
            Assert.That(hb.ModSetDigest, Is.EqualTo(new byte[] { 1, 2 }));
        }

        [Test]
        public void OutOfBoundsFieldsAreRefused()
        {
            // A command longer than the limit, written by hand.
            var w = new NetWriter();
            w.U8((byte)NetMessageKind.ClientCommands);
            w.U16(1);
            w.I32(1);
            w.I32(NetLimits.MaxCommandBytes + 1);
            Assert.Throws<NetProtocolException>(() => NetCodec.Decode(w.ToArray()));

            // A count over the limit.
            var c = new NetWriter();
            c.U8((byte)NetMessageKind.Turn);
            c.I64(1);
            c.U16(NetLimits.MaxControls + 1);
            Assert.Throws<NetProtocolException>(() => NetCodec.Decode(c.ToArray()));

            // Trailing bytes, a negative length, an unknown kind, an empty message.
            byte[] ack = NetCodec.Encode(new TurnNumberMessage(NetMessageKind.Ack) { Turn = 5 });
            var longer = new byte[ack.Length + 1];
            Buffer.BlockCopy(ack, 0, longer, 0, ack.Length);
            Assert.Throws<NetProtocolException>(() => NetCodec.Decode(longer));
            Assert.Throws<NetProtocolException>(() => NetCodec.Decode(new byte[] { (byte)NetMessageKind.Lobby, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF }));
            Assert.Throws<NetProtocolException>(() => NetCodec.Decode(new byte[] { 200 }));
            Assert.Throws<NetProtocolException>(() => NetCodec.Decode(new byte[0]));

            // Nobody issues as the rules or the AI over the network, and player numbers stop at 15.
            foreach (int issuer in new[] { -2, -1, 16 })
            {
                var input = new InputMessage { Player = 1, Turn = 3 };
                input.Commands.Add(new NetCommand(1, new byte[] { 1 }));
                byte[] good = NetCodec.Encode(input);
                byte[] bad = (byte[])good.Clone();
                int at = bad.Length - 4 - 1 - 4; // the command's issuer: before its length and its one byte
                BitConverter.GetBytes(issuer).CopyTo(bad, at);
                Assert.Throws<NetProtocolException>(() => NetCodec.Decode(bad), "issuer " + issuer);
            }

            // A snapshot announced bigger than any save.
            var s = new NetWriter();
            s.U8((byte)NetMessageKind.SnapshotBegin);
            s.U64(0);
            s.I64(0);
            s.I32(-5);
            Assert.Throws<NetProtocolException>(() => NetCodec.Decode(s.ToArray()));
        }

        [Test]
        public void RandomBytesNeverCrashTheDecoder()
        {
            var random = new Random(371);
            for (int i = 0; i < 20_000; i++)
            {
                var b = new byte[random.Next(1, 80)];
                random.NextBytes(b);
                b[0] = (byte)random.Next(0, 26);
                try
                {
                    NetCodec.Decode(b);
                }
                catch (NetProtocolException)
                {
                    // Refused: fine.
                }
            }
        }

        [Test]
        public void LoopbackDeliversInOrderAndCloses()
        {
            var net = new LoopbackNetwork();
            LoopbackListener l = net.Host("a").Listen(7);
            INetConnection client = net.Host("b").Dial("a:7");
            Assert.That(l.TryAccept(out INetConnection server), Is.True);
            Assert.That(server.RemoteHost, Is.EqualTo("b"));
            client.Send(new byte[] { 1 });
            client.Send(new byte[] { 2 });
            client.Close();
            Assert.That(server.TryReceive(out byte[] f1) && f1[0] == 1, Is.True);
            Assert.That(server.TryReceive(out byte[] f2) && f2[0] == 2, Is.True);
            Assert.That(server.State, Is.EqualTo(NetConnectionState.Closed));
            Assert.That(net.Host("b").Dial("a:8").State, Is.EqualTo(NetConnectionState.Closed), "nobody listens there");
        }

        [Test]
        public void AddressesParse()
        {
            Assert.That(NetAddress.TryParse("10.0.0.2:5000", out string h, out int p) && h == "10.0.0.2" && p == 5000, Is.True);
            Assert.That(NetAddress.TryParse("city.example", out h, out p) && p == NetAddress.DefaultPort, Is.True);
            Assert.That(NetAddress.TryParse("[::1]:6000", out h, out p) && h == "::1" && p == 6000, Is.True);
            Assert.That(NetAddress.TryParse("host:99999", out _, out _), Is.False);
            Assert.That(NetAddress.TryParse("", out _, out _), Is.False);
            Assert.That(NetAddress.Join("::1", 5), Is.EqualTo("[::1]:5"));
        }

        [Test]
        public void TcpCarriesFramesAndRefusesAnOversizedOne()
        {
            using (var listener = new TcpNetListener(0, IPAddress.Loopback))
            {
                INetConnection client = new TcpNetDialer().Dial("127.0.0.1:" + listener.Port);
                INetConnection server = WaitAccept(listener);
                client.Send(new byte[] { 4, 5, 6 });
                byte[] got = WaitReceive(server);
                Assert.That(got, Is.EqualTo(new byte[] { 4, 5, 6 }));
                server.Send(new byte[70_000]);
                Assert.That(WaitReceive(client).Length, Is.EqualTo(70_000));
                client.Close();
                Wait(() => server.State == NetConnectionState.Closed);
                Assert.That(server.State, Is.EqualTo(NetConnectionState.Closed));

                // A raw peer claiming a 2 GiB frame is cut off; the listener goes on.
                using (var raw = new TcpClient())
                {
                    raw.Connect(IPAddress.Loopback, listener.Port);
                    INetConnection victim = WaitAccept(listener);
                    raw.GetStream().Write(new byte[] { 0xFF, 0xFF, 0xFF, 0x7F, 1, 2 }, 0, 6);
                    Wait(() => victim.State == NetConnectionState.Closed);
                    Assert.That(victim.State, Is.EqualTo(NetConnectionState.Closed));
                    Assert.That(victim.CloseReason, Does.Contain("refused"));
                }

                INetConnection again = new TcpNetDialer().Dial("127.0.0.1:" + listener.Port);
                Assert.That(WaitAccept(listener), Is.Not.Null);
                again.Dispose();
            }
        }

        [Test]
        public void AnIdleTcpLinkKeepsShowingActivity()
        {
            using (var listener = new TcpNetListener(0, IPAddress.Loopback))
            {
                INetConnection client = new TcpNetDialer().Dial("127.0.0.1:" + listener.Port);
                INetConnection server = WaitAccept(listener);
                Wait(() => client.State == NetConnectionState.Open);
                long before = server.Activity;
                long clientBefore = client.Activity;

                // Nobody sends anything: the writer threads' keepalives still arrive.
                System.Threading.Thread.Sleep(TcpNetConnection.KeepaliveMs * 2 + 500);
                Assert.That(server.Activity, Is.GreaterThan(before));
                Assert.That(client.Activity, Is.GreaterThan(clientBefore));
                Assert.That(server.TryReceive(out _), Is.False, "keepalives are not delivered");
                client.Dispose();
                server.Dispose();
            }
        }

        [Test]
        public void TcpReportsAnUnreachableAddress()
        {
            int port;
            using (var probe = new TcpNetListener(0, IPAddress.Loopback))
            {
                port = probe.Port;
            }

            INetConnection c = new TcpNetDialer().Dial("127.0.0.1:" + port);
            Wait(() => c.State == NetConnectionState.Closed, 15_000);
            Assert.That(c.State, Is.EqualTo(NetConnectionState.Closed));
            Assert.That(c.CloseReason, Does.Contain("connect"));
        }

        internal static void Wait(Func<bool> done, int ms = 5000)
        {
            var watch = Stopwatch.StartNew();
            while (!done() && watch.ElapsedMilliseconds < ms)
            {
                Thread.Sleep(2);
            }
        }

        static INetConnection WaitAccept(INetListener l)
        {
            INetConnection c = null;
            Wait(() => l.TryAccept(out c));
            Assert.That(c, Is.Not.Null, "accepted");
            return c;
        }

        static byte[] WaitReceive(INetConnection c)
        {
            byte[] f = null;
            Wait(() => c.TryReceive(out f));
            Assert.That(f, Is.Not.Null, "received");
            return f;
        }
    }
}
