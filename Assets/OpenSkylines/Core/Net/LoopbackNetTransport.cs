using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;

namespace OpenSkylines.Core.Net
{
    /// <summary>
    /// An in-memory network for tests: hosts by name, each listening on ports,
    /// dialling each other by "name:port". Frames arrive in order and at once.
    /// A link is alive (<see cref="INetConnection.Activity"/> keeps growing, as
    /// a TCP link's keepalives make it) until it is closed, cut
    /// (<see cref="Cut"/>, a network split; <see cref="Mend"/> lets new links
    /// through) or its host is killed (<see cref="Kill"/>, a dead process). A
    /// host whose game merely stops polling stays alive.
    /// </summary>
    public sealed class LoopbackNetwork
    {
        readonly Dictionary<string, LoopbackListener> m_Listeners = new Dictionary<string, LoopbackListener>();
        readonly HashSet<(string, string)> m_Cuts = new HashSet<(string, string)>();
        readonly List<LoopbackConnection> m_Connections = new List<LoopbackConnection>();
        readonly object m_Lock = new object();

        public int MaxFrameBytes { get; set; } = NetFrames.DefaultMaxFrameBytes;

        /// <summary>A machine named <paramref name="host"/>, which can listen and dial.</summary>
        public LoopbackHost Host(string host) => new LoopbackHost(this, host);

        internal LoopbackListener Listen(string host, int port)
        {
            lock (m_Lock)
            {
                if (port == 0)
                {
                    port = 1;
                    while (m_Listeners.ContainsKey(Key(host, port)))
                    {
                        port++;
                    }
                }

                string key = Key(host, port);
                if (m_Listeners.ContainsKey(key))
                {
                    throw new InvalidOperationException("port taken: " + key);
                }

                var l = new LoopbackListener(this, key, port);
                m_Listeners[key] = l;
                return l;
            }
        }

        internal void Unlisten(string key)
        {
            lock (m_Lock)
            {
                m_Listeners.Remove(key);
            }
        }

        internal INetConnection Dial(string fromHost, string address)
        {
            lock (m_Lock)
            {
                var (mine, theirs) = LoopbackConnection.Pair(MaxFrameBytes, fromHost, "?");
                if (!NetAddress.TryParse(address, out string host, out int port) || !m_Listeners.TryGetValue(Key(host, port), out LoopbackListener l) || IsCut(fromHost, host))
                {
                    mine.FailWith("could not connect to " + address);
                    return mine;
                }

                mine.SetRemoteHost(host);
                mine.Hosts = (fromHost, host);
                theirs.Hosts = (host, fromHost);
                m_Connections.Add(mine);
                m_Connections.Add(theirs);
                l.Enqueue(theirs);
                return mine;
            }
        }

        readonly HashSet<string> m_Killed = new HashSet<string>();

        bool IsCut(string a, string b) => m_Cuts.Contains((a, b)) || m_Cuts.Contains((b, a)) || m_Killed.Contains(a) || m_Killed.Contains(b);

        /// <summary>The host's process dies: its links go silent both ways (no keepalives either) and nobody reaches it any more.</summary>
        public void Kill(string host)
        {
            lock (m_Lock)
            {
                m_Killed.Add(host);
                foreach (LoopbackConnection c in m_Connections)
                {
                    if (c.Hosts.Item1 == host || c.Hosts.Item2 == host)
                    {
                        c.Silenced = true;
                    }
                }
            }
        }

        /// <summary>Stops all traffic between two hosts, silently: frames already sent and frames sent later are lost, nobody is told.</summary>
        public void Cut(string a, string b)
        {
            lock (m_Lock)
            {
                m_Cuts.Add((a, b));
                foreach (LoopbackConnection c in m_Connections)
                {
                    if (c.Hosts == (a, b) || c.Hosts == (b, a))
                    {
                        c.Silenced = true;
                    }
                }
            }
        }

        /// <summary>Lets new connections between two hosts through again (old ones stay silent).</summary>
        public void Mend(string a, string b)
        {
            lock (m_Lock)
            {
                m_Cuts.Remove((a, b));
                m_Cuts.Remove((b, a));
            }
        }

        static string Key(string host, int port) => host + ":" + port.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>One machine of a <see cref="LoopbackNetwork"/>.</summary>
    public sealed class LoopbackHost : INetDialer
    {
        readonly LoopbackNetwork m_Network;

        internal LoopbackHost(LoopbackNetwork network, string name)
        {
            m_Network = network;
            Name = name;
        }

        public string Name { get; }

        public LoopbackListener Listen(int port = 0) => m_Network.Listen(Name, port);

        public INetConnection Dial(string address) => m_Network.Dial(Name, address);

        public string Address(int port) => NetAddress.Join(Name, port);
    }

    public sealed class LoopbackListener : INetListener
    {
        readonly LoopbackNetwork m_Network;
        readonly string m_Key;
        readonly ConcurrentQueue<INetConnection> m_Incoming = new ConcurrentQueue<INetConnection>();

        internal LoopbackListener(LoopbackNetwork network, string key, int port)
        {
            m_Network = network;
            m_Key = key;
            Port = port;
        }

        public int Port { get; }

        internal void Enqueue(INetConnection c) => m_Incoming.Enqueue(c);

        public bool TryAccept(out INetConnection connection) => m_Incoming.TryDequeue(out connection);

        public void Dispose() => m_Network.Unlisten(m_Key);
    }

    /// <summary>One end of an in-memory connection.</summary>
    public sealed class LoopbackConnection : INetConnection
    {
        readonly ConcurrentQueue<byte[]> m_Inbox = new ConcurrentQueue<byte[]>();
        readonly int m_MaxFrameBytes;
        LoopbackConnection m_Peer;
        volatile NetConnectionState m_State = NetConnectionState.Open;
        volatile string m_CloseReason;
        string m_RemoteHost;
        long m_Activity;

        LoopbackConnection(int maxFrameBytes, string remoteHost)
        {
            m_MaxFrameBytes = maxFrameBytes;
            m_RemoteHost = remoteHost;
        }

        /// <summary>Two connected ends: the first is the dialler's (its remote is <paramref name="listenerHost"/>), the second the listener's.</summary>
        public static (LoopbackConnection, LoopbackConnection) Pair(int maxFrameBytes, string dialerHost, string listenerHost)
        {
            var a = new LoopbackConnection(maxFrameBytes, listenerHost);
            var b = new LoopbackConnection(maxFrameBytes, dialerHost);
            a.m_Peer = b;
            b.m_Peer = a;
            return (a, b);
        }

        internal (string, string) Hosts { get; set; }

        /// <summary>When set, frames are lost both ways and neither side is told (a cut cable).</summary>
        public bool Silenced { get; set; }

        public NetConnectionState State => m_State;
        public string RemoteHost => m_RemoteHost;
        public string CloseReason => m_CloseReason;

        /// <summary>Grows at every read while the link is alive (as if keepalives arrived all the time); still once it is silenced or closed.</summary>
        public long Activity => m_State != NetConnectionState.Closed && !Silenced && !m_Peer.Silenced && m_Peer.m_State != NetConnectionState.Closed
            ? System.Threading.Interlocked.Increment(ref m_Activity)
            : System.Threading.Interlocked.Read(ref m_Activity);

        internal void SetRemoteHost(string host) => m_RemoteHost = host;

        internal void FailWith(string reason)
        {
            m_CloseReason = reason;
            m_State = NetConnectionState.Closed;
        }

        public void Send(byte[] payload)
        {
            NetFrames.Check(payload, m_MaxFrameBytes);
            if (m_State == NetConnectionState.Closed || Silenced || m_Peer.Silenced || m_Peer.m_State == NetConnectionState.Closed)
            {
                return;
            }

            m_Peer.m_Inbox.Enqueue((byte[])payload.Clone());
        }

        public bool TryReceive(out byte[] payload) => m_Inbox.TryDequeue(out payload);

        public void Close()
        {
            if (m_State == NetConnectionState.Closed)
            {
                return;
            }

            FailWith("closed");
            if (!Silenced && m_Peer.m_State != NetConnectionState.Closed)
            {
                m_Peer.FailWith("closed by the other side");
            }
        }

        public void Dispose() => Close();
    }
}
