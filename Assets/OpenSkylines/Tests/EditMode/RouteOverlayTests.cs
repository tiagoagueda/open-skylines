using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The hierarchical route layer (issue #165): routes through the overlay cost
    /// exactly what a search of the whole graph finds, follow real arcs, follow
    /// cost changes once the cells are marked, and do not depend on the order the
    /// cells were worked out in. Pure C#: runs in .NET and in Unity.
    /// </summary>
    public class RouteOverlayTests
    {
        /// <summary>
        /// A street grid of <see cref="Side"/> by <see cref="Side"/> corners <see cref="Spacing"/> metres
        /// apart, both ways between neighbours at seeded speeds, a seeded share of the streets one-way.
        /// A node's arcs cost its slowdown times their free time; closed arcs cost infinity.
        /// </summary>
        internal sealed class StreetGrid : IRouteGraph
        {
            public readonly int Side;
            public readonly float Spacing;
            readonly List<RouteArc>[] m_Arcs;
            public readonly float[] Slowdown;
            public readonly HashSet<int> Closed = new(); // arc tags

            public StreetGrid(int side, float spacing, ulong seed, int oneWayPercent = 15)
            {
                Side = side;
                Spacing = spacing;
                var random = new Benchmark.Seeded(seed);
                m_Arcs = new List<RouteArc>[side * side];
                Slowdown = new float[side * side];
                for (int i = 0; i < m_Arcs.Length; i++)
                {
                    m_Arcs[i] = new List<RouteArc>(4);
                    Slowdown[i] = 1f;
                }

                int tag = 0;
                for (int x = 0; x < side; x++)
                {
                    for (int z = 0; z < side; z++)
                    {
                        int n = x * side + z;
                        for (int d = 0; d < 2; d++)
                        {
                            int m = d == 0 ? (x + 1 < side ? n + side : -1) : (z + 1 < side ? n + 1 : -1);
                            if (m < 0)
                            {
                                continue;
                            }

                            float seconds = spacing / random.Range(8, 31);
                            int oneWay = random.Range(100) < oneWayPercent ? 1 + random.Range(2) : 0;
                            if (oneWay != 2)
                            {
                                m_Arcs[n].Add(new RouteArc(m, seconds, tag++));
                            }

                            if (oneWay != 1)
                            {
                                m_Arcs[m].Add(new RouteArc(n, seconds, tag++));
                            }
                        }
                    }
                }
            }

            public int NodeCount => m_Arcs.Length;

            public void PositionOf(int node, out float x, out float z)
            {
                x = node / Side * Spacing;
                z = node % Side * Spacing;
            }

            public void ArcsOf(int node, List<RouteArc> arcs)
            {
                foreach (RouteArc arc in m_Arcs[node])
                {
                    float cost = Closed.Contains(arc.Tag) ? float.PositiveInfinity : arc.Cost * Slowdown[node];
                    arcs.Add(new RouteArc(arc.To, cost, arc.Tag));
                }
            }

            /// <summary>Straight-line time at the fastest speed, a consistent lower bound.</summary>
            public Func<int, float> TimeTo(int target)
            {
                PositionOf(target, out float tx, out float tz);
                return n =>
                {
                    PositionOf(n, out float x, out float z);
                    return MathF.Sqrt((x - tx) * (x - tx) + (z - tz) * (z - tz)) / 30f;
                };
            }

            /// <summary>Plain Dijkstra over the whole graph: the reference cost, and the nodes it settled.</summary>
            public float Dijkstra(int source, int target, out int settled)
            {
                var cost = new float[NodeCount];
                var done = new bool[NodeCount];
                for (int i = 0; i < cost.Length; i++)
                {
                    cost[i] = float.PositiveInfinity;
                }

                var open = new SortedSet<(float, int)>();
                cost[source] = 0f;
                open.Add((0f, source));
                settled = 0;
                var arcs = new List<RouteArc>();
                while (open.Count > 0)
                {
                    (float g, int n) = open.Min;
                    open.Remove(open.Min);
                    if (done[n])
                    {
                        continue;
                    }

                    done[n] = true;
                    settled++;
                    if (n == target)
                    {
                        return g;
                    }

                    arcs.Clear();
                    ArcsOf(n, arcs);
                    foreach (RouteArc arc in arcs)
                    {
                        float c = g + arc.Cost;
                        if (!done[arc.To] && c < cost[arc.To])
                        {
                            open.Remove((cost[arc.To], arc.To));
                            cost[arc.To] = c;
                            open.Add((c, arc.To));
                        }
                    }
                }

                return float.PositiveInfinity;
            }

            /// <summary>The cost of following <paramref name="nodes"/> by the arcs tagged <paramref name="tags"/>; fails on a missing arc.</summary>
            public float CostOf(List<int> nodes, List<int> tags)
            {
                Assert.That(tags.Count, Is.EqualTo(nodes.Count - 1));
                float total = 0f;
                var arcs = new List<RouteArc>();
                for (int i = 0; i < tags.Count; i++)
                {
                    arcs.Clear();
                    ArcsOf(nodes[i], arcs);
                    RouteArc found = arcs.Find(a => a.Tag == tags[i]);
                    Assert.That(found.To, Is.EqualTo(nodes[i + 1]), $"arc {tags[i]} leads from {nodes[i]} to {nodes[i + 1]}");
                    total += found.Cost;
                }

                return total;
            }
        }

        static List<(int, int)> Pairs(int nodes, int count, ulong seed)
        {
            var random = new Benchmark.Seeded(seed);
            var pairs = new List<(int, int)>();
            while (pairs.Count < count)
            {
                int a = random.Range(nodes), b = random.Range(nodes);
                if (a != b)
                {
                    pairs.Add((a, b));
                }
            }

            return pairs;
        }

        static void AssertSameAsWholeGraph(StreetGrid grid, RouteOverlay overlay, List<(int, int)> pairs, bool astar)
        {
            var nodes = new List<int>();
            var tags = new List<int>();
            int unreachable = 0;
            foreach ((int a, int b) in pairs)
            {
                float reference = grid.Dijkstra(a, b, out _);
                float found = overlay.Find(a, b, nodes, tags, astar ? grid.TimeTo(b) : null);
                if (float.IsPositiveInfinity(reference))
                {
                    unreachable++;
                    Assert.That(found, Is.EqualTo(float.PositiveInfinity), $"{a} to {b} cannot be reached");
                    continue;
                }

                Assert.That(found, Is.EqualTo(reference).Within(reference * 1e-4f + 1e-3f), $"{a} to {b} costs what the whole graph says");
                Assert.That(nodes[0], Is.EqualTo(a));
                Assert.That(nodes[nodes.Count - 1], Is.EqualTo(b));
                Assert.That(grid.CostOf(nodes, tags), Is.EqualTo(found).Within(found * 1e-4f + 1e-3f), "the unpacked path costs what the search said");
            }

            Assert.That(unreachable, Is.LessThan(pairs.Count / 2), "most pairs are connected");
        }

        [Test]
        public void RoutesCostWhatASearchOfTheWholeGraphFinds()
        {
            var grid = new StreetGrid(40, 100f, 165);
            var single = new RouteOverlay(grid, 500f, levels: 1);
            Assert.That(single.CellCount(1), Is.EqualTo(64), "4 km cut into 500 m cells");
            AssertSameAsWholeGraph(grid, single, Pairs(grid.NodeCount, 150, 1), astar: false);
            AssertSameAsWholeGraph(grid, single, Pairs(grid.NodeCount, 150, 2), astar: true);

            var layered = new RouteOverlay(grid, 250f, levels: 3, fanout: 2);
            Assert.That(layered.CellCount(1), Is.EqualTo(256), "250 m cells");
            Assert.That(layered.CellCount(3), Is.EqualTo(16), "1 km cells at the third level");
            AssertSameAsWholeGraph(grid, layered, Pairs(grid.NodeCount, 150, 1), astar: false);
            AssertSameAsWholeGraph(grid, layered, Pairs(grid.NodeCount, 150, 2), astar: true);
        }

        [Test]
        public void LongRoutesSettleFarFewerNodes()
        {
            // 12 km of streets 100 m apart in cells of 500 m, 2 and 8 km: a plain grid is the worst case for cells (many streets cross their edges).
            var grid = new StreetGrid(120, 100f, 7);
            var overlay = new RouteOverlay(grid, 500f, levels: 3);
            int corner = 0, opposite = grid.NodeCount - 1;
            float reference = grid.Dijkstra(corner, opposite, out int flat);
            float found = overlay.Find(corner, opposite, new List<int>(), new List<int>());
            Assert.That(found, Is.EqualTo(reference).Within(reference * 1e-4f));
            Assert.That(overlay.LastSettled, Is.LessThan(flat / 3), "corner to corner crosses cells, not streets");
        }

        [Test]
        public void FollowsCostChangesInTheCellsMarked()
        {
            var grid = new StreetGrid(40, 100f, 31);
            var overlay = new RouteOverlay(grid, 250f, levels: 3, fanout: 2);
            List<(int, int)> pairs = Pairs(grid.NodeCount, 60, 3);
            AssertSameAsWholeGraph(grid, overlay, pairs, astar: true);

            // A jam across the middle of the map, and a few closed streets.
            var random = new Benchmark.Seeded(99);
            for (int i = 0; i < 300; i++)
            {
                int n = 18 * grid.Side + random.Range(grid.NodeCount - 36 * grid.Side);
                grid.Slowdown[n] = 1f + random.Range(1, 5);
                overlay.InvalidateNode(n);
            }

            var arcs = new List<RouteArc>();
            for (int i = 0; i < 40; i++)
            {
                int n = random.Range(grid.NodeCount);
                arcs.Clear();
                grid.ArcsOf(n, arcs);
                if (arcs.Count > 0)
                {
                    grid.Closed.Add(arcs[0].Tag);
                    overlay.InvalidateNode(n);
                }
            }

            AssertSameAsWholeGraph(grid, overlay, pairs, astar: true);
        }

        [Test]
        public void ResultsDoNotDependOnTheOrderCellsWereWorkedOut()
        {
            var grid = new StreetGrid(40, 100f, 5);
            List<(int, int)> pairs = Pairs(grid.NodeCount, 80, 4);
            var cold = new RouteOverlay(grid, 250f, levels: 3, fanout: 2);
            var warm = new RouteOverlay(grid, 250f, levels: 3, fanout: 2);
            for (int i = pairs.Count - 1; i >= 0; i--)
            {
                warm.Find(pairs[i].Item2, pairs[i].Item1, null, null);
            }

            var n1 = new List<int>();
            var t1 = new List<int>();
            var n2 = new List<int>();
            var t2 = new List<int>();
            foreach ((int a, int b) in pairs)
            {
                float c1 = cold.Find(a, b, n1, t1);
                float c2 = warm.Find(a, b, n2, t2);
                Assert.That(c2, Is.EqualTo(c1), "bit for bit the same cost");
                Assert.That(t2, Is.EqualTo(t1), "the same arcs");
            }
        }

        [Test]
        public void ClosedArcsAreNeverTaken()
        {
            var grid = new StreetGrid(30, 100f, 12, oneWayPercent: 0);
            var arcs = new List<RouteArc>();
            for (int n = 0; n < grid.NodeCount; n++)
            {
                // Close every street across x = 1500 m but one, so routes funnel through it.
                if (n / grid.Side == 14 && n % grid.Side != 20)
                {
                    arcs.Clear();
                    grid.ArcsOf(n, arcs);
                    foreach (RouteArc arc in arcs)
                    {
                        if (arc.To / grid.Side == 15)
                        {
                            grid.Closed.Add(arc.Tag);
                        }
                    }
                }
            }

            var overlay = new RouteOverlay(grid, 500f);
            var nodes = new List<int>();
            var tags = new List<int>();
            float cost = overlay.Find(3 * grid.Side + 2, 27 * grid.Side + 2, nodes, tags);
            Assert.That(cost, Is.EqualTo(grid.Dijkstra(3 * grid.Side + 2, 27 * grid.Side + 2, out _)).Within(cost * 1e-4f));
            Assert.That(nodes, Has.Member(14 * grid.Side + 20), "through the one open street");
        }

        [Test]
        public void ReportsNoRouteWhenThereIsNone()
        {
            var grid = new StreetGrid(20, 100f, 2, oneWayPercent: 0);
            var arcs = new List<RouteArc>();
            int target = grid.NodeCount - 1;
            for (int n = 0; n < grid.NodeCount; n++)
            {
                arcs.Clear();
                grid.ArcsOf(n, arcs);
                foreach (RouteArc arc in arcs)
                {
                    if (arc.To == target)
                    {
                        grid.Closed.Add(arc.Tag);
                    }
                }
            }

            var overlay = new RouteOverlay(grid, 500f);
            var nodes = new List<int>();
            Assert.That(overlay.Find(0, target, nodes, new List<int>()), Is.EqualTo(float.PositiveInfinity));
            Assert.That(nodes, Is.Empty);
        }
    }

    /// <summary>
    /// Benchmarks of the hierarchical route layer (issue #165) on a 200 km region
    /// (<see cref="Region"/>): long routes through the overlay against the same
    /// A* over the whole graph, and working every cell out again after the costs
    /// changed everywhere. A plain street grid is the overlay's worst case (as many
    /// streets cross a cell's edge as its size allows); towns linked by a few roads,
    /// as real maps are, is what it is for.
    /// </summary>
    [Category(Benchmark.Category)]
    public class RouteOverlayBenchmarks
    {
        /// <summary>
        /// 200 km a side: country roads every 2 km (every tenth a trunk road at 120 km/h), and every
        /// 10 km a town of 15 by 15 streets 100 m apart, joined to the roads at its four corners.
        /// About 100 000 nodes and 390 000 arcs.
        /// </summary>
        internal sealed class Region : IRouteGraph
        {
            readonly List<(float x, float z)> m_Positions = new();
            readonly List<List<RouteArc>> m_Arcs = new();
            int m_Tag;
            public readonly List<int> TownCentres = new();

            public Region(ulong seed)
            {
                var random = new Benchmark.Seeded(seed);
                const int roads = 101;
                var rural = new int[roads, roads];
                for (int i = 0; i < roads; i++)
                {
                    for (int j = 0; j < roads; j++)
                    {
                        rural[i, j] = Add(i * 2000f, j * 2000f);
                    }
                }

                for (int i = 0; i < roads; i++)
                {
                    for (int j = 0; j < roads; j++)
                    {
                        if (i + 1 < roads) Road(rural[i, j], rural[i + 1, j], j % 10 == 0 ? 33f : 20f);
                        if (j + 1 < roads) Road(rural[i, j], rural[i, j + 1], i % 10 == 0 ? 33f : 20f);
                    }
                }

                const int side = 15;
                for (int ti = 0; ti < 20; ti++)
                {
                    for (int tj = 0; tj < 20; tj++)
                    {
                        float ox = ti * 10000f + 5300f, oz = tj * 10000f + 5300f;
                        var town = new int[side, side];
                        for (int i = 0; i < side; i++)
                        {
                            for (int j = 0; j < side; j++)
                            {
                                town[i, j] = Add(ox + i * 100f, oz + j * 100f);
                            }
                        }

                        for (int i = 0; i < side; i++)
                        {
                            for (int j = 0; j < side; j++)
                            {
                                if (i + 1 < side) Road(town[i, j], town[i + 1, j], 8f + random.Range(6));
                                if (j + 1 < side) Road(town[i, j], town[i, j + 1], 8f + random.Range(6));
                            }
                        }

                        int rx = (int)(ox / 2000f), rz = (int)(oz / 2000f);
                        Road(town[0, 0], rural[rx, rz], 15f);
                        Road(town[side - 1, 0], rural[rx + 1, rz], 15f);
                        Road(town[0, side - 1], rural[rx, rz + 1], 15f);
                        Road(town[side - 1, side - 1], rural[rx + 1, rz + 1], 15f);
                        TownCentres.Add(town[side / 2, side / 2]);
                    }
                }
            }

            int Add(float x, float z)
            {
                m_Positions.Add((x, z));
                m_Arcs.Add(new List<RouteArc>(4));
                return m_Positions.Count - 1;
            }

            void Road(int a, int b, float speed)
            {
                float seconds = Distance(a, b) / speed;
                m_Arcs[a].Add(new RouteArc(b, seconds, m_Tag++));
                m_Arcs[b].Add(new RouteArc(a, seconds, m_Tag++));
            }

            public float Distance(int a, int b)
            {
                float dx = m_Positions[a].x - m_Positions[b].x, dz = m_Positions[a].z - m_Positions[b].z;
                return MathF.Sqrt(dx * dx + dz * dz);
            }

            public int NodeCount => m_Positions.Count;

            public void PositionOf(int node, out float x, out float z)
            {
                x = m_Positions[node].x;
                z = m_Positions[node].z;
            }

            public void ArcsOf(int node, List<RouteArc> arcs) => arcs.AddRange(m_Arcs[node]);

            /// <summary>Straight-line time at the trunk roads' speed, a consistent lower bound.</summary>
            public Func<int, float> TimeTo(int target) => n => Distance(n, target) / 33f;
        }

        [Test]
        public void RoutesAcrossARegion()
        {
            var region = new Region(165);
            var overlay = new RouteOverlay(region, 1000f, levels: 3);
            var random = new Benchmark.Seeded(165);
            var pairs = new List<(int, int)>();
            while (pairs.Count < 60)
            {
                // Between streets of two towns at least 40 km apart.
                int a = region.TownCentres[random.Range(region.TownCentres.Count)] + random.Range(-50, 50);
                int b = region.TownCentres[random.Range(region.TownCentres.Count)] + random.Range(-50, 50);
                if (region.Distance(a, b) > 40000f)
                {
                    pairs.Add((a, b));
                }
            }

            var nodes = new List<int>();
            var tags = new List<int>();
            int next = 0;
            Benchmark.Measure("route overlay, 200 km region, first routes (cells worked out on the way)", 400.0, 0, 10, () =>
            {
                (int a, int b) = pairs[next++];
                overlay.Find(a, b, nodes, tags, region.TimeTo(b));
            });

            next = 0;
            int hierarchical = 0;
            float hierarchicalSeconds = 0f;
            Benchmark.Measure("route overlay, 200 km region, a route", 5.0, 10, pairs.Count - 10, () =>
            {
                (int a, int b) = pairs[next++ % pairs.Count];
                hierarchicalSeconds += overlay.Find(a, b, nodes, tags, region.TimeTo(b));
                hierarchical += overlay.LastSettled;
            });

            // The same search over the whole graph: one cell holding every node.
            var whole = new RouteOverlay(region, 1e7f, levels: 1);
            next = 0;
            int flat = 0;
            float flatSeconds = 0f;
            Benchmark.Measure("plain A*, 200 km region, a route (for comparison)", 60.0, 10, pairs.Count - 10, () =>
            {
                (int a, int b) = pairs[next++ % pairs.Count];
                flatSeconds += whole.Find(a, b, nodes, tags, region.TimeTo(b));
                flat += whole.LastSettled;
            });

            int runs = pairs.Count - 10;
            TestContext.Out.WriteLine($"[benchmark] nodes settled per route: overlay {hierarchical / runs}, whole graph {flat / runs}");
            Assert.That(hierarchicalSeconds, Is.EqualTo(flatSeconds).Within(flatSeconds * 1e-4f), "the same route costs");
            Assert.That(hierarchical / runs, Is.LessThan(flat / runs / 5), "the overlay settles at least five times fewer nodes");

            Benchmark.Measure("route overlay, 200 km region, every cell worked out again", 5000.0, 0, 1, () =>
            {
                overlay.InvalidateAll();
                for (int level = 1; level <= overlay.Levels; level++)
                {
                    for (int c = 0; c < overlay.CellCount(level); c++)
                    {
                        overlay.Customize(level, c);
                    }
                }
            });
        }
    }
}