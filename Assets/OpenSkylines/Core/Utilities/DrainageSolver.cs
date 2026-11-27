using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Networks;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>What a building (or a street) gets from the sewers or the storm drains.</summary>
    public enum DrainService : byte
    {
        /// <summary>No sewer or drain within reach.</summary>
        NotConnected,
        /// <summary>Everything it lets out flows away.</summary>
        Ok,
        /// <summary>Connected, but the pipes lead nowhere downhill: no treatment works, outfall or lift station at the end.</summary>
        NoOutlet,
        /// <summary>More flows in than the pipes or outlets take: sewage backs up, streets flood.</summary>
        BackedUp,
    }

    /// <summary>Where a drainage network ends.</summary>
    public enum DrainOutletKind : byte
    {
        /// <summary>Wastewater treatment works, or a connection to a regional interceptor: the flow is treated.</summary>
        Treatment,
        /// <summary>Straight into a river, lake or the sea.</summary>
        Outfall,
        /// <summary>A retention basin: holds water while it has room.</summary>
        Storage,
    }

    /// <summary>A manhole, a junction or the end of a pipe.</summary>
    public struct DrainNode
    {
        /// <summary>Ground level, millimetres above sea level.</summary>
        public long GroundMm;
        public int Tag;
    }

    /// <summary>A gravity sewer or drain, a lift station (a pump from A to B), or a rising main (a pressure pipe from a lift station).</summary>
    public struct DrainPipe
    {
        public int A;
        public int B;

        /// <summary>Inner diameter, millimetres (sets the least fall it is laid at).</summary>
        public int DiameterMm;

        /// <summary>Pipes: flow when running full on a 1 % fall. Pumps: their rating. Millilitres per second.</summary>
        public long Capacity;

        public long LengthM;

        /// <summary>A pump lifts from A to B whatever the ground does (up to <see cref="HeadMm"/>).</summary>
        public bool Pump;

        /// <summary>
        /// A rising main: a pressure pipe that carries what a lift station pumps
        /// into it, away from the station, whatever the ground does. It carries
        /// nothing unless a lift station feeds it.
        /// </summary>
        public bool Rising;

        /// <summary>Pumps: how high above the ground at their inlet they lift, millimetres, through any rising mains they feed; 0 for no limit.</summary>
        public long HeadMm;

        public int Tag;
    }

    /// <summary>Wastewater or rainwater entering the network at a node.</summary>
    public struct DrainInflow
    {
        public int Node;

        /// <summary>Millilitres per second.</summary>
        public long Flow;

        public int Tag;

        /// <summary>
        /// A retention basin letting out what it holds (issue #241): routed
        /// only after every other inflow has had the treatment works and
        /// outfalls, only to them (never into a basin or a works' overflow),
        /// and not counted in the totals.
        /// </summary>
        public bool Release;
    }

    public struct DrainOutlet
    {
        public int Node;
        public DrainOutletKind Kind;

        /// <summary>Most it takes now, millilitres per second (0 for an outfall means no limit but its pipes).</summary>
        public long Capacity;

        /// <summary>Treatment works: what it cannot treat still goes through, untreated, to its outfall (a storm overflow).</summary>
        public bool Overflow;

        public int Tag;
    }

    /// <summary>A sewer or storm drain network reduced to what <see cref="DrainageSolver"/> needs.</summary>
    public sealed class DrainageGraph
    {
        public readonly UtilityKind Kind;
        public readonly List<DrainNode> Nodes = new List<DrainNode>();
        public readonly List<DrainPipe> Pipes = new List<DrainPipe>();
        public readonly List<DrainInflow> Inflows = new List<DrainInflow>();
        public readonly List<DrainOutlet> Outlets = new List<DrainOutlet>();

        public DrainageGraph(UtilityKind kind)
        {
            Kind = kind;
        }

        public int AddNode(long groundMm, int tag = -1)
        {
            Nodes.Add(new DrainNode { GroundMm = groundMm, Tag = tag });
            return Nodes.Count - 1;
        }

        public int AddPipe(int a, int b, int diameterMm, long capacity, long lengthM, int tag = -1)
        {
            Check(a);
            Check(b);
            Pipes.Add(new DrainPipe { A = a, B = b, DiameterMm = diameterMm, Capacity = Math.Max(0, capacity), LengthM = Math.Max(1, lengthM), Tag = tag });
            return Pipes.Count - 1;
        }

        public int AddPump(int inlet, int outlet, long capacity, int tag = -1, long headMm = 0)
        {
            Check(inlet);
            Check(outlet);
            Pipes.Add(new DrainPipe { A = inlet, B = outlet, Capacity = Math.Max(0, capacity), LengthM = 1, Pump = true, HeadMm = Math.Max(0, headMm), Tag = tag });
            return Pipes.Count - 1;
        }

        /// <summary>A rising main between two nodes; it carries away from whichever end a lift station feeds.</summary>
        public int AddRisingMain(int a, int b, int diameterMm, long capacity, long lengthM, int tag = -1)
        {
            Check(a);
            Check(b);
            Pipes.Add(new DrainPipe { A = a, B = b, DiameterMm = diameterMm, Capacity = Math.Max(0, capacity), LengthM = Math.Max(1, lengthM), Rising = true, Tag = tag });
            return Pipes.Count - 1;
        }

        public int AddInflow(int node, long flow, int tag = -1)
        {
            Check(node);
            Inflows.Add(new DrainInflow { Node = node, Flow = Math.Max(0, flow), Tag = tag });
            return Inflows.Count - 1;
        }

        /// <summary>A basin letting out what it holds at a node (see <see cref="DrainInflow.Release"/>).</summary>
        public int AddRelease(int node, long flow, int tag = -1)
        {
            Check(node);
            Inflows.Add(new DrainInflow { Node = node, Flow = Math.Max(0, flow), Tag = tag, Release = true });
            return Inflows.Count - 1;
        }

        public int AddOutlet(int node, DrainOutletKind kind, long capacity, bool overflow = false, int tag = -1)
        {
            Check(node);
            Outlets.Add(new DrainOutlet { Node = node, Kind = kind, Capacity = Math.Max(0, capacity), Overflow = overflow, Tag = tag });
            return Outlets.Count - 1;
        }

        void Check(int node)
        {
            if (node < 0 || node >= Nodes.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(node), $"no node {node} in a graph of {Nodes.Count}");
            }
        }
    }

    public sealed class DrainageResult
    {
        /// <summary>Flow in each pipe or pump, millilitres per second; positive from A to B.</summary>
        public long[] PipeFlow;

        /// <summary>What each pipe can carry in the direction it flows (or downhill when idle), millilitres per second.</summary>
        public long[] PipeCapacity;

        /// <summary>Whether water can run along the pipe at all, in either direction.</summary>
        public bool[] PipeUsable;

        public DrainService[] Inflow;

        /// <summary>Millilitres per second of each inflow that gets away.</summary>
        public long[] InflowServed;

        /// <summary>Millilitres per second each outlet takes and deals with properly: treated, released or stored.</summary>
        public long[] OutletFlow;

        /// <summary>Treatment works: millilitres per second spilled untreated because it is full or without power.</summary>
        public long[] OutletOverflow;

        /// <summary>Whether each node drains to an outlet at all (ignoring capacity).</summary>
        public bool[] NodeDrains;

        /// <summary>
        /// How much deeper than usual a sewer may arrive at each node and still
        /// get to an outlet, millimetres (see <see cref="DrainageSolver.MaxDeepeningMm"/>);
        /// <see cref="DrainageSolver.NoRoute"/> where no outlet can be reached within it.
        /// </summary>
        public long[] DepthBudget;

        public long TotalInflow;
        public long TotalServed;

        /// <summary>Treated (or, for storm drains, released or stored as designed).</summary>
        public long TotalHandled;

        /// <summary>Spilled untreated at treatment works over their capacity.</summary>
        public long TotalOverflow;

        public long TotalBackedUp => TotalInflow - TotalServed;

        /// <summary>What basins let out that got away (<see cref="DrainInflow.Release"/>; not in <see cref="TotalInflow"/> or <see cref="TotalServed"/>).</summary>
        public long TotalReleased;

        public int Count(DrainService service) => Inflow.Count(c => c == service);
    }

    /// <summary>
    /// Sewers and storm drains, kept simple on purpose:
    ///
    /// <list type="number">
    /// <item>Water runs by gravity. A pipe carries flow downhill, and on level or
    /// slightly rising ground too: the pipe is then laid at its least fall
    /// (1 in D) and goes deeper towards its lower end. Depth adds up along a
    /// chain: a pipe starts as deep as the one before it ended, and comes back
    /// up to its usual depth only where the ground falls away faster than the
    /// pipe. Nowhere may it be more than <see cref="MaxDeepeningMm"/> deeper
    /// than usual; beyond that it needs a lift station, which takes sewage
    /// arriving at any depth and pumps it back up to the usual depth (see
    /// <see cref="DepthBudget"/>).</item>
    /// <item>Lift stations pump from their inlet to their outlet, and on along
    /// the rising mains drawn from it, to wherever the last one ends, at most
    /// their head above the ground at the inlet. A rising main carries only
    /// away from the station that feeds it, and gravity sewers cannot run into
    /// it part of the way along.</item>
    /// <item>A pipe's capacity follows Manning: flowing full, it carries the
    /// square root of its fall times its capacity on a 1 % fall; steep pipes
    /// carry up to four times that.</item>
    /// <item>Inflows are routed as maximum flow to treatment works and outfalls
    /// first, then to retention basins, and last through the overflow of
    /// treatment works that are full. What still cannot get away backs up
    /// where it came in. Basins let out what they hold (releases) after the
    /// first step, into what the works and outfalls have left.</item>
    /// </list>
    ///
    /// Integer only and in a fixed order, so it gives the same answer everywhere.
    /// </summary>
    public static class DrainageSolver
    {
        /// <summary>How much deeper than usual a pipe may go to cross level or rising ground, millimetres.</summary>
        public const long MaxDeepeningMm = 3000;

        /// <summary>Most a steep pipe carries against its 1 % capacity, in thousandths (√16 = 4).</summary>
        const long MaxSlopeFactor = 4000;

        /// <summary>Capacity of a gravity pipe flowing from <paramref name="from"/> to <paramref name="to"/>, millilitres per second; 0 if it cannot flow that way.</summary>
        public static long Capacity(in DrainPipe pipe, long groundFromMm, long groundToMm)
        {
            if (pipe.Pump)
            {
                return pipe.Capacity;
            }

            long length = Math.Max(1, pipe.LengthM);
            long minSlope = UtilityCatalog.MinSlopePpm(pipe.DiameterMm);
            long fall = groundFromMm - groundToMm;
            long needed = -fall + minSlope * length / 1000;   // extra depth at the lower end to keep the least fall, mm
            if (needed > MaxDeepeningMm)
            {
                return 0;
            }

            long slopePpm = Math.Max(minSlope, fall * 1000 / length);
            long factor = Math.Min(MaxSlopeFactor, ISqrt(slopePpm * 1_000_000 / UtilityCatalog.ReferenceSlopePpm));
            return pipe.Capacity * factor / 1000;
        }

        public static DrainageResult Solve(DrainageGraph graph)
        {
            int n = graph.Nodes.Count;
            var net = new FlowNetwork();
            for (int i = 0; i < n; i++)
            {
                net.AddNode();
            }

            int s = net.AddNode();
            int t = net.AddNode();

            int pipes = graph.Pipes.Count;
            var arc = new int[pipes];
            var forward = new long[pipes];
            var backward = new long[pipes];
            Directions(graph, forward, backward, out long[] budget);
            for (int i = 0; i < pipes; i++)
            {
                DrainPipe p = graph.Pipes[i];
                arc[i] = net.AddArc(p.A, p.B, forward[i], backward[i]);
            }

            var inflowArc = new int[graph.Inflows.Count];
            bool releases = false;
            for (int i = 0; i < graph.Inflows.Count; i++)
            {
                // Basins' releases come in from their own source, after the first step.
                releases |= graph.Inflows[i].Release;
                inflowArc[i] = graph.Inflows[i].Release ? -1 : net.AddArc(s, graph.Inflows[i].Node, graph.Inflows[i].Flow);
            }

            const long Unlimited = long.MaxValue / 8;
            int outlets = graph.Outlets.Count;
            var outletArc = new int[outlets];
            var overflowArc = new int[outlets];

            // 1. Treatment works and outfalls.
            for (int i = 0; i < outlets; i++)
            {
                DrainOutlet o = graph.Outlets[i];
                overflowArc[i] = -1;
                outletArc[i] = o.Kind == DrainOutletKind.Storage ? -1
                    : net.AddArc(o.Node, t, o.Kind == DrainOutletKind.Outfall && o.Capacity == 0 ? Unlimited : o.Capacity);
            }

            net.Augment(s, t);

            // 1b. Basins let out what they hold into what the works and outfalls have left, in the order they were
            //     added. Each from a source of its own, with no basins or overflows to reach yet, so what one lets
            //     out is never taken back by a later step nor handed to another.
            if (releases)
            {
                for (int i = 0; i < graph.Inflows.Count; i++)
                {
                    if (graph.Inflows[i].Release)
                    {
                        int release = net.AddNode();
                        inflowArc[i] = net.AddArc(release, graph.Inflows[i].Node, graph.Inflows[i].Flow);
                        net.Augment(release, t);
                    }
                }
            }

            // 2. Retention basins hold what is left while they have room.
            for (int i = 0; i < outlets; i++)
            {
                DrainOutlet o = graph.Outlets[i];
                if (o.Kind == DrainOutletKind.Storage)
                {
                    outletArc[i] = net.AddArc(o.Node, t, o.Capacity);
                }
            }

            net.Augment(s, t);

            // 3. Full treatment works spill the rest untreated.
            for (int i = 0; i < outlets; i++)
            {
                if (graph.Outlets[i].Overflow)
                {
                    overflowArc[i] = net.AddArc(graph.Outlets[i].Node, t, Unlimited);
                }
            }

            net.Augment(s, t);

            bool[] drains = Drains(graph, forward, backward);
            var result = new DrainageResult
            {
                PipeFlow = new long[pipes],
                PipeCapacity = new long[pipes],
                PipeUsable = new bool[pipes],
                Inflow = new DrainService[graph.Inflows.Count],
                InflowServed = new long[graph.Inflows.Count],
                OutletFlow = new long[outlets],
                OutletOverflow = new long[outlets],
                NodeDrains = drains,
                DepthBudget = budget,
            };

            for (int i = 0; i < pipes; i++)
            {
                long f = net.Flow(arc[i]);
                result.PipeFlow[i] = f;
                result.PipeCapacity[i] = f < 0 ? backward[i] : f > 0 ? forward[i] : Math.Max(forward[i], backward[i]);
                result.PipeUsable[i] = forward[i] > 0 || backward[i] > 0;
            }

            for (int i = 0; i < graph.Inflows.Count; i++)
            {
                DrainInflow inflow = graph.Inflows[i];
                long served = net.Flow(inflowArc[i]);
                result.InflowServed[i] = served;
                if (inflow.Release)
                {
                    result.TotalReleased += served;
                }
                else
                {
                    result.TotalInflow += inflow.Flow;
                    result.TotalServed += served;
                }

                result.Inflow[i] = !drains[inflow.Node] ? DrainService.NoOutlet
                    : served < inflow.Flow ? DrainService.BackedUp
                    : DrainService.Ok;
            }

            for (int i = 0; i < outlets; i++)
            {
                result.OutletFlow[i] = outletArc[i] < 0 ? 0 : net.Flow(outletArc[i]);
                result.OutletOverflow[i] = overflowArc[i] < 0 ? 0 : net.Flow(overflowArc[i]);
                result.TotalHandled += result.OutletFlow[i];
                result.TotalOverflow += result.OutletOverflow[i];
            }

            return result;
        }

        /// <summary>Depth budget of a node from which no outlet can be reached.</summary>
        public const long NoRoute = long.MinValue;

        /// <summary>Extra depth at its lower end a gravity pipe needs to run from <paramref name="groundFromMm"/> to <paramref name="groundToMm"/> at its least fall, millimetres (negative when the ground falls faster).</summary>
        public static long Deepening(in DrainPipe pipe, long groundFromMm, long groundToMm) =>
            groundToMm - groundFromMm + UtilityCatalog.MinSlopePpm(pipe.DiameterMm) * Math.Max(1, pipe.LengthM) / 1000;

        /// <summary>
        /// What each pipe can carry each way once the whole network is
        /// considered: rising mains oriented away from the lift stations that
        /// feed them, and gravity pipes only where the depth they reach along
        /// the chain still gets to an outlet.
        ///
        /// The depth budget is worked out from the outlets upstream: an outlet
        /// takes sewage at any depth up to <see cref="MaxDeepeningMm"/>; a node
        /// upstream of a gravity pipe may arrive as deep as the budget at the
        /// pipe's lower end less the deepening the pipe needs; a lift station's
        /// inlet takes anything. A pipe may carry towards a node only when, laid
        /// from its usual depth, it arrives within that node's budget. Where no
        /// outlet can be reached at all, each pipe is judged on its own.
        /// </summary>
        static void Directions(DrainageGraph graph, long[] forward, long[] backward, out long[] budget)
        {
            int n = graph.Nodes.Count, pipes = graph.Pipes.Count;
            long Ground(int node) => graph.Nodes[node].GroundMm;

            // 1. Lift stations and the rising mains they feed, in pipe order.
            var risingAt = new List<int>[n];
            for (int i = 0; i < pipes; i++)
            {
                DrainPipe p = graph.Pipes[i];
                if (p.Rising)
                {
                    (risingAt[p.A] ??= new List<int>()).Add(i);
                    (risingAt[p.B] ??= new List<int>()).Add(i);
                }
            }

            var risingFrom = new int[pipes];   // node a rising main is fed from, or -1
            for (int i = 0; i < pipes; i++)
            {
                risingFrom[i] = -1;
            }

            var pressure = new bool[n];   // a rising main leaves it: gravity sewers cannot run into it
            var reached = new bool[n];
            var queue = new Queue<int>();
            for (int i = 0; i < pipes; i++)
            {
                DrainPipe p = graph.Pipes[i];
                if (!p.Pump)
                {
                    continue;
                }

                long inlet = Ground(p.A);
                bool Within(int node) => p.HeadMm <= 0 || Ground(node) - inlet <= p.HeadMm;
                forward[i] = Within(p.B) ? p.Capacity : 0;
                if (forward[i] <= 0 || reached[p.B])
                {
                    continue;
                }

                reached[p.B] = true;
                queue.Enqueue(p.B);
                while (queue.Count > 0)
                {
                    int x = queue.Dequeue();
                    if (risingAt[x] == null)
                    {
                        continue;
                    }

                    foreach (int j in risingAt[x])
                    {
                        if (risingFrom[j] >= 0)
                        {
                            continue;
                        }

                        DrainPipe main = graph.Pipes[j];
                        int y = main.A == x ? main.B : main.A;
                        risingFrom[j] = x;
                        if (!Within(y))
                        {
                            continue;   // stays without flow: the pump cannot lift that high
                        }

                        pressure[x] = true;
                        if (main.A == x) { forward[j] = main.Capacity; }
                        else { backward[j] = main.Capacity; }

                        if (!reached[y])
                        {
                            reached[y] = true;
                            queue.Enqueue(y);
                        }
                    }
                }
            }

            // 2. Gravity pipes on their own.
            var down = new long[pipes];   // deepening needed A -> B
            var up = new long[pipes];     // deepening needed B -> A
            for (int i = 0; i < pipes; i++)
            {
                DrainPipe p = graph.Pipes[i];
                if (p.Pump || p.Rising)
                {
                    continue;
                }

                long ga = Ground(p.A), gb = Ground(p.B);
                down[i] = Deepening(p, ga, gb);
                up[i] = Deepening(p, gb, ga);
                forward[i] = pressure[p.B] ? 0 : Capacity(p, ga, gb);
                backward[i] = pressure[p.A] ? 0 : Capacity(p, gb, ga);
            }

            // 3. The depth budget, from the outlets upstream (label-correcting, first in first out).
            var into = new List<int>[n];   // pipes that can carry into each node, as pipe * 2 + (1 if B -> A)
            for (int i = 0; i < pipes; i++)
            {
                DrainPipe p = graph.Pipes[i];
                if (forward[i] > 0)
                {
                    (into[p.B] ??= new List<int>()).Add(i * 2);
                }

                if (backward[i] > 0)
                {
                    (into[p.A] ??= new List<int>()).Add(i * 2 + 1);
                }
            }

            budget = new long[n];
            for (int v = 0; v < n; v++)
            {
                budget[v] = NoRoute;
            }

            var queued = new bool[n];
            foreach (DrainOutlet o in graph.Outlets)
            {
                bool takes = o.Kind == DrainOutletKind.Outfall || o.Capacity > 0 || o.Overflow;
                if (takes && !queued[o.Node])
                {
                    budget[o.Node] = MaxDeepeningMm;
                    queued[o.Node] = true;
                    queue.Enqueue(o.Node);
                }
            }

            while (queue.Count > 0)
            {
                int w = queue.Dequeue();
                queued[w] = false;
                if (into[w] == null)
                {
                    continue;
                }

                foreach (int e in into[w])
                {
                    DrainPipe p = graph.Pipes[e / 2];
                    bool reverse = (e & 1) == 1;
                    int u = reverse ? p.B : p.A;
                    long candidate = p.Pump || p.Rising ? MaxDeepeningMm
                        : Math.Min(MaxDeepeningMm, budget[w] - (reverse ? up[e / 2] : down[e / 2]));
                    if (candidate >= 0 && candidate > budget[u])
                    {
                        budget[u] = candidate;
                        if (!queued[u])
                        {
                            queued[u] = true;
                            queue.Enqueue(u);
                        }
                    }
                }
            }

            // 4. Gravity pipes along the chain: only towards a node they reach within its budget.
            for (int i = 0; i < pipes; i++)
            {
                DrainPipe p = graph.Pipes[i];
                if (p.Pump || p.Rising)
                {
                    continue;
                }

                // Too deep: and the other way only leads where no outlet can be reached, so the pipe shows as unusable.
                bool deepDown = forward[i] > 0 && budget[p.B] != NoRoute && down[i] > budget[p.B];
                bool deepUp = backward[i] > 0 && budget[p.A] != NoRoute && up[i] > budget[p.A];
                if (deepDown)
                {
                    forward[i] = 0;
                    if (budget[p.A] == NoRoute) { backward[i] = 0; }
                }

                if (deepUp)
                {
                    backward[i] = 0;
                    if (budget[p.B] == NoRoute) { forward[i] = 0; }
                }
            }
        }

        /// <summary>Nodes from which water can run to any outlet, whatever the capacities.</summary>
        static bool[] Drains(DrainageGraph graph, long[] forward, long[] backward)
        {
            int n = graph.Nodes.Count;

            // Walk upstream from the outlets: an arc u -> v lets u drain when v drains.
            var upstream = new List<int>[n];
            for (int i = 0; i < graph.Pipes.Count; i++)
            {
                DrainPipe p = graph.Pipes[i];
                if (forward[i] > 0)
                {
                    (upstream[p.B] ??= new List<int>()).Add(p.A);
                }

                if (backward[i] > 0)
                {
                    (upstream[p.A] ??= new List<int>()).Add(p.B);
                }
            }

            var seen = new bool[n];
            var stack = new Stack<int>();
            foreach (DrainOutlet o in graph.Outlets)
            {
                bool takes = o.Kind == DrainOutletKind.Outfall || o.Capacity > 0 || o.Overflow;
                if (takes && !seen[o.Node])
                {
                    seen[o.Node] = true;
                    stack.Push(o.Node);
                }
            }

            while (stack.Count > 0)
            {
                int v = stack.Pop();
                if (upstream[v] == null)
                {
                    continue;
                }

                foreach (int u in upstream[v])
                {
                    if (!seen[u])
                    {
                        seen[u] = true;
                        stack.Push(u);
                    }
                }
            }

            return seen;
        }

        /// <summary>Whole-number square root, rounded down.</summary>
        public static long ISqrt(long x)
        {
            if (x <= 0)
            {
                return 0;
            }

            long r = (long)Math.Sqrt(x);
            while (r * r > x)
            {
                r--;
            }

            while ((r + 1) * (r + 1) <= x)
            {
                r++;
            }

            return r;
        }

        /// <summary>
        /// Wastewater a building lets out, millilitres per second: what it gets
        /// from the mains less what never reaches the drain (gardens, cooking,
        /// evaporation), about 80 % in European practice.
        /// </summary>
        public static long Wastewater(long waterMlPerS) => waterMlPerS * ReturnPermille / 1000;

        public const int ReturnPermille = 800;

        /// <summary>
        /// Rain running off a sealed area, millilitres per second, from runoff in
        /// tenths of a millimetre per hour (1 mm on 1 m² is 1 litre).
        /// </summary>
        public static long Runoff(int runoffDeciMmPerHour, long areaM2) =>
            runoffDeciMmPerHour <= 0 ? 0 : runoffDeciMmPerHour * areaM2 * 1000 / 36_000;
    }
}
