using System;
using System.Collections.Generic;

namespace OpenSquare.Core.Utilities
{
    /// <summary>What an element a district hangs on is; <see cref="None"/> for links that are not warned about.</summary>
    public enum SinglePointKind : byte
    {
        None,
        /// <summary>A line, cable or main, drawn or under a road.</summary>
        Main,
        Substation,
        Pump,
        TreatmentWorks,
    }

    /// <summary>One element that alone feeds much of a district.</summary>
    public struct SinglePoint
    {
        /// <summary>The district (0: the land in no named district, taken together).</summary>
        public byte District;

        public SinglePointKind Kind;

        /// <summary>The link of the graph that is it.</summary>
        public int Link;

        /// <summary>Households and jobs of that district that lose their supply when it fails.</summary>
        public int Units;

        /// <summary>One of the consumers cut off (an index into the graph's consumers): where the warning points.</summary>
        public int Consumer;
    }

    /// <summary>
    /// Redundancy warnings (issue #738): the substations, pumps, works and
    /// mains a district hangs on alone. An element is such when, with it taken
    /// out, no path is left from any firm source to the buildings behind it
    /// (a bridge of the network, whichever way a pump runs). A second path
    /// counts only if every link on it can carry as much as the element
    /// does, or all the network's demand when that is less (issue #829).
    /// Finds every one with one pass over the graph for each capacity class.
    /// </summary>
    public static class Redundancy
    {
        /// <summary>A named district is warned about when at least this many households and jobs, and half of those the network reaches there, hang on one element.</summary>
        public const int DistrictUnits = 100;

        /// <summary>Outside the named districts, when at least this many households and jobs hang on one element: a neighbourhood's worth.</summary>
        public const int NeighbourhoodUnits = 500;

        /// <summary>
        /// For each district, the element most of it hangs on, if it is enough
        /// to warn about (by district number). Of elements that cut off the
        /// same, a substation, pump or works is named rather than the main
        /// before or after it. <paramref name="firm"/> says which sources
        /// stay when the weather turns (not the sun, the wind or a battery);
        /// <paramref name="units"/> and <paramref name="district"/> are by
        /// consumer (0 units for what is not a building).
        /// </summary>
        public static List<SinglePoint> Find(UtilityGraph graph, Func<int, bool> firm, int[] units, byte[] district, Func<int, SinglePointKind> kindOf)
        {
            int n = graph.Nodes.Count, root = n;
            var adjacency = new List<(int to, int link)>[n + 1];
            void Join(int a, int b, int link)
            {
                (adjacency[a] ??= new List<(int, int)>()).Add((b, link));
                (adjacency[b] ??= new List<(int, int)>()).Add((a, link));
            }

            for (int i = 0; i < graph.Links.Count; i++) Join(graph.Links[i].A, graph.Links[i].B, i);
            // The firm sources hang from one imagined root; its edges have ids below -1, one each.
            for (int s = 0; s < graph.Sources.Count; s++)
            {
                if (firm(s)) Join(root, graph.Sources[s].Node, -2 - s);
            }

            // What each element is, and how much a second way must carry to count (issue #829).
            long totalDemand = 0;
            for (int c = 0; c < graph.Consumers.Count; c++) totalDemand += Math.Max(0, graph.Consumers[c].Demand);
            var kinds = new SinglePointKind[graph.Links.Count];
            var need = new long[graph.Links.Count];
            var classes = new SortedSet<long>();
            for (int i = 0; i < graph.Links.Count; i++)
            {
                kinds[i] = kindOf(i);
                if (kinds[i] == SinglePointKind.None) continue;
                need[i] = Math.Min(graph.Links[i].Capacity, totalDemand);
                classes.Add(need[i]);
            }

            long CapacityOf(int link) => link >= 0 ? graph.Links[link].Capacity : graph.Sources[-2 - link].Capacity;

            var best = new SortedDictionary<byte, SinglePoint>();
            var enter = new int[n + 1];
            var leave = new int[n + 1];
            var low = new int[n + 1];
            foreach (long threshold in classes)
            {
                // Tarjan's bridges, without recursion: a tree edge is a bridge when nothing below it climbs above it.
                // A way that cannot carry the threshold still joins the tree, but is no way round: it lifts no low-link.
                for (int i = 0; i <= n; i++) enter[i] = -1;
                var bridges = new List<(int link, int below)>();
                var stack = new Stack<(int node, int viaLink, int next)>();
                int time = 0;
                enter[root] = low[root] = time++;
                stack.Push((root, -1, 0));
                while (stack.Count > 0)
                {
                    (int v, int via, int next) = stack.Pop();
                    if (adjacency[v] != null && next < adjacency[v].Count)
                    {
                        stack.Push((v, via, next + 1));
                        (int w, int link) = adjacency[v][next];
                        if (link == via) continue;
                        if (enter[w] < 0)
                        {
                            enter[w] = low[w] = time++;
                            stack.Push((w, link, 0));
                        }
                        else if (CapacityOf(link) >= threshold)
                        {
                            low[v] = Math.Min(low[v], enter[w]);
                        }

                        continue;
                    }

                    leave[v] = time - 1;
                    if (stack.Count == 0) break;
                    if (CapacityOf(via) < threshold) continue;
                    int parent = stack.Peek().node;
                    low[parent] = Math.Min(low[parent], low[v]);
                    if (via >= 0 && low[v] > enter[parent] && need[via] == threshold && kinds[via] != SinglePointKind.None) bridges.Add((via, v));
                }

                if (bridges.Count == 0) continue;

                // Each district's reached consumers in the order the walk entered their nodes: what lies below a bridge is one run of them.
                var groups = new SortedDictionary<byte, List<(int at, int units, int consumer)>>();
                for (int c = 0; c < graph.Consumers.Count; c++)
                {
                    int at = enter[graph.Consumers[c].Node];
                    if (at < 0 || units[c] <= 0) continue;
                    if (!groups.TryGetValue(district[c], out List<(int, int, int)> list)) groups[district[c]] = list = new List<(int, int, int)>();
                    list.Add((at, units[c], c));
                }

                bridges.Sort((a, b) => a.link.CompareTo(b.link));
                foreach (KeyValuePair<byte, List<(int at, int units, int consumer)>> group in groups)
                {
                    List<(int at, int units, int consumer)> list = group.Value;
                    list.Sort((a, b) => a.at != b.at ? a.at.CompareTo(b.at) : a.consumer.CompareTo(b.consumer));
                    var sum = new long[list.Count + 1];
                    for (int i = 0; i < list.Count; i++) sum[i + 1] = sum[i] + list[i].units;
                    long needed = group.Key == 0 ? NeighbourhoodUnits : Math.Max(DistrictUnits, (sum[list.Count] + 1) / 2);

                    best.TryGetValue(group.Key, out SinglePoint top);
                    foreach ((int link, int below) in bridges)
                    {
                        SinglePointKind kind = kinds[link];
                        int from = First(list, enter[below]), to = First(list, leave[below] + 1);
                        long cut = sum[to] - sum[from];
                        if (cut < needed) continue;
                        bool better = top.Kind == SinglePointKind.None || cut > top.Units ||
                                      (cut == top.Units && top.Kind == SinglePointKind.Main && kind != SinglePointKind.Main);
                        if (better) top = new SinglePoint { District = group.Key, Kind = kind, Link = link, Units = (int)Math.Min(int.MaxValue, cut), Consumer = list[from].consumer };
                    }

                    if (top.Kind != SinglePointKind.None) best[group.Key] = top;
                }
            }

            return new List<SinglePoint>(best.Values);
        }

        /// <summary>The first entry at or after a time of entry.</summary>
        static int First(List<(int at, int units, int consumer)> list, int at)
        {
            int lo = 0, hi = list.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (list[mid].at < at) lo = mid + 1;
                else hi = mid;
            }

            return lo;
        }
    }
}
