using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>One arc of a <see cref="IRouteGraph"/>: where it goes, what it costs now, and the caller's own tag for it.</summary>
    public readonly struct RouteArc
    {
        public readonly int To;

        /// <summary>Cost now (seconds, for traffic), never below 0; <see cref="float.PositiveInfinity"/> while the arc is closed.</summary>
        public readonly float Cost;

        /// <summary>The graph's own id for the arc (a turn, a lane change as -1, a transfer...), handed back when a path is unpacked.</summary>
        public readonly int Tag;

        public RouteArc(int to, float cost, int tag)
        {
            To = to;
            Cost = cost;
            Tag = tag;
        }
    }

    /// <summary>
    /// A directed graph a <see cref="RouteOverlay"/> can sit on: numbered nodes
    /// with a place on the ground, and arcs with costs that may change (congestion,
    /// water, junction control).
    /// </summary>
    public interface IRouteGraph
    {
        int NodeCount { get; }

        /// <summary>Where a node is, in metres on the ground (x and z), to cut the map into cells.</summary>
        void PositionOf(int node, out float x, out float z);

        /// <summary>
        /// Appends every arc out of <paramref name="node"/> to <paramref name="arcs"/>, always in the
        /// same order. An arc that is closed for now (a flooded street) stays in the list with an
        /// infinite cost, so the overlay sees the same arcs whatever the costs are.
        /// </summary>
        void ArcsOf(int node, List<RouteArc> arcs);
    }

    /// <summary>
    /// The hierarchical route layer for large maps (issue #165): a multi-level
    /// Dijkstra overlay (the "customizable route planning" idea) on any
    /// <see cref="IRouteGraph"/>.
    /// <para>
    /// The map is cut into square cells of <see cref="CellMetres"/> (level 1), and
    /// those are grouped <see cref="Fanout"/> by <see cref="Fanout"/> into the cells
    /// of the next level, up to <see cref="Levels"/>. A node is an <i>entry</i> of
    /// its cell at a level when an arc from another cell of that level reaches it,
    /// an <i>exit</i> when it has an arc to another cell. For each cell the overlay
    /// keeps a <i>clique</i>: the exact cheapest cost, staying inside the cell, from
    /// each entry to each exit, under the costs of now (worked out over the cliques
    /// of the level below). A query (<see cref="Find"/>, or a caller's own search such
    /// as <c>Pathfinder</c>) follows plain arcs near its two ends and crosses every
    /// cell that holds neither end in one step, at the highest such level, so routes
    /// are exactly as cheap as a search of the whole graph (up to float rounding
    /// and which of equal routes wins), while it settles far fewer nodes on long trips.
    /// </para>
    /// <para>
    /// Costs change: a caller marks the nodes whose out-arcs changed cost
    /// (<see cref="InvalidateNode"/>, <see cref="InvalidateAll"/>) and the overlay
    /// works the cliques of their cells out again the next time a search crosses
    /// them. A clique is a pure function of the costs at that moment, so results never
    /// depend on when or in which order cells were worked out: the layer is a cache
    /// and is never saved. Paths across a cell are unpacked on demand
    /// (<see cref="Unpack"/>) by the same deterministic search that made the clique.
    /// </para>
    /// <para>
    /// API for other route graphs (the multi-modal graph of issue #181): implement
    /// <see cref="IRouteGraph"/>, build one overlay per cost profile, call
    /// <see cref="InvalidateNode"/> when a node's out-arcs change cost and
    /// <see cref="Find"/> for a route. A custom search (as <c>Pathfinder</c>'s, which
    /// has its own start and end rules) calls <see cref="SetEnds"/>, then for each
    /// node it settles asks <see cref="LevelOf"/>: at level 0 it follows plain arcs;
    /// above, a node it reached across a cell (<see cref="CliqueCost"/>) follows only the
    /// arcs that leave its cell at that level, and an <see cref="IsEntry"/> node goes
    /// across the cell (<see cref="Customize"/>, <see cref="ExitCount"/>,
    /// <see cref="ExitOf"/>, <see cref="CliqueCost"/>) and, when it is an
    /// <see cref="IsExit"/> node, also out of it; any other node follows plain arcs.
    /// Steps across cells are turned back into arcs with <see cref="Unpack"/>.
    /// Not thread-safe: one overlay per thread, or a lock.
    /// </para>
    /// </summary>
    public sealed class RouteOverlay
    {
        /// <summary>Default side of a level-1 cell, metres.</summary>
        public const float DefaultCellMetres = 500f;

        /// <summary>Default number of levels: 500 m, 2 km and 8 km cells with the defaults.</summary>
        public const int DefaultLevels = 3;

        /// <summary>Default cells of a level along each side of a cell of the level above.</summary>
        public const int DefaultFanout = 4;

        /// <summary>Tag of a step across a cell (never seen in unpacked paths).</summary>
        const int CliqueStep = int.MinValue;

        /// <summary>One level of cells.</summary>
        sealed class Level
        {
            public int Cells;
            public int[] CellOf; // node -> cell
            public byte[] Role; // 1: entry, 2: exit
            public int[] EntryIndex; // index of an entry among its cell's entries, -1 otherwise
            public int[] EntryStart;
            public int[] Entries;
            public int[] ExitStart;
            public int[] Exits;
            public int[] ChildStart; // the cells of the level below inside each cell (level 2 and up)
            public int[] Children;
            public int[] Parent; // the cell of the level above holding each cell, -1 at the top
            public float[][] Clique; // per cell: entries x exits, row by entry; null when stale
        }

        readonly IRouteGraph m_Graph;
        readonly int m_Nodes;
        readonly Level[] m_Levels; // m_Levels[l - 1] is level l

        // Scratch for searches inside one cell.
        readonly float[] m_LocalCost;
        readonly int[] m_LocalParent;
        readonly int[] m_LocalTag;
        readonly int[] m_LocalStamp;
        int m_LocalSearch;
        readonly RouteHeap m_LocalOpen = new();
        readonly List<RouteArc> m_LocalArcs = new();

        // Scratch for Find.
        float[] m_Cost;
        int[] m_Parent;
        int[] m_Tag;
        int[] m_Stamp;
        bool[] m_Closed;
        int m_Search;
        readonly RouteHeap m_Open = new();
        readonly List<RouteArc> m_Arcs = new();
        readonly int[] m_SourceCell;
        readonly int[] m_TargetCell;

        /// <summary>
        /// Cuts <paramref name="graph"/> into cells of <paramref name="cellMetres"/>, groups them
        /// <paramref name="fanout"/> by <paramref name="fanout"/> into <paramref name="levels"/> levels
        /// and finds every cell's entries and exits. Cliques are worked out later, on first use.
        /// </summary>
        public RouteOverlay(IRouteGraph graph, float cellMetres = DefaultCellMetres, int levels = DefaultLevels, int fanout = DefaultFanout)
        {
            m_Graph = graph ?? throw new ArgumentNullException(nameof(graph));
            CellMetres = cellMetres > 1f ? cellMetres : DefaultCellMetres;
            Levels = Math.Max(1, Math.Min(8, levels));
            Fanout = Math.Max(2, fanout);
            m_Nodes = Math.Max(0, graph.NodeCount);
            m_LocalCost = new float[m_Nodes];
            m_LocalParent = new int[m_Nodes];
            m_LocalTag = new int[m_Nodes];
            m_LocalStamp = new int[m_Nodes];
            m_SourceCell = new int[Levels];
            m_TargetCell = new int[Levels];

            var cx = new long[m_Nodes];
            var cz = new long[m_Nodes];
            for (int n = 0; n < m_Nodes; n++)
            {
                graph.PositionOf(n, out float x, out float z);
                cx[n] = (long)Math.Floor(x / CellMetres);
                cz[n] = (long)Math.Floor(z / CellMetres);
            }

            var arcs = new List<int>[m_Nodes];
            for (int n = 0; n < m_Nodes; n++)
            {
                m_Arcs.Clear();
                graph.ArcsOf(n, m_Arcs);
                arcs[n] = new List<int>(m_Arcs.Count);
                foreach (RouteArc arc in m_Arcs)
                {
                    if ((uint)arc.To < (uint)m_Nodes)
                    {
                        arcs[n].Add(arc.To);
                    }
                }
            }

            m_Levels = new Level[Levels];
            long scale = 1;
            for (int l = 0; l < Levels; l++)
            {
                m_Levels[l] = BuildLevel(cx, cz, scale, arcs);
                scale *= Fanout;
            }

            for (int l = 0; l < Levels; l++)
            {
                Level level = m_Levels[l];
                level.Parent = new int[level.Cells];
                for (int c = 0; c < level.Cells; c++)
                {
                    level.Parent[c] = -1;
                }

                if (l + 1 < Levels)
                {
                    Level up = m_Levels[l + 1];
                    for (int n = 0; n < m_Nodes; n++)
                    {
                        level.Parent[level.CellOf[n]] = up.CellOf[n];
                    }
                }

                if (l > 0)
                {
                    // Children of each cell: the cells of the level below inside it, in their number order.
                    Level down = m_Levels[l - 1];
                    level.ChildStart = new int[level.Cells + 1];
                    for (int c = 0; c < down.Cells; c++)
                    {
                        level.ChildStart[down.Parent[c] + 1]++;
                    }

                    for (int c = 0; c < level.Cells; c++)
                    {
                        level.ChildStart[c + 1] += level.ChildStart[c];
                    }

                    level.Children = new int[down.Cells];
                    var fill = new int[level.Cells];
                    for (int c = 0; c < down.Cells; c++)
                    {
                        int p = down.Parent[c];
                        level.Children[level.ChildStart[p] + fill[p]++] = c;
                    }
                }
            }
        }

        Level BuildLevel(long[] cx, long[] cz, long scale, List<int>[] arcs)
        {
            var level = new Level
            {
                CellOf = new int[m_Nodes],
                Role = new byte[m_Nodes],
                EntryIndex = new int[m_Nodes],
            };

            // Cells are numbered in the order of their lowest node, so the numbering only depends on the graph.
            var cellOfKey = new Dictionary<long, int>();
            for (int n = 0; n < m_Nodes; n++)
            {
                long x = FloorDiv(cx[n], scale);
                long z = FloorDiv(cz[n], scale);
                long key = (x << 32) ^ (z & 0xffffffffL);
                if (!cellOfKey.TryGetValue(key, out int cell))
                {
                    cell = cellOfKey.Count;
                    cellOfKey.Add(key, cell);
                }

                level.CellOf[n] = cell;
            }

            level.Cells = cellOfKey.Count;
            for (int n = 0; n < m_Nodes; n++)
            {
                foreach (int to in arcs[n])
                {
                    if (level.CellOf[to] != level.CellOf[n])
                    {
                        level.Role[n] |= 2;
                        level.Role[to] |= 1;
                    }
                }
            }

            level.EntryStart = new int[level.Cells + 1];
            level.ExitStart = new int[level.Cells + 1];
            level.Entries = Bucket(level, 1, level.EntryStart);
            level.Exits = Bucket(level, 2, level.ExitStart);
            for (int n = 0; n < m_Nodes; n++)
            {
                level.EntryIndex[n] = -1;
            }

            for (int c = 0; c < level.Cells; c++)
            {
                for (int i = level.EntryStart[c]; i < level.EntryStart[c + 1]; i++)
                {
                    level.EntryIndex[level.Entries[i]] = i - level.EntryStart[c];
                }
            }

            level.Clique = new float[level.Cells][];
            return level;
        }

        static long FloorDiv(long a, long b) => a >= 0 ? a / b : -((-a + b - 1) / b);

        /// <summary>The nodes of each cell with <paramref name="role"/>, in node order, as offsets and items.</summary>
        int[] Bucket(Level level, byte role, int[] start)
        {
            int count = 0;
            for (int n = 0; n < m_Nodes; n++)
            {
                if ((level.Role[n] & role) != 0)
                {
                    start[level.CellOf[n] + 1]++;
                    count++;
                }
            }

            for (int c = 0; c < level.Cells; c++)
            {
                start[c + 1] += start[c];
            }

            var items = new int[count];
            var fill = new int[level.Cells];
            for (int n = 0; n < m_Nodes; n++)
            {
                if ((level.Role[n] & role) != 0)
                {
                    int c = level.CellOf[n];
                    items[start[c] + fill[c]++] = n;
                }
            }

            return items;
        }

        /// <summary>Side of a level-1 cell, metres.</summary>
        public float CellMetres { get; }

        /// <summary>Levels of cells, at least 1.</summary>
        public int Levels { get; }

        /// <summary>Cells of a level along each side of a cell of the level above.</summary>
        public int Fanout { get; }

        public int NodeCount => m_Nodes;

        /// <summary>Cells at <paramref name="level"/> (1 to <see cref="Levels"/>).</summary>
        public int CellCount(int level) => m_Levels[level - 1].Cells;

        /// <summary>Cliques worked out since the overlay was made (for tests and profiling).</summary>
        public int Customizations { get; private set; }

        /// <summary>Nodes the last <see cref="Find"/> settled (for tests and profiling).</summary>
        public int LastSettled { get; private set; }

        /// <summary>The cell at <paramref name="level"/> (1 to <see cref="Levels"/>) holding <paramref name="node"/>.</summary>
        public int CellOf(int level, int node) => m_Levels[level - 1].CellOf[node];

        /// <summary>Whether an arc from another cell of <paramref name="level"/> reaches <paramref name="node"/>.</summary>
        public bool IsEntry(int level, int node) => (m_Levels[level - 1].Role[node] & 1) != 0;

        /// <summary>Whether <paramref name="node"/> has an arc to another cell of <paramref name="level"/>.</summary>
        public bool IsExit(int level, int node) => (m_Levels[level - 1].Role[node] & 2) != 0;

        public int EntryCount(int level, int cell) => m_Levels[level - 1].EntryStart[cell + 1] - m_Levels[level - 1].EntryStart[cell];

        public int ExitCount(int level, int cell) => m_Levels[level - 1].ExitStart[cell + 1] - m_Levels[level - 1].ExitStart[cell];

        public int ExitOf(int level, int cell, int index) => m_Levels[level - 1].Exits[m_Levels[level - 1].ExitStart[cell] + index];

        /// <summary>Whether a cell's clique matches the costs of now.</summary>
        public bool IsCustomized(int level, int cell) => m_Levels[level - 1].Clique[cell] != null;

        /// <summary>Marks every clique stale (costs changed everywhere).</summary>
        public void InvalidateAll()
        {
            foreach (Level level in m_Levels)
            {
                Array.Clear(level.Clique, 0, level.Clique.Length);
            }
        }

        /// <summary>Marks stale the cliques of every cell holding <paramref name="node"/>: the cost of an arc out of it changed.</summary>
        public void InvalidateNode(int node)
        {
            if ((uint)node >= (uint)m_Nodes)
            {
                return;
            }

            foreach (Level level in m_Levels)
            {
                level.Clique[level.CellOf[node]] = null;
            }
        }

        /// <summary>
        /// Notes a query's two ends, which <see cref="LevelOf"/> measures against. <see cref="Find"/>
        /// calls it itself; a custom search calls it before its first <see cref="LevelOf"/>.
        /// </summary>
        public void SetEnds(int source, int target)
        {
            for (int l = 0; l < Levels; l++)
            {
                m_SourceCell[l] = m_Levels[l].CellOf[source];
                m_TargetCell[l] = m_Levels[l].CellOf[target];
            }
        }

        /// <summary>
        /// The highest level at which <paramref name="node"/>'s cell holds neither end of the query
        /// (<see cref="SetEnds"/>), so the search may cross that cell in one step; 0 when its
        /// level-1 cell holds an end, and plain arcs must be followed.
        /// </summary>
        public int LevelOf(int node)
        {
            for (int l = Levels - 1; l >= 0; l--)
            {
                int cell = m_Levels[l].CellOf[node];
                if (cell != m_SourceCell[l] && cell != m_TargetCell[l])
                {
                    return l + 1;
                }
            }

            return 0;
        }

        /// <summary>Works out a cell's clique, when stale, under the costs of now (and first those of the cells inside it).</summary>
        public void Customize(int level, int cell)
        {
            Level lv = m_Levels[level - 1];
            if (lv.Clique[cell] != null)
            {
                return;
            }

            if (level > 1)
            {
                for (int i = lv.ChildStart[cell]; i < lv.ChildStart[cell + 1]; i++)
                {
                    Customize(level - 1, lv.Children[i]);
                }
            }

            int entries = lv.EntryStart[cell + 1] - lv.EntryStart[cell];
            int exits = lv.ExitStart[cell + 1] - lv.ExitStart[cell];
            var clique = new float[entries * exits];
            for (int e = 0; e < entries; e++)
            {
                LocalSearch(level, lv.Entries[lv.EntryStart[cell] + e], -1);
                for (int x = 0; x < exits; x++)
                {
                    int exit = lv.Exits[lv.ExitStart[cell] + x];
                    clique[e * exits + x] = m_LocalStamp[exit] == m_LocalSearch ? m_LocalCost[exit] : float.PositiveInfinity;
                }
            }

            lv.Clique[cell] = clique;
            Customizations++;
        }

        /// <summary>
        /// Cheapest cost inside its cell at <paramref name="level"/> from <paramref name="entry"/> to the
        /// cell's exit number <paramref name="exitIndex"/> (infinite when there is no way inside the cell).
        /// The cell must be customized.
        /// </summary>
        public float CliqueCost(int level, int entry, int exitIndex)
        {
            Level lv = m_Levels[level - 1];
            int cell = lv.CellOf[entry];
            return lv.Clique[cell][lv.EntryIndex[entry] * (lv.ExitStart[cell + 1] - lv.ExitStart[cell]) + exitIndex];
        }

        /// <summary>
        /// The cheapest path inside their cell at <paramref name="level"/> from <paramref name="entry"/> to
        /// <paramref name="exit"/>, as plain nodes (both ends included) and the tags of the arcs between
        /// them (one fewer). Returns its cost, the one the clique holds, or infinity (and empty lists)
        /// when there is none.
        /// </summary>
        public float Unpack(int level, int entry, int exit, List<int> nodes, List<int> tags)
        {
            nodes.Clear();
            tags.Clear();
            Level lv = m_Levels[level - 1];
            if (lv.CellOf[entry] != lv.CellOf[exit])
            {
                return float.PositiveInfinity;
            }

            Customize(level, lv.CellOf[entry]);
            LocalSearch(level, entry, exit);
            if (m_LocalStamp[exit] != m_LocalSearch)
            {
                return float.PositiveInfinity;
            }

            float cost = m_LocalCost[exit];
            var steps = new List<(int node, int tag)>();
            for (int n = exit; n != entry; n = m_LocalParent[n])
            {
                steps.Add((n, m_LocalTag[n]));
            }

            steps.Reverse();
            nodes.Add(entry);
            List<int> subNodes = null, subTags = null;
            int at = entry;
            foreach ((int node, int tag) in steps)
            {
                if (tag == CliqueStep)
                {
                    subNodes ??= new List<int>();
                    subTags ??= new List<int>();
                    Unpack(level - 1, at, node, subNodes, subTags);
                    for (int i = 1; i < subNodes.Count; i++)
                    {
                        nodes.Add(subNodes[i]);
                    }

                    tags.AddRange(subTags);
                }
                else
                {
                    nodes.Add(node);
                    tags.Add(tag);
                }

                at = node;
            }

            return cost;
        }

        /// <summary>
        /// The cheapest path from <paramref name="source"/> to <paramref name="target"/>: nodes (both ends
        /// included) and the tags of the arcs between them. Returns its cost, or infinity when the
        /// target cannot be reached. <paramref name="heuristic"/>, when given, is a lower bound of the
        /// cost from a node to the target (A*); it must be consistent, as a straight-line time is.
        /// </summary>
        public float Find(int source, int target, List<int> nodes, List<int> tags, Func<int, float> heuristic = null)
        {
            nodes?.Clear();
            tags?.Clear();
            if ((uint)source >= (uint)m_Nodes || (uint)target >= (uint)m_Nodes)
            {
                return float.PositiveInfinity;
            }

            if (m_Cost == null)
            {
                m_Cost = new float[m_Nodes];
                m_Parent = new int[m_Nodes];
                m_Tag = new int[m_Nodes];
                m_Stamp = new int[m_Nodes];
                m_Closed = new bool[m_Nodes];
            }

            m_Search++;
            m_Open.Clear();
            LastSettled = 0;
            SetEnds(source, target);
            Reach(source, 0f, -1, -1, heuristic);
            while (m_Open.Count > 0)
            {
                int node = m_Open.Pop();
                if (m_Closed[node])
                {
                    continue;
                }

                m_Closed[node] = true;
                LastSettled++;
                if (node == target)
                {
                    break;
                }

                float g = m_Cost[node];
                int level = LevelOf(node);
                bool across = m_Tag[node] == CliqueStep;
                if (level > 0 && (across || IsEntry(level, node)))
                {
                    int cell = CellOf(level, node);
                    if (!across)
                    {
                        Customize(level, cell);
                        int exits = ExitCount(level, cell);
                        for (int x = 0; x < exits; x++)
                        {
                            float c = CliqueCost(level, node, x);
                            if (!float.IsPositiveInfinity(c))
                            {
                                Reach(ExitOf(level, cell, x), g + c, node, CliqueStep, heuristic);
                            }
                        }
                    }

                    if (IsExit(level, node))
                    {
                        Relax(node, g, level, cell, heuristic);
                    }

                    continue;
                }

                Relax(node, g, 0, -1, heuristic);
            }

            if (m_Stamp[target] != m_Search || !m_Closed[target])
            {
                return float.PositiveInfinity;
            }

            if (nodes != null && tags != null)
            {
                var revNodes = new List<int>();
                var revTags = new List<int>();
                var subNodes = new List<int>();
                var subTags = new List<int>();
                int n = target;
                while (n != source)
                {
                    int parent = m_Parent[n];
                    if (m_Tag[n] == CliqueStep)
                    {
                        // The step was taken at the level the search crossed its cell at.
                        Unpack(LevelOf(parent), parent, n, subNodes, subTags);
                        for (int i = subTags.Count - 1; i >= 0; i--)
                        {
                            revNodes.Add(subNodes[i + 1]);
                            revTags.Add(subTags[i]);
                        }
                    }
                    else
                    {
                        revNodes.Add(n);
                        revTags.Add(m_Tag[n]);
                    }

                    n = parent;
                }

                revNodes.Add(source);
                for (int i = revNodes.Count - 1; i >= 0; i--)
                {
                    nodes.Add(revNodes[i]);
                }

                for (int i = revTags.Count - 1; i >= 0; i--)
                {
                    tags.Add(revTags[i]);
                }
            }

            return m_Cost[target];
        }

        /// <summary>Follows every open arc out of <paramref name="node"/>, or only those leaving <paramref name="leaveCell"/> of <paramref name="level"/> when it is above 0.</summary>
        void Relax(int node, float g, int level, int leaveCell, Func<int, float> heuristic)
        {
            m_Arcs.Clear();
            m_Graph.ArcsOf(node, m_Arcs);
            int[] cellOf = level > 0 ? m_Levels[level - 1].CellOf : null;
            foreach (RouteArc arc in m_Arcs)
            {
                if ((uint)arc.To >= (uint)m_Nodes || float.IsPositiveInfinity(arc.Cost) || cellOf != null && cellOf[arc.To] == leaveCell)
                {
                    continue;
                }

                Reach(arc.To, g + Math.Max(0f, arc.Cost), node, arc.Tag, heuristic);
            }
        }

        void Reach(int node, float cost, int parent, int tag, Func<int, float> heuristic)
        {
            if (m_Stamp[node] != m_Search)
            {
                m_Stamp[node] = m_Search;
                m_Closed[node] = false;
                m_Cost[node] = float.PositiveInfinity;
            }

            if (m_Closed[node] || cost >= m_Cost[node])
            {
                return;
            }

            m_Cost[node] = cost;
            m_Parent[node] = parent;
            m_Tag[node] = tag;
            m_Open.Push(cost + (heuristic != null ? heuristic(node) : 0f), node, node);
        }

        /// <summary>
        /// Dijkstra from <paramref name="from"/> inside its cell at <paramref name="level"/>, over the
        /// cliques of the level below (plain arcs at level 1); stops once <paramref name="stopAt"/> is
        /// settled (-1: the whole cell). The cells of the level below must be customized.
        /// </summary>
        void LocalSearch(int level, int from, int stopAt)
        {
            m_LocalSearch++;
            m_LocalOpen.Clear();
            int[] cellOf = m_Levels[level - 1].CellOf;
            int cell = cellOf[from];
            int sub = level - 1; // the level the search crosses cells at; 0: plain arcs
            int[] subCellOf = sub > 0 ? m_Levels[sub - 1].CellOf : null;
            m_LocalStamp[from] = m_LocalSearch;
            m_LocalCost[from] = 0f;
            m_LocalParent[from] = -1;
            m_LocalTag[from] = -1;
            m_LocalOpen.Push(0f, from, from);
            while (m_LocalOpen.Count > 0)
            {
                float key = m_LocalOpen.PeekKey();
                int node = m_LocalOpen.Pop();
                if (key > m_LocalCost[node])
                {
                    continue; // an older, dearer entry
                }

                if (node == stopAt)
                {
                    return;
                }

                float g = m_LocalCost[node];
                int leaveCell = -1;
                if (sub > 0)
                {
                    bool across = m_LocalTag[node] == CliqueStep;
                    if (across || IsEntry(sub, node))
                    {
                        int subCell = subCellOf[node];
                        if (!across)
                        {
                            int exits = ExitCount(sub, subCell);
                            for (int x = 0; x < exits; x++)
                            {
                                float c = CliqueCost(sub, node, x);
                                if (!float.IsPositiveInfinity(c))
                                {
                                    LocalReach(ExitOf(sub, subCell, x), g + c, node, CliqueStep);
                                }
                            }
                        }

                        if (!IsExit(sub, node))
                        {
                            continue;
                        }

                        leaveCell = subCell;
                    }
                }

                m_LocalArcs.Clear();
                m_Graph.ArcsOf(node, m_LocalArcs);
                foreach (RouteArc arc in m_LocalArcs)
                {
                    int to = arc.To;
                    if ((uint)to >= (uint)m_Nodes || cellOf[to] != cell || float.IsPositiveInfinity(arc.Cost)
                        || leaveCell >= 0 && subCellOf[to] == leaveCell)
                    {
                        continue;
                    }

                    LocalReach(to, g + Math.Max(0f, arc.Cost), node, arc.Tag);
                }
            }
        }

        void LocalReach(int node, float cost, int parent, int tag)
        {
            if (m_LocalStamp[node] == m_LocalSearch && cost >= m_LocalCost[node])
            {
                return;
            }

            m_LocalStamp[node] = m_LocalSearch;
            m_LocalCost[node] = cost;
            m_LocalParent[node] = parent;
            m_LocalTag[node] = tag;
            m_LocalOpen.Push(cost, node, node);
        }
    }

    /// <summary>A binary min-heap of nodes by cost, ties broken by a number, so searches are deterministic.</summary>
    internal sealed class RouteHeap
    {
        struct Item
        {
            public float Key;
            public long Tie;
            public int Value;
        }

        Item[] m_Items = new Item[64];

        public int Count { get; private set; }

        public void Clear() => Count = 0;

        public float PeekKey() => m_Items[0].Key;

        public void Push(float key, long tie, int value)
        {
            if (Count == m_Items.Length)
            {
                Array.Resize(ref m_Items, Count * 2);
            }

            int i = Count++;
            var item = new Item { Key = key, Tie = tie, Value = value };
            while (i > 0)
            {
                int parent = (i - 1) >> 1;
                if (!Less(item, m_Items[parent]))
                {
                    break;
                }

                m_Items[i] = m_Items[parent];
                i = parent;
            }

            m_Items[i] = item;
        }

        public int Pop()
        {
            int value = m_Items[0].Value;
            Item last = m_Items[--Count];
            int i = 0;
            while (true)
            {
                int left = 2 * i + 1;
                if (left >= Count)
                {
                    break;
                }

                int smallest = left + 1 < Count && Less(m_Items[left + 1], m_Items[left]) ? left + 1 : left;
                if (!Less(m_Items[smallest], last))
                {
                    break;
                }

                m_Items[i] = m_Items[smallest];
                i = smallest;
            }

            if (Count > 0)
            {
                m_Items[i] = last;
            }

            return value;
        }

        static bool Less(in Item a, in Item b) => a.Key < b.Key || a.Key == b.Key && a.Tie < b.Tie;
    }
}
