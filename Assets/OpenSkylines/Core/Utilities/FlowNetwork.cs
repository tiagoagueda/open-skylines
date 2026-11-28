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
        // Arcs and nodes in plain arrays (grown by doubling), not lists: the
        // search loops below read them millions of times a solve (issue #143).
        int[] m_To = new int[16];
        long[] m_Cap = new long[16];
        long[] m_Original = new long[16];
        int[] m_Next = new int[16];
        int m_Arcs;
        int[] m_Head = new int[16];
        int m_Nodes;

        int[] m_Level = Array.Empty<int>();
        int[] m_Iter = Array.Empty<int>();
        int[] m_Queue = Array.Empty<int>();

        public int NodeCount => m_Nodes;

        public int AddNode()
        {
            if (m_Nodes == m_Head.Length)
            {
                Array.Resize(ref m_Head, m_Nodes * 2);
            }

            m_Head[m_Nodes] = -1;
            return m_Nodes++;
        }

        /// <summary>Adds an arc and returns its id. With <paramref name="reverseCapacity"/> equal to <paramref name="capacity"/> the arc carries flow both ways (an undirected pipe or line).</summary>
        public int AddArc(int from, int to, long capacity, long reverseCapacity = 0)
        {
            if (capacity < 0 || reverseCapacity < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity), "capacities cannot be negative");
            }

            int id = m_Arcs;
            Push(from, to, capacity);
            Push(to, from, reverseCapacity);
            return id;
        }

        void Push(int from, int to, long cap)
        {
            if (m_Arcs == m_To.Length)
            {
                int size = m_Arcs * 2;
                Array.Resize(ref m_To, size);
                Array.Resize(ref m_Cap, size);
                Array.Resize(ref m_Original, size);
                Array.Resize(ref m_Next, size);
            }

            m_To[m_Arcs] = to;
            m_Cap[m_Arcs] = cap;
            m_Original[m_Arcs] = cap;
            m_Next[m_Arcs] = m_Head[from];
            m_Head[from] = m_Arcs;
            m_Arcs++;
        }

        /// <summary>Net flow along an arc, in its forward direction (negative when it runs backwards on a two-way arc).</summary>
        public long Flow(int arc) => m_Original[arc] - m_Cap[arc];

        /// <summary>Capacity left on an arc in its forward direction.</summary>
        public long Residual(int arc) => m_Cap[arc];

        /// <summary>
        /// Raises (or, with a negative <paramref name="delta"/>, lowers) an arc's
        /// capacity without changing the flow on it: the power solver holds back
        /// what dear sources have left while storage charges (issue #248).
        /// Lowered at most to the flow it already carries.
        /// </summary>
        public void AddCapacity(int arc, long delta)
        {
            if (m_Cap[arc] + delta < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(delta), "an arc's capacity cannot go below its flow");
            }

            m_Cap[arc] += delta;
            m_Original[arc] += delta;
        }

        /// <summary>Pushes as much more flow as fits from source to sink; returns the extra amount.</summary>
        public long Augment(int source, int sink)
        {
            int n = m_Nodes;
            if (m_Level.Length < n)
            {
                m_Level = new int[n];
                m_Iter = new int[n];
                m_Queue = new int[n];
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

            // Nodes as far from the source as the sink, or further, are never
            // expanded: no path through them reaches the sink one level up, so
            // the search below would only find dead ends there. The paths found,
            // and so the flows, are the same; the search is much shorter when the
            // sink is close to most nodes (every consumer has an arc to it).
            int head = 0, tail = 0;
            m_Level[source] = 0;
            m_Queue[tail++] = source;
            while (head < tail)
            {
                int v = m_Queue[head++];
                int next = m_Level[v] + 1;
                if (m_Level[sink] >= 0 && next > m_Level[sink])
                {
                    break; // breadth first: every node left is at least this far
                }

                for (int e = m_Head[v]; e >= 0; e = m_Next[e])
                {
                    int w = m_To[e];
                    if (m_Cap[e] > 0 && m_Level[w] < 0)
                    {
                        m_Level[w] = next;
                        m_Queue[tail++] = w;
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
            var seen = new bool[m_Nodes];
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
