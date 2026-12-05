using System;
using System.Collections.Generic;
using OpenSquare.Core.Networks;

namespace OpenSquare.Core.Utilities
{
    /// <summary>What a link of a utility graph is.</summary>
    public enum UtilityLinkKind : byte
    {
        /// <summary>A power line or cable, or a water pipe: carries flow both ways.</summary>
        Line,
        /// <summary>A transformer between two voltage levels: carries power both ways, up to its rating.</summary>
        Transformer,
        /// <summary>A pumping station: carries water from A to B only, and raises the pressure at B.</summary>
        Pump,
    }

    /// <summary>A point of a utility network: a junction, a pole, a busbar, a pipe joint.</summary>
    public struct UtilityGraphNode
    {
        /// <summary>Ground level at the node, in millimetres above sea level.</summary>
        public long ElevationMm;

        /// <summary>Id of whatever the node stands for in the world (an entity index), for results and debugging.</summary>
        public int Tag;
    }

    public struct UtilityGraphLink
    {
        public int A;
        public int B;
        public UtilityLinkKind Kind;

        /// <summary>Most the link can carry: watts for power, millilitres per second for water.</summary>
        public long Capacity;

        public long LengthM;

        /// <summary>Water: pressure head lost per kilometre when the pipe runs at full capacity, in millimetres. Losses scale with the square of the flow.</summary>
        public long LossMmPerKmAtCapacity;

        /// <summary>Pump: water pressure at the outlet, as millimetres of head above the pump's ground level.</summary>
        public long PumpHeadMm;

        /// <summary>Water: a treatment works (a pump that also treats): raw water on its inlet side comes out drinkable (see <see cref="UtilityGraph.AddTreatment"/>).</summary>
        public bool Treats;

        public int Tag;
    }

    /// <summary>Where a utility enters the network: an outside connection, a plant, a well.</summary>
    public struct UtilitySource
    {
        public int Node;

        /// <summary>Most it can supply now: watts or millilitres per second.</summary>
        public long Capacity;

        /// <summary>Water: hydraulic head at the outlet, in millimetres above sea level.</summary>
        public long HeadMm;

        /// <summary>Water: raw water from an intake, drinkable only after a treatment works.</summary>
        public bool Raw;

        public int Tag;

        /// <summary>
        /// Power: its place in the merit order, the cost of a megawatt-hour
        /// from it in euro cents (issue #247, <see cref="PowerPlants"/>). The
        /// solver takes the cheapest first, as far as the lines allow; sources
        /// of equal merit share as the flow finds them. 0 for everything that
        /// is not dispatched (sun, wind, rivers, waste).
        /// </summary>
        public long Merit;

        /// <summary>Power: a battery or pumped-storage plant (issue #248, <see cref="PowerStorage"/>): <see cref="Capacity"/> is what it can give back now, at its <see cref="Merit"/>.</summary>
        public bool Storage;

        /// <summary>Storage: most it can take in to charge now, watts (0 when full).</summary>
        public long ChargeCapacity;

        /// <summary>Storage: it charges only from sources whose merit is below this, cents a MWh (from cheap surplus, never from dearer plants).</summary>
        public long ChargeBelowMerit;
    }

    /// <summary>A building or block that uses the utility.</summary>
    public struct UtilityConsumerPoint
    {
        public int Node;

        /// <summary>What it asks for now: watts or millilitres per second.</summary>
        public long Demand;

        /// <summary>Lower is shed first when there is not enough power. Hospitals and pumps get high values.</summary>
        public int Priority;

        /// <summary>Water: least pressure for good service at this building, in kilopascals.</summary>
        public int MinPressureKpa;

        /// <summary>Water: most pressure the pipes in the building can take, in kilopascals.</summary>
        public int MaxPressureKpa;

        public int Tag;
    }

    /// <summary>
    /// A water tank or service reservoir: it holds the pressure of the network
    /// around it at its water level, covers peaks from storage and refills from
    /// spare supply.
    /// </summary>
    public struct UtilityReservoir
    {
        public int Node;

        /// <summary>Water level when it has water, in millimetres above sea level.</summary>
        public long HeadMm;

        /// <summary>Most it can give right now, in millilitres per second (0 when empty).</summary>
        public long DrawCapacity;

        /// <summary>Most it can take right now, in millilitres per second (0 when full).</summary>
        public long FillCapacity;

        public bool HasWater;

        public int Tag;
    }

    /// <summary>
    /// One connected utility network reduced to what the solvers need: nodes,
    /// links with capacities, sources, consumers and reservoirs. Built fresh by
    /// the simulation from the world whenever the network changes, then solved
    /// every few calendar minutes with the current demand.
    /// </summary>
    public sealed class UtilityGraph
    {
        public readonly UtilityKind Kind;
        public readonly List<UtilityGraphNode> Nodes = new List<UtilityGraphNode>();
        public readonly List<UtilityGraphLink> Links = new List<UtilityGraphLink>();
        public readonly List<UtilitySource> Sources = new List<UtilitySource>();
        public readonly List<UtilityConsumerPoint> Consumers = new List<UtilityConsumerPoint>();
        public readonly List<UtilityReservoir> Reservoirs = new List<UtilityReservoir>();

        /// <summary>
        /// Capacity of a link with no limit of its own: a building's service
        /// connection, or a join inside one site. Not a pipe or cable that was laid.
        /// </summary>
        public const long Unlimited = long.MaxValue / 4;

        public UtilityGraph(UtilityKind kind)
        {
            Kind = kind;
        }

        public int AddNode(long elevationMm, int tag = -1)
        {
            Nodes.Add(new UtilityGraphNode { ElevationMm = elevationMm, Tag = tag });
            return Nodes.Count - 1;
        }

        public int AddLine(int a, int b, long capacity, long lengthM, long lossMmPerKmAtCapacity = 0, int tag = -1) =>
            AddLink(new UtilityGraphLink { A = a, B = b, Kind = UtilityLinkKind.Line, Capacity = capacity, LengthM = Math.Max(1, lengthM), LossMmPerKmAtCapacity = lossMmPerKmAtCapacity, Tag = tag });

        public int AddTransformer(int a, int b, long capacity, int tag = -1) =>
            AddLink(new UtilityGraphLink { A = a, B = b, Kind = UtilityLinkKind.Transformer, Capacity = capacity, LengthM = 1, Tag = tag });

        /// <summary>A pump from <paramref name="inlet"/> to <paramref name="outlet"/>.</summary>
        public int AddPump(int inlet, int outlet, long capacity, long headMm, int tag = -1) =>
            AddLink(new UtilityGraphLink { A = inlet, B = outlet, Kind = UtilityLinkKind.Pump, Capacity = capacity, LengthM = 1, PumpHeadMm = headMm, Tag = tag });

        /// <summary>
        /// A drinking water treatment works from <paramref name="inlet"/> (raw
        /// water) to <paramref name="outlet"/> (treated): carries water one way,
        /// up to <paramref name="capacity"/>, and holds its outlet at
        /// <paramref name="headMm"/> above its ground, like a pump (works pump
        /// their treated water into the network).
        /// </summary>
        public int AddTreatment(int inlet, int outlet, long capacity, long headMm, int tag = -1) =>
            AddLink(new UtilityGraphLink { A = inlet, B = outlet, Kind = UtilityLinkKind.Pump, Capacity = capacity, LengthM = 1, PumpHeadMm = headMm, Treats = true, Tag = tag });

        public int AddLink(UtilityGraphLink link)
        {
            CheckNode(link.A);
            CheckNode(link.B);
            Links.Add(link);
            return Links.Count - 1;
        }

        public int AddSource(int node, long capacity, long headMm = 0, int tag = -1, bool raw = false)
        {
            CheckNode(node);
            Sources.Add(new UtilitySource { Node = node, Capacity = Math.Max(0, capacity), HeadMm = headMm, Raw = raw, Tag = tag });
            return Sources.Count - 1;
        }

        /// <summary>Sets a source's place in the merit order (see <see cref="UtilitySource.Merit"/>).</summary>
        public void SetMerit(int source, long merit)
        {
            UtilitySource s = Sources[source];
            s.Merit = merit;
            Sources[source] = s;
        }

        /// <summary>
        /// Makes a power source a storage plant (issue #248, <see cref="PowerStorage"/>):
        /// it gives back up to <paramref name="dischargeCapacity"/> at
        /// <paramref name="merit"/> in the merit order, and takes up to
        /// <paramref name="chargeCapacity"/> from sources cheaper than
        /// <paramref name="chargeBelowMerit"/> once every consumer is served.
        /// </summary>
        public void SetStorage(int source, long dischargeCapacity, long chargeCapacity, long merit, long chargeBelowMerit)
        {
            UtilitySource s = Sources[source];
            s.Storage = true;
            s.Capacity = Math.Max(0, dischargeCapacity);
            s.ChargeCapacity = Math.Max(0, chargeCapacity);
            s.Merit = merit;
            s.ChargeBelowMerit = chargeBelowMerit;
            Sources[source] = s;
        }

        public int AddConsumer(int node, long demand, int priority = 0, int minPressureKpa = 0, int maxPressureKpa = int.MaxValue, int tag = -1)
        {
            CheckNode(node);
            Consumers.Add(new UtilityConsumerPoint
            {
                Node = node, Demand = Math.Max(0, demand), Priority = priority,
                MinPressureKpa = minPressureKpa, MaxPressureKpa = maxPressureKpa, Tag = tag,
            });
            return Consumers.Count - 1;
        }

        public int AddReservoir(int node, long headMm, long drawCapacity, long fillCapacity, bool hasWater, int tag = -1)
        {
            CheckNode(node);
            Reservoirs.Add(new UtilityReservoir
            {
                Node = node, HeadMm = headMm, DrawCapacity = Math.Max(0, drawCapacity),
                FillCapacity = Math.Max(0, fillCapacity), HasWater = hasWater, Tag = tag,
            });
            return Reservoirs.Count - 1;
        }

        void CheckNode(int node)
        {
            if (node < 0 || node >= Nodes.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(node), $"no node {node} in a graph of {Nodes.Count}");
            }
        }

        /// <summary>
        /// Nodes connected to at least one source (or, for water, a reservoir
        /// with water) through links that are not in <paramref name="cut"/>,
        /// ignoring capacity. Pumps only count in their own direction.
        /// </summary>
        public bool[] ConnectedToSupply(bool[] cut = null)
        {
            var adjacency = new List<int>[Nodes.Count];
            for (int i = 0; i < Links.Count; i++)
            {
                if (cut != null && cut[i])
                {
                    continue;
                }

                UtilityGraphLink l = Links[i];
                (adjacency[l.A] ??= new List<int>()).Add(l.B);
                if (l.Kind != UtilityLinkKind.Pump)
                {
                    (adjacency[l.B] ??= new List<int>()).Add(l.A);
                }
            }

            var seen = new bool[Nodes.Count];
            var stack = new Stack<int>();
            foreach (UtilitySource s in Sources)
            {
                if (s.Capacity > 0 && !seen[s.Node])
                {
                    seen[s.Node] = true;
                    stack.Push(s.Node);
                }
            }

            foreach (UtilityReservoir r in Reservoirs)
            {
                if (r.HasWater && r.DrawCapacity > 0 && !seen[r.Node])
                {
                    seen[r.Node] = true;
                    stack.Push(r.Node);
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
                    if (!seen[w])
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
