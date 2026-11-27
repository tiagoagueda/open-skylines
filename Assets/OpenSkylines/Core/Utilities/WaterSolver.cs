using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>What a consumer gets from the water network.</summary>
    public enum WaterService : byte
    {
        /// <summary>Not connected to any pipe that leads to a source or a reservoir with water.</summary>
        NotConnected,
        /// <summary>Enough water at a good pressure.</summary>
        Ok,
        /// <summary>Water, but below the pressure the building needs: upper floors are dry.</summary>
        LowPressure,
        /// <summary>Water, but above what the building's pipes take: leaks and bursts.</summary>
        HighPressure,
        /// <summary>Less water than asked for: pipes or sources are too small.</summary>
        Short,
        /// <summary>Connected, but no water arrives: the ground is higher than the water can rise.</summary>
        Dry,
        /// <summary>On pipes that carry raw water from an intake that has not been through a treatment works: none is given.</summary>
        Untreated,
    }

    public sealed class WaterResult
    {
        /// <summary>Flow in each pipe or pump, millilitres per second; positive from A to B.</summary>
        public long[] LinkFlow;
        /// <summary>Hydraulic head at each node, millimetres above sea level; <see cref="long.MinValue"/> where no water reaches.</summary>
        public long[] NodeHeadMm;
        public WaterService[] Consumer;
        /// <summary>Millilitres per second each consumer receives.</summary>
        public long[] ConsumerFlow;
        /// <summary>Water pressure at each consumer, kilopascals (0 when dry).</summary>
        public int[] ConsumerPressureKpa;
        public long[] SourceOutput;
        /// <summary>Millilitres per second out of each reservoir: positive while it supplies, negative while it fills.</summary>
        public long[] ReservoirFlow;
        public long TotalDemand;
        public long TotalServed;
        public long TotalCapacity;

        public int Count(WaterService service) => Consumer.Count(c => c == service);
    }

    /// <summary>
    /// Supply and pressure for a drinking water network:
    ///
    /// <list type="number">
    /// <item>Water is routed from sources to consumers as far as source and pipe
    /// capacities allow; reservoirs cover what the sources cannot, and spare
    /// supply refills them.</item>
    /// <item>Pressure comes from real elevation, solved over the whole network
    /// (<see cref="WaterPressure"/>, issue #238). Each source, pump and
    /// reservoir holds a hydraulic head (the height its water would rise to);
    /// the head falls along each pipe with friction, more as the pipe runs
    /// fuller, with the flow shared between parallel mains so that the losses
    /// around every loop balance; the pressure at a building is its head
    /// minus its ground level. High ground needs a pump or a high reservoir.</item>
    /// <item>Buildings above the head get no water; they are left out and the
    /// flow is routed again so the water goes where it can arrive.</item>
    /// </list>
    /// </summary>
    public static class WaterSolver
    {
        /// <summary>Kilopascals per metre of water head (ρg = 9.80665 kPa/m).</summary>
        public static int KpaFromHeadMm(long headMm) => (int)Math.Max(0, Math.Min(int.MaxValue, headMm * 980_665L / 100_000_000L));

        public static long HeadMmFromKpa(int kpa) => kpa * 100_000_000L / 980_665L;

        public static WaterResult Solve(UtilityGraph graph)
        {
            int consumers = graph.Consumers.Count;
            var active = new bool[consumers];
            bool[] connected = graph.ConnectedToSupply();
            bool[] untreated = Untreated(graph);
            for (int i = 0; i < consumers; i++)
            {
                int node = graph.Consumers[i].Node;
                active[i] = connected[node] && (untreated == null || !untreated[node]);
            }

            WaterResult result = Route(graph, active);

            // Buildings where no water can rise get none: route again without them.
            bool rerun = false;
            for (int i = 0; i < consumers; i++)
            {
                UtilityConsumerPoint c = graph.Consumers[i];
                if (active[i] && result.NodeHeadMm[c.Node] <= graph.Nodes[c.Node].ElevationMm)
                {
                    active[i] = false;
                    rerun = true;
                }
            }

            if (rerun)
            {
                result = Route(graph, active);
            }

            for (int i = 0; i < consumers; i++)
            {
                UtilityConsumerPoint c = graph.Consumers[i];
                long head = result.NodeHeadMm[c.Node];
                long pressureMm = head == long.MinValue ? 0 : head - graph.Nodes[c.Node].ElevationMm;
                int kpa = pressureMm > 0 ? KpaFromHeadMm(pressureMm) : 0;
                result.ConsumerPressureKpa[i] = kpa;

                if (!connected[c.Node])
                {
                    result.Consumer[i] = WaterService.NotConnected;
                }
                else if (untreated != null && untreated[c.Node])
                {
                    result.Consumer[i] = WaterService.Untreated;
                    result.ConsumerFlow[i] = 0;
                }
                else if (!active[i] || pressureMm <= 0 || (c.Demand > 0 && result.ConsumerFlow[i] == 0))
                {
                    result.Consumer[i] = WaterService.Dry;
                    result.ConsumerFlow[i] = 0;
                }
                else if (result.ConsumerFlow[i] < c.Demand)
                {
                    result.Consumer[i] = WaterService.Short;
                }
                else if (kpa < c.MinPressureKpa)
                {
                    result.Consumer[i] = WaterService.LowPressure;
                }
                else if (kpa > c.MaxPressureKpa)
                {
                    result.Consumer[i] = WaterService.HighPressure;
                }
                else
                {
                    result.Consumer[i] = WaterService.Ok;
                }
            }

            result.TotalServed = result.ConsumerFlow.Sum();
            if (untreated != null || graph.Links.Any(l => l.Treats))
            {
                // What can be drunk: treated sources and what the treatment works can put out.
                result.TotalCapacity = graph.Sources.Where(src => !src.Raw).Sum(src => src.Capacity) + graph.Links.Where(l => l.Treats).Sum(l => l.Capacity);
            }

            return result;
        }

        /// <summary>
        /// Nodes holding raw water: reached from a raw intake along pipes
        /// (pumps only forwards) without passing through a treatment works.
        /// Treated water mixed with raw water is raw. Null when there is no
        /// raw intake, so networks without one solve exactly as before.
        /// </summary>
        public static bool[] Untreated(UtilityGraph graph)
        {
            if (!graph.Sources.Any(src => src.Raw))
            {
                return null;
            }

            var adjacency = new List<int>[graph.Nodes.Count];
            foreach (UtilityGraphLink l in graph.Links)
            {
                if (l.Treats)
                {
                    continue;
                }

                (adjacency[l.A] ??= new List<int>()).Add(l.B);
                if (l.Kind != UtilityLinkKind.Pump)
                {
                    (adjacency[l.B] ??= new List<int>()).Add(l.A);
                }
            }

            var raw = new bool[graph.Nodes.Count];
            var stack = new Stack<int>();
            foreach (UtilitySource src in graph.Sources)
            {
                if (src.Raw && !raw[src.Node])
                {
                    raw[src.Node] = true;
                    stack.Push(src.Node);
                }
            }

            while (stack.Count > 0)
            {
                int v = stack.Pop();
                if (adjacency[v] == null)
                {
                    continue;
                }

                foreach (int w in adjacency[v])
                {
                    if (!raw[w])
                    {
                        raw[w] = true;
                        stack.Push(w);
                    }
                }
            }

            return raw;
        }

        static WaterResult Route(UtilityGraph graph, bool[] active)
        {
            var net = new FlowNetwork();
            int n = graph.Nodes.Count;
            for (int i = 0; i < n; i++)
            {
                net.AddNode();
            }

            int s = net.AddNode();
            int t = net.AddNode();

            var linkArc = new int[graph.Links.Count];
            for (int i = 0; i < graph.Links.Count; i++)
            {
                UtilityGraphLink l = graph.Links[i];
                linkArc[i] = net.AddArc(l.A, l.B, l.Capacity, l.Kind == UtilityLinkKind.Pump ? 0 : l.Capacity);
            }

            var sourceArc = new int[graph.Sources.Count];
            for (int i = 0; i < graph.Sources.Count; i++)
            {
                sourceArc[i] = net.AddArc(s, graph.Sources[i].Node, graph.Sources[i].Capacity);
            }

            var consumerArc = new int[graph.Consumers.Count];
            long wanted = 0;
            for (int i = 0; i < graph.Consumers.Count; i++)
            {
                consumerArc[i] = -1;
                if (active[i])
                {
                    consumerArc[i] = net.AddArc(graph.Consumers[i].Node, t, graph.Consumers[i].Demand);
                    wanted += graph.Consumers[i].Demand;
                }
            }

            // 1. Sources serve consumers.
            long served = net.Augment(s, t);

            // 2. Reservoirs cover the rest from storage.
            var drawArc = new int[graph.Reservoirs.Count];
            var fillArc = new int[graph.Reservoirs.Count];
            for (int i = 0; i < graph.Reservoirs.Count; i++)
            {
                drawArc[i] = fillArc[i] = -1;
            }

            if (served < wanted)
            {
                for (int i = 0; i < graph.Reservoirs.Count; i++)
                {
                    UtilityReservoir r = graph.Reservoirs[i];
                    if (r.HasWater && r.DrawCapacity > 0)
                    {
                        drawArc[i] = net.AddArc(s, r.Node, r.DrawCapacity);
                    }
                }

                net.Augment(s, t);
            }

            // 3. Spare supply refills the reservoirs that are not supplying.
            // Augmenting further never lowers the flow already reaching consumers.
            for (int i = 0; i < graph.Reservoirs.Count; i++)
            {
                UtilityReservoir r = graph.Reservoirs[i];
                bool drawing = drawArc[i] >= 0 && net.Flow(drawArc[i]) > 0;
                if (!drawing && r.FillCapacity > 0)
                {
                    fillArc[i] = net.AddArc(r.Node, t, r.FillCapacity);
                }
            }

            net.Augment(s, t);

            var result = new WaterResult
            {
                LinkFlow = new long[graph.Links.Count],
                NodeHeadMm = new long[n],
                Consumer = new WaterService[graph.Consumers.Count],
                ConsumerFlow = new long[graph.Consumers.Count],
                ConsumerPressureKpa = new int[graph.Consumers.Count],
                SourceOutput = new long[graph.Sources.Count],
                ReservoirFlow = new long[graph.Reservoirs.Count],
                TotalDemand = graph.Consumers.Sum(c => c.Demand),
                TotalCapacity = graph.Sources.Sum(c => c.Capacity),
            };

            for (int i = 0; i < graph.Links.Count; i++)
            {
                result.LinkFlow[i] = net.Flow(linkArc[i]);
            }

            for (int i = 0; i < graph.Sources.Count; i++)
            {
                result.SourceOutput[i] = net.Flow(sourceArc[i]);
            }

            for (int i = 0; i < graph.Consumers.Count; i++)
            {
                result.ConsumerFlow[i] = consumerArc[i] < 0 ? 0 : net.Flow(consumerArc[i]);
            }

            for (int i = 0; i < graph.Reservoirs.Count; i++)
            {
                long draw = drawArc[i] < 0 ? 0 : net.Flow(drawArc[i]);
                long fill = fillArc[i] < 0 ? 0 : net.Flow(fillArc[i]);
                result.ReservoirFlow[i] = draw - fill;
            }

            // Heads and pipe flows from the network solve; the highest head
            // reaching each node along the routed flows only if it fails.
            if (!WaterPressure.Solve(graph, result))
            {
                Heads(graph, result);
            }

            return result;
        }

        /// <summary>
        /// Head at every node: the highest head any source, reservoir or pump
        /// can deliver there, minus the friction lost on the way. A pump only
        /// works when water reaches its inlet; its outlet is then held at its
        /// rated head above its own ground. The simple estimate from before
        /// the network solve, kept only as a fallback should that fail.
        /// </summary>
        static void Heads(UtilityGraph graph, WaterResult result)
        {
            int n = graph.Nodes.Count;
            long[] head = result.NodeHeadMm;
            for (int i = 0; i < n; i++)
            {
                head[i] = long.MinValue;
            }

            var adjacency = new List<(int to, int link)>[n];
            for (int i = 0; i < graph.Links.Count; i++)
            {
                UtilityGraphLink l = graph.Links[i];
                if (l.Kind == UtilityLinkKind.Pump)
                {
                    continue;
                }

                (adjacency[l.A] ??= new List<(int, int)>()).Add((l.B, i));
                (adjacency[l.B] ??= new List<(int, int)>()).Add((l.A, i));
            }

            var seeds = new List<(int node, long head)>();
            foreach (UtilitySource src in graph.Sources)
            {
                if (src.Capacity > 0)
                {
                    seeds.Add((src.Node, src.HeadMm));
                }
            }

            foreach (UtilityReservoir r in graph.Reservoirs)
            {
                if (r.HasWater)
                {
                    seeds.Add((r.Node, r.HeadMm));
                }
            }

            var pumpOn = new bool[graph.Links.Count];
            while (true)
            {
                Propagate(graph, adjacency, seeds, head, result.LinkFlow);

                bool more = false;
                for (int i = 0; i < graph.Links.Count; i++)
                {
                    UtilityGraphLink l = graph.Links[i];
                    if (l.Kind != UtilityLinkKind.Pump || pumpOn[i])
                    {
                        continue;
                    }

                    if (head[l.A] > graph.Nodes[l.A].ElevationMm)
                    {
                        pumpOn[i] = true;
                        seeds.Add((l.B, graph.Nodes[l.A].ElevationMm + l.PumpHeadMm));
                        more = true;
                    }
                }

                if (!more)
                {
                    return;
                }
            }
        }

        static void Propagate(UtilityGraph graph, List<(int to, int link)>[] adjacency, List<(int node, long head)> seeds, long[] head, long[] flow)
        {
            // Dijkstra on the highest head: losses are never negative, so the
            // first time a node is settled its head is final. A binary heap with
            // stale entries skipped when they come up (issue #143; a sorted set
            // with removals was most of the solve): the heads are the same, as a
            // node's final head does not depend on the order nodes are settled in.
            var queue = new HeadHeap(head.Length);
            foreach ((int node, long h) in seeds)
            {
                if (h > head[node])
                {
                    head[node] = h;
                }
            }

            // Seeds, and nodes already settled by an earlier pass, start from their heads.
            for (int i = 0; i < head.Length; i++)
            {
                if (head[i] != long.MinValue)
                {
                    queue.Push(-head[i], i);
                }
            }

            while (queue.Count > 0)
            {
                (long negHead, int v) = queue.Pop();
                if (-negHead < head[v] || adjacency[v] == null)
                {
                    continue;
                }

                foreach ((int w, int link) in adjacency[v])
                {
                    long h = head[v] - Loss(graph.Links[link], flow[link]);
                    if (h > head[w])
                    {
                        head[w] = h;
                        queue.Push(-h, w);
                    }
                }
            }
        }

        /// <summary>A binary min-heap of (key, node), ordered by key then node, so ties pop in one fixed order.</summary>
        sealed class HeadHeap
        {
            long[] m_Keys;
            int[] m_Nodes;

            public int Count { get; private set; }

            public HeadHeap(int capacity)
            {
                m_Keys = new long[Math.Max(4, capacity)];
                m_Nodes = new int[m_Keys.Length];
            }

            bool Less(int a, int b) => m_Keys[a] < m_Keys[b] || (m_Keys[a] == m_Keys[b] && m_Nodes[a] < m_Nodes[b]);

            void Swap(int a, int b)
            {
                (m_Keys[a], m_Keys[b]) = (m_Keys[b], m_Keys[a]);
                (m_Nodes[a], m_Nodes[b]) = (m_Nodes[b], m_Nodes[a]);
            }

            public void Push(long key, int node)
            {
                if (Count == m_Keys.Length)
                {
                    Array.Resize(ref m_Keys, Count * 2);
                    Array.Resize(ref m_Nodes, Count * 2);
                }

                int i = Count++;
                m_Keys[i] = key;
                m_Nodes[i] = node;
                while (i > 0)
                {
                    int parent = (i - 1) / 2;
                    if (!Less(i, parent))
                    {
                        break;
                    }

                    Swap(i, parent);
                    i = parent;
                }
            }

            public (long key, int node) Pop()
            {
                (long, int) top = (m_Keys[0], m_Nodes[0]);
                Count--;
                m_Keys[0] = m_Keys[Count];
                m_Nodes[0] = m_Nodes[Count];
                int i = 0;
                while (true)
                {
                    int l = 2 * i + 1, r = l + 1, least = i;
                    if (l < Count && Less(l, least)) least = l;
                    if (r < Count && Less(r, least)) least = r;
                    if (least == i)
                    {
                        break;
                    }

                    Swap(i, least);
                    i = least;
                }

                return top;
            }
        }

        /// <summary>Head lost along a pipe carrying <paramref name="flow"/>, in millimetres: the loss at capacity scaled by the square of how full it runs.</summary>
        public static long Loss(in UtilityGraphLink link, long flow)
        {
            if (link.LossMmPerKmAtCapacity <= 0 || link.Capacity <= 0 || flow == 0)
            {
                return 0;
            }

            long ppm = Math.Abs(flow) * 1_000_000L / link.Capacity;   // fullness, millionths
            long squared = ppm * ppm / 1_000_000L;                    // millionths
            return squared * link.LossMmPerKmAtCapacity / 1000 * link.LengthM / 1_000_000L;
        }
    }
}
