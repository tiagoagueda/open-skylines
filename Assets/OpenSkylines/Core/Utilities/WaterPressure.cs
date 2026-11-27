using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>
    /// The pressure solve of a drinking water network (issue #238): heads at
    /// every node and the flow in every pipe such that water is conserved at
    /// each node and, around every loop, the friction lost adds up to the
    /// difference in head, as in a real network. Water shares itself between
    /// parallel mains by their resistance, and a demand far from the works
    /// pulls down the pressure of everything on the way.
    ///
    /// <para>What each building is given, and what each source, reservoir and
    /// pump puts in, comes from <see cref="WaterSolver"/>'s routing (capacities
    /// and the storage rules). This solve then finds the pressure that
    /// delivery takes:</para>
    /// <list type="bullet">
    /// <item>Withdrawals are fixed: what each building is given, what each
    /// reservoir takes while it fills, what each pump draws from its inlet.</item>
    /// <item>Sources, reservoirs while they supply and running pumps hold
    /// their head (a pump's outlet at its rated head above its ground, once
    /// water reaches its inlet), within what they can give: one asked for
    /// more than its capacity gives its capacity and its head falls with the
    /// network; one the network pushes water back into gives nothing (a
    /// check valve). The last one holding the head of a connected network
    /// keeps it, so every network that has water has a level.</item>
    /// <item>Friction in each pipe grows with the square of its flow, as in
    /// <see cref="WaterSolver.Loss"/>.</item>
    /// </list>
    ///
    /// <para>The method is the global gradient algorithm (Todini and Pilati,
    /// as in EPANET): Newton steps on the flows and heads together, from still
    /// water, each a symmetric positive definite system over the free heads
    /// solved by a sparse Cholesky factorisation. A street grid of 2 500
    /// junctions settles to half a millimetre in four steps. Doubles in a
    /// fixed order with nothing beyond add, multiply, divide and square root
    /// (all exactly rounded), so every machine gets the same bits; results are
    /// rounded to whole millimetres and millilitres per second.</para>
    /// </summary>
    public static class WaterPressure
    {
        /// <summary>Newton steps stop when no head moves by more than this, in millimetres...</summary>
        const double HeadTolerance = 0.5;

        /// <summary>...and the flows change by less than this share of their total.</summary>
        const double Accuracy = 1e-2;

        const int MaxNewtonSteps = 60;

        /// <summary>Rounds of switching supplies between holding head and giving a set flow, and of starting pumps.</summary>
        const int MaxRounds = 32;

        /// <summary>Millilitres per second a supply may be over or under its limits before it is switched.</summary>
        const double FlowTolerance = 0.5;

        enum Mode : byte
        {
            /// <summary>A pump whose inlet has no water yet.</summary>
            Off,
            /// <summary>Holds its head; gives what the network takes.</summary>
            Head,
            /// <summary>Gives a set flow; its head is the network's.</summary>
            Flow,
        }

        struct Supply
        {
            public int Node;
            public double Head;
            public double Max;
            /// <summary>The pump link, or -1 for a source or a reservoir.</summary>
            public int Pump;
            public Mode Mode;
            /// <summary>What it gives: set in <see cref="Mode.Flow"/>, solved in <see cref="Mode.Head"/>.</summary>
            public double Given;
            /// <summary>In <see cref="Mode.Flow"/>: giving its most (true) or shut (false).</summary>
            public bool Capped;
        }

        /// <summary>
        /// Solves heads and pipe flows for the routing already in
        /// <paramref name="result"/> (consumer, reservoir and link flows) and
        /// writes <see cref="WaterResult.NodeHeadMm"/> and
        /// <see cref="WaterResult.LinkFlow"/>. Returns false, writing nothing,
        /// if the solve fails (it should not), so the caller can fall back.
        /// </summary>
        public static bool Solve(UtilityGraph graph, WaterResult result)
        {
            Cholesky solver = SolverFor(graph);
            lock (solver)
            {
                return Solve(graph, result, solver);
            }
        }

        /// <summary>
        /// The factor kept with each network: a network is solved again every
        /// few minutes with new demands but the same pipes, so its order and
        /// shape carry over. Only speed: the order depends on nothing but the
        /// shape, so the heads are the same bits either way.
        /// </summary>
        static readonly ConditionalWeakTable<UtilityGraph, Cholesky> s_Solvers = new ConditionalWeakTable<UtilityGraph, Cholesky>();

        static Cholesky SolverFor(UtilityGraph graph)
        {
            int n = graph.Nodes.Count;
            lock (s_Solvers)
            {
                if (s_Solvers.TryGetValue(graph, out Cholesky kept))
                {
                    if (kept.Size == n)
                    {
                        return kept;
                    }

                    s_Solvers.Remove(graph);
                }

                var made = new Cholesky(n);
                s_Solvers.Add(graph, made);
                return made;
            }
        }

        static bool Solve(UtilityGraph graph, WaterResult result, Cholesky solver)
        {
            int n = graph.Nodes.Count;
            int linkCount = graph.Links.Count;

            // Pipes: resistance (millimetres per (mL/s)²) and the network's shape.
            var resistance = new double[linkCount];
            var minFlow = new double[linkCount];
            var isPipe = new bool[linkCount];
            var start = new int[n + 1];
            var parent = new int[n];
            for (int i = 0; i < n; i++)
            {
                parent[i] = i;
            }

            for (int j = 0; j < linkCount; j++)
            {
                UtilityGraphLink l = graph.Links[j];
                if (l.Kind == UtilityLinkKind.Pump || l.Capacity <= 0 || l.A == l.B)
                {
                    continue;
                }

                isPipe[j] = true;
                double capacity = l.Capacity;
                double lossAtCapacity = Math.Max(1.0, l.LossMmPerKmAtCapacity * (double)Math.Max(1, l.LengthM) / 1000.0);
                resistance[j] = lossAtCapacity / (capacity * capacity);
                minFlow[j] = Math.Max(1.0, capacity * 1e-3);
                start[l.A + 1]++;
                start[l.B + 1]++;
                Union(parent, l.A, l.B);
            }

            for (int i = 0; i < n; i++)
            {
                start[i + 1] += start[i];
            }

            var adjPipe = new int[start[n]];
            var adjOther = new int[start[n]];
            var fill = new int[n];
            Array.Copy(start, fill, n);
            for (int j = 0; j < linkCount; j++)
            {
                if (!isPipe[j])
                {
                    continue;
                }

                UtilityGraphLink l = graph.Links[j];
                adjPipe[fill[l.A]] = j;
                adjOther[fill[l.A]++] = l.B;
                adjPipe[fill[l.B]] = j;
                adjOther[fill[l.B]++] = l.A;
            }

            var comp = new int[n];
            for (int i = 0; i < n; i++)
            {
                comp[i] = Find(parent, i);
            }

            // Fixed withdrawals: buildings, reservoirs that fill.
            var demand = new double[n];
            for (int i = 0; i < graph.Consumers.Count; i++)
            {
                demand[graph.Consumers[i].Node] += result.ConsumerFlow[i];
            }

            var supplies = new List<Supply>();
            foreach (UtilitySource src in graph.Sources)
            {
                if (src.Capacity > 0)
                {
                    supplies.Add(new Supply { Node = src.Node, Head = src.HeadMm, Max = src.Capacity, Pump = -1, Mode = Mode.Head });
                }
            }

            for (int i = 0; i < graph.Reservoirs.Count; i++)
            {
                UtilityReservoir r = graph.Reservoirs[i];
                long routed = result.ReservoirFlow[i];
                if (r.HasWater && routed > 0)
                {
                    supplies.Add(new Supply { Node = r.Node, Head = r.HeadMm, Max = Math.Max(routed, r.DrawCapacity), Pump = -1, Mode = Mode.Head });
                }
                else if (routed < 0)
                {
                    demand[r.Node] -= routed;
                }
            }

            for (int j = 0; j < linkCount; j++)
            {
                UtilityGraphLink l = graph.Links[j];
                if (l.Kind == UtilityLinkKind.Pump && l.Capacity > 0)
                {
                    supplies.Add(new Supply { Node = l.B, Head = graph.Nodes[l.A].ElevationMm + l.PumpHeadMm, Max = l.Capacity, Pump = j, Mode = Mode.Off });
                }
            }

            // Flows start still (the first step is then the laminar split), heads
            // from the highest head of their network.
            var flow = new double[linkCount];
            var linkA = new int[linkCount];
            var linkB = new int[linkCount];
            for (int j = 0; j < linkCount; j++)
            {
                linkA[j] = graph.Links[j].A;
                linkB[j] = graph.Links[j].B;
            }

            var head = new double[n];
            var known = new bool[n];
            var fixedHead = new double[n];
            var isFixed = new bool[n];
            var maxOut = new double[n];
            var inj = new double[n];
            var supplied = new double[n];
            var wet = new bool[n];
            var holding = new int[n];
            var idx = new int[n];
            var compTop = new double[n];
            var nodeOf = new int[n];
            var p = new double[linkCount];
            var basis = new double[linkCount];

            for (int round = 0; round < MaxRounds; round++)
            {
                Array.Clear(isFixed, 0, n);
                Array.Clear(maxOut, 0, n);
                Array.Clear(wet, 0, n);
                Array.Clear(holding, 0, n);
                for (int i = 0; i < n; i++)
                {
                    inj[i] = -demand[i];
                    compTop[i] = double.MinValue;
                }

                for (int s = 0; s < supplies.Count; s++)
                {
                    Supply sp = supplies[s];
                    if (sp.Mode == Mode.Off)
                    {
                        continue;
                    }

                    if (sp.Pump >= 0)
                    {
                        inj[graph.Links[sp.Pump].A] -= sp.Given;
                    }

                    if (sp.Mode == Mode.Flow)
                    {
                        inj[sp.Node] += sp.Given;
                        continue;
                    }

                    if (!isFixed[sp.Node] || sp.Head > fixedHead[sp.Node])
                    {
                        fixedHead[sp.Node] = sp.Head;
                    }

                    isFixed[sp.Node] = true;
                    maxOut[sp.Node] += sp.Max;
                }

                for (int i = 0; i < n; i++)
                {
                    if (isFixed[i])
                    {
                        int c = comp[i];
                        wet[c] = true;
                        holding[c]++;
                        head[i] = fixedHead[i];
                        known[i] = true;
                        compTop[c] = Math.Max(compTop[c], fixedHead[i]);
                    }
                }

                int m = 0;
                for (int i = 0; i < n; i++)
                {
                    idx[i] = -1;
                    if (!isFixed[i] && wet[comp[i]])
                    {
                        if (!known[i])
                        {
                            head[i] = compTop[comp[i]];
                            known[i] = true;
                        }

                        idx[i] = m;
                        nodeOf[m++] = i;
                    }
                }

                if (!Newton(linkA, linkB, isPipe, comp, wet, idx, nodeOf, m, start, adjPipe, adjOther, resistance, minFlow, inj, head, flow, p, basis, solver))
                {
                    return false;
                }

                // What each holding node gives: what leaves it along pipes, plus what is drawn there.
                for (int i = 0; i < n; i++)
                {
                    if (!isFixed[i])
                    {
                        continue;
                    }

                    double sum = -inj[i];
                    for (int a = start[i]; a < start[i + 1]; a++)
                    {
                        int j = adjPipe[a];
                        sum += linkA[j] == i ? flow[j] : -flow[j];
                    }

                    supplied[i] = sum;
                }

                // Supplies switch between holding their head and a set flow, one
                // kind of switch a round: those the network would now draw from
                // (or give less) open again; then those water is pushed back into
                // shut (a check valve); then those asked for more than they have
                // give their most.
                bool changed = Reopen(supplies, isFixed, idx, head, comp, holding);
                if (!changed)
                {
                    changed = Release(supplies, isFixed, supplied, maxOut, comp, holding, fixedHead, n, over: false);
                }

                if (!changed)
                {
                    changed = Release(supplies, isFixed, supplied, maxOut, comp, holding, fixedHead, n, over: true);
                }

                for (int s = 0; s < supplies.Count; s++)
                {
                    Supply sp = supplies[s];
                    if (sp.Pump < 0)
                    {
                        continue;
                    }

                    int inlet = graph.Links[sp.Pump].A;
                    if (sp.Mode == Mode.Off)
                    {
                        // Water reaches the inlet: the pump starts.
                        bool inletWet = isFixed[inlet] || idx[inlet] >= 0;
                        if (inletWet && head[inlet] > graph.Nodes[inlet].ElevationMm)
                        {
                            sp.Mode = Mode.Head;
                            sp.Given = 0;
                            supplies[s] = sp;
                            changed = true;
                        }
                    }
                    else if (sp.Mode == Mode.Head && isFixed[sp.Node])
                    {
                        // A running pump draws from its inlet what it gives at its outlet.
                        double share = maxOut[sp.Node] > 0 ? supplied[sp.Node] * (sp.Max / maxOut[sp.Node]) : 0;
                        share = Math.Max(0, Math.Min(sp.Max, share));
                        if (Math.Abs(share - sp.Given) > FlowTolerance + 1e-6 * share)
                        {
                            sp.Given = share;
                            supplies[s] = sp;
                            changed = true;
                        }
                    }
                }

                if (!changed)
                {
                    break;
                }
            }

            // Write back, if the numbers are sound.
            for (int i = 0; i < n; i++)
            {
                if ((isFixed[i] || idx[i] >= 0) && !IsFinite(head[i]))
                {
                    return false;
                }
            }

            for (int j = 0; j < linkCount; j++)
            {
                if (isPipe[j] && !IsFinite(flow[j]))
                {
                    return false;
                }
            }

            for (int i = 0; i < n; i++)
            {
                result.NodeHeadMm[i] = isFixed[i] || idx[i] >= 0 ? (long)Math.Round(head[i]) : long.MinValue;
            }

            for (int j = 0; j < linkCount; j++)
            {
                result.LinkFlow[j] = isPipe[j] && wet[comp[graph.Links[j].A]] ? (long)Math.Round(flow[j]) : 0;
            }

            foreach (Supply sp in supplies)
            {
                if (sp.Pump >= 0)
                {
                    result.LinkFlow[sp.Pump] = sp.Mode == Mode.Off ? 0 : (long)Math.Round(sp.Given);
                }
            }

            return true;
        }

        /// <summary>
        /// Supplies on a set flow that should hold their head again: shut ones
        /// where the network's head has fallen below theirs, capped ones where
        /// it has risen above.
        /// </summary>
        static bool Reopen(List<Supply> supplies, bool[] isFixed, int[] idx, double[] head, int[] comp, int[] holding)
        {
            bool changed = false;
            for (int s = 0; s < supplies.Count; s++)
            {
                Supply sp = supplies[s];
                int i = sp.Node;
                if (sp.Mode != Mode.Flow || !(isFixed[i] || idx[i] >= 0))
                {
                    continue;
                }

                if (sp.Capped ? head[i] > sp.Head + HeadTolerance : head[i] < sp.Head - HeadTolerance)
                {
                    sp.Mode = Mode.Head;
                    supplies[s] = sp;
                    holding[comp[i]]++;
                    changed = true;
                }
            }

            return changed;
        }

        /// <summary>
        /// Switches holding nodes past their limits to a set flow: nothing
        /// where water is pushed back in, their most where they are asked for
        /// more. The last node holding the head of its network hands over to
        /// another supply there that can make up the difference (the highest
        /// shut one, or the lowest capped one), or keeps holding if there is
        /// none, so every network with water keeps a level.
        /// </summary>
        static bool Release(List<Supply> supplies, bool[] isFixed, double[] supplied, double[] maxOut, int[] comp, int[] holding, double[] fixedHead, int n, bool over)
        {
            List<int> past = null;
            for (int i = 0; i < n; i++)
            {
                if (isFixed[i] && (over ? supplied[i] > maxOut[i] + FlowTolerance : supplied[i] < -FlowTolerance))
                {
                    (past ??= new List<int>()).Add(i);
                }
            }

            if (past == null)
            {
                return false;
            }

            // Highest heads give up first when over, lowest first when water is pushed back.
            past.Sort((a, b) => fixedHead[a] != fixedHead[b] ? (over ? fixedHead[b].CompareTo(fixedHead[a]) : fixedHead[a].CompareTo(fixedHead[b])) : a.CompareTo(b));
            bool changed = false;
            foreach (int i in past)
            {
                int c = comp[i];
                if (holding[c] <= 1)
                {
                    // Hand over: over its most, to the highest shut supply; pushed back into, to the lowest capped one.
                    int best = -1;
                    for (int s = 0; s < supplies.Count; s++)
                    {
                        Supply other = supplies[s];
                        if (other.Mode != Mode.Flow || other.Node == i || comp[other.Node] != c || other.Capped != !over)
                        {
                            continue;
                        }

                        if (best < 0 || (over ? other.Head > supplies[best].Head : other.Head < supplies[best].Head))
                        {
                            best = s;
                        }
                    }

                    if (best < 0)
                    {
                        continue;
                    }

                    Supply open = supplies[best];
                    open.Mode = Mode.Head;
                    supplies[best] = open;
                    holding[c]++;
                }

                holding[c]--;
                changed = true;
                for (int s = 0; s < supplies.Count; s++)
                {
                    Supply sp = supplies[s];
                    if (sp.Node == i && sp.Mode == Mode.Head)
                    {
                        sp.Mode = Mode.Flow;
                        sp.Capped = over;
                        sp.Given = over ? sp.Max : 0;
                        supplies[s] = sp;
                    }
                }
            }

            return changed;
        }

        /// <summary>Newton steps of the global gradient algorithm until the flows settle; false if a step cannot be solved.</summary>
        static bool Newton(int[] linkA, int[] linkB, bool[] isPipe, int[] comp, bool[] wet, int[] idx, int[] nodeOf, int m,
            int[] start, int[] adjPipe, int[] adjOther, double[] resistance, double[] minFlow, double[] inj,
            double[] head, double[] flow, double[] p, double[] basis, Cholesky solver)
        {
            int linkCount = linkA.Length;
            double[] diag = solver.Diag, rhs = solver.Rhs, x = solver.X;
            if (m > 0)
            {
                solver.Analyse(m, nodeOf, idx, start, adjPipe, adjOther);
            }

            for (int step = 0; step < MaxNewtonSteps; step++)
            {
                for (int u = 0; u < m; u++)
                {
                    diag[u] = 0;
                    rhs[u] = inj[nodeOf[u]];
                }

                int pipes = 0;
                for (int j = 0; j < linkCount; j++)
                {
                    if (!isPipe[j])
                    {
                        continue;
                    }

                    int a = linkA[j], b = linkB[j];
                    if (!wet[comp[a]])
                    {
                        continue;
                    }

                    pipes++;
                    // Linearised about the current flow: the loss R|Q|Q has slope 2R|Q|
                    // (floored, so a still pipe stays finite); p is its inverse.
                    double q = flow[j];
                    double qa = Math.Max(Math.Abs(q), minFlow[j]);
                    double pj = 1.0 / (2.0 * resistance[j] * qa);
                    p[j] = pj;
                    double bj = q - q * Math.Abs(q) / (2.0 * qa);
                    basis[j] = bj;

                    int ua = idx[a], ub = idx[b];
                    if (ua >= 0)
                    {
                        diag[ua] += pj;
                        rhs[ua] -= bj;
                        if (ub < 0)
                        {
                            rhs[ua] += pj * head[b];
                        }
                    }

                    if (ub >= 0)
                    {
                        diag[ub] += pj;
                        rhs[ub] += bj;
                        if (ua < 0)
                        {
                            rhs[ub] += pj * head[a];
                        }
                    }
                }

                if (pipes == 0)
                {
                    return true;
                }

                double moved = 0;
                if (m > 0)
                {
                    if (!solver.Factor(p))
                    {
                        return false;
                    }

                    solver.Solve();
                    for (int u = 0; u < m; u++)
                    {
                        moved = Math.Max(moved, Math.Abs(head[nodeOf[u]] - x[u]));
                        head[nodeOf[u]] = x[u];
                    }
                }

                double change = 0, total = 0;
                for (int j = 0; j < linkCount; j++)
                {
                    if (!isPipe[j])
                    {
                        continue;
                    }

                    int a = linkA[j], b = linkB[j];
                    if (!wet[comp[a]])
                    {
                        continue;
                    }

                    double q = basis[j] + p[j] * (head[a] - head[b]);
                    change += Math.Abs(q - flow[j]);
                    total += Math.Abs(q);
                    flow[j] = q;
                }

                if (moved <= HeadTolerance && change <= Accuracy * total + 1e-3 * pipes)
                {
                    return true;
                }
            }

            return true;
        }

        /// <summary>
        /// Sparse Cholesky factorisation of the free heads' matrix (its diagonal
        /// and minus each pipe's p between two free heads). The order comes from
        /// nested dissection (the network split by middle levels of a breadth
        /// first search, the split last), which keeps the factor sparse on
        /// street grids; the shape is worked out once a round, the numbers
        /// every Newton step (up-looking, as in Davis's CSparse).
        /// </summary>
        sealed class Cholesky
        {
            public double[] Diag, Rhs, X;

            int m_Count;
            int[] m_Perm, m_Inv;
            int[] m_ColStart, m_ColRow, m_ColPipe;
            int[] m_Parent, m_Lp, m_Li, m_Next, m_Mark, m_Stack;
            double[] m_Lx, m_Work;

            // Nested dissection scratch.
            int[] m_AdjStart, m_Adj, m_AdjPipe, m_Set, m_Level, m_Queue;
            int m_SetId, m_Placed, m_Stamp = -1;
            int[] m_Fill, m_RowStart, m_RowPattern;

            public readonly int Size;

            public Cholesky(int n)
            {
                Size = n;
                Diag = new double[n];
                Rhs = new double[n];
                X = new double[n];
                m_Perm = new int[n];
                m_Inv = new int[n];
                m_Parent = new int[n];
                m_Lp = new int[n + 1];
                m_Next = new int[n];
                m_Mark = new int[n];
                m_Stack = new int[n];
                m_Work = new double[n];
                m_Set = new int[n];
                m_Level = new int[n];
                m_Queue = new int[n];
                m_Fill = new int[n];
            }

            /// <summary>Order and shape for the free heads <paramref name="nodeOf"/>[0..m).</summary>
            public void Analyse(int m, int[] nodeOf, int[] idx, int[] start, int[] adjPipe, int[] adjOther)
            {
                // The free heads' own graph.
                var adjStart = new int[m + 1];
                int entries = 0;
                for (int u = 0; u < m; u++)
                {
                    int i = nodeOf[u];
                    adjStart[u] = entries;
                    for (int a = start[i]; a < start[i + 1]; a++)
                    {
                        if (idx[adjOther[a]] >= 0)
                        {
                            entries++;
                        }
                    }
                }

                adjStart[m] = entries;
                var adj = new int[entries];
                var adjPipes = new int[entries];
                for (int u = 0, e = 0; u < m; u++)
                {
                    int i = nodeOf[u];
                    for (int a = start[i]; a < start[i + 1]; a++)
                    {
                        int k = idx[adjOther[a]];
                        if (k >= 0)
                        {
                            adj[e] = k;
                            adjPipes[e++] = adjPipe[a];
                        }
                    }
                }

                // The same shape as last time (the next round, the next solve of
                // the same network): the order and the factor's shape still hold.
                if (m_Adj != null && m == m_Count && Same(adjStart, m_AdjStart, m + 1) && Same(adj, m_Adj, entries) && Same(adjPipes, m_AdjPipe, entries) && m_Adj.Length == entries)
                {
                    return;
                }

                m_Count = m;
                m_AdjStart = adjStart;
                m_Adj = adj;
                m_AdjPipe = adjPipes;

                // Order.
                m_Placed = 0;
                m_SetId = 0;
                for (int u = 0; u < m; u++)
                {
                    m_Set[u] = 0;
                    m_Level[u] = -1;
                }

                var all = new List<int>(m);
                for (int u = 0; u < m; u++)
                {
                    all.Add(u);
                }

                Dissect(all);
                for (int k = 0; k < m; k++)
                {
                    m_Inv[m_Perm[k]] = k;
                }

                // Upper triangle by permuted column: rows above the diagonal, with their pipes.
                m_ColStart = new int[m + 1];
                for (int k = 0; k < m; k++)
                {
                    int u = m_Perm[k];
                    for (int e = m_AdjStart[u]; e < m_AdjStart[u + 1]; e++)
                    {
                        if (m_Inv[m_Adj[e]] < k)
                        {
                            m_ColStart[k + 1]++;
                        }
                    }
                }

                for (int k = 0; k < m; k++)
                {
                    m_ColStart[k + 1] += m_ColStart[k];
                }

                m_ColRow = new int[m_ColStart[m]];
                m_ColPipe = new int[m_ColStart[m]];
                for (int k = 0; k < m; k++)
                {
                    int u = m_Perm[k], at = m_ColStart[k];
                    for (int e = m_AdjStart[u]; e < m_AdjStart[u + 1]; e++)
                    {
                        int r = m_Inv[m_Adj[e]];
                        if (r < k)
                        {
                            m_ColRow[at] = r;
                            m_ColPipe[at++] = m_AdjPipe[e];
                        }
                    }
                }

                // Elimination tree (m_Next as the ancestors, path-compressed).
                for (int k = 0; k < m; k++)
                {
                    m_Parent[k] = -1;
                    m_Next[k] = -1;
                    for (int c = m_ColStart[k]; c < m_ColStart[k + 1]; c++)
                    {
                        for (int i = m_ColRow[c]; i != -1 && i < k;)
                        {
                            int up = m_Next[i];
                            m_Next[i] = k;
                            if (up == -1)
                            {
                                m_Parent[i] = k;
                                break;
                            }

                            i = up;
                        }
                    }
                }

                // Column counts of the factor, from each row's reach.
                for (int k = 0; k <= m; k++)
                {
                    m_Lp[k] = 0;
                }

                for (int k = 0; k < m; k++)
                {
                    m_Mark[k] = -1;
                }

                for (int k = 0; k < m; k++)
                {
                    int top = Reach(k);
                    for (int t = top; t < m; t++)
                    {
                        m_Lp[m_Stack[t] + 1]++;
                    }

                    m_Lp[k + 1]++;
                }

                for (int k = 0; k < m; k++)
                {
                    m_Lp[k + 1] += m_Lp[k];
                }

                m_Li = new int[m_Lp[m]];
                m_Lx = new double[m_Lp[m]];

                // Each row's pattern, kept for every factorisation of this shape.
                m_RowStart = new int[m + 1];
                m_RowPattern = new int[m_Lp[m] - m];
                for (int k = 0; k < m; k++)
                {
                    m_Mark[k] = -1;
                }

                for (int k = 0, at = 0; k < m; k++)
                {
                    m_RowStart[k] = at;
                    int top = Reach(k);
                    for (int t = top; t < m; t++)
                    {
                        m_RowPattern[at++] = m_Stack[t];
                    }

                    m_RowStart[k + 1] = at;
                }
            }

            static bool Same(int[] a, int[] b, int count)
            {
                if (b.Length < count)
                {
                    return false;
                }

                for (int i = 0; i < count; i++)
                {
                    if (a[i] != b[i])
                    {
                        return false;
                    }
                }

                return true;
            }

            /// <summary>Columns of the factor with a non-zero in row <paramref name="k"/>, in m_Stack[top..m).</summary>
            int Reach(int k)
            {
                int top = m_Count;
                m_Mark[k] = k;
                for (int c = m_ColStart[k]; c < m_ColStart[k + 1]; c++)
                {
                    int len = 0;
                    for (int i = m_ColRow[c]; m_Mark[i] != k; i = m_Parent[i])
                    {
                        m_Next[len++] = i;
                        m_Mark[i] = k;
                    }

                    while (len > 0)
                    {
                        m_Stack[--top] = m_Next[--len];
                    }
                }

                return top;
            }

            /// <summary>Factorises with the current <see cref="Diag"/> and pipe values; false if the matrix is not positive definite.</summary>
            public bool Factor(double[] p)
            {
                int m = m_Count;
                int[] fillAt = m_Fill, li = m_Li, pattern = m_RowPattern;
                double[] lx = m_Lx, work = m_Work;
                for (int k = 0; k < m; k++)
                {
                    work[k] = 0;
                    fillAt[k] = m_Lp[k];
                }

                for (int k = 0; k < m; k++)
                {
                    for (int c = m_ColStart[k]; c < m_ColStart[k + 1]; c++)
                    {
                        m_Work[m_ColRow[c]] -= p[m_ColPipe[c]];
                    }

                    double d = Diag[m_Perm[k]];
                    for (int t = m_RowStart[k], end = m_RowStart[k + 1]; t < end; t++)
                    {
                        int i = pattern[t];
                        double lki = work[i] / lx[m_Lp[i]];
                        work[i] = 0;
                        for (int q = m_Lp[i] + 1, last = fillAt[i]; q < last; q++)
                        {
                            work[li[q]] -= lx[q] * lki;
                        }

                        d -= lki * lki;
                        int at = fillAt[i]++;
                        li[at] = k;
                        lx[at] = lki;
                    }

                    if (!(d > 0))
                    {
                        return false;
                    }

                    int diagAt = fillAt[k]++;
                    m_Li[diagAt] = k;
                    m_Lx[diagAt] = Math.Sqrt(d);
                }

                return true;
            }

            /// <summary>Solves for <see cref="X"/> from <see cref="Rhs"/>, both in free head order.</summary>
            public void Solve() => Apply(Rhs, X);

            /// <summary>Solves with the factor: <paramref name="into"/> from <paramref name="b"/>, both in free head order.</summary>
            void Apply(double[] b, double[] into)
            {
                int m = m_Count;
                double[] y = m_Work;
                for (int k = 0; k < m; k++)
                {
                    y[k] = b[m_Perm[k]];
                }

                for (int j = 0; j < m; j++)
                {
                    y[j] /= m_Lx[m_Lp[j]];
                    double yj = y[j];
                    for (int q = m_Lp[j] + 1; q < m_Lp[j + 1]; q++)
                    {
                        y[m_Li[q]] -= m_Lx[q] * yj;
                    }
                }

                for (int j = m - 1; j >= 0; j--)
                {
                    double s = y[j];
                    for (int q = m_Lp[j] + 1; q < m_Lp[j + 1]; q++)
                    {
                        s -= m_Lx[q] * y[m_Li[q]];
                    }

                    y[j] = s / m_Lx[m_Lp[j]];
                }

                for (int k = 0; k < m; k++)
                {
                    into[m_Perm[k]] = y[k];
                    y[k] = 0;
                }
            }

            /// <summary>Places <paramref name="set"/> (free heads marked with no set yet or a parent's): each connected part split by its middle level, the parts first, the split last.</summary>
            void Dissect(List<int> set)
            {
                if (set.Count <= 8)
                {
                    foreach (int u in set)
                    {
                        m_Perm[m_Placed++] = u;
                    }

                    return;
                }

                int id = ++m_SetId;
                foreach (int u in set)
                {
                    m_Set[u] = id;
                }

                // Connected parts, each on its own.
                int reached = Search(set[0], id, out int levels);
                if (reached < set.Count)
                {
                    int partId = ++m_SetId;
                    var parts = new List<List<int>>();
                    foreach (int u in set)
                    {
                        if (m_Set[u] != id)
                        {
                            continue;
                        }

                        int count = Search(u, id, out _);
                        var part = new List<int>(count);
                        for (int q = 0; q < count; q++)
                        {
                            part.Add(m_Queue[q]);
                            m_Set[m_Queue[q]] = partId;
                        }

                        parts.Add(part);
                    }

                    foreach (List<int> part in parts)
                    {
                        Dissect(part);
                    }

                    return;
                }

                // From a far node, the middle level splits the part in two.
                int far = m_Queue[reached - 1];
                Search(far, id, out levels);
                if (levels < 3)
                {
                    foreach (int u in set)
                    {
                        m_Perm[m_Placed++] = u;
                    }

                    return;
                }

                int middle = levels / 2;
                var near = new List<int>();
                var beyond = new List<int>();
                var split = new List<int>();
                foreach (int u in set)
                {
                    int level = m_Level[u];
                    (level < middle ? near : level > middle ? beyond : split).Add(u);
                }

                Dissect(near);
                Dissect(beyond);
                foreach (int u in split)
                {
                    m_Perm[m_Placed++] = u;
                }
            }

            /// <summary>Breadth first search from <paramref name="from"/> within set <paramref name="id"/>: levels into m_Level, the order into m_Queue; returns how many were reached.</summary>
            int Search(int from, int id, out int levels)
            {
                int head = 0, tail = 0;
                m_Queue[tail++] = from;
                m_Level[from] = 0;
                int stamp = --m_Stamp;
                m_Mark[from] = stamp;
                levels = 1;
                while (head < tail)
                {
                    int u = m_Queue[head++];
                    for (int e = m_AdjStart[u]; e < m_AdjStart[u + 1]; e++)
                    {
                        int v = m_Adj[e];
                        if (m_Set[v] == id && m_Mark[v] != stamp)
                        {
                            m_Mark[v] = stamp;
                            m_Level[v] = m_Level[u] + 1;
                            levels = Math.Max(levels, m_Level[v] + 1);
                            m_Queue[tail++] = v;
                        }
                    }
                }

                return tail;
            }
        }

        static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

        static int Find(int[] parent, int i)
        {
            while (parent[i] != i)
            {
                parent[i] = parent[parent[i]];
                i = parent[i];
            }

            return i;
        }

        static void Union(int[] parent, int a, int b)
        {
            int ra = Find(parent, a), rb = Find(parent, b);
            if (ra != rb)
            {
                // The smaller root wins, so components do not depend on the order links come in.
                if (ra < rb)
                {
                    parent[rb] = ra;
                }
                else
                {
                    parent[ra] = rb;
                }
            }
        }
    }
}
