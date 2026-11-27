using System;
using System.Collections.Generic;
using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Core.Routing
{
    /// <summary>The layer a node of the <see cref="RouteGraph"/> belongs to: how a traveller is moving there.</summary>
    public enum RouteLayer : byte
    {
        /// <summary>On foot, on the streets (pavements, paths).</summary>
        Walk,

        /// <summary>On a bike, on the lanes bikes may use.</summary>
        Bike,

        /// <summary>In a car, on the lanes cars may use.</summary>
        Car,

        /// <summary>At a public transport stop, on foot (where waits start and rides end).</summary>
        Stop,

        /// <summary>Aboard a line, at a place of its round (not a place to start or end a trip).</summary>
        Line,
    }

    /// <summary>The ways a trip may use, as a mask for <see cref="RouteQuery.Modes"/>. Walking is always allowed.</summary>
    [Flags]
    public enum RouteModes : byte
    {
        Walk = 1,
        Bike = 2,
        Car = 4,
        Transit = 8,

        /// <summary>Everything: the best trip however it goes (park-and-ride, bike-and-ride included).</summary>
        All = Walk | Bike | Car | Transit,
    }

    /// <summary>What an edge of the <see cref="RouteGraph"/> is: each kind has its own cost (see <see cref="RouteCosts"/>).</summary>
    public enum RouteEdgeKind : byte
    {
        /// <summary>Walking along a street, from a street to a stop, or between stops.</summary>
        Walk,

        /// <summary>Cycling along a lane.</summary>
        Bike,

        /// <summary>Driving along a lane.</summary>
        Drive,

        /// <summary>Getting the car out at the start of the trip (only from the origin).</summary>
        Unpark,

        /// <summary>Parking the car and walking on from it (car layer to walk layer); the car stays there.</summary>
        Park,

        /// <summary>Getting the bike out at the start of the trip (only from the origin).</summary>
        UnlockBike,

        /// <summary>Locking the bike and walking on (bike layer to walk layer); the bike stays there.</summary>
        LockBike,

        /// <summary>Waiting at a stop for a line and getting on (stop to the line's place): half its headway.</summary>
        Board,

        /// <summary>Riding a line from one place of its round to the next.</summary>
        Ride,

        /// <summary>Getting off a line at a stop (free).</summary>
        Alight,
    }

    /// <summary>
    /// An edge of the <see cref="RouteGraph"/>: where it goes, what it is and
    /// what it costs before <see cref="RouteCosts"/> weighs it. The times are
    /// free-flow (cost hooks may replace them: congestion, issue #179); the
    /// money is what the edge itself charges (a toll; issue #176 sets them).
    /// </summary>
    public readonly struct RouteEdge
    {
        public readonly int From;
        public readonly int To;
        public readonly RouteEdgeKind Kind;
        public readonly float Seconds;
        public readonly float Metres;

        /// <summary>Money charged on the edge itself (a toll), cents.</summary>
        public readonly float Cents;

        /// <summary>Index into <see cref="RouteGraph.Lines"/> for boarding, riding and getting off; -1 otherwise.</summary>
        public readonly int Line;

        /// <summary>For boarding and getting off, the place in the line's round (as <see cref="TransitLeg"/>); -1 otherwise.</summary>
        public readonly int Place;

        public RouteEdge(int from, int to, RouteEdgeKind kind, float seconds, float metres, float cents = 0f, int line = -1, int place = -1)
        {
            From = from;
            To = to;
            Kind = kind;
            Seconds = float.IsNaN(seconds) || seconds < 0f ? 0f : seconds;
            Metres = float.IsNaN(metres) || metres < 0f ? 0f : metres;
            Cents = float.IsNaN(cents) || cents < 0f ? 0f : cents;
            Line = line;
            Place = place;
        }
    }

    /// <summary>A public transport line as the <see cref="RouteGraph"/> knows it.</summary>
    public sealed class RouteLine
    {
        /// <summary><see cref="TransitLine.Id"/>.</summary>
        public int Id;
        public TransitMode Mode;

        /// <summary>Stop keys over one round (as <see cref="TransitGraph.Line.Round"/>).</summary>
        public readonly List<long> Round = new List<long>();

        /// <summary>Seconds between vehicles now; 0 when it is not running (nobody boards it).</summary>
        public int HeadwaySeconds;
    }

    /// <summary>
    /// One graph for every way of getting about (issue #181; docs/design/ROUTING.md):
    /// walking, cycling and driving on the traffic network's lanes, public
    /// transport lines with their waits, and the points where a trip changes
    /// from one to another. Each node is in one <see cref="RouteLayer"/>; a
    /// trip may only move "down" from a vehicle to its feet (park the car,
    /// lock the bike) and between walking and the lines, never back into a
    /// car or onto a bike it left: so the car and bike layers have no edges
    /// coming in, and a trip enters them only at its origin (see
    /// <see cref="RouteSearch"/>). Built by <see cref="RouteGraphBuilder"/>;
    /// searched by <see cref="RouteSearch"/>. Deterministic: nodes and edges
    /// keep the order they were added in. Built once, then read only, except
    /// for the lines' headways (<see cref="SetHeadway"/>), which change by
    /// the hour and are read at search time.
    /// </summary>
    public sealed class RouteGraph
    {
        /// <summary>Size of the buckets the nodes are found by, metres.</summary>
        public const float BucketMetres = 64f;

        const int LayerCount = 5;

        readonly List<float> m_X = new List<float>();
        readonly List<float> m_Z = new List<float>();
        readonly List<RouteLayer> m_Layer = new List<RouteLayer>();
        readonly List<long> m_Key = new List<long>();
        readonly List<float> m_Reach = new List<float>();
        readonly List<RouteEdge> m_Edges = new List<RouteEdge>();
        readonly List<RouteLine> m_Lines = new List<RouteLine>();
        readonly Dictionary<long, List<int>>[] m_Buckets = new Dictionary<long, List<int>>[LayerCount];
        readonly int[] m_LayerCount = new int[LayerCount];

        // Packed edges by start node (compressed rows), built on first read.
        int[] m_First;
        RouteEdge[] m_Packed;

        public RouteGraph()
        {
            for (int i = 0; i < LayerCount; i++)
            {
                m_Buckets[i] = new Dictionary<long, List<int>>();
            }
        }

        public int NodeCount => m_X.Count;
        public int EdgeCount => m_Edges.Count;
        public IReadOnlyList<RouteLine> Lines => m_Lines;

        public float X(int node) => m_X[node];
        public float Z(int node) => m_Z[node];
        public RouteLayer Layer(int node) => m_Layer[node];

        /// <summary>The stop key of a <see cref="RouteLayer.Stop"/> node or of a hub's transfer node (issue #195); 0 for the others.</summary>
        public long StopKey(int node) => m_Key[node];

        /// <summary>How far people walk straight to a stop node from a door, metres (the furthest of its lines' <see cref="TransitModes.WalkReachMetres"/>); 0 for other nodes.</summary>
        public float Reach(int node) => m_Reach[node];

        /// <summary>Nodes in a layer.</summary>
        public int CountIn(RouteLayer layer) => m_LayerCount[(int)layer];

        /// <summary>Adds a node and returns its index. Nodes of every layer but <see cref="RouteLayer.Line"/> can be found by <see cref="Nearest"/>.</summary>
        public int AddNode(float x, float z, RouteLayer layer, long stopKey = 0L, float reach = 0f)
        {
            int n = m_X.Count;
            m_X.Add(x);
            m_Z.Add(z);
            m_Layer.Add(layer);
            m_Key.Add(stopKey);
            m_Reach.Add(reach);
            MaxReach = Math.Max(MaxReach, reach);
            m_LayerCount[(int)layer]++;
            if (layer != RouteLayer.Line)
            {
                Dictionary<long, List<int>> buckets = m_Buckets[(int)layer];
                long key = BucketOf(x, z);
                if (!buckets.TryGetValue(key, out List<int> list))
                {
                    buckets[key] = list = new List<int>();
                }

                list.Add(n);
            }

            m_First = null;
            return n;
        }

        /// <summary>Raises a stop node's reach (a line of a further-reaching mode calls there).</summary>
        public void RaiseReach(int node, float reach)
        {
            if (reach > m_Reach[node])
            {
                m_Reach[node] = reach;
                MaxReach = Math.Max(MaxReach, reach);
            }
        }

        /// <summary>The largest <see cref="Reach"/> of any node, metres.</summary>
        public float MaxReach { get; private set; }

        public void AddEdge(in RouteEdge edge)
        {
            if ((uint)edge.From >= (uint)m_X.Count || (uint)edge.To >= (uint)m_X.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(edge));
            }

            m_Edges.Add(edge);
            m_First = null;
        }

        /// <summary>Adds a line and returns its index (for <see cref="RouteEdge.Line"/>).</summary>
        public int AddLine(RouteLine line)
        {
            m_Lines.Add(line ?? throw new ArgumentNullException(nameof(line)));
            return m_Lines.Count - 1;
        }

        /// <summary>Changes a line's headway (0: not running).</summary>
        public void SetHeadway(int line, int seconds) => m_Lines[line].HeadwaySeconds = Math.Max(0, seconds);

        /// <summary>The packed edges leaving <paramref name="node"/>: indices [start, end) for <see cref="Edge"/>.</summary>
        public void EdgesFrom(int node, out int start, out int end)
        {
            Pack();
            start = m_First[node];
            end = m_First[node + 1];
        }

        /// <summary>A packed edge (see <see cref="EdgesFrom"/>).</summary>
        public ref readonly RouteEdge Edge(int packed)
        {
            Pack();
            return ref m_Packed[packed];
        }

        void Pack()
        {
            if (m_First != null)
            {
                return;
            }

            int n = m_X.Count, e = m_Edges.Count;
            var first = new int[n + 1];
            for (int i = 0; i < e; i++)
            {
                first[m_Edges[i].From + 1]++;
            }

            for (int i = 0; i < n; i++)
            {
                first[i + 1] += first[i];
            }

            var fill = new int[n];
            var packed = new RouteEdge[e];
            for (int i = 0; i < e; i++)
            {
                int from = m_Edges[i].From;
                packed[first[from] + fill[from]++] = m_Edges[i];
            }

            m_Packed = packed;
            m_First = first;
        }

        /// <summary>
        /// Up to <paramref name="max"/> nodes of <paramref name="layer"/> within
        /// <paramref name="radius"/> metres of (x, z), nearest first (ties by
        /// index), into <paramref name="into"/> (cleared first). Returns how many.
        /// </summary>
        public int Nearest(RouteLayer layer, float x, float z, float radius, int max, List<NodeDistance> into)
        {
            into.Clear();
            Dictionary<long, List<int>> buckets = m_Buckets[(int)layer];
            if (max <= 0 || radius < 0f || buckets.Count == 0)
            {
                return 0;
            }

            int b0x = (int)Math.Floor((x - radius) / BucketMetres), b1x = (int)Math.Floor((x + radius) / BucketMetres);
            int b0z = (int)Math.Floor((z - radius) / BucketMetres), b1z = (int)Math.Floor((z + radius) / BucketMetres);
            float r2 = radius * radius;
            for (int bz = b0z; bz <= b1z; bz++)
            {
                for (int bx = b0x; bx <= b1x; bx++)
                {
                    if (!buckets.TryGetValue(Key(bx, bz), out List<int> list))
                    {
                        continue;
                    }

                    foreach (int n in list)
                    {
                        float dx = m_X[n] - x, dz = m_Z[n] - z;
                        float d2 = dx * dx + dz * dz;
                        if (d2 <= r2)
                        {
                            into.Add(new NodeDistance(n, (float)Math.Sqrt(d2)));
                        }
                    }
                }
            }

            into.Sort((a, b) => a.Metres != b.Metres ? a.Metres.CompareTo(b.Metres) : a.Node.CompareTo(b.Node));
            if (into.Count > max)
            {
                into.RemoveRange(max, into.Count - max);
            }

            return into.Count;
        }

        /// <summary>A hash of every node, edge and line (headways included): equal graphs give equal fingerprints.</summary>
        public ulong Fingerprint()
        {
            ulong h = 14695981039346656037UL;
            void mix(ulong v)
            {
                h ^= v;
                h *= 1099511628211UL;
            }

            mix((ulong)m_X.Count);
            for (int i = 0; i < m_X.Count; i++)
            {
                mix(Bits(m_X[i]));
                mix(Bits(m_Z[i]));
                mix((ulong)m_Layer[i]);
                mix((ulong)m_Key[i]);
                mix(Bits(m_Reach[i]));
            }

            foreach (RouteEdge e in m_Edges)
            {
                mix((ulong)e.From);
                mix((ulong)e.To);
                mix((ulong)e.Kind);
                mix(Bits(e.Seconds));
                mix(Bits(e.Metres));
                mix(Bits(e.Cents));
                mix((ulong)(uint)e.Line);
                mix((ulong)(uint)e.Place);
            }

            foreach (RouteLine l in m_Lines)
            {
                mix((ulong)l.Id);
                mix((ulong)l.Mode);
                mix((ulong)l.HeadwaySeconds);
                foreach (long k in l.Round)
                {
                    mix((ulong)k);
                }
            }

            return h;
        }

        static ulong Bits(float v) => (ulong)(uint)BitConverter.SingleToInt32Bits(v);

        static long BucketOf(float x, float z) => Key((int)Math.Floor(x / BucketMetres), (int)Math.Floor(z / BucketMetres));

        static long Key(int bx, int bz) => ((long)bx << 32) ^ (uint)bz;
    }
}
