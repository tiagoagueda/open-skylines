using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>
    /// Maximum flow on a graph with whole-number capacities (Dinic's
    /// algorithm). Integer only and visiting arcs in the order they were added,
    /// so the same network always gives the same flows on every machine.
    ///
    /// Arcs can be added between runs: <see cref="Augment"/> continues from the
    /// flow already found, which never lowers the flow already reaching the
    /// sink. The utility solvers use that to serve consumers first and only
    /// then send what is spare to reservoirs.
    /// </summary>
    public sealed class FlowNetwork
    {
        readonly List<int> m_To = new List<int>();
        readonly List<long> m_Cap = new List<long>();
        readonly List<long> m_Original = new List<long>();
        readonly List<int> m_Next = new List<int>();
        readonly List<int> m_Head = new List<int>();

        int[] m_Level = Array.Empty<int>();
        int[] m_Iter = Array.Empty<int>();

        public int NodeCount => m_Head.Count;

        public int AddNode()
        {
            m_Head.Add(-1);
            return m_Head.Count - 1;
        }

        /// <summary>Adds an arc and returns its id. With <paramref name="reverseCapacity"/> equal to <paramref name="capacity"/> the arc carries flow both ways (an undirected pipe or line).</summary>
        public int AddArc(int from, int to, long capacity, long reverseCapacity = 0)
        {
            if (capacity < 0 || reverseCapacity < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity), "capacities cannot be negative");
            }

            int id = m_To.Count;
            Push(from, to, capacity);
            Push(to, from, reverseCapacity);
            return id;
        }

        void Push(int from, int to, long cap)
        {
            m_To.Add(to);
            m_Cap.Add(cap);
            m_Original.Add(cap);
            m_Next.Add(m_Head[from]);
            m_Head[from] = m_To.Count - 1;
        }

        /// <summary>Net flow along an arc, in its forward direction (negative when it runs backwards on a two-way arc).</summary>
        public long Flow(int arc) => m_Original[arc] - m_Cap[arc];

        /// <summary>Capacity left on an arc in its forward direction.</summary>
        public long Residual(int arc) => m_Cap[arc];

        /// <summary>Pushes as much more flow as fits from source to sink; returns the extra amount.</summary>
        public long Augment(int source, int sink)
        {
            int n = m_Head.Count;
            if (m_Level.Length < n)
            {
                m_Level = new int[n];
                m_Iter = new int[n];
            }

            long total = 0;
            while (Bfs(source, sink, n))
            {
                for (int i = 0; i < n; i++)
                {
                    m_Iter[i] = m_Head[i];
                }

                long f;
                while ((f = Dfs(source, sink, long.MaxValue)) > 0)
                {
                    total += f;
                }
            }

            return total;
        }

        bool Bfs(int source, int sink, int n)
        {
            for (int i = 0; i < n; i++)
            {
                m_Level[i] = -1;
            }

            var queue = new Queue<int>();
            m_Level[source] = 0;
            queue.Enqueue(source);
            while (queue.Count > 0)
            {
                int v = queue.Dequeue();
                for (int e = m_Head[v]; e >= 0; e = m_Next[e])
                {
                    int w = m_To[e];
                    if (m_Cap[e] > 0 && m_Level[w] < 0)
                    {
                        m_Level[w] = m_Level[v] + 1;
                        queue.Enqueue(w);
                    }
                }
            }

            return m_Level[sink] >= 0;
        }

        // Iterative-deepening DFS would avoid recursion, but levels bound the
        // depth by the number of nodes on the shortest path, which is small
        // for utility networks (hundreds), so plain recursion is safe here.
        long Dfs(int v, int sink, long limit)
        {
            if (v == sink)
            {
                return limit;
            }

            for (; m_Iter[v] >= 0; m_Iter[v] = m_Next[m_Iter[v]])
            {
                int e = m_Iter[v];
                int w = m_To[e];
                if (m_Cap[e] > 0 && m_Level[w] == m_Level[v] + 1)
                {
                    long d = Dfs(w, sink, Math.Min(limit, m_Cap[e]));
                    if (d > 0)
                    {
                        m_Cap[e] -= d;
                        m_Cap[e ^ 1] += d;
                        return d;
                    }
                }
            }

            return 0;
        }

        /// <summary>Nodes still reachable from the source through arcs with capacity left: the source side of a minimum cut.</summary>
        public bool[] ReachableFrom(int source)
        {
            var seen = new bool[m_Head.Count];
            var stack = new Stack<int>();
            seen[source] = true;
            stack.Push(source);
            while (stack.Count > 0)
            {
                int v = stack.Pop();
                for (int e = m_Head[v]; e >= 0; e = m_Next[e])
                {
                    int w = m_To[e];
                    if (m_Cap[e] > 0 && !seen[w])
                    {
                        seen[w] = true;
                        stack.Push(w);
                    }
                }
            }

            return seen;
        }
    }
}
