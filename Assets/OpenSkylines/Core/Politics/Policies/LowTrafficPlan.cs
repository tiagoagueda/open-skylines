using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Politics.Policies
{
    /// <summary>A modal filter a low-traffic neighbourhood put on a road end: the road (by its persistent key) and which end.</summary>
    public struct PolicyFilter : IEquatable<PolicyFilter>
    {
        public ulong Road;
        public bool AtStart;

        public PolicyFilter(ulong road, bool atStart)
        {
            Road = road;
            AtStart = atStart;
        }

        public bool Equals(PolicyFilter o) => Road == o.Road && AtStart == o.AtStart;
        public override bool Equals(object obj) => obj is PolicyFilter o && Equals(o);
        public override int GetHashCode() => Road.GetHashCode() * 2 + (AtStart ? 1 : 0);
        public override string ToString() => $"{Road}{(AtStart ? "@start" : "@end")}";
    }

    /// <summary>
    /// Where a low-traffic neighbourhood puts its modal filters (issue #319, driving issue
    /// #168's filters). The district's inner streets are its local streets; every node where an
    /// inner street meets any other road (a collector, a main road, a street outside) is an
    /// entry. Each inner junction belongs to the entry nearest it along the inner streets
    /// (ties to the entry first in order), and a street between junctions of different entries
    /// gets a filter at its farther end. So no route crosses the neighbourhood from one entry
    /// to another on its inner streets, while every street is still reached by car from the
    /// entry it belongs to (a filtered street from its other end). Plain data in, plain data
    /// out: the same streets always give the same filters.
    /// </summary>
    public static class LowTrafficPlan
    {
        /// <summary>A road as the plan sees it.</summary>
        public struct Street
        {
            /// <summary>The road's persistent key; the order streets are looked at.</summary>
            public ulong Key;

            /// <summary>Its end nodes (any numbers; the same node, the same number).</summary>
            public int Start;
            public int End;

            /// <summary>A local street of the district (its middle in it), not the state's.</summary>
            public bool Inner;

            /// <summary>Whether it can take a filter (two-way: <c>ModalFilters.CanFilter</c>).</summary>
            public bool Filterable;
        }

        /// <summary>The filters to place, in street key order.</summary>
        public static List<PolicyFilter> Filters(IReadOnlyList<Street> streets)
        {
            var sorted = new List<Street>(streets);
            sorted.Sort((a, b) => a.Key.CompareTo(b.Key));

            // Inner streets at each node, and the nodes some other road meets (the entries).
            var inner = new SortedDictionary<int, List<int>>();
            var entries = new SortedSet<int>();
            for (int i = 0; i < sorted.Count; i++)
            {
                Street s = sorted[i];
                if (!s.Inner)
                {
                    continue;
                }

                Add(inner, s.Start, i);
                Add(inner, s.End, i);
            }

            foreach (Street s in sorted)
            {
                if (s.Inner) continue;
                if (inner.ContainsKey(s.Start)) entries.Add(s.Start);
                if (inner.ContainsKey(s.End)) entries.Add(s.End);
            }

            // Breadth-first from every entry at once, in entry order: each node takes the nearest entry.
            var cell = new Dictionary<int, int>();
            var distance = new Dictionary<int, int>();
            var queue = new Queue<int>();
            foreach (int e in entries)
            {
                cell[e] = e;
                distance[e] = 0;
                queue.Enqueue(e);
            }

            while (queue.Count > 0)
            {
                int node = queue.Dequeue();
                foreach (int i in inner[node])
                {
                    Street s = sorted[i];
                    int next = s.Start == node ? s.End : s.Start;
                    if (cell.ContainsKey(next)) continue;
                    cell[next] = cell[node];
                    distance[next] = distance[node] + 1;
                    queue.Enqueue(next);
                }
            }

            var filters = new List<PolicyFilter>();
            foreach (Street s in sorted)
            {
                if (!s.Inner || !s.Filterable || s.Start == s.End) continue;
                if (!cell.TryGetValue(s.Start, out int a) || !cell.TryGetValue(s.End, out int b) || a == b) continue;

                // The street stays with the nearer junction's entry; the filter stands at the farther end.
                bool atStart = distance[s.Start] > distance[s.End] || distance[s.Start] == distance[s.End] && a > b;
                filters.Add(new PolicyFilter(s.Key, atStart));
            }

            return filters;
        }

        static void Add(SortedDictionary<int, List<int>> at, int node, int street)
        {
            if (!at.TryGetValue(node, out List<int> list)) at[node] = list = new List<int>();
            list.Add(street);
        }
    }
}
