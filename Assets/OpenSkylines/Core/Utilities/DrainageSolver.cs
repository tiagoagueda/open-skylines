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

    /// <summary>A gravity sewer or drain, or a lift station (a pump from A to B).</summary>
    public struct DrainPipe
    {
        public int A;
        public int B;

        /// <summary>Inner diameter, millimetres (sets the least fall it is laid at).</summary>
        public int DiameterMm;

        /// <summary>Pipes: flow when running full on a 1 % fall. Pumps: their rating. Millilitres per second.</summary>
        public long Capacity;

        public long LengthM;

        /// <summary>A pump lifts from A to B whatever the ground does.</summary>
        public bool Pump;

        public int Tag;
    }

    /// <summary>Wastewater or rainwater entering the network at a node.</summary>
    public struct DrainInflow
    {
        public int Node;

        /// <summary>Millilitres per second.</summary>
        public long Flow;

        public int Tag;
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

        public int AddPump(int inlet, int outlet, long capacity, int tag = -1)
        {
            Check(inlet);
            Check(outlet);
            Pipes.Add(new DrainPipe { A = inlet, B = outlet, Capacity = Math.Max(0, capacity), LengthM = 1, Pump = true, Tag = tag });
            return Pipes.Count - 1;
        }

        public int AddInflow(int node, long flow, int tag = -1)
        {
            Check(node);
            Inflows.Add(new DrainInflow { Node = node, Flow = Math.Max(0, flow), Tag = tag });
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

        public long TotalInflow;
        public long TotalServed;

        /// <summary>Treated (or, for storm drains, released or stored as designed).</summary>
        public long TotalHandled;

        /// <summary>Spilled untreated at treatment works over their capacity.</summary>
        public long TotalOverflow;

        public long TotalBackedUp => TotalInflow - TotalServed;

        public int Count(DrainService service) => Inflow.Count(c => c == service);
    }

    /// <summary>
    /// Sewers and storm drains, kept simple on purpose:
    ///
    /// <list type="number">
    /// <item>Water runs by gravity. A pipe carries flow downhill, and on level or
    /// slightly rising ground too: the pipe is then laid at its least fall
    /// (1 in D) and goes deeper towards its lower end, up to
    /// <see cref="MaxDeepeningMm"/> more than its usual depth. Beyond that it
    /// needs a lift station. Each pipe is judged on its own, so a long chain of
    /// level pipes does not keep getting deeper (to revisit).</item>
    /// <item>A pipe's capacity follows Manning: flowing full, it carries the
    /// square root of its fall times its capacity on a 1 % fall; steep pipes
    /// carry up to four times that.</item>
    /// <item>Inflows are routed as maximum flow to treatment works and outfalls
    /// first, then to retention basins, and last through the overflow of
    /// treatment works that are full. What still cannot get away backs up
    /// where it came in.</item>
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
            for (int i = 0; i < pipes; i++)
            {
                DrainPipe p = graph.Pipes[i];
                long ga = graph.Nodes[p.A].GroundMm, gb = graph.Nodes[p.B].GroundMm;
                forward[i] = Capacity(p, ga, gb);
                backward[i] = p.Pump ? 0 : Capacity(p, gb, ga);
                arc[i] = net.AddArc(p.A, p.B, forward[i], backward[i]);
            }

            var inflowArc = new int[graph.Inflows.Count];
            for (int i = 0; i < graph.Inflows.Count; i++)
            {
                inflowArc[i] = net.AddArc(s, graph.Inflows[i].Node, graph.Inflows[i].Flow);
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
                result.TotalInflow += inflow.Flow;
                result.TotalServed += served;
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
