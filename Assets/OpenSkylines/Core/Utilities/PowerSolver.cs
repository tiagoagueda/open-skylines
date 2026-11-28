using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>What a consumer gets from the power network.</summary>
    public enum PowerService : byte
    {
        /// <summary>Not connected to any line that leads to a supply.</summary>
        NotConnected,
        /// <summary>Powered.</summary>
        On,
        /// <summary>Dark because a line or transformer on the way tripped on overload.</summary>
        Tripped,
        /// <summary>Dark because there is not enough supply, and this consumer was shed.</summary>
        Shed,
    }

    public sealed class PowerResult
    {
        /// <summary>Power on each link, watts; positive from A to B.</summary>
        public long[] LinkFlow;
        /// <summary>Links switched off by their protection because demand exceeded their capacity.</summary>
        public bool[] LinkTripped;
        public PowerService[] Consumer;
        /// <summary>Watts each source supplies.</summary>
        public long[] SourceOutput;
        /// <summary>Watts each storage source takes in to charge (issue #248); 0 for every other source.</summary>
        public long[] SourceCharge;
        public long TotalDemand;
        public long TotalServed;
        public long TotalCapacity;

        public int Count(PowerService service) => Consumer.Count(c => c == service);

        /// <summary>Load of a link as thousandths of its capacity.</summary>
        public int LoadPermille(UtilityGraph graph, int link)
        {
            long cap = graph.Links[link].Capacity;
            return cap <= 0 ? 0 : (int)Math.Min(int.MaxValue, Math.Abs(LinkFlow[link]) * 1000 / cap);
        }
    }

    /// <summary>
    /// Capacity and blackout checks for an electricity network, kept simple on
    /// purpose (no load flow, no voltages or phases): power is routed from the
    /// sources to the consumers as far as line, transformer and supply
    /// capacities allow.
    ///
    /// <list type="number">
    /// <item>Consumers with no path to a source are <see cref="PowerService.NotConnected"/>.</item>
    /// <item>When demand cannot be met because lines or transformers are too
    /// small, the overloaded ones (the saturated links of the minimum cut
    /// nearest the supply) trip, and everything that only they fed goes dark.</item>
    /// <item>When the supply itself is short, consumers are shed in a rota
    /// that changes every period (rolling blackouts), lowest priority first,
    /// until what is left fits.</item>
    /// </list>
    ///
    /// Sources are drawn on in merit order (<see cref="UtilitySource.Merit"/>,
    /// issue #247): the flow is pushed from the cheapest sources first, then
    /// the next dearer ones only for what is still wanted. Flow already sent
    /// from a source is never taken back by a later, dearer one, so a plant
    /// further up the order runs only for what the cheaper ones (and the lines
    /// from them) cannot give.
    ///
    /// Storage plants (issue #248, <see cref="PowerStorage"/>) give back at
    /// their own place in the order, like any source; once every consumer is
    /// served (and nobody is in a rota cut) they charge from what the sources
    /// cheaper than their threshold have spare (<see cref="PowerResult.SourceCharge"/>).
    /// </summary>
    public static class PowerSolver
    {
        public static PowerResult Solve(UtilityGraph graph, int rotation = 0)
        {
            int links = graph.Links.Count;
            int consumers = graph.Consumers.Count;
            var result = new PowerResult
            {
                LinkFlow = new long[links],
                LinkTripped = new bool[links],
                Consumer = new PowerService[consumers],
                SourceOutput = new long[graph.Sources.Count],
                SourceCharge = new long[graph.Sources.Count],
                TotalDemand = graph.Consumers.Sum(c => c.Demand),
                TotalCapacity = graph.Sources.Sum(s => s.Capacity),
            };

            var active = new bool[consumers];
            bool[] connected = graph.ConnectedToSupply();
            for (int i = 0; i < consumers; i++)
            {
                active[i] = connected[graph.Consumers[i].Node];
                result.Consumer[i] = active[i] ? PowerService.On : PowerService.NotConnected;
            }

            // Each round either meets demand, trips at least one link or sheds
            // at least one consumer, so it ends.
            for (int round = 0; round <= links + consumers + 1; round++)
            {
                Built b = Build(graph, active, result.LinkTripped);
                long served = Supply(graph, b);
                long wanted = 0;
                for (int i = 0; i < consumers; i++)
                {
                    if (active[i])
                    {
                        wanted += graph.Consumers[i].Demand;
                    }
                }

                if (served >= wanted)
                {
                    // Storage charges from what cheap sources have spare, never while a rota cut is on.
                    if (Array.IndexOf(result.Consumer, PowerService.Shed) < 0)
                    {
                        Charge(graph, b, result);
                    }

                    Finish(graph, b, active, result);
                    return result;
                }

                bool[] sourceSide = b.Net.ReachableFrom(b.S);
                bool[] starved = StarvedNodes(graph, b, active, sourceSide);
                var trip = new List<int>();
                for (int l = 0; l < links; l++)
                {
                    if (b.LinkArc[l] < 0)
                    {
                        continue;
                    }

                    UtilityGraphLink link = graph.Links[l];
                    bool aIn = sourceSide[b.Node[link.A]];
                    bool bIn = sourceSide[b.Node[link.B]];

                    // Crossing the cut means no capacity is left in the direction
                    // away from the supply. It is overloaded only if the area
                    // beyond it still lacks power; a line exactly at its rating
                    // feeding a fully served area stays on.
                    if (aIn != bIn && starved[aIn ? link.B : link.A])
                    {
                        trip.Add(l);
                    }
                }

                if (trip.Count > 0)
                {
                    foreach (int l in trip)
                    {
                        result.LinkTripped[l] = true;
                    }

                    bool[] stillConnected = graph.ConnectedToSupply(result.LinkTripped);
                    for (int i = 0; i < consumers; i++)
                    {
                        if (active[i] && !stillConnected[graph.Consumers[i].Node])
                        {
                            active[i] = false;
                            result.Consumer[i] = PowerService.Tripped;
                        }
                    }

                    continue;
                }

                // Supply is short: shed consumers of the starved areas in rota
                // order (any of them, not just the ones the routing happened to
                // leave short, so the blackout moves around) until it fits.
                long deficit = wanted - served;
                var candidates = new List<int>();
                for (int i = 0; i < consumers; i++)
                {
                    if (active[i] && starved[graph.Consumers[i].Node])
                    {
                        candidates.Add(i);
                    }
                }

                candidates.Sort((x, y) =>
                {
                    int p = graph.Consumers[x].Priority.CompareTo(graph.Consumers[y].Priority);
                    return p != 0 ? p : RotaKey(x, rotation).CompareTo(RotaKey(y, rotation));
                });

                foreach (int i in candidates)
                {
                    if (deficit <= 0)
                    {
                        break;
                    }

                    active[i] = false;
                    result.Consumer[i] = PowerService.Shed;
                    deficit -= graph.Consumers[i].Demand;
                }
            }

            throw new InvalidOperationException("power solver did not settle");
        }

        /// <summary>
        /// Graph nodes on the far side of the cut whose area (connected through
        /// links that are still on, without crossing back to the supply side)
        /// holds a consumer that is not fully served.
        /// </summary>
        static bool[] StarvedNodes(UtilityGraph graph, Built b, bool[] active, bool[] sourceSide)
        {
            int n = graph.Nodes.Count;
            var area = new int[n];
            for (int i = 0; i < n; i++)
            {
                area[i] = -1;
            }

            var adjacency = new List<int>[n];
            for (int l = 0; l < graph.Links.Count; l++)
            {
                if (b.LinkArc[l] < 0)
                {
                    continue;
                }

                UtilityGraphLink link = graph.Links[l];
                (adjacency[link.A] ??= new List<int>()).Add(link.B);
                (adjacency[link.B] ??= new List<int>()).Add(link.A);
            }

            int areas = 0;
            var stack = new Stack<int>();
            for (int start = 0; start < n; start++)
            {
                if (area[start] >= 0 || sourceSide[b.Node[start]])
                {
                    continue;
                }

                area[start] = areas;
                stack.Push(start);
                while (stack.Count > 0)
                {
                    int v = stack.Pop();
                    if (adjacency[v] == null)
                    {
                        continue;
                    }

                    foreach (int w in adjacency[v])
                    {
                        if (area[w] < 0 && !sourceSide[b.Node[w]])
                        {
                            area[w] = areas;
                            stack.Push(w);
                        }
                    }
                }

                areas++;
            }

            var short_ = new bool[areas];
            for (int i = 0; i < graph.Consumers.Count; i++)
            {
                int node = graph.Consumers[i].Node;
                if (active[i] && area[node] >= 0 && b.Net.Residual(b.ConsumerArc[i]) > 0)
                {
                    short_[area[node]] = true;
                }
            }

            var starved = new bool[n];
            for (int i = 0; i < n; i++)
            {
                starved[i] = area[i] >= 0 && short_[area[i]];
            }

            return starved;
        }

        /// <summary>Order of shedding within a priority: a fixed shuffle that changes with the rotation.</summary>
        static uint RotaKey(int consumer, int rotation)
        {
            uint h = (uint)consumer * 0x9E3779B1u ^ (uint)rotation * 0x85EBCA77u;
            h ^= h >> 15;
            h *= 0x2C1B3C6Du;
            h ^= h >> 12;
            return h;
        }

        struct Built
        {
            public FlowNetwork Net;
            public int S, T;
            public int[] Node;
            public int[] LinkArc;
            public int[] SourceArc;
            public int[] ConsumerArc;
        }

        static Built Build(UtilityGraph graph, bool[] active, bool[] tripped)
        {
            var net = new FlowNetwork();
            var b = new Built
            {
                Net = net,
                Node = new int[graph.Nodes.Count],
                LinkArc = new int[graph.Links.Count],
                SourceArc = new int[graph.Sources.Count],
                ConsumerArc = new int[graph.Consumers.Count],
            };

            for (int i = 0; i < graph.Nodes.Count; i++)
            {
                b.Node[i] = net.AddNode();
            }

            b.S = net.AddNode();
            b.T = net.AddNode();
            for (int i = 0; i < graph.Links.Count; i++)
            {
                UtilityGraphLink l = graph.Links[i];
                b.LinkArc[i] = tripped[i] ? -1 : net.AddArc(b.Node[l.A], b.Node[l.B], l.Capacity, l.Capacity);
            }

            // The cheapest sources now, the others in merit order by Supply.
            long first = long.MaxValue;
            foreach (UtilitySource s in graph.Sources)
            {
                first = Math.Min(first, s.Merit);
            }

            for (int i = 0; i < graph.Sources.Count; i++)
            {
                b.SourceArc[i] = graph.Sources[i].Merit == first ? net.AddArc(b.S, b.Node[graph.Sources[i].Node], graph.Sources[i].Capacity) : -1;
            }

            for (int i = 0; i < graph.Consumers.Count; i++)
            {
                b.ConsumerArc[i] = active[i] ? net.AddArc(b.Node[graph.Consumers[i].Node], b.T, graph.Consumers[i].Demand) : -1;
            }

            return b;
        }

        /// <summary>
        /// Pushes the flow from the sources already in the network, then adds
        /// the dearer ones a merit at a time, each pushing only what is still
        /// wanted. With every source of one merit this is a single max flow.
        /// </summary>
        static long Supply(UtilityGraph graph, Built b)
        {
            long served = b.Net.Augment(b.S, b.T);
            while (true)
            {
                long next = long.MaxValue;
                for (int i = 0; i < graph.Sources.Count; i++)
                {
                    if (b.SourceArc[i] < 0)
                    {
                        next = Math.Min(next, graph.Sources[i].Merit);
                    }
                }

                if (next == long.MaxValue)
                {
                    return served;
                }

                for (int i = 0; i < graph.Sources.Count; i++)
                {
                    if (b.SourceArc[i] < 0 && graph.Sources[i].Merit == next)
                    {
                        b.SourceArc[i] = b.Net.AddArc(b.S, b.Node[graph.Sources[i].Node], graph.Sources[i].Capacity);
                    }
                }

                served += b.Net.Augment(b.S, b.T);
            }
        }

        /// <summary>
        /// Charges the storage plants (issue #248, <see cref="PowerStorage"/>)
        /// once every consumer is served: each takes what the sources cheaper
        /// than its <see cref="UtilitySource.ChargeBelowMerit"/> have spare, as
        /// far as the lines allow. Dearer sources and other storage are held at
        /// what they already give, so a plant never runs to fill a battery and
        /// one battery never fills another. The pickiest storage (the lowest
        /// threshold) charges first. A storage plant that gave power at this
        /// solve does not also charge.
        /// </summary>
        static void Charge(UtilityGraph graph, Built b, PowerResult result)
        {
            int sources = graph.Sources.Count;
            var storage = new List<int>();
            for (int i = 0; i < sources; i++)
            {
                UtilitySource s = graph.Sources[i];
                if (s.Storage && s.ChargeCapacity > 0 && b.SourceArc[i] >= 0 && b.Net.Flow(b.SourceArc[i]) == 0)
                {
                    storage.Add(i);
                }
            }

            if (storage.Count == 0)
            {
                return;
            }

            storage.Sort((x, y) =>
            {
                int c = graph.Sources[x].ChargeBelowMerit.CompareTo(graph.Sources[y].ChargeBelowMerit);
                return c != 0 ? c : x.CompareTo(y);
            });

            var held = new long[sources];
            var chargeArc = new int[sources];
            int k = 0;
            while (k < storage.Count)
            {
                long below = graph.Sources[storage[k]].ChargeBelowMerit;
                for (int j = 0; j < sources; j++)
                {
                    int arc = b.SourceArc[j];
                    if (arc < 0)
                    {
                        continue;
                    }

                    bool may = !graph.Sources[j].Storage && graph.Sources[j].Merit < below;
                    if (may && held[j] > 0)
                    {
                        b.Net.AddCapacity(arc, held[j]);
                        held[j] = 0;
                    }
                    else if (!may && b.Net.Residual(arc) > 0)
                    {
                        long spare = b.Net.Residual(arc);
                        b.Net.AddCapacity(arc, -spare);
                        held[j] += spare;
                    }
                }

                for (; k < storage.Count && graph.Sources[storage[k]].ChargeBelowMerit == below; k++)
                {
                    int s = storage[k];
                    chargeArc[s] = b.Net.AddArc(b.Node[graph.Sources[s].Node], b.T, graph.Sources[s].ChargeCapacity);
                }

                b.Net.Augment(b.S, b.T);
            }

            for (int j = 0; j < sources; j++)
            {
                if (held[j] > 0)
                {
                    b.Net.AddCapacity(b.SourceArc[j], held[j]);
                }
            }

            foreach (int s in storage)
            {
                result.SourceCharge[s] = b.Net.Flow(chargeArc[s]);
            }
        }

        static void Finish(UtilityGraph graph, Built b, bool[] active, PowerResult result)
        {
            for (int i = 0; i < graph.Links.Count; i++)
            {
                result.LinkFlow[i] = b.LinkArc[i] < 0 ? 0 : b.Net.Flow(b.LinkArc[i]);
            }

            for (int i = 0; i < graph.Sources.Count; i++)
            {
                result.SourceOutput[i] = b.Net.Flow(b.SourceArc[i]);
            }

            for (int i = 0; i < graph.Consumers.Count; i++)
            {
                if (active[i])
                {
                    result.TotalServed += graph.Consumers[i].Demand;
                }
            }
        }
    }
}
