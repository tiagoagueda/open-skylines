using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace OpenSkylines.Core.Net
{
    /// <summary>What kind of game a <see cref="LanAnnouncement"/> offers.</summary>
    public enum LanGameKind : byte
    {
        /// <summary>A mesh: every player connects to every other.</summary>
        Serverless = 0,

        /// <summary>A star hosted by a player's game.</summary>
        Server = 1,

        /// <summary>A star run by a dedicated server (no player of its own).</summary>
        DedicatedServer = 2,
    }

    /// <summary>
    /// The datagram a hosting game sends on the local network (#449;
    /// docs/MULTIPLAYER.md, "Finding games on the local network"): magic
    /// <c>OSLA</c>, a format byte, the kind, the game's TCP port, players now
    /// and at most, flags (in progress), then the game version and the host's
    /// name as a byte length and strict UTF-8. Never more than
    /// <see cref="MaxBytes"/>; <see cref="TryRead"/> never throws. The
    /// address is never in the bytes: a listener takes it from where the
    /// datagram came from.
    /// </summary>
    public sealed class LanAnnouncement
    {
        /// <summary>The UDP port games announce to and listeners listen on (the game's TCP port plus one).</summary>
        public const int DefaultPort = NetAddress.DefaultPort + 1;

        /// <summary>A datagram at most (bytes); anything bigger is not an announcement.</summary>
        public const int MaxBytes = 256;

        public const int MaxVersionBytes = 64;
        public const int MaxNameBytes = 96;
        const byte Format = 1;
        static readonly byte[] Magic = { (byte)'O', (byte)'S', (byte)'L', (byte)'A' };
        static readonly UTF8Encoding Strict = new UTF8Encoding(false, true);

        public LanGameKind Kind;

        /// <summary>The game's TCP port, to join at (1 to 65535).</summary>
        public int Port = NetAddress.DefaultPort;

        public int Players;
        public int MaxPlayers;

        /// <summary>The game started: a joiner gets the running city.</summary>
        public bool InProgress;

        public string GameVersion = string.Empty;

        /// <summary>The host's name (a player's, or the server's): display only, never trusted.</summary>
        public string Name = string.Empty;

        /// <summary>
        /// The packages the game runs (#587), or null: not in this datagram,
        /// whose format stays as it was, but sent beside it as its own
        /// (<see cref="LanPackages"/>), which older games ignore.
        /// </summary>
        public SessionPackages Packages;

        public byte[] ToBytes()
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(Magic);
                w.Write(Format);
                w.Write((byte)Kind);
                w.Write((ushort)Math.Max(1, Math.Min(65535, Port)));
                w.Write((byte)Math.Max(0, Math.Min(255, Players)));
                w.Write((byte)Math.Max(0, Math.Min(255, MaxPlayers)));
                w.Write((byte)(InProgress ? 1 : 0));
                WriteString(w, GameVersion, MaxVersionBytes);
                WriteString(w, Name, MaxNameBytes);
                w.Flush();
                return ms.ToArray();
            }
        }

        static void WriteString(BinaryWriter w, string s, int maxBytes)
        {
            byte[] bytes = Strict.GetBytes(s ?? string.Empty);
            int n = bytes.Length;
            if (n > maxBytes)
            {
                // Cut on a character boundary, so the reader's strict UTF-8 takes it.
                n = maxBytes;
                while (n > 0 && (bytes[n] & 0xC0) == 0x80)
                {
                    n--;
                }
            }

            w.Write((byte)n);
            w.Write(bytes, 0, n);
        }

        /// <summary>Reads an announcement from the first <paramref name="length"/> bytes; false (never throws) for anything else.</summary>
        public static bool TryRead(byte[] data, int length, out LanAnnouncement announcement)
        {
            announcement = null;
            if (data == null || length < Magic.Length + 9 || length > MaxBytes || length > data.Length)
            {
                return false;
            }

            for (int i = 0; i < Magic.Length; i++)
            {
                if (data[i] != Magic[i])
                {
                    return false;
                }
            }

            int at = Magic.Length;
            if (data[at++] != Format)
            {
                return false;
            }

            var a = new LanAnnouncement();
            byte kind = data[at++];
            if (kind > (byte)LanGameKind.DedicatedServer)
            {
                return false;
            }

            a.Kind = (LanGameKind)kind;
            a.Port = data[at] | (data[at + 1] << 8);
            at += 2;
            a.Players = data[at++];
            a.MaxPlayers = data[at++];
            byte flags = data[at++];
            if (a.Port == 0 || (flags & ~1) != 0)
            {
                return false;
            }

            a.InProgress = (flags & 1) != 0;
            if (!TryReadString(data, length, ref at, MaxVersionBytes, out a.GameVersion) || !TryReadString(data, length, ref at, MaxNameBytes, out a.Name))
            {
                return false;
            }

            if (at != length)
            {
                return false;
            }

            announcement = a;
            return true;
        }

        static bool TryReadString(byte[] data, int length, ref int at, int maxBytes, out string s)
        {
            s = null;
            if (at >= length)
            {
                return false;
            }

            int n = data[at++];
            if (n > maxBytes || at + n > length)
            {
                return false;
            }

            try
            {
                s = Strict.GetString(data, at, n);
            }
            catch (ArgumentException)
            {
                return false;
            }

            if (s.Any(char.IsControl))
            {
                return false;
            }

            at += n;
            return true;
        }
    }

    /// <summary>A game a <see cref="LanBrowser"/> heard of.</summary>
    public sealed class LanGame
    {
        /// <summary>Where the announcement came from (the datagram's source, never its bytes).</summary>
        public string Host;

        public LanAnnouncement Announcement;

        /// <summary>When it was last heard, on the browser's clock (ms).</summary>
        public long LastHeardMs;

        /// <summary>The packages it runs (#587, <see cref="LanPackages"/>), or null when it did not say (an older game). Shown only, never trusted.</summary>
        public SessionPackages Packages;

        /// <summary>The address to join: host and the announced TCP port.</summary>
        public string Address => NetAddress.Join(Host, Announcement.Port);
    }

    /// <summary>
    /// Sends a hosting game's announcement on the local network: to the
    /// broadcast address and each IPv4 interface's own broadcast address
    /// (port <see cref="LanAnnouncement.DefaultPort"/>), or to one target in
    /// tests. Rate-limited: <see cref="Poll"/> sends at most once every
    /// <see cref="IntervalMs"/> (never under a second). Never throws on a
    /// network error: a machine with no network just announces nothing.
    /// </summary>
    public sealed class LanAnnouncer : IDisposable
    {
        public const int DefaultIntervalMs = 2000;
        public const int MinIntervalMs = 1000;
        const int MaxTargets = 8;

        readonly Socket m_Socket;
        readonly List<IPEndPoint> m_Targets;
        readonly int m_IntervalMs;
        long m_NextMs = long.MinValue;

        /// <summary>Announces to <paramref name="target"/>, or (null) to the local network's broadcast addresses.</summary>
        public LanAnnouncer(IPEndPoint target = null, int intervalMs = DefaultIntervalMs)
        {
            m_IntervalMs = Math.Max(MinIntervalMs, intervalMs);
            m_Targets = target != null ? new List<IPEndPoint> { target } : BroadcastTargets(LanAnnouncement.DefaultPort);
            m_Socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { Blocking = false, EnableBroadcast = true };
        }

        public int IntervalMs => m_IntervalMs;

        /// <summary>Datagrams sent so far (for tests and the log).</summary>
        public int Sent { get; private set; }

        /// <summary>Sends <paramref name="announcement"/> if the interval has passed since the last send; true when it sent.</summary>
        public bool Poll(LanAnnouncement announcement, long nowMs)
        {
            if (announcement == null || nowMs < m_NextMs)
            {
                return false;
            }

            m_NextMs = nowMs + m_IntervalMs;
            byte[] bytes = announcement.ToBytes();
            byte[] packages = announcement.Packages != null ? LanPackages.ToBytes(announcement.Port, announcement.Packages) : null;
            bool any = false;
            foreach (IPEndPoint t in m_Targets)
            {
                try
                {
                    m_Socket.SendTo(bytes, t);
                    if (packages != null) m_Socket.SendTo(packages, t); // after the announcement, so the game is known when it arrives (#587)
                    any = true;
                }
                catch (SocketException)
                {
                    // No route to that network now (unplugged, a VPN down): try again next time.
                }
                catch (ObjectDisposedException)
                {
                    return false;
                }
            }

            if (any)
            {
                Sent++;
            }

            return any;
        }

        /// <summary>255.255.255.255 and the directed broadcast address of each IPv4 interface that is up (a few at most).</summary>
        static List<IPEndPoint> BroadcastTargets(int port)
        {
            var targets = new List<IPEndPoint> { new IPEndPoint(IPAddress.Broadcast, port) };
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    {
                        continue;
                    }

                    foreach (UnicastIPAddressInformation u in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (u.Address.AddressFamily != AddressFamily.InterNetwork || u.IPv4Mask == null)
                        {
                            continue;
                        }

                        byte[] ip = u.Address.GetAddressBytes();
                        byte[] mask = u.IPv4Mask.GetAddressBytes();
                        if (mask.Length != 4 || mask.All(b => b == 0))
                        {
                            continue;
                        }

                        var b = new byte[4];
                        for (int i = 0; i < 4; i++)
                        {
                            b[i] = (byte)(ip[i] | ~mask[i]);
                        }

                        var target = new IPEndPoint(new IPAddress(b), port);
                        if (targets.Count < MaxTargets && !targets.Any(t => t.Equals(target)))
                        {
                            targets.Add(target);
                        }
                    }
                }
            }
            catch (Exception e) when (e is NetworkInformationException || e is NotSupportedException || e is NotImplementedException || e is PlatformNotSupportedException)
            {
                // The limited broadcast alone, then.
            }

            return targets;
        }

        public void Dispose() => m_Socket.Dispose();
    }

    /// <summary>
    /// Listens for <see cref="LanAnnouncement"/>s and keeps the games heard
    /// lately (#449). Bounded: at most <see cref="MaxGames"/> games and
    /// <see cref="MaxDatagramsPerPoll"/> datagrams read per <see cref="Poll"/>
    /// (the rest wait, or the system drops them), one update per game every
    /// <see cref="MinUpdateMs"/>, and a game not heard for
    /// <see cref="ExpireMs"/> is forgotten. Nothing it hears is trusted: the
    /// address is the datagram's source, the rest is only shown.
    /// </summary>
    public sealed class LanBrowser : IDisposable
    {
        public const int MaxGames = 32;
        public const int MaxDatagramsPerPoll = 64;
        public const int ExpireMs = 7000;
        public const int MinUpdateMs = 250;

        readonly Socket m_Socket;
        readonly byte[] m_Buffer = new byte[2048];
        readonly Dictionary<string, LanGame> m_Games = new Dictionary<string, LanGame>(StringComparer.Ordinal);

        /// <summary>Listens on <paramref name="port"/> (0: the system chooses; see <see cref="Port"/>), shared with other listeners on this machine. Throws <see cref="SocketException"/> when it cannot.</summary>
        public LanBrowser(int port = LanAnnouncement.DefaultPort)
        {
            m_Socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            try
            {
                m_Socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                m_Socket.Bind(new IPEndPoint(IPAddress.Any, port));
                m_Socket.Blocking = false;
            }
            catch
            {
                m_Socket.Dispose();
                throw;
            }

            Port = ((IPEndPoint)m_Socket.LocalEndPoint).Port;
        }

        public int Port { get; }

        /// <summary>Datagrams that were not announcements (for tests and the log).</summary>
        public int Ignored { get; private set; }

        /// <summary>The games heard lately, by host name then address.</summary>
        public IReadOnlyList<LanGame> Games =>
            m_Games.Values.OrderBy(g => g.Announcement.Name, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Address, StringComparer.Ordinal).ToList();

        /// <summary>Reads what arrived (a bounded amount) and forgets games gone quiet. True when the list changed.</summary>
        public bool Poll(long nowMs)
        {
            bool changed = false;
            for (int i = 0; i < MaxDatagramsPerPoll; i++)
            {
                int n;
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                try
                {
                    if (m_Socket.Available <= 0)
                    {
                        break;
                    }

                    n = m_Socket.ReceiveFrom(m_Buffer, ref from);
                }
                catch (SocketException)
                {
                    // Would block, or an ICMP "port unreachable" echoed on Windows: nothing to read now.
                    break;
                }
                catch (ObjectDisposedException)
                {
                    return changed;
                }

                if (from is IPEndPoint packagesFrom && LanPackages.TryRead(m_Buffer, n, out int port, out SessionPackages packages))
                {
                    changed |= HeardPackages(packagesFrom.Address, port, packages);
                    continue;
                }

                if (!LanAnnouncement.TryRead(m_Buffer, n, out LanAnnouncement a) || !(from is IPEndPoint source))
                {
                    Ignored++;
                    continue;
                }

                changed |= Heard(source.Address, a, nowMs);
            }

            foreach (string key in m_Games.Where(kv => nowMs - kv.Value.LastHeardMs > ExpireMs).Select(kv => kv.Key).ToList())
            {
                m_Games.Remove(key);
                changed = true;
            }

            return changed;
        }

        bool Heard(IPAddress address, LanAnnouncement a, long nowMs)
        {
            if (address.IsIPv4MappedToIPv6)
            {
                address = address.MapToIPv4();
            }

            string host = address.ToString();
            string key = NetAddress.Join(host, a.Port);
            if (m_Games.TryGetValue(key, out LanGame game))
            {
                if (nowMs - game.LastHeardMs < MinUpdateMs)
                {
                    return false;
                }

                bool different = !Same(game.Announcement, a);
                game.Announcement = a;
                game.LastHeardMs = nowMs;
                return different;
            }

            if (m_Games.Count >= MaxGames)
            {
                Ignored++;
                return false;
            }

            m_Games[key] = new LanGame { Host = host, Announcement = a, LastHeardMs = nowMs };
            return true;
        }

        /// <summary>A game's packages (#587): kept on a game already heard from that address and port; ignored for one not heard (yet).</summary>
        bool HeardPackages(IPAddress address, int port, SessionPackages packages)
        {
            if (address.IsIPv4MappedToIPv6)
            {
                address = address.MapToIPv4();
            }

            if (!m_Games.TryGetValue(NetAddress.Join(address.ToString(), port), out LanGame game))
            {
                Ignored++;
                return false;
            }

            bool different = game.Packages == null || !game.Packages.ToBytes().SequenceEqual(packages.ToBytes());
            game.Packages = packages;
            return different;
        }

        static bool Same(LanAnnouncement x, LanAnnouncement y) =>
            x.Kind == y.Kind && x.Port == y.Port && x.Players == y.Players && x.MaxPlayers == y.MaxPlayers && x.InProgress == y.InProgress &&
            x.GameVersion == y.GameVersion && x.Name == y.Name;

        public void Dispose() => m_Socket.Dispose();
    }
}
