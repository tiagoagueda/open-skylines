using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Accessibility
{
    /// <summary>How a trip gets onto a network from a point and off it again.</summary>
    public struct AccessRule
    {
        /// <summary>Furthest a node may be from the point, metres (straight line).</summary>
        public float RadiusMetres;

        /// <summary>At most this many of the nearest nodes are tried.</summary>
        public int MaxNodes;

        /// <summary>Seconds per straight-line metre to get there (walking, with the streets' detour).</summary>
        public float SecondsPerMetre;

        /// <summary>Seconds added once at the start (fetching a bike, getting to the car and parking it).</summary>
        public float StartSeconds;

        /// <summary>On foot at <see cref="TravelSearch.WalkSpeed"/>, with the streets' detour.</summary>
        public static AccessRule Walking(float radiusMetres, float startSeconds = 0f, int maxNodes = 4) => new AccessRule
        {
            RadiusMetres = radiusMetres,
            MaxNodes = maxNodes,
            SecondsPerMetre = TravelSearch.WalkDetour / TravelSearch.WalkSpeed,
            StartSeconds = startSeconds,
        };
    }

    /// <summary>
    /// Travel times over a <see cref="TravelGraph"/> from one start (a point
    /// or a few nodes) to everything within a time limit: Dijkstra's search,
    /// stopped at the limit, so its cost is what lies within reach. This is
    /// the isochrone machinery: accessibility (issue #117) counts what each
    /// reached node holds, and service coverage by travel time (issue #280)
    /// can ask how long from a building to each place. One search object per
    /// graph and thread; it reuses its arrays from one search to the next.
    /// Deterministic: equal times are settled by lower node index, and only
    /// float additions are used.
    /// </summary>
    public sealed class TravelSearch
    {
        /// <summary>Walking speed and the detour of streets over the straight line (as <c>JourneyPlanner</c>).</summary>
        public const float WalkSpeed = 1.3f;
        public const float WalkDetour = 1.3f;

        readonly TravelGraph m_Graph;
        readonly float[] m_Seconds;
        readonly bool[] m_Done;
        readonly List<int> m_Touched = new List<int>();
        readonly List<int> m_Settled = new List<int>();
        readonly List<NodeDistance> m_Near = new List<NodeDistance>();

        // Binary heap of (seconds, node), lowest first, ties by node.
        float[] m_HeapKey = new float[64];
        int[] m_HeapNode = new int[64];
        int m_HeapCount;

        public TravelSearch(TravelGraph graph)
        {
            m_Graph = graph ?? throw new ArgumentNullException(nameof(graph));
            m_Seconds = new float[graph.NodeCount];
            m_Done = new bool[graph.NodeCount];
            for (int i = 0; i < m_Seconds.Length; i++)
            {
                m_Seconds[i] = float.PositiveInfinity;
            }
        }

        public TravelGraph Graph => m_Graph;

        /// <summary>Nodes settled by the last search, soonest first (each within the limit).</summary>
        public IReadOnlyList<int> Settled => m_Settled;

        /// <summary>Seconds to a node in the last search; +infinity when it was not reached within the limit.</summary>
        public float SecondsTo(int node) => m_Done[node] ? m_Seconds[node] : float.PositiveInfinity;

        /// <summary>Forgets the last search and its starts.</summary>
        public void Clear()
        {
            foreach (int n in m_Touched)
            {
                m_Seconds[n] = float.PositiveInfinity;
                m_Done[n] = false;
            }

            m_Touched.Clear();
            m_Settled.Clear();
            m_HeapCount = 0;
        }

        /// <summary>A start: the search leaves <paramref name="node"/> after <paramref name="seconds"/>.</summary>
        public void AddStart(int node, float seconds)
        {
            if ((uint)node >= (uint)m_Seconds.Length || !(seconds < m_Seconds[node]))
            {
                return;
            }

            if (float.IsPositiveInfinity(m_Seconds[node]))
            {
                m_Touched.Add(node);
            }

            m_Seconds[node] = seconds;
            Push(seconds, node);
        }

        /// <summary>
        /// Starts at the access nodes near (x, z) by <paramref name="access"/>;
        /// false when none is in reach (nothing to search).
        /// </summary>
        public bool AddStartsNear(float x, float z, in AccessRule access)
        {
            if (m_Graph.Nearest(x, z, access.RadiusMetres, access.MaxNodes, m_Near) == 0)
            {
                return false;
            }

            foreach (NodeDistance n in m_Near)
            {
                AddStart(n.Node, access.StartSeconds + n.Metres * access.SecondsPerMetre);
            }

            return true;
        }

        /// <summary>
        /// Settles every node reachable from the starts within
        /// <paramref name="limitSeconds"/>; returns how many (the work done).
        /// </summary>
        public int Run(float limitSeconds)
        {
            while (m_HeapCount > 0)
            {
                Pop(out float seconds, out int node);
                if (m_Done[node] || seconds > m_Seconds[node])
                {
                    continue;
                }

                if (seconds > limitSeconds)
                {
                    break;
                }

                m_Done[node] = true;
                m_Settled.Add(node);
                m_Graph.EdgesFrom(node, out int start, out int end);
                for (int e = start; e < end; e++)
                {
                    int to = m_Graph.EdgeTo(e);
                    if (m_Done[to])
                    {
                        continue;
                    }

                    float t = seconds + m_Graph.EdgeSeconds(e);
                    if (t < m_Seconds[to] && t <= limitSeconds)
                    {
                        if (float.IsPositiveInfinity(m_Seconds[to]))
                        {
                            m_Touched.Add(to);
                        }

                        m_Seconds[to] = t;
                        Push(t, to);
                    }
                }
            }

            m_HeapCount = 0;
            return m_Settled.Count;
        }

        /// <summary>
        /// One whole search from a point: clears, starts near (x, z) and runs to
        /// the limit. Returns false when no node is in reach.
        /// </summary>
        public bool From(float x, float z, in AccessRule access, float limitSeconds)
        {
            Clear();
            if (!AddStartsNear(x, z, access))
            {
                return false;
            }

            Run(limitSeconds);
            return true;
        }

        /// <summary>
        /// Seconds from the last search's starts to the point (x, z), leaving
        /// the network by <paramref name="access"/> (its start seconds are not
        /// added again); +infinity when out of reach.
        /// </summary>
        public float SecondsToPoint(float x, float z, in AccessRule access)
        {
            float best = float.PositiveInfinity;
            m_Graph.Nearest(x, z, access.RadiusMetres, access.MaxNodes, m_Near);
            foreach (NodeDistance n in m_Near)
            {
                float t = SecondsTo(n.Node) + n.Metres * access.SecondsPerMetre;
                if (t < best)
                {
                    best = t;
                }
            }

            return best;
        }

        static bool Before(float ka, int na, float kb, int nb) => ka < kb || (ka == kb && na < nb);

        void Push(float key, int node)
        {
            if (m_HeapCount == m_HeapKey.Length)
            {
                Array.Resize(ref m_HeapKey, m_HeapCount * 2);
                Array.Resize(ref m_HeapNode, m_HeapCount * 2);
            }

            int i = m_HeapCount++;
            while (i > 0)
            {
                int parent = (i - 1) >> 1;
                if (!Before(key, node, m_HeapKey[parent], m_HeapNode[parent]))
                {
                    break;
                }

                m_HeapKey[i] = m_HeapKey[parent];
                m_HeapNode[i] = m_HeapNode[parent];
                i = parent;
            }

            m_HeapKey[i] = key;
            m_HeapNode[i] = node;
        }

        void Pop(out float key, out int node)
        {
            key = m_HeapKey[0];
            node = m_HeapNode[0];
            int count = --m_HeapCount;
            if (count == 0)
            {
                return;
            }

            float lastKey = m_HeapKey[count];
            int lastNode = m_HeapNode[count];
            int i = 0;
            while (true)
            {
                int child = 2 * i + 1;
                if (child >= count)
                {
                    break;
                }

                if (child + 1 < count && Before(m_HeapKey[child + 1], m_HeapNode[child + 1], m_HeapKey[child], m_HeapNode[child]))
                {
                    child++;
                }

                if (!Before(m_HeapKey[child], m_HeapNode[child], lastKey, lastNode))
                {
                    break;
                }

                m_HeapKey[i] = m_HeapKey[child];
                m_HeapNode[i] = m_HeapNode[child];
                i = child;
            }

            m_HeapKey[i] = lastKey;
            m_HeapNode[i] = lastNode;
        }
    }
}
