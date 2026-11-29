using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Accessibility
{
    /// <summary>A node found near a point: its index and the straight-line metres to it.</summary>
    public readonly struct NodeDistance
    {
        public readonly int Node;
        public readonly float Metres;

        public NodeDistance(int node, float metres)
        {
            Node = node;
            Metres = metres;
        }
    }

    /// <summary>
    /// A network as travel time sees it, for one way of getting about: nodes
    /// on the map and directed edges with the seconds they take. Built from
    /// the traffic network (walking, cycling, driving; see
    /// <c>Simulation.Accessibility.AccessGraphBuilder</c>) or from walking
    /// plus the public transport lines (<see cref="TransitAccess.Build"/>),
    /// and read by <see cref="TravelSearch"/>. Only access nodes are places a
    /// trip can start or end at (a street corner, a point along a street);
    /// the others are inside the network (a line's place in its round).
    /// Deterministic: nodes and edges keep the order they were added in.
    /// Built once, then read only (edges are packed on first read).
    /// </summary>
    public sealed class TravelGraph
    {
        /// <summary>Size of the buckets the access nodes are found by, metres.</summary>
        public const float BucketMetres = 64f;

        readonly List<float> m_X = new List<float>();
        readonly List<float> m_Z = new List<float>();
        readonly List<float> m_Y = new List<float>();
        readonly List<bool> m_Access = new List<bool>();
        readonly List<int> m_EdgeFrom = new List<int>();
        readonly List<int> m_EdgeTo = new List<int>();
        readonly List<float> m_EdgeSeconds = new List<float>();
        readonly Dictionary<long, List<int>> m_Buckets = new Dictionary<long, List<int>>();

        // Packed edges by start node (compressed rows), built on first read.
        int[] m_First;
        int[] m_To;
        float[] m_Seconds;

        public int NodeCount => m_X.Count;
        public int EdgeCount => m_EdgeFrom.Count;

        public float X(int node) => m_X[node];
        public float Z(int node) => m_Z[node];

        /// <summary>The node's height where the graph's maker gave one (a walkway's), else NaN. Only a stop on a deck or in a tunnel asks (issue #824).</summary>
        public float Y(int node) => m_Y[node];

        /// <summary>Whether a trip may start or end at the node.</summary>
        public bool IsAccess(int node) => m_Access[node];

        /// <summary>Adds a node and returns its index.</summary>
        public int AddNode(float x, float z, bool access = true, float y = float.NaN)
        {
            int n = m_X.Count;
            m_X.Add(x);
            m_Z.Add(z);
            m_Y.Add(y);
            m_Access.Add(access);
            if (access)
            {
                long key = BucketOf(x, z);
                if (!m_Buckets.TryGetValue(key, out List<int> list))
                {
                    m_Buckets[key] = list = new List<int>();
                }

                list.Add(n);
            }

            m_First = null;
            return n;
        }

        /// <summary>A directed edge taking <paramref name="seconds"/> (at least 0).</summary>
        public void AddEdge(int from, int to, float seconds)
        {
            if ((uint)from >= (uint)m_X.Count || (uint)to >= (uint)m_X.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(from));
            }

            m_EdgeFrom.Add(from);
            m_EdgeTo.Add(to);
            m_EdgeSeconds.Add(float.IsNaN(seconds) || seconds < 0f ? 0f : seconds);
            m_First = null;
        }

        /// <summary>An edge each way, taking the same time.</summary>
        public void AddBothWays(int a, int b, float seconds)
        {
            AddEdge(a, b, seconds);
            AddEdge(b, a, seconds);
        }

        /// <summary>The packed edges leaving <paramref name="node"/>: indices [start, end) of <see cref="EdgeTo"/> and <see cref="EdgeSeconds"/>.</summary>
        public void EdgesFrom(int node, out int start, out int end)
        {
            Pack();
            start = m_First[node];
            end = m_First[node + 1];
        }

        public int EdgeTo(int packed) => m_To[packed];
        public float EdgeSeconds(int packed) => m_Seconds[packed];

        void Pack()
        {
            if (m_First != null)
            {
                return;
            }

            int n = m_X.Count, e = m_EdgeFrom.Count;
            var first = new int[n + 1];
            for (int i = 0; i < e; i++)
            {
                first[m_EdgeFrom[i] + 1]++;
            }

            for (int i = 0; i < n; i++)
            {
                first[i + 1] += first[i];
            }

            var fill = new int[n];
            var to = new int[e];
            var seconds = new float[e];
            for (int i = 0; i < e; i++)
            {
                int from = m_EdgeFrom[i];
                int at = first[from] + fill[from]++;
                to[at] = m_EdgeTo[i];
                seconds[at] = m_EdgeSeconds[i];
            }

            m_To = to;
            m_Seconds = seconds;
            m_First = first;
        }

        /// <summary>
        /// Up to <paramref name="max"/> access nodes within <paramref name="radius"/>
        /// metres of (x, z), nearest first (ties by index), into <paramref name="into"/>
        /// (cleared first). Returns how many.
        /// </summary>
        public int Nearest(float x, float z, float radius, int max, List<NodeDistance> into)
        {
            into.Clear();
            if (max <= 0 || radius < 0f || m_Buckets.Count == 0)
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
                    if (!m_Buckets.TryGetValue(Key(bx, bz), out List<int> list))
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

        /// <summary>A copy to build on (the transit graph starts from the walking one).</summary>
        public TravelGraph Clone()
        {
            var g = new TravelGraph();
            for (int i = 0; i < m_X.Count; i++)
            {
                g.AddNode(m_X[i], m_Z[i], m_Access[i], m_Y[i]);
            }

            g.m_EdgeFrom.AddRange(m_EdgeFrom);
            g.m_EdgeTo.AddRange(m_EdgeTo);
            g.m_EdgeSeconds.AddRange(m_EdgeSeconds);
            return g;
        }

        /// <summary>A hash of every node and edge: equal graphs give equal fingerprints (to know when to rebuild what depends on it).</summary>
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
                if (!float.IsNaN(m_Y[i])) mix(Bits(m_Y[i]));
                mix(m_Access[i] ? 1UL : 0UL);
            }

            for (int i = 0; i < m_EdgeFrom.Count; i++)
            {
                mix((ulong)m_EdgeFrom[i]);
                mix((ulong)m_EdgeTo[i]);
                mix(Bits(m_EdgeSeconds[i]));
            }

            return h;
        }

        static ulong Bits(float v) => (ulong)(uint)BitConverter.SingleToInt32Bits(v);

        static long BucketOf(float x, float z) => Key((int)Math.Floor(x / BucketMetres), (int)Math.Floor(z / BucketMetres));

        static long Key(int bx, int bz) => ((long)bx << 32) ^ (uint)bz;
    }
}
