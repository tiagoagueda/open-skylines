using System;
using System.Collections.Generic;
using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Core.Routing
{
    /// <summary>One trip to route: from a door to a door, by the ways allowed.</summary>
    public struct RouteQuery
    {
        public float FromX;
        public float FromZ;
        public float ToX;
        public float ToZ;

        /// <summary>The ways the trip may use (walking always): <c>Walk | Transit</c> for public transport, <c>Walk | Car</c> for driving and parking, <c>All</c> for park-and-ride too.</summary>
        public RouteModes Modes;

        /// <summary>Furthest a street, bike or car node may be from the door, metres (0: <see cref="RouteSearch.DefaultAccessMetres"/>).</summary>
        public float AccessMetres;

        /// <summary>Give up beyond this many generalised seconds (0: <see cref="RouteSearch.DefaultMaxCost"/>).</summary>
        public float MaxCost;

        /// <summary>
        /// The trip sets off in its own car or on its own bike (issue #180,
        /// park-and-ride and bike-and-ride): no starts on foot or at a stop,
        /// only getting the vehicle out at the door.
        /// </summary>
        public bool VehicleStart;

        public RouteQuery(float fromX, float fromZ, float toX, float toZ, RouteModes modes)
        {
            FromX = fromX;
            FromZ = fromZ;
            ToX = toX;
            ToZ = toZ;
            Modes = modes;
            AccessMetres = 0f;
            MaxCost = 0f;
            VehicleStart = false;
        }
    }

    /// <summary>A stretch of a trip in one way of moving (consecutive edges of a kind; a ride is one line from boarding to getting off).</summary>
    public struct RouteLeg
    {
        /// <summary>What the leg is (<see cref="RouteEdgeKind.Board"/>: the wait at the stop; <see cref="RouteEdgeKind.Alight"/> never appears).</summary>
        public RouteEdgeKind Kind;
        public float Seconds;
        public float Metres;
        public float Cents;

        /// <summary>Generalised seconds of the leg (boarding penalties included).</summary>
        public float Cost;

        /// <summary>Where it starts and ends (graph nodes; -1 at the doors).</summary>
        public int FromNode;
        public int ToNode;

        /// <summary>For waits and rides: the line's <see cref="TransitLine.Id"/>, where in its round it is boarded and left, and the stops.</summary>
        public int LineId;
        public int BoardAt;
        public int AlightAt;
        public long BoardStop;
        public long AlightStop;
    }

    /// <summary>The best trip a <see cref="RouteSearch"/> found: its legs in order and their totals.</summary>
    public sealed class RouteResult
    {
        public readonly List<RouteLeg> Legs = new List<RouteLeg>();

        /// <summary>Door-to-door seconds, money (no fares) and generalised seconds (what was minimised; a single boarding carries no penalty).</summary>
        public float Seconds;
        public float Cents;
        public float GeneralisedSeconds;

        /// <summary>Seconds of the legs of a kind.</summary>
        public float SecondsOf(RouteEdgeKind kind)
        {
            float s = 0f;
            foreach (RouteLeg l in Legs) if (l.Kind == kind) s += l.Seconds;
            return s;
        }

        /// <summary>Metres of the legs of a kind.</summary>
        public float MetresOf(RouteEdgeKind kind)
        {
            float m = 0f;
            foreach (RouteLeg l in Legs) if (l.Kind == kind) m += l.Metres;
            return m;
        }

        public int Rides
        {
            get
            {
                int n = 0;
                foreach (RouteLeg l in Legs) if (l.Kind == RouteEdgeKind.Ride) n++;
                return n;
            }
        }

        public int Transfers => Math.Max(0, Rides - 1);
        public bool UsesCar => Has(RouteEdgeKind.Drive) || Has(RouteEdgeKind.Unpark);
        public bool UsesBike => Has(RouteEdgeKind.Bike) || Has(RouteEdgeKind.UnlockBike);
        public bool UsesTransit => Rides > 0;

        bool Has(RouteEdgeKind kind)
        {
            foreach (RouteLeg l in Legs) if (l.Kind == kind) return true;
            return false;
        }

        /// <summary>The trip's main way as mode choice counts it: the car if it drove (park-and-ride too), else public transport if it rode, else the bike if it cycled, else walking.</summary>
        public TripMode MainMode => UsesCar ? TripMode.Car : UsesTransit ? TripMode.PublicTransport : UsesBike ? TripMode.Bike : TripMode.Walk;

        /// <summary>
        /// The public transport part as a <see cref="Journey"/> (what riders,
        /// fares and mode choice take): its rides, waits, and the rest of the
        /// trip as access before the first wait, changes between rides and
        /// egress after the last (a drive to a park-and-ride is access).
        /// Null when the trip rides nothing.
        /// </summary>
        public Journey ToJourney()
        {
            int first = -1, last = -1;
            for (int i = 0; i < Legs.Count; i++)
            {
                if (Legs[i].Kind == RouteEdgeKind.Ride)
                {
                    if (first < 0) first = i;
                    last = i;
                }
            }

            if (first < 0)
            {
                return null;
            }

            var j = new Journey { GeneralisedSeconds = GeneralisedSeconds };
            for (int i = 0; i < Legs.Count; i++)
            {
                RouteLeg l = Legs[i];
                switch (l.Kind)
                {
                    case RouteEdgeKind.Ride:
                        j.Legs.Add(new TransitLeg(l.LineId, l.BoardAt, l.AlightAt));
                        j.BoardStops.Add(l.BoardStop);
                        j.AlightStops.Add(l.AlightStop);
                        j.InVehicleSeconds += l.Seconds;
                        j.InVehicleMetres += l.Metres;
                        break;
                    case RouteEdgeKind.Board:
                        j.WaitSeconds += l.Seconds;
                        break;
                    default:
                        if (i < first) j.AccessSeconds += l.Seconds;
                        else if (i > last) j.EgressSeconds += l.Seconds;
                        else j.TransferWalkSeconds += l.Seconds;
                        break;
                }
            }

            return j;
        }
    }

    /// <summary>
    /// The one query for a whole trip over the <see cref="RouteGraph"/>
    /// (issue #181): Dijkstra's search on generalised seconds from the origin
    /// door to the destination door, over the layers the trip may use.
    /// Starts: walking to the nearest street corners and (with public
    /// transport) straight to the stops within their reach; with a bike or a
    /// car allowed, getting it out (<see cref="RouteEdgeKind.UnlockBike"/>,
    /// <see cref="RouteEdgeKind.Unpark"/>) at the nearest bike or car nodes,
    /// the only way into those layers. Ends: walking from a street corner or
    /// a stop to the door, locking the bike at the door, or parking the car
    /// there (cars must park: the <see cref="RouteEdgeKind.Park"/> cost hook
    /// applies). Boarding is only allowed with public transport. Stops when
    /// nothing left can beat the best trip found, or at the query's cost limit.
    /// One search object per graph and thread; it reuses its arrays.
    /// Deterministic: equal costs settle by lower node index, ties between
    /// equal trips go to the lower end node, only float additions are used.
    /// </summary>
    public sealed class RouteSearch
    {
        public const float DefaultAccessMetres = 400f;
        public const int AccessNodes = 4;

        /// <summary>Three hours of generalised time.</summary>
        public const float DefaultMaxCost = 3f * 3600f;

        readonly RouteGraph m_Graph;
        readonly float[] m_Cost;
        readonly float[] m_Seconds;
        readonly float[] m_Cents;
        readonly int[] m_Pred;          // packed edge in, -1 for a start
        readonly bool[] m_Done;
        readonly List<int> m_Touched = new List<int>();
        readonly List<NodeDistance> m_Near = new List<NodeDistance>();
        readonly Dictionary<int, RouteEdge> m_Starts = new Dictionary<int, RouteEdge>();
        readonly Dictionary<int, RouteEdge> m_Ends = new Dictionary<int, RouteEdge>();

        float[] m_HeapKey = new float[64];
        int[] m_HeapNode = new int[64];
        int m_HeapCount;

        public RouteSearch(RouteGraph graph)
        {
            m_Graph = graph ?? throw new ArgumentNullException(nameof(graph));
            int n = graph.NodeCount;
            m_Cost = new float[n];
            m_Seconds = new float[n];
            m_Cents = new float[n];
            m_Pred = new int[n];
            m_Done = new bool[n];
            for (int i = 0; i < n; i++)
            {
                m_Cost[i] = float.PositiveInfinity;
            }
        }

        public RouteGraph Graph => m_Graph;

        /// <summary>Nodes settled by the last search (its work).</summary>
        public int LastSettled { get; private set; }

        /// <summary>The best trip for <paramref name="q"/> at <paramref name="costs"/>; null when none is within reach.</summary>
        public RouteResult Find(in RouteQuery q, RouteCosts costs)
        {
            costs ??= new RouteCosts();
            Clear();
            RouteModes modes = q.Modes | RouteModes.Walk;
            bool transit = (modes & RouteModes.Transit) != 0;
            float access = q.AccessMetres > 0f ? q.AccessMetres : DefaultAccessMetres;
            float limit = q.MaxCost > 0f ? q.MaxCost : DefaultMaxCost;
            float walkPerMetre = TravelSearch.WalkDetour / TravelSearch.WalkSpeed;

            // Starts: the virtual edges from the door (From = To = the node).
            if (!q.VehicleStart)
            {
                AddStarts(RouteLayer.Walk, RouteEdgeKind.Walk, q.FromX, q.FromZ, access, walkPerMetre, costs, false);
                if (transit) AddStarts(RouteLayer.Stop, RouteEdgeKind.Walk, q.FromX, q.FromZ, 0f, walkPerMetre, costs, false);
            }

            if ((modes & RouteModes.Bike) != 0) AddStarts(RouteLayer.Bike, RouteEdgeKind.UnlockBike, q.FromX, q.FromZ, access, walkPerMetre, costs, false);
            if ((modes & RouteModes.Car) != 0) AddStarts(RouteLayer.Car, RouteEdgeKind.Unpark, q.FromX, q.FromZ, access, walkPerMetre, costs, false);

            // Ends: to the door.
            AddStarts(RouteLayer.Walk, RouteEdgeKind.Walk, q.ToX, q.ToZ, access, walkPerMetre, costs, true);
            if (transit) AddStarts(RouteLayer.Stop, RouteEdgeKind.Walk, q.ToX, q.ToZ, 0f, walkPerMetre, costs, true);
            if ((modes & RouteModes.Bike) != 0) AddStarts(RouteLayer.Bike, RouteEdgeKind.LockBike, q.ToX, q.ToZ, access, walkPerMetre, costs, true);
            if ((modes & RouteModes.Car) != 0) AddStarts(RouteLayer.Car, RouteEdgeKind.Park, q.ToX, q.ToZ, access, walkPerMetre, costs, true);

            if (m_HeapCount == 0 || m_Ends.Count == 0)
            {
                return null;
            }

            int bestEnd = -1;
            float bestCost = float.PositiveInfinity, bestSeconds = 0f, bestCents = 0f;
            int settled = 0;
            while (m_HeapCount > 0)
            {
                Pop(out float cost, out int node);
                if (m_Done[node] || cost > m_Cost[node])
                {
                    continue;
                }

                if (cost >= bestCost || cost > limit)
                {
                    break;
                }

                m_Done[node] = true;
                settled++;
                if (m_Ends.TryGetValue(node, out RouteEdge end))
                {
                    float c = cost + costs.Cost(end, m_Graph, out float s, out float cents);
                    if (c < bestCost || (c == bestCost && node < bestEnd))
                    {
                        bestCost = c;
                        bestEnd = node;
                        bestSeconds = m_Seconds[node] + s;
                        bestCents = m_Cents[node] + cents;
                    }
                }

                m_Graph.EdgesFrom(node, out int start, out int stop);
                for (int e = start; e < stop; e++)
                {
                    ref readonly RouteEdge edge = ref m_Graph.Edge(e);
                    int to = edge.To;
                    if (m_Done[to] || (edge.Kind == RouteEdgeKind.Board && !transit))
                    {
                        continue;
                    }

                    float c = cost + costs.Cost(edge, m_Graph, out float s, out float cents);
                    if (c < m_Cost[to] && c <= limit)
                    {
                        Touch(to);
                        m_Cost[to] = c;
                        m_Seconds[to] = m_Seconds[node] + s;
                        m_Cents[to] = m_Cents[node] + cents;
                        m_Pred[to] = e;
                        Push(c, to);
                    }
                }
            }

            m_HeapCount = 0;
            LastSettled = settled;
            return bestEnd < 0 || bestCost > limit ? null : Trace(bestEnd, bestCost, bestSeconds, bestCents, costs);
        }

        void AddStarts(RouteLayer layer, RouteEdgeKind kind, float x, float z, float radius, float walkPerMetre, RouteCosts costs, bool ends)
        {
            // Stops are reached as far as their lines' reach; the rest within the radius.
            bool stops = layer == RouteLayer.Stop;
            float r = stops ? m_Graph.MaxReach : radius;
            int max = stops ? int.MaxValue : AccessNodes;
            if (m_Graph.Nearest(layer, x, z, r, max, m_Near) == 0)
            {
                return;
            }

            foreach (NodeDistance n in m_Near)
            {
                if (stops && n.Metres > m_Graph.Reach(n.Node))
                {
                    continue;
                }

                var edge = new RouteEdge(n.Node, n.Node, kind, n.Metres * walkPerMetre, n.Metres);
                if (ends)
                {
                    if (!m_Ends.TryGetValue(n.Node, out RouteEdge had) || costs.Cost(edge, m_Graph, out _, out _) < costs.Cost(had, m_Graph, out _, out _))
                    {
                        m_Ends[n.Node] = edge;
                    }

                    continue;
                }

                float c = costs.Cost(edge, m_Graph, out float s, out float cents);
                if (c < m_Cost[n.Node])
                {
                    Touch(n.Node);
                    m_Cost[n.Node] = c;
                    m_Seconds[n.Node] = s;
                    m_Cents[n.Node] = cents;
                    m_Pred[n.Node] = -1;
                    m_Starts[n.Node] = edge;
                    Push(c, n.Node);
                }
            }
        }

        RouteResult Trace(int endNode, float cost, float seconds, float cents, RouteCosts costs)
        {
            var edges = new List<RouteEdge>();
            int at = endNode;
            while (m_Pred[at] >= 0)
            {
                RouteEdge e = m_Graph.Edge(m_Pred[at]);
                edges.Add(e);
                at = e.From;
            }

            edges.Add(m_Starts[at]);
            edges.Reverse();
            edges.Add(m_Ends[endNode]);

            var r = new RouteResult { Seconds = seconds, Cents = cents };
            float total = 0f;
            bool boarded = false;
            for (int i = 0; i < edges.Count; i++)
            {
                RouteEdge e = edges[i];
                bool door = i == 0 || i == edges.Count - 1;
                float c = costs.Cost(e, m_Graph, out float s, out float money);
                if (e.Kind == RouteEdgeKind.Board && !boarded)
                {
                    // The first boarding is not a change.
                    c -= costs.TransferPenaltySeconds;
                    boarded = true;
                }

                total += c;
                if (e.Kind == RouteEdgeKind.Alight)
                {
                    // Getting off closes the ride.
                    for (int k = r.Legs.Count - 1; k >= 0; k--)
                    {
                        if (r.Legs[k].Kind == RouteEdgeKind.Ride)
                        {
                            RouteLeg ride = r.Legs[k];
                            ride.AlightAt = e.Place;
                            ride.AlightStop = m_Graph.StopKey(e.To);
                            ride.ToNode = e.To;
                            ride.Cost += c;
                            r.Legs[k] = ride;
                            break;
                        }
                    }

                    continue;
                }

                int last = r.Legs.Count - 1;
                bool merge = last >= 0 && r.Legs[last].Kind == e.Kind && e.Kind != RouteEdgeKind.Board
                    && e.Kind != RouteEdgeKind.Unpark && e.Kind != RouteEdgeKind.Park
                    && e.Kind != RouteEdgeKind.UnlockBike && e.Kind != RouteEdgeKind.LockBike
                    && (e.Kind != RouteEdgeKind.Ride || r.Legs[last].LineId == m_Graph.Lines[e.Line].Id && r.Legs[last].AlightAt < 0);
                if (merge)
                {
                    RouteLeg l = r.Legs[last];
                    l.Seconds += s;
                    l.Metres += e.Metres;
                    l.Cents += money;
                    l.Cost += c;
                    l.ToNode = door && i == edges.Count - 1 ? -1 : e.To;
                    r.Legs[last] = l;
                    continue;
                }

                var leg = new RouteLeg
                {
                    Kind = e.Kind,
                    Seconds = s,
                    Metres = e.Metres,
                    Cents = money,
                    Cost = c,
                    FromNode = i == 0 ? -1 : e.From,
                    ToNode = i == edges.Count - 1 ? -1 : e.To,
                    LineId = -1,
                    BoardAt = -1,
                    AlightAt = -1,
                };

                if (e.Kind == RouteEdgeKind.Board)
                {
                    leg.LineId = m_Graph.Lines[e.Line].Id;
                    leg.BoardAt = e.Place;
                    leg.BoardStop = m_Graph.StopKey(e.From);
                }
                else if (e.Kind == RouteEdgeKind.Ride)
                {
                    // A ride follows its boarding.
                    RouteLeg wait = r.Legs[last];
                    leg.LineId = wait.LineId;
                    leg.BoardAt = wait.BoardAt;
                    leg.BoardStop = wait.BoardStop;
                }

                r.Legs.Add(leg);
            }

            r.GeneralisedSeconds = total;
            return r;
        }

        void Clear()
        {
            foreach (int n in m_Touched)
            {
                m_Cost[n] = float.PositiveInfinity;
                m_Done[n] = false;
            }

            m_Touched.Clear();
            m_Starts.Clear();
            m_Ends.Clear();
            m_HeapCount = 0;
        }

        void Touch(int node)
        {
            if (float.IsPositiveInfinity(m_Cost[node]) && !m_Done[node])
            {
                m_Touched.Add(node);
            }
        }

        static bool Before(float ka, int na, float kb, int nb) => ka < kb || (ka == kb && na < nb);

        void Push(float key, int node)
        {
            if (m_HeapCount == m_HeapKey.Length)
            {
                Array.Resize(ref m_HeapKey, m_HeapCount * 2);
                Array.Resize(ref m_HeapNode, m_HeapCount * 2);
            }

            int i = m_HeapCount++;
            while (i > 0)
            {
                int parent = (i - 1) >> 1;
                if (!Before(key, node, m_HeapKey[parent], m_HeapNode[parent]))
                {
                    break;
                }

                m_HeapKey[i] = m_HeapKey[parent];
                m_HeapNode[i] = m_HeapNode[parent];
                i = parent;
            }

            m_HeapKey[i] = key;
            m_HeapNode[i] = node;
        }

        void Pop(out float key, out int node)
        {
            key = m_HeapKey[0];
            node = m_HeapNode[0];
            int count = --m_HeapCount;
            if (count == 0)
            {
                return;
            }

            float lastKey = m_HeapKey[count];
            int lastNode = m_HeapNode[count];
            int i = 0;
            while (true)
            {
                int child = 2 * i + 1;
                if (child >= count)
                {
                    break;
                }

                if (child + 1 < count && Before(m_HeapKey[child + 1], m_HeapNode[child + 1], m_HeapKey[child], m_HeapNode[child]))
                {
                    child++;
                }

                if (!Before(m_HeapKey[child], m_HeapNode[child], lastKey, lastNode))
                {
                    break;
                }

                m_HeapKey[i] = m_HeapKey[child];
                m_HeapNode[i] = m_HeapNode[child];
                i = child;
            }

            m_HeapKey[i] = lastKey;
            m_HeapNode[i] = lastNode;
        }
    }
}
