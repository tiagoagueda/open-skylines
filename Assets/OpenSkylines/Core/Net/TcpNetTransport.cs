using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace OpenSkylines.Core.Net
{
    /// <summary>
    /// A framed connection over TCP. A reader thread cuts the stream into
    /// frames and queues them; a writer thread sends what <see cref="Send"/>
    /// queued. The game polls <see cref="TryReceive"/> from its main thread.
    /// A bad frame closes the connection with a reason.
    /// </summary>
    public sealed class TcpNetConnection : INetConnection
    {
        const int ConnectTimeoutMs = 10_000;
        const int SendTimeoutMs = 10_000;
        const int LingerMs = 2_000;

        /// <summary>After this long with nothing to send, the writer sends a keepalive.</summary>
        public const int KeepaliveMs = 1_000;

        /// <summary>
        /// What may wait in the inbox for the game to read, in bytes (each
        /// frame counted at least <see cref="FrameOverheadBytes"/>), before the
        /// reader stops reading the socket until the game catches up (#502):
        /// the sender then waits, as TCP makes it.
        /// </summary>
        public const int DefaultMaxInboxBytes = 64 * 1024 * 1024;
        const int FrameOverheadBytes = 64;

        readonly int m_MaxFrameBytes;
        readonly long m_MaxInboxBytes;
        readonly ConcurrentQueue<byte[]> m_Inbox = new ConcurrentQueue<byte[]>();
        readonly ManualResetEventSlim m_InboxRoom = new ManualResetEventSlim(true);
        long m_InboxBytes;
        readonly BlockingCollection<byte[]> m_Outbox = new BlockingCollection<byte[]>(new ConcurrentQueue<byte[]>());
        readonly ManualResetEventSlim m_ReaderDone = new ManualResetEventSlim(false);
        readonly object m_Lock = new object();
        Socket m_Socket;
        volatile NetConnectionState m_State;
        volatile string m_CloseReason;
        volatile bool m_Closing;
        string m_RemoteHost;
        long m_Activity;

        TcpNetConnection(int maxFrameBytes, long maxInboxBytes = DefaultMaxInboxBytes)
        {
            m_MaxFrameBytes = maxFrameBytes;
            m_MaxInboxBytes = Math.Max(1, maxInboxBytes);
        }

        /// <summary>Bytes waiting in the inbox (frame overheads included).</summary>
        public long InboxBytes => Interlocked.Read(ref m_InboxBytes);

        static long Cost(byte[] frame) => frame.Length + FrameOverheadBytes;

        public NetConnectionState State => m_State;
        public string RemoteHost => m_RemoteHost;
        public string CloseReason => m_CloseReason;
        public long Activity => Interlocked.Read(ref m_Activity);

        internal static TcpNetConnection Accepted(Socket socket, int maxFrameBytes, long maxInboxBytes = DefaultMaxInboxBytes)
        {
            var c = new TcpNetConnection(maxFrameBytes, maxInboxBytes) { m_Socket = socket, m_State = NetConnectionState.Open };
            c.m_RemoteHost = (socket.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "?";
            Configure(socket);
            c.StartThreads();
            return c;
        }

        /// <summary>Dials <paramref name="host"/>:<paramref name="port"/> in the background; frames sent meanwhile wait.</summary>
        public static TcpNetConnection Connect(string host, int port, int maxFrameBytes = NetFrames.DefaultMaxFrameBytes)
        {
            var c = new TcpNetConnection(maxFrameBytes) { m_State = NetConnectionState.Connecting, m_RemoteHost = host };
            var t = new Thread(() => c.ConnectThread(host, port)) { IsBackground = true, Name = "os-net-connect" };
            t.Start();
            return c;
        }

        void ConnectThread(string host, int port)
        {
            try
            {
                IPAddress[] addresses = IPAddress.TryParse(host, out IPAddress literal) ? new[] { literal } : Dns.GetHostAddresses(host);
                foreach (IPAddress address in addresses)
                {
                    var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                    try
                    {
                        var task = socket.ConnectAsync(new IPEndPoint(address, port));
                        if (task.Wait(ConnectTimeoutMs) && socket.Connected)
                        {
                            lock (m_Lock)
                            {
                                if (m_State == NetConnectionState.Closed)
                                {
                                    socket.Dispose();
                                    return;
                                }

                                m_Socket = socket;
                                m_RemoteHost = address.ToString();
                                Configure(socket);
                                m_State = NetConnectionState.Open;
                            }

                            StartThreads();
                            return;
                        }
                    }
                    catch (Exception)
                    {
                        // Try the next address.
                    }

                    socket.Dispose();
                }

                Fail($"could not connect to {NetAddress.Join(host, port)}");
            }
            catch (Exception e)
            {
                Fail($"could not connect to {NetAddress.Join(host, port)}: {e.Message}");
            }
        }

        static void Configure(Socket socket)
        {
            socket.NoDelay = true;
            socket.SendTimeout = SendTimeoutMs;
        }

        void StartThreads()
        {
            new Thread(ReadLoop) { IsBackground = true, Name = "os-net-read" }.Start();
            new Thread(WriteLoop) { IsBackground = true, Name = "os-net-write" }.Start();
        }

        void ReadLoop()
        {
            var buffer = new byte[64 * 1024];
            var framer = new NetFrameReader(m_MaxFrameBytes);
            try
            {
                while (true)
                {
                    // The game is behind (stalled, or a peer streams big frames): stop
                    // reading until it catches up, so the inbox stays bounded (#502).
                    while (Interlocked.Read(ref m_InboxBytes) >= m_MaxInboxBytes)
                    {
                        if (m_State == NetConnectionState.Closed)
                        {
                            return;
                        }

                        m_InboxRoom.Reset();
                        if (Interlocked.Read(ref m_InboxBytes) < m_MaxInboxBytes)
                        {
                            break;
                        }

                        m_InboxRoom.Wait(250);
                    }

                    Socket socket = m_Socket;
                    if (socket == null)
                    {
                        return;
                    }

                    int n = socket.Receive(buffer);
                    if (n == 0)
                    {
                        Fail("closed by the other side");
                        return;
                    }

                    Interlocked.Increment(ref m_Activity);

                    if (!framer.Push(buffer, 0, n, f =>
                    {
                        Interlocked.Add(ref m_InboxBytes, Cost(f));
                        m_Inbox.Enqueue(f);
                    }))
                    {
                        Fail(framer.Error);
                        return;
                    }
                }
            }
            catch (Exception e)
            {
                Fail(m_Closing ? "closed" : "connection lost: " + e.Message);
            }
            finally
            {
                m_ReaderDone.Set();
            }
        }

        void WriteLoop()
        {
            try
            {
                // Quiet for a second: a keepalive, so the other side knows this
                // process and the network are alive even while the game is busy.
                while (!m_Outbox.IsCompleted)
                {
                    byte[] frame;
                    try
                    {
                        if (!m_Outbox.TryTake(out frame, KeepaliveMs))
                        {
                            frame = NetFrames.Keepalive;
                        }
                    }
                    catch (InvalidOperationException)
                    {
                        break; // completed while waiting
                    }

                    int sent = 0;
                    while (sent < frame.Length)
                    {
                        sent += m_Socket.Send(frame, sent, frame.Length - sent, SocketFlags.None);
                    }
                }

                // Closing gracefully: everything queued is out. Tell the other
                // side, wait briefly for it to close, then let go.
                m_Socket.Shutdown(SocketShutdown.Send);
                m_ReaderDone.Wait(LingerMs);
                DisposeSocket();
            }
            catch (Exception e)
            {
                Fail(m_Closing ? "closed" : "send failed: " + e.Message);
            }
        }

        void Fail(string reason)
        {
            lock (m_Lock)
            {
                if (m_CloseReason == null)
                {
                    m_CloseReason = reason;
                }

                m_State = NetConnectionState.Closed;
            }

            m_Outbox.CompleteAdding();
            DisposeSocket();
            m_ReaderDone.Set();
        }

        void DisposeSocket()
        {
            Socket s;
            lock (m_Lock)
            {
                s = m_Socket;
                m_Socket = null;
            }

            try
            {
                s?.Dispose();
            }
            catch (Exception)
            {
                // Already gone.
            }
        }

        public void Send(byte[] payload)
        {
            NetFrames.Check(payload, m_MaxFrameBytes);
            if (m_State == NetConnectionState.Closed || m_Closing)
            {
                return;
            }

            try
            {
                m_Outbox.Add(NetFrames.Encode(payload, m_MaxFrameBytes));
            }
            catch (InvalidOperationException)
            {
                // Closed meanwhile.
            }
        }

        public bool TryReceive(out byte[] payload)
        {
            if (!m_Inbox.TryDequeue(out payload))
            {
                return false;
            }

            Interlocked.Add(ref m_InboxBytes, -Cost(payload));
            m_InboxRoom.Set();
            return true;
        }

        public void Close()
        {
            lock (m_Lock)
            {
                if (m_State == NetConnectionState.Closed || m_Closing)
                {
                    return;
                }

                m_Closing = true;
                m_CloseReason = "closed";

                // Still dialling: the connect thread sees this and gives up.
                m_State = NetConnectionState.Closed;
            }

            // The writer drains the queue, shuts the socket down and disposes it.
            m_Outbox.CompleteAdding();
            if (m_Socket == null)
            {
                m_ReaderDone.Set();
            }
        }

        public void Dispose()
        {
            m_Closing = true;
            Fail("closed");
        }
    }

    /// <summary>Listens for TCP connections on a port, accepting them on a background thread.</summary>
    public sealed class TcpNetListener : INetListener
    {
        readonly TcpListener m_Listener;
        readonly ConcurrentQueue<INetConnection> m_Accepted = new ConcurrentQueue<INetConnection>();
        readonly int m_MaxFrameBytes;
        readonly long m_MaxInboxBytes;
        volatile bool m_Stopped;

        /// <summary>Accepted connections the game has not taken yet, at most; more are closed at once (#502: each holds two threads).</summary>
        public const int MaxQueuedConnections = 32;

        /// <summary>Starts listening; throws a SocketException when the port is taken. Port 0 lets the system choose (see <see cref="Port"/>).</summary>
        public TcpNetListener(int port = NetAddress.DefaultPort, IPAddress address = null, int maxFrameBytes = NetFrames.DefaultMaxFrameBytes, long maxInboxBytes = TcpNetConnection.DefaultMaxInboxBytes)
        {
            m_MaxFrameBytes = maxFrameBytes;
            m_MaxInboxBytes = maxInboxBytes;
            m_Listener = new TcpListener(address ?? IPAddress.Any, port);
            m_Listener.Start();
            Port = ((IPEndPoint)m_Listener.LocalEndpoint).Port;
            new Thread(AcceptLoop) { IsBackground = true, Name = "os-net-accept" }.Start();
        }

        public int Port { get; }

        void AcceptLoop()
        {
            try
            {
                while (!m_Stopped)
                {
                    Socket s = m_Listener.AcceptSocket();
                    if (m_Stopped)
                    {
                        s.Dispose();
                        return;
                    }

                    if (m_Accepted.Count >= MaxQueuedConnections)
                    {
                        s.Dispose(); // the game is not taking them: no threads for more
                        continue;
                    }

                    m_Accepted.Enqueue(TcpNetConnection.Accepted(s, m_MaxFrameBytes, m_MaxInboxBytes));
                }
            }
            catch (Exception)
            {
                // Stopped.
            }
        }

        public bool TryAccept(out INetConnection connection) => m_Accepted.TryDequeue(out connection);

        public void Dispose()
        {
            m_Stopped = true;
            try
            {
                m_Listener.Stop();
            }
            catch (Exception)
            {
                // Already stopped.
            }

            while (m_Accepted.TryDequeue(out INetConnection c))
            {
                c.Dispose();
            }
        }
    }

    /// <summary>Dials "host:port" over TCP.</summary>
    public sealed class TcpNetDialer : INetDialer
    {
        readonly int m_MaxFrameBytes;

        public TcpNetDialer(int maxFrameBytes = NetFrames.DefaultMaxFrameBytes)
        {
            m_MaxFrameBytes = maxFrameBytes;
        }

        public INetConnection Dial(string address)
        {
            if (!NetAddress.TryParse(address, out string host, out int port))
            {
                var bad = LoopbackConnection.Pair(m_MaxFrameBytes, "?", "?").Item1;
                bad.FailWith("not an address: " + address);
                return bad;
            }

            return TcpNetConnection.Connect(host, port, m_MaxFrameBytes);
        }
    }
}
