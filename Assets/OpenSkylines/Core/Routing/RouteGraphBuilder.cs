using System;
using System.Collections.Generic;
using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Core.Routing
{
    /// <summary>How the layers of a <see cref="RouteGraph"/> are joined.</summary>
    public sealed class RouteGraphOptions
    {
        /// <summary>A stop is linked on foot to the street corners within this many metres...</summary>
        public float StopLinkMetres = 250f;

        /// <summary>...at most this many of them.</summary>
        public int StopLinks = 3;

        /// <summary>Stops this close are also joined by a straight walk (changing lines without a street between them; as <see cref="JourneyPlanner.TransferWalkMetres"/>).</summary>
        public float TransferWalkMetres = JourneyPlanner.TransferWalkMetres;

        /// <summary>A car or bike node is joined to the nearest walking node within this many metres (where the car is parked or the bike locked).</summary>
        public float DismountMetres = 150f;

        public static readonly RouteGraphOptions Default = new RouteGraphOptions();
    }

    /// <summary>
    /// Builds the <see cref="RouteGraph"/> from the networks as travel time sees
    /// them: the walking, cycling and driving <see cref="TravelGraph"/>s
    /// (<c>Simulation.Accessibility.AccessGraphBuilder</c>, from the traffic
    /// network's lanes) and the public transport lines (<see cref="TransitGraph"/>).
    /// Any of them may be null (no network: stops are then reached in a
    /// straight line from the door). The transfer points: every car and bike
    /// node has a <see cref="RouteEdgeKind.Park"/> or <see cref="RouteEdgeKind.LockBike"/>
    /// edge to the nearest walking node; every stop is linked both ways to
    /// its nearest street corners and to the stops close by; and each line
    /// has a node at every place of its round, with boarding (the wait),
    /// riding and getting-off edges. Where a two-way line turns at a terminus
    /// the arriving riders must get off (they may not ride on past the end of
    /// the direction they boarded, as <see cref="TransitLine.SegmentEnds"/>
    /// says), so that place has a separate node to leave from.
    /// </summary>
    public static class RouteGraphBuilder
    {
        /// <param name="carTollCents">
        /// Tolls (issue #176): what a car pays on arriving at each node of
        /// <paramref name="car"/> (a toll barrier or gantry), cents, by node
        /// index; null or shorter than the graph: no tolls there. Put on the
        /// driving edges' <see cref="RouteEdge.Cents"/>.
        /// </param>
        public static RouteGraph Build(TravelGraph walk, TravelGraph bike, TravelGraph car, TransitGraph lines, RouteGraphOptions options = null,
            IReadOnlyList<float> carTollCents = null)
        {
            RouteGraphOptions o = options ?? RouteGraphOptions.Default;
            var g = new RouteGraph();
            int walkBase = CopyLayer(g, walk, RouteLayer.Walk, RouteEdgeKind.Walk);
            int bikeBase = CopyLayer(g, bike, RouteLayer.Bike, RouteEdgeKind.Bike);
            int carBase = CopyLayer(g, car, RouteLayer.Car, RouteEdgeKind.Drive, carTollCents);
            var near = new List<NodeDistance>();
            float walkPerMetre = TravelSearch.WalkDetour / TravelSearch.WalkSpeed;

            // Leaving the vehicle: park the car, lock the bike, walk on from there.
            Dismount(g, bike, bikeBase, RouteEdgeKind.LockBike, o, near);
            Dismount(g, car, carBase, RouteEdgeKind.Park, o, near);

            if (lines == null)
            {
                return g;
            }

            // Stops, linked on foot to the streets and to each other.
            var stopNode = new Dictionary<long, int>();
            foreach (TransitGraph.Stop stop in lines.Stops)
            {
                int s = g.AddNode(stop.X, stop.Z, RouteLayer.Stop, stop.Key);
                stopNode[stop.Key] = s;
                if (walk == null)
                {
                    continue;
                }

                if (stop.Entrances.Count > 0)
                {
                    // An underground station (issue #203): the streets reach its stair heads, then the way down to the platform.
                    foreach (TransitGraph.StopEntrance entrance in stop.Entrances)
                    {
                        g.Nearest(RouteLayer.Walk, entrance.X, entrance.Z, o.StopLinkMetres, o.StopLinks, near);
                        foreach (NodeDistance n in near)
                        {
                            float seconds = n.Metres * walkPerMetre + entrance.InsideSeconds;
                            g.AddEdge(new RouteEdge(n.Node, s, RouteEdgeKind.Walk, seconds, n.Metres));
                            g.AddEdge(new RouteEdge(s, n.Node, RouteEdgeKind.Walk, seconds, n.Metres));
                        }
                    }

                    continue;
                }

                bool deck = !float.IsNaN(stop.Height);
                g.Nearest(RouteLayer.Walk, stop.X, stop.Z, o.StopLinkMetres, deck ? int.MaxValue : o.StopLinks, near);
                if (deck)
                {
                    // A stop on a deck or in a tunnel (issue #824) is walked to from walkways at its own level, not through the air.
                    TransitAccess.KeepAtLevel(walk, walkBase, stop.Height, o.StopLinks, near);
                }

                foreach (NodeDistance n in near)
                {
                    float seconds = n.Metres * walkPerMetre;
                    g.AddEdge(new RouteEdge(n.Node, s, RouteEdgeKind.Walk, seconds, n.Metres));
                    g.AddEdge(new RouteEdge(s, n.Node, RouteEdgeKind.Walk, seconds, n.Metres));
                }
            }

            foreach (TransitGraph.Stop stop in lines.Stops)
            {
                int s = stopNode[stop.Key];
                g.Nearest(RouteLayer.Stop, stop.X, stop.Z, o.TransferWalkMetres, int.MaxValue, near);
                foreach (NodeDistance n in near)
                {
                    if (n.Node != s)
                    {
                        g.AddEdge(new RouteEdge(s, n.Node, RouteEdgeKind.Walk, n.Metres * walkPerMetre, n.Metres));
                    }
                }
            }

            Dictionary<long, int> hubNode = HubTransfers(g, lines, stopNode);

            // Lines: a place node per stop of the round; wait, ride, get off.
            foreach (TransitGraph.Line line in lines.Lines)
            {
                int count = line.Round.Count;
                if (count < 2 || line.LegSeconds.Count < count)
                {
                    continue;
                }

                var rl = new RouteLine { Id = line.Id, Mode = line.Mode, HeadwaySeconds = Math.Max(0, line.HeadwaySeconds) };
                rl.Round.AddRange(line.Round);
                int l = g.AddLine(rl);
                float reach = TransitModes.WalkReachMetres(line.Mode);
                var arrive = new int[count];
                var depart = new int[count];
                for (int i = 0; i < count; i++)
                {
                    arrive[i] = depart[i] = -1;
                    if (!stopNode.TryGetValue(line.Round[i], out int s))
                    {
                        continue;
                    }

                    // No walking straight from a door to a stop on a deck or in a tunnel: by the streets (#824).
                    if (walk == null || float.IsNaN(lines.StopOf(line.Round[i])?.Height ?? float.NaN)) g.RaiseReach(s, reach);
                    int previous = (i - 1 + count) % count;
                    bool through = line.SegmentEnd(previous) - previous >= 2;
                    arrive[i] = g.AddNode(g.X(s), g.Z(s), RouteLayer.Line);
                    depart[i] = through ? arrive[i] : g.AddNode(g.X(s), g.Z(s), RouteLayer.Line);
                    bool hub = hubNode.TryGetValue(line.Round[i], out int transfer);
                    if (line.SegmentEnd(i) - i >= 1)
                    {
                        g.AddEdge(new RouteEdge(s, depart[i], RouteEdgeKind.Board, 0f, 0f, 0f, l, i));
                        if (hub) g.AddEdge(new RouteEdge(transfer, depart[i], RouteEdgeKind.Board, 0f, 0f, 0f, l, i));
                    }

                    // In a hub, riders get off onto its transfer node (issue #195).
                    g.AddEdge(new RouteEdge(arrive[i], hub ? transfer : s, RouteEdgeKind.Alight, 0f, 0f, 0f, l, i));
                }

                for (int i = 0; i < count; i++)
                {
                    int next = (i + 1) % count;
                    if (depart[i] >= 0 && arrive[next] >= 0 && line.SegmentEnd(i) - i >= 1)
                    {
                        float metres = i < line.LegMetres.Count ? line.LegMetres[i] : 0f;
                        g.AddEdge(new RouteEdge(depart[i], arrive[next], RouteEdgeKind.Ride, line.LegSeconds[i], metres, 0f, l));
                    }
                }
            }

            return g;
        }

        /// <summary>Copies a travel graph's nodes and edges into a layer; returns the index of its first node (-1 when null). <paramref name="arriveCents"/>: charged on each edge into a node (tolls).</summary>
        static int CopyLayer(RouteGraph g, TravelGraph from, RouteLayer layer, RouteEdgeKind kind, IReadOnlyList<float> arriveCents = null)
        {
            if (from == null)
            {
                return -1;
            }

            int first = g.NodeCount;
            for (int i = 0; i < from.NodeCount; i++)
            {
                g.AddNode(from.X(i), from.Z(i), layer);
            }

            for (int i = 0; i < from.NodeCount; i++)
            {
                from.EdgesFrom(i, out int start, out int end);
                for (int e = start; e < end; e++)
                {
                    int to = from.EdgeTo(e);
                    float dx = from.X(to) - from.X(i), dz = from.Z(to) - from.Z(i);
                    float cents = arriveCents != null && to < arriveCents.Count ? arriveCents[to] : 0f;
                    g.AddEdge(new RouteEdge(first + i, first + to, kind, from.EdgeSeconds(e), (float)Math.Sqrt(dx * dx + dz * dz), cents));
                }
            }

            return first;
        }

        /// <summary>
        /// Multimodal hubs (issue #195; <see cref="TransitHubs"/>): each stop in
        /// a hub gets a transfer node (in the <see cref="RouteLayer.Line"/>
        /// layer, so no trip starts or ends there) that riders getting off in
        /// the hub land on. From it: out to the stop (no time), to the other
        /// stops' transfer nodes of the same hub (a straight walk without the
        /// streets' detour, plus the way down to an underground platform at
        /// either end, however far apart they are), and boarding every line
        /// there, which <see cref="RouteCosts"/> charges the hub's smaller
        /// change penalty. Only riders who got off reach it, so a first
        /// boarding is never a change. Returns the transfer node by stop key.
        /// </summary>
        static Dictionary<long, int> HubTransfers(RouteGraph g, TransitGraph lines, Dictionary<long, int> stopNode)
        {
            var transfer = new Dictionary<long, int>();
            var hubs = new SortedDictionary<int, List<TransitGraph.Stop>>();
            foreach (TransitGraph.Stop stop in lines.Stops)
            {
                if (stop.Hub <= 0) continue;
                if (!hubs.TryGetValue(stop.Hub, out List<TransitGraph.Stop> list)) hubs[stop.Hub] = list = new List<TransitGraph.Stop>();
                list.Add(stop);
            }

            foreach (List<TransitGraph.Stop> members in hubs.Values)
            {
                foreach (TransitGraph.Stop stop in members)
                {
                    int t = g.AddNode(stop.X, stop.Z, RouteLayer.Line, stop.Key);
                    transfer[stop.Key] = t;
                    g.AddEdge(new RouteEdge(t, stopNode[stop.Key], RouteEdgeKind.Walk, 0f, 0f));
                }

                foreach (TransitGraph.Stop a in members)
                {
                    foreach (TransitGraph.Stop b in members)
                    {
                        if (a == b) continue;
                        float dx = a.X - b.X, dz = a.Z - b.Z;
                        float metres = (float)Math.Sqrt(dx * dx + dz * dz);
                        float seconds = metres / TravelSearch.WalkSpeed + a.InsideSeconds + b.InsideSeconds;
                        g.AddEdge(new RouteEdge(transfer[a.Key], transfer[b.Key], RouteEdgeKind.Walk, seconds, metres));
                    }
                }
            }

            return transfer;
        }

        static void Dismount(RouteGraph g, TravelGraph from, int first, RouteEdgeKind kind, RouteGraphOptions o, List<NodeDistance> near)
        {
            if (from == null)
            {
                return;
            }

            float walkPerMetre = TravelSearch.WalkDetour / TravelSearch.WalkSpeed;
            for (int i = 0; i < from.NodeCount; i++)
            {
                int n = first + i;
                if (g.Nearest(RouteLayer.Walk, g.X(n), g.Z(n), o.DismountMetres, 1, near) > 0)
                {
                    g.AddEdge(new RouteEdge(n, near[0].Node, kind, near[0].Metres * walkPerMetre, near[0].Metres));
                }
            }
        }

        /// <summary>
        /// A hash of what <see cref="Build"/> reads from the lines but their
        /// headways (which <see cref="RouteNetwork"/> copies in without a rebuild).
        /// </summary>
        public static ulong ShapeFingerprint(TransitGraph lines)
        {
            if (lines == null)
            {
                return 0UL;
            }

            ulong h = 14695981039346656037UL;
            void mix(ulong v)
            {
                h ^= v;
                h *= 1099511628211UL;
            }

            foreach (TransitGraph.Stop s in lines.Stops)
            {
                mix((ulong)s.Key);
                mix((ulong)(uint)BitConverter.SingleToInt32Bits(s.X));
                mix((ulong)(uint)BitConverter.SingleToInt32Bits(s.Z));
                mix((ulong)(uint)s.Hub);
                foreach (TransitGraph.StopEntrance e in s.Entrances)
                {
                    mix((ulong)(uint)BitConverter.SingleToInt32Bits(e.X));
                    mix((ulong)(uint)BitConverter.SingleToInt32Bits(e.Z));
                    mix((ulong)(uint)BitConverter.SingleToInt32Bits(e.InsideSeconds));
                }
            }

            foreach (TransitGraph.Line l in lines.Lines)
            {
                mix((ulong)l.Id);
                mix((ulong)l.Mode);
                foreach (long k in l.Round) mix((ulong)k);
                foreach (float s in l.LegSeconds) mix((ulong)(uint)BitConverter.SingleToInt32Bits(s));
                foreach (float m in l.LegMetres) mix((ulong)(uint)BitConverter.SingleToInt32Bits(m));
                for (int i = 0; i < l.Round.Count; i++) mix((ulong)l.SegmentEnd(i));
            }

            return h;
        }
    }
}
