using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace OpenSkylines.Core.Shipping
{
    /// <summary>What kind of water a lane runs over.</summary>
    public enum WaterwayKind : byte
    {
        /// <summary>The sea, an estuary or a lake: the open-water grid.</summary>
        Open,

        /// <summary>A river from the map's water lines.</summary>
        River,

        /// <summary>A canal, from the map or dug in a game (issue #38).</summary>
        Canal,

        /// <summary>A fairway, approach or berth link added by a facility (a port, a pier, a ferry line).</summary>
        Fairway,
    }

    /// <summary>
    /// A place on the water network: a point of the open-water grid, an end of
    /// a river or canal, or a berth or link a facility attached
    /// (<see cref="WaterwayNetwork.Attach"/>). <see cref="Key"/> is the owner's
    /// own name for a node it added (0 for the map's own), so it can find it
    /// again after a load.
    /// </summary>
    public sealed class WaterwayNode
    {
        public int Id;
        public Vector2 Position;

        /// <summary>Water depth here at mean water, metres.</summary>
        public float Depth;

        /// <summary>On the open water at the map's edge: where sea lanes leave the map (issue #223).</summary>
        public bool AtEdge;

        /// <summary>Added in the game (saved with the boats), not built from the map.</summary>
        public bool Added;

        /// <summary>The adder's key, 0 for the map's own nodes.</summary>
        public long Key;

        public bool Removed;
        internal readonly List<int> Lanes = new List<int>();
    }

    /// <summary>
    /// A stretch of navigable water between two nodes, used both ways: its
    /// course, the narrowest and shallowest water along it, and its speed limit.
    /// The bridges over it are <see cref="WaterwayCrossing"/>s.
    /// </summary>
    public sealed class WaterwayLane
    {
        public int Id;
        public int A;
        public int B;
        public WaterwayKind Kind;

        /// <summary>The course from node A to node B, both ends included.</summary>
        public Vector2[] Points;

        public float Length;

        /// <summary>Navigable width, metres (the grid's spacing on open water).</summary>
        public float Width;

        /// <summary>Least depth along it at mean water, metres.</summary>
        public float Depth;

        /// <summary>Speed limit, metres a second; +∞ for none.</summary>
        public float SpeedLimit = float.PositiveInfinity;

        /// <summary>Added in the game (saved with the boats), not built from the map.</summary>
        public bool Added;

        /// <summary>The adder's key, 0 for the map's own lanes.</summary>
        public long Key;

        public bool Removed;

        /// <summary>Indices into the network's crossings that pass over this lane (worked out on demand).</summary>
        internal readonly List<int> Crossings = new List<int>();

        public int Other(int node) => node == A ? B : A;
    }

    /// <summary>
    /// Something over the water a boat passes under: a bridge's deck, as the
    /// line it makes on the water, and the headroom under it. A movable
    /// bridge (issue #39) has a gate registered under the same
    /// <see cref="Key"/> (<see cref="BoatTraffic.SetGate"/>) that lifts the
    /// headroom to the gate's <see cref="IBoatGate.OpenClearance"/> when open.
    /// </summary>
    public struct WaterwayCrossing
    {
        /// <summary>
        /// Who it belongs to: for the decks of road and rail bridges, the
        /// persistent id of the segment carrying them. Several crossings may share one.
        /// </summary>
        public long Key;

        public Vector2 A;
        public Vector2 B;

        /// <summary>Headroom above the water under it, closed, metres.</summary>
        public float Clearance;

        public WaterwayCrossing(long key, Vector2 a, Vector2 b, float clearance)
        {
            Key = key;
            A = a;
            B = b;
            Clearance = clearance;
        }
    }

    /// <summary>The sizes that decide where a boat can go.</summary>
    public struct BoatFit
    {
        /// <summary>Depth of the hull below the water, metres.</summary>
        public float Draught;

        /// <summary>Width, metres.</summary>
        public float Beam;

        /// <summary>Height above the water, metres (its air draught).</summary>
        public float AirDraught;

        /// <summary>Its own top speed, metres a second.</summary>
        public float Speed;

        public BoatFit(float draught, float beam, float airDraught, float speed)
        {
            Draught = draught;
            Beam = beam;
            AirDraught = airDraught;
            Speed = speed;
        }
    }

    /// <summary>A movable bridge on a route: where the boat meets it and which gate to ask.</summary>
    public struct RouteGate
    {
        /// <summary>Metres along the route to the crossing.</summary>
        public float Along;

        /// <summary>The crossing's key (the gate's).</summary>
        public long Key;

        /// <summary>The gate has let this boat through (it may sail under).</summary>
        public bool Granted;

        public RouteGate(float along, long key)
        {
            Along = along;
            Key = key;
            Granted = false;
        }
    }

    /// <summary>
    /// A way across the water for one boat: the course, each piece's speed
    /// limit, and the movable bridges it must ask to open, in order.
    /// </summary>
    public sealed class WaterwayRoute
    {
        public readonly List<Vector2> Points = new List<Vector2>();

        /// <summary>Speed limit of each piece (Points[i] to Points[i + 1]), metres a second.</summary>
        public readonly List<float> Limits = new List<float>();

        public readonly List<RouteGate> Gates = new List<RouteGate>();

        /// <summary>The node it ends at, or -1 when it ends off the network (at a given point).</summary>
        public int ToNode = -1;

        public float Length
        {
            get
            {
                float sum = 0f;
                for (int i = 1; i < Points.Count; i++)
                {
                    sum += Vector2.Distance(Points[i - 1], Points[i]);
                }

                return sum;
            }
        }

        /// <summary>The place <paramref name="along"/> metres along the course (clamped to its ends) and the way it runs there.</summary>
        public Vector2 PointAt(float along, out Vector2 heading)
        {
            heading = new Vector2(0f, 1f);
            if (Points.Count == 0) return Vector2.Zero;
            if (Points.Count == 1) return Points[0];
            float left = Math.Max(0f, along);
            for (int i = 1; i < Points.Count; i++)
            {
                Vector2 d = Points[i] - Points[i - 1];
                float l = d.Length();
                if (l > 1e-4f) heading = d / l;
                if (left <= l || i == Points.Count - 1)
                {
                    return l > 1e-4f ? Points[i - 1] + d * Math.Min(1f, left / l) : Points[i];
                }

                left -= l;
            }

            return Points[Points.Count - 1];
        }
    }

    /// <summary>What a gate (a movable bridge) can do for routing: how high it opens.</summary>
    public interface IBoatGates
    {
        /// <summary>Headroom when the crossings of this key are open, or NaN when nothing can open there.</summary>
        float OpenClearance(long key);
    }

    /// <summary>The tunables of the water network.</summary>
    public sealed class WaterwayRules
    {
        /// <summary>Least water a lane needs at all, metres (a small boat's draught and margin).</summary>
        public float MinDepth = 1f;

        /// <summary>Water kept under a keel: this share of the draught, at least <see cref="MinUnderKeel"/>.</summary>
        public float UnderKeelShare = 0.1f;
        public float MinUnderKeel = 0.3f;

        /// <summary>Headroom kept over a boat under a bridge, metres.</summary>
        public float AirMargin = 1f;

        /// <summary>A lane must be this many times as wide as a boat's beam.</summary>
        public float WidthPerBeam = 1.5f;

        /// <summary>Narrowest river or canal from the map that gets a lane, metres.</summary>
        public float MinRiverWidth = 8f;

        /// <summary>Speed limits on rivers and canals, metres a second (about 18 and 7 km/h).</summary>
        public float RiverSpeed = 5f;
        public float CanalSpeed = 2f;

        /// <summary>The open-water grid: about this many points along the longer side, no closer than <see cref="MinGrid"/> and no further than <see cref="MaxGrid"/> metres.</summary>
        public int GridCells = 200;
        public float MinGrid = 100f;
        public float MaxGrid = 1000f;

        /// <summary>A river end joins the open water or another river's end this far away at most, in grid spacings.</summary>
        public float JoinReach = 1.5f;

        /// <summary>Time a route counts for each movable bridge that must open, seconds.</summary>
        public float GatePenalty = 300f;

        public static WaterwayRules Default() => new WaterwayRules();

        /// <summary>Depth a boat of this draught needs.</summary>
        public float DepthFor(float draught) => draught + Math.Max(MinUnderKeel, draught * UnderKeelShare);
    }

    /// <summary>
    /// The water network boats sail on (issue #214): a coarse grid over the
    /// open water (the sea, estuaries, lakes) joined to the map's rivers and
    /// canals, plus the fairways and berths facilities attach, and the bridges
    /// over it all. Routing finds the quickest way for a boat of a given
    /// draught, beam and air draught, asking movable bridges to open where it
    /// does not fit under them closed.
    ///
    /// <para>The map's part is built from the map (<see cref="WaterwayBuilder"/>)
    /// and never saved; what is added in a game (<see cref="AddNode"/>,
    /// <see cref="AddLane"/>, <see cref="Attach"/>) is saved by
    /// <see cref="WriteAdded"/>. Crossings follow the bridges and are never
    /// saved. Same inputs, same network, same routes.</para>
    /// </summary>
    public sealed class WaterwayNetwork
    {
        public const int FormatVersion = 1;

        readonly List<WaterwayNode> m_Nodes = new List<WaterwayNode>();
        readonly List<WaterwayLane> m_Lanes = new List<WaterwayLane>();
        readonly List<WaterwayCrossing> m_Crossings = new List<WaterwayCrossing>();
        bool m_CrossingsDirty = true;

        public readonly WaterwayRules Rules;

        /// <summary>The open-water depth grid the network was built on, for straightening courses (null when built by hand).</summary>
        public DepthGrid Grid;

        /// <summary>Counts every change; routes made before a change may be stale.</summary>
        public uint Revision { get; private set; }

        public WaterwayNetwork(WaterwayRules rules = null)
        {
            Rules = rules ?? WaterwayRules.Default();
        }

        public IReadOnlyList<WaterwayNode> Nodes => m_Nodes;
        public IReadOnlyList<WaterwayLane> Lanes => m_Lanes;
        public IReadOnlyList<WaterwayCrossing> Crossings => m_Crossings;

        public WaterwayNode Node(int id) => id >= 0 && id < m_Nodes.Count && !m_Nodes[id].Removed ? m_Nodes[id] : null;
        public WaterwayLane Lane(int id) => id >= 0 && id < m_Lanes.Count && !m_Lanes[id].Removed ? m_Lanes[id] : null;

        // ------------------------------------------------------------------ building

        /// <summary>Adds a node; <paramref name="key"/> non-zero marks it as added in the game (saved).</summary>
        public int AddNode(Vector2 position, float depth, long key = 0, bool atEdge = false)
        {
            var n = new WaterwayNode { Id = m_Nodes.Count, Position = position, Depth = depth, AtEdge = atEdge, Key = key, Added = key != 0 };
            m_Nodes.Add(n);
            Revision++;
            return n.Id;
        }

        /// <summary>
        /// Adds a lane between two nodes, straight or along <paramref name="via"/>
        /// (points between the ends); <paramref name="key"/> non-zero marks it as
        /// added in the game (saved). Returns its id, or -1 if a node is missing.
        /// </summary>
        public int AddLane(int a, int b, WaterwayKind kind, float width, float depth, float speedLimit = float.PositiveInfinity, IReadOnlyList<Vector2> via = null, long key = 0)
        {
            WaterwayNode na = Node(a), nb = Node(b);
            if (na == null || nb == null || a == b)
            {
                return -1;
            }

            var points = new Vector2[(via?.Count ?? 0) + 2];
            points[0] = na.Position;
            for (int i = 0; i < (via?.Count ?? 0); i++)
            {
                points[i + 1] = via[i];
            }

            points[points.Length - 1] = nb.Position;
            float length = 0f;
            for (int i = 1; i < points.Length; i++)
            {
                length += Vector2.Distance(points[i - 1], points[i]);
            }

            var lane = new WaterwayLane
            {
                Id = m_Lanes.Count, A = a, B = b, Kind = kind, Points = points, Length = length,
                Width = width, Depth = depth, SpeedLimit = speedLimit > 0f ? speedLimit : float.PositiveInfinity,
                Key = key, Added = key != 0,
            };
            m_Lanes.Add(lane);
            na.Lanes.Add(lane.Id);
            nb.Lanes.Add(lane.Id);
            m_CrossingsDirty = true;
            Revision++;
            return lane.Id;
        }

        /// <summary>Takes a lane out (its id is not reused).</summary>
        public bool RemoveLane(int id)
        {
            WaterwayLane lane = Lane(id);
            if (lane == null)
            {
                return false;
            }

            lane.Removed = true;
            m_Nodes[lane.A].Lanes.Remove(id);
            m_Nodes[lane.B].Lanes.Remove(id);
            Revision++;
            return true;
        }

        /// <summary>Takes a node and its lanes out (its id is not reused).</summary>
        public bool RemoveNode(int id)
        {
            WaterwayNode node = Node(id);
            if (node == null)
            {
                return false;
            }

            foreach (int lane in node.Lanes.ToArray())
            {
                RemoveLane(lane);
            }

            node.Removed = true;
            Revision++;
            return true;
        }

        /// <summary>Takes out every node and lane added under a key (a facility demolished).</summary>
        public int RemoveAdded(long key)
        {
            int removed = 0;
            foreach (WaterwayLane lane in m_Lanes)
            {
                if (!lane.Removed && lane.Added && lane.Key == key && RemoveLane(lane.Id)) removed++;
            }

            foreach (WaterwayNode node in m_Nodes)
            {
                if (!node.Removed && node.Added && node.Key == key && RemoveNode(node.Id)) removed++;
            }

            return removed;
        }

        /// <summary>The first live node added under a key, or -1.</summary>
        public int FindNode(long key)
        {
            foreach (WaterwayNode n in m_Nodes)
            {
                if (!n.Removed && n.Key == key && key != 0) return n.Id;
            }

            return -1;
        }

        /// <summary>
        /// Puts a place (a berth, a pier head, the end of a ferry line) on the
        /// network: a node there of the given depth, joined by fairways to the
        /// <paramref name="links"/> nearest nodes within <paramref name="reach"/>
        /// metres the water between allows (by the grid, when there is one).
        /// Saved under <paramref name="key"/> (non-zero). Returns the node, or -1
        /// when nothing is in reach.
        /// </summary>
        public int Attach(Vector2 position, float depth, long key, float reach, int links = 2, float width = 0f)
        {
            if (key == 0)
            {
                throw new ArgumentException("Attached nodes need a non-zero key.", nameof(key));
            }

            var near = new List<(float d, int id)>();
            foreach (WaterwayNode n in m_Nodes)
            {
                if (n.Removed) continue;
                float d = Vector2.Distance(n.Position, position);
                if (d <= reach && d > 0.01f) near.Add((d, n.Id));
            }

            near.Sort((x, y) => x.d != y.d ? x.d.CompareTo(y.d) : x.id.CompareTo(y.id));
            int node = -1;
            int made = 0;
            foreach ((float d, int id) in near)
            {
                if (made >= links) break;
                WaterwayNode other = m_Nodes[id];
                float least = Math.Min(depth, other.Depth);
                if (Grid != null)
                {
                    // The water between must be there; the ends themselves are the attacher's word.
                    float between = Grid.LeastDepth(position, other.Position, skipEnds: true);
                    if (!(between >= Rules.MinDepth)) continue;
                    least = Math.Min(least, between);
                }

                if (node < 0) node = AddNode(position, depth, key);
                float w = width > 0f ? width : (Grid != null ? Grid.Spacing : 50f);
                AddLane(node, id, WaterwayKind.Fairway, w, least, float.PositiveInfinity, null, key);
                made++;
            }

            return node;
        }

        // ------------------------------------------------------------------ crossings

        /// <summary>Replaces every crossing (the bridges changed).</summary>
        public void SetCrossings(IEnumerable<WaterwayCrossing> crossings)
        {
            m_Crossings.Clear();
            m_Crossings.AddRange(crossings);
            m_CrossingsDirty = true;
            Revision++;
        }

        public void AddCrossing(in WaterwayCrossing crossing)
        {
            m_Crossings.Add(crossing);
            m_CrossingsDirty = true;
            Revision++;
        }

        public int RemoveCrossings(long key)
        {
            int removed = m_Crossings.RemoveAll(c => c.Key == key);
            if (removed > 0)
            {
                m_CrossingsDirty = true;
                Revision++;
            }

            return removed;
        }

        /// <summary>Side of the buckets crossings are sorted into for finding the lanes under them, metres.</summary>
        const float BucketSize = 250f;

        static long Bucket(int x, int z) => ((long)x << 32) ^ (uint)z;

        void IndexCrossings()
        {
            if (!m_CrossingsDirty) return;
            m_CrossingsDirty = false;
            foreach (WaterwayLane lane in m_Lanes) lane.Crossings.Clear();
            if (m_Crossings.Count == 0) return;

            // Each crossing into the buckets its box touches, then each lane looks only in the buckets its box touches.
            var buckets = new Dictionary<long, List<int>>();
            for (int c = 0; c < m_Crossings.Count; c++)
            {
                WaterwayCrossing x = m_Crossings[c];
                Vector2 lo = Vector2.Min(x.A, x.B), hi = Vector2.Max(x.A, x.B);
                for (int bx = (int)Math.Floor(lo.X / BucketSize); bx <= (int)Math.Floor(hi.X / BucketSize); bx++)
                {
                    for (int bz = (int)Math.Floor(lo.Y / BucketSize); bz <= (int)Math.Floor(hi.Y / BucketSize); bz++)
                    {
                        if (!buckets.TryGetValue(Bucket(bx, bz), out List<int> list)) buckets[Bucket(bx, bz)] = list = new List<int>();
                        list.Add(c);
                    }
                }
            }

            var seen = new HashSet<int>();
            foreach (WaterwayLane lane in m_Lanes)
            {
                if (lane.Removed) continue;
                Vector2 lo = lane.Points[0], hi = lane.Points[0];
                foreach (Vector2 p in lane.Points)
                {
                    lo = Vector2.Min(lo, p);
                    hi = Vector2.Max(hi, p);
                }

                seen.Clear();
                for (int bx = (int)Math.Floor(lo.X / BucketSize); bx <= (int)Math.Floor(hi.X / BucketSize); bx++)
                {
                    for (int bz = (int)Math.Floor(lo.Y / BucketSize); bz <= (int)Math.Floor(hi.Y / BucketSize); bz++)
                    {
                        if (!buckets.TryGetValue(Bucket(bx, bz), out List<int> list)) continue;
                        foreach (int c in list)
                        {
                            if (seen.Add(c) && CrossAlong(lane.Points, m_Crossings[c], out _)) lane.Crossings.Add(c);
                        }
                    }
                }

                lane.Crossings.Sort();
            }
        }

        /// <summary>The crossings over a lane (indices into <see cref="Crossings"/>).</summary>
        public IReadOnlyList<int> CrossingsOver(int lane)
        {
            IndexCrossings();
            return Lane(lane)?.Crossings ?? (IReadOnlyList<int>)Array.Empty<int>();
        }

        /// <summary>Whether a course passes a crossing's line, and how far along it first does.</summary>
        public static bool CrossAlong(IReadOnlyList<Vector2> points, in WaterwayCrossing c, out float along)
        {
            along = 0f;
            for (int i = 1; i < points.Count; i++)
            {
                if (SegmentHit(points[i - 1], points[i], c.A, c.B, out float t))
                {
                    along += t * Vector2.Distance(points[i - 1], points[i]);
                    return true;
                }

                along += Vector2.Distance(points[i - 1], points[i]);
            }

            return false;
        }

        static float Cross(Vector2 u, Vector2 v) => u.X * v.Y - u.Y * v.X;

        /// <summary>Whether segment p-q meets segment a-b, and where along p-q (0..1).</summary>
        public static bool SegmentHit(Vector2 p, Vector2 q, Vector2 a, Vector2 b, out float t)
        {
            t = 0f;
            Vector2 r = q - p, s = b - a;
            float denom = Cross(r, s);
            if (Math.Abs(denom) < 1e-9f) return false;
            float tt = Cross(a - p, s) / denom;
            float u = Cross(a - p, r) / denom;
            if (tt < 0f || tt > 1f || u < 0f || u > 1f) return false;
            t = tt;
            return true;
        }

        // ------------------------------------------------------------------ fitting

        /// <summary>Whether a boat fits a lane's water (depth and width), bridges aside.</summary>
        public bool FitsWater(WaterwayLane lane, in BoatFit fit) =>
            lane.Depth >= Rules.DepthFor(fit.Draught) && lane.Width >= fit.Beam * Rules.WidthPerBeam;

        /// <summary>
        /// Whether a boat passes a crossing: 0 under it closed, 1 only if it opens
        /// (a gate that opens high enough), -1 not at all.
        /// </summary>
        public int Passes(in WaterwayCrossing c, in BoatFit fit, IBoatGates gates)
        {
            float need = fit.AirDraught + Rules.AirMargin;
            if (c.Clearance >= need) return 0;
            float open = gates?.OpenClearance(c.Key) ?? float.NaN;
            return !float.IsNaN(open) && open >= need ? 1 : -1;
        }

        // ------------------------------------------------------------------ routing

        /// <summary>The nearest live node a boat of this draught can float at, or -1.</summary>
        public int NearestNode(Vector2 p, float draught = 0f, float maxDistance = float.PositiveInfinity)
        {
            float need = Rules.DepthFor(draught);
            int best = -1;
            float bestD = maxDistance;
            foreach (WaterwayNode n in m_Nodes)
            {
                if (n.Removed || n.Lanes.Count == 0 || n.Depth < need) continue;
                float d = Vector2.Distance(n.Position, p);
                if (d < bestD || (d == bestD && best >= 0 && n.Id < best))
                {
                    bestD = d;
                    best = n.Id;
                }
            }

            return best;
        }

        /// <summary>The live open-water nodes at the map's edge (sea lanes out, issue #223), in id order.</summary>
        public List<int> EdgeNodes()
        {
            var list = new List<int>();
            foreach (WaterwayNode n in m_Nodes)
            {
                if (!n.Removed && n.AtEdge && n.Lanes.Count > 0) list.Add(n.Id);
            }

            return list;
        }

        /// <summary>
        /// The quickest route between two nodes for a boat, or null when there is
        /// none: lanes too shallow or narrow for it are left out, and bridges it
        /// does not fit under, unless they open for it (then counted as
        /// <see cref="WaterwayRules.GatePenalty"/> more). Ties go to the lower
        /// node id, so the same network always gives the same route.
        /// </summary>
        public WaterwayRoute FindRoute(int from, int to, in BoatFit fit, IBoatGates gates = null)
        {
            WaterwayRoute route = RawRoute(from, to, fit, gates, out List<bool> open);
            if (route == null)
            {
                return null;
            }

            Straighten(route, open, fit);
            AddGates(route, fit, gates);
            return route;
        }

        /// <summary>The lanes' courses laid end to end, and whether each point may be straightened past.</summary>
        WaterwayRoute RawRoute(int from, int to, in BoatFit fit, IBoatGates gates, out List<bool> open)
        {
            open = null;
            if (Node(from) == null || Node(to) == null)
            {
                return null;
            }

            IndexCrossings();
            float speed = fit.Speed > 0f ? fit.Speed : 5f;
            int n = m_Nodes.Count;
            var cost = new float[n];
            var via = new int[n];
            var closed = new bool[n];
            for (int i = 0; i < n; i++)
            {
                cost[i] = float.PositiveInfinity;
                via[i] = -1;
            }

            Vector2 goal = m_Nodes[to].Position;
            var heap = new MinHeap();
            cost[from] = 0f;
            heap.Push(Vector2.Distance(m_Nodes[from].Position, goal) / speed, from);
            BoatFit f = fit;
            while (heap.Count > 0)
            {
                int u = heap.Pop();
                if (closed[u]) continue;
                closed[u] = true;
                if (u == to) break;
                foreach (int laneId in m_Nodes[u].Lanes)
                {
                    WaterwayLane lane = m_Lanes[laneId];
                    int v = lane.Other(u);
                    if (closed[v] || m_Nodes[v].Removed || !FitsWater(lane, f)) continue;
                    float extra = 0f;
                    bool blocked = false;
                    foreach (int c in lane.Crossings)
                    {
                        int pass = Passes(m_Crossings[c], f, gates);
                        if (pass < 0) { blocked = true; break; }
                        if (pass > 0) extra += Rules.GatePenalty;
                    }

                    if (blocked) continue;
                    float c2 = cost[u] + lane.Length / Math.Min(speed, lane.SpeedLimit) + extra;
                    if (c2 < cost[v])
                    {
                        cost[v] = c2;
                        via[v] = laneId;
                        heap.Push(c2 + Vector2.Distance(m_Nodes[v].Position, goal) / speed, v);
                    }
                }
            }

            if (from != to && via[to] < 0)
            {
                return null;
            }

            // Walk back, then lay the lanes' courses out in order.
            var lanes = new List<(int lane, bool forward)>();
            for (int at = to; at != from;)
            {
                WaterwayLane lane = m_Lanes[via[at]];
                lanes.Add((lane.Id, lane.B == at));
                at = lane.Other(at);
            }

            lanes.Reverse();
            var route = new WaterwayRoute { ToNode = to };
            open = new List<bool>(); // whether each point is a free open-water point (may be straightened past)
            route.Points.Add(m_Nodes[from].Position);
            open.Add(true);
            foreach ((int laneId, bool forward) in lanes)
            {
                WaterwayLane lane = m_Lanes[laneId];
                float limit = lane.SpeedLimit;
                int count = lane.Points.Length;
                for (int k = 1; k < count; k++)
                {
                    route.Points.Add(lane.Points[forward ? k : count - 1 - k]);
                    route.Limits.Add(limit);
                    open.Add(lane.Kind == WaterwayKind.Open && lane.Crossings.Count == 0);
                }

                if (lane.Kind != WaterwayKind.Open || lane.Crossings.Count > 0)
                {
                    // A lane's own course and anything under a bridge stays as it is.
                    open[open.Count - 1 - (count - 1)] = false;
                    open[open.Count - 1] = false;
                }
            }

            return route;
        }

        /// <summary>
        /// A route between two points: from the nearest node the boat floats at
        /// to the nearest to the destination, with straight legs at each end.
        /// Null when either end is off the network or nothing joins them.
        /// </summary>
        public WaterwayRoute FindRoute(Vector2 from, Vector2 to, in BoatFit fit, IBoatGates gates = null, float reach = float.PositiveInfinity)
        {
            int a = NearestNode(from, fit.Draught, reach);
            int b = NearestNode(to, fit.Draught, reach);
            if (a < 0 || b < 0)
            {
                return null;
            }

            WaterwayRoute route = RawRoute(a, b, fit, gates, out List<bool> open);
            if (route == null)
            {
                return null;
            }

            if (Vector2.Distance(from, route.Points[0]) > 0.5f)
            {
                route.Points.Insert(0, from);
                route.Limits.Insert(0, float.PositiveInfinity);
                open.Insert(0, false);
            }

            if (Vector2.Distance(to, route.Points[route.Points.Count - 1]) > 0.5f)
            {
                route.Points.Add(to);
                route.Limits.Add(float.PositiveInfinity);
                open.Add(false);
                route.ToNode = -1;
            }

            Straighten(route, open, fit);
            AddGates(route, fit, gates);
            return route;
        }

        /// <summary>The movable bridges along a course that must open for this boat, in order.</summary>
        public void AddGates(WaterwayRoute route, in BoatFit fit, IBoatGates gates)
        {
            var hits = new List<(float along, long key)>();
            foreach (WaterwayCrossing c in m_Crossings)
            {
                if (Passes(c, fit, gates) == 1 && CrossAlong(route.Points, c, out float along))
                {
                    hits.Add((along, c.Key));
                }
            }

            hits.Sort((x, y) => x.along != y.along ? x.along.CompareTo(y.along) : x.key.CompareTo(y.key));
            foreach ((float along, long key) in hits)
            {
                // One gate a bridge: its deck pieces share the key.
                if (route.Gates.Count > 0 && route.Gates[route.Gates.Count - 1].Key == key && along - route.Gates[route.Gates.Count - 1].Along < 200f) continue;
                route.Gates.Add(new RouteGate(along, key));
            }
        }

        /// <summary>Drops corners of the open-water grid where the water between allows a straight course.</summary>
        void Straighten(WaterwayRoute route, List<bool> open, in BoatFit fit)
        {
            if (Grid == null || route.Points.Count < 3)
            {
                return;
            }

            float need = Rules.DepthFor(fit.Draught);
            var points = new List<Vector2> { route.Points[0] };
            var limits = new List<float>();
            int i = 0;
            int last = route.Points.Count - 1;
            while (i < last)
            {
                int j = i + 1;
                // Reach as far as every point between is free open water and the straight line floats.
                while (j < last && open[j] && LineClear(route.Points[i], route.Points[j + 1], need))
                {
                    j++;
                }

                points.Add(route.Points[j]);
                float limit = float.PositiveInfinity;
                for (int k = i; k < j; k++) limit = Math.Min(limit, route.Limits[k]);
                limits.Add(limit);
                i = j;
            }

            route.Points.Clear();
            route.Points.AddRange(points);
            route.Limits.Clear();
            route.Limits.AddRange(limits);
        }

        bool LineClear(Vector2 a, Vector2 b, float need)
        {
            if (!(Grid.LeastDepth(a, b) >= need)) return false;
            foreach (WaterwayCrossing c in m_Crossings)
            {
                if (SegmentHit(a, b, c.A, c.B, out _)) return false;
            }

            return true;
        }

        // ------------------------------------------------------------------ saving

        /// <summary>Writes the nodes and lanes added in the game (not the map's own), by id.</summary>
        public void WriteAdded(BinaryWriter w)
        {
            w.Write(FormatVersion);
            var nodes = new List<WaterwayNode>();
            foreach (WaterwayNode n in m_Nodes) if (n.Added && !n.Removed) nodes.Add(n);
            w.Write(nodes.Count);
            foreach (WaterwayNode n in nodes)
            {
                w.Write(n.Key);
                w.Write(n.Position.X);
                w.Write(n.Position.Y);
                w.Write(n.Depth);
                w.Write(n.AtEdge);
            }

            var lanes = new List<WaterwayLane>();
            foreach (WaterwayLane l in m_Lanes) if (l.Added && !l.Removed) lanes.Add(l);
            w.Write(lanes.Count);
            foreach (WaterwayLane l in lanes)
            {
                // Ends by their place in the list above, or as a map node (by its position: ids of the map's own are rebuilt the same).
                WriteEnd(w, nodes, l.A);
                WriteEnd(w, nodes, l.B);
                w.Write(l.Key);
                w.Write((byte)l.Kind);
                w.Write(l.Width);
                w.Write(l.Depth);
                w.Write(l.SpeedLimit);
                w.Write(l.Points.Length - 2);
                for (int k = 1; k < l.Points.Length - 1; k++)
                {
                    w.Write(l.Points[k].X);
                    w.Write(l.Points[k].Y);
                }
            }
        }

        void WriteEnd(BinaryWriter w, List<WaterwayNode> added, int id)
        {
            int index = added.IndexOf(m_Nodes[id]);
            w.Write(index);
            if (index < 0)
            {
                w.Write(id);
            }
        }

        /// <summary>Adds back what <see cref="WriteAdded"/> wrote, onto the map's own network built afresh.</summary>
        public void ReadAdded(BinaryReader r)
        {
            int version = r.ReadInt32();
            if (version > FormatVersion)
            {
                throw new InvalidDataException($"Water network format {version} is newer than this game ({FormatVersion}).");
            }

            int nodeCount = global::OpenSkylines.Core.Saving.BoundedRead.Count(r, 21, what: "the water network's nodes");
            var ids = new int[nodeCount];
            for (int i = 0; i < nodeCount; i++)
            {
                long key = r.ReadInt64();
                var p = new Vector2(r.ReadSingle(), r.ReadSingle());
                float depth = r.ReadSingle();
                bool edge = r.ReadBoolean();
                ids[i] = AddNode(p, depth, key, edge);
            }

            int laneCount = r.ReadInt32();
            for (int i = 0; i < laneCount; i++)
            {
                int a = ReadEnd(r, ids);
                int b = ReadEnd(r, ids);
                long key = r.ReadInt64();
                var kind = (WaterwayKind)r.ReadByte();
                float width = r.ReadSingle();
                float depth = r.ReadSingle();
                float limit = r.ReadSingle();
                int via = global::OpenSkylines.Core.Saving.BoundedRead.Count(r, 8, what: "a water lane");
                var points = new Vector2[via];
                for (int k = 0; k < via; k++) points[k] = new Vector2(r.ReadSingle(), r.ReadSingle());
                AddLane(a, b, kind, width, depth, limit, points, key);
            }
        }

        static int ReadEnd(BinaryReader r, int[] ids)
        {
            int index = r.ReadInt32();
            return index >= 0 ? ids[index] : r.ReadInt32();
        }

        /// <summary>A binary heap of (priority, node), lowest first, ties to the lower node.</summary>
        sealed class MinHeap
        {
            readonly List<(float p, int n)> m_Items = new List<(float, int)>();
            public int Count => m_Items.Count;

            static bool Less((float p, int n) x, (float p, int n) y) => x.p < y.p || (x.p == y.p && x.n < y.n);

            public void Push(float priority, int node)
            {
                m_Items.Add((priority, node));
                int i = m_Items.Count - 1;
                while (i > 0)
                {
                    int parent = (i - 1) / 2;
                    if (!Less(m_Items[i], m_Items[parent])) break;
                    (m_Items[i], m_Items[parent]) = (m_Items[parent], m_Items[i]);
                    i = parent;
                }
            }

            public int Pop()
            {
                int top = m_Items[0].n;
                int last = m_Items.Count - 1;
                m_Items[0] = m_Items[last];
                m_Items.RemoveAt(last);
                int i = 0;
                while (true)
                {
                    int l = i * 2 + 1, r = l + 1, best = i;
                    if (l < m_Items.Count && Less(m_Items[l], m_Items[best])) best = l;
                    if (r < m_Items.Count && Less(m_Items[r], m_Items[best])) best = r;
                    if (best == i) break;
                    (m_Items[i], m_Items[best]) = (m_Items[best], m_Items[i]);
                    i = best;
                }

                return top;
            }
        }
    }

    /// <summary>The open water's depth sampled on the network's grid (cell centres), for straight courses.</summary>
    public sealed class DepthGrid
    {
        public readonly Vector2 Origin;
        public readonly float Spacing;
        public readonly int CountX;
        public readonly int CountZ;
        readonly float[] m_Depth;

        public DepthGrid(Vector2 origin, float spacing, int countX, int countZ, float[] depth)
        {
            Origin = origin;
            Spacing = spacing;
            CountX = countX;
            CountZ = countZ;
            m_Depth = depth;
        }

        public Vector2 Position(int i, int j) => Origin + new Vector2(i * Spacing, j * Spacing);

        /// <summary>Depth at the grid point nearest a place (0 outside).</summary>
        public float DepthAt(Vector2 p)
        {
            int i = (int)Math.Round((p.X - Origin.X) / Spacing);
            int j = (int)Math.Round((p.Y - Origin.Y) / Spacing);
            return i < 0 || j < 0 || i >= CountX || j >= CountZ ? 0f : m_Depth[j * CountX + i];
        }

        /// <summary>
        /// The least depth at points every half spacing along a line; +∞ when no
        /// point is looked at. <paramref name="skipEnds"/> leaves out the points
        /// within a spacing of either end (a quay or a river mouth the coarse
        /// grid sees as dry ground).
        /// </summary>
        public float LeastDepth(Vector2 a, Vector2 b, bool skipEnds = false)
        {
            float length = Vector2.Distance(a, b);
            int steps = Math.Max(1, (int)Math.Ceiling(length / (Spacing * 0.5f)));
            float least = float.PositiveInfinity;
            for (int s = 0; s <= steps; s++)
            {
                float along = length * s / steps;
                if (skipEnds && (along < Spacing || length - along < Spacing)) continue;
                least = Math.Min(least, DepthAt(Vector2.Lerp(a, b, s / (float)steps)));
            }

            return least;
        }
    }

    /// <summary>A river or canal of the map for <see cref="WaterwayBuilder"/>: its centre line, width and depth.</summary>
    public struct WaterwayCentreline
    {
        public Vector2[] Points;
        public float Width;
        public float Depth;
        public WaterwayKind Kind;

        public WaterwayCentreline(Vector2[] points, float width, float depth, WaterwayKind kind = WaterwayKind.River)
        {
            Points = points;
            Width = width;
            Depth = depth;
            Kind = kind;
        }
    }

    /// <summary>
    /// Builds the map's part of the water network: a grid over the open water
    /// (each point with enough depth, joined to its eight neighbours when the
    /// water between is deep enough too; points on the grid's outer ring are
    /// the map's edge), then every river and canal wide enough as a lane along
    /// its centre line, its ends joined to each other and to the open water.
    /// </summary>
    public static class WaterwayBuilder
    {
        /// <summary>Water depth at a place, metres; 0 (or NaN) where dry.</summary>
        public delegate float DepthSampler(float x, float z);

        public static WaterwayNetwork Build(Vector2 min, Vector2 max, DepthSampler depthAt, IEnumerable<WaterwayCentreline> rivers = null, WaterwayRules rules = null)
        {
            var net = new WaterwayNetwork(rules);
            WaterwayRules r = net.Rules;
            Vector2 size = max - min;
            float side = Math.Max(size.X, size.Y);
            float spacing = Math.Max(r.MinGrid, Math.Min(r.MaxGrid, side / Math.Max(2, r.GridCells)));
            int nx = Math.Max(1, (int)Math.Floor(size.X / spacing));
            int nz = Math.Max(1, (int)Math.Floor(size.Y / spacing));
            var origin = new Vector2(min.X + (size.X - (nx - 1) * spacing) * 0.5f, min.Y + (size.Y - (nz - 1) * spacing) * 0.5f);

            float Sample(Vector2 p)
            {
                float d = depthAt(p.X, p.Y);
                return float.IsNaN(d) ? 0f : Math.Max(0f, d);
            }

            var depth = new float[nx * nz];
            var ids = new int[nx * nz];
            for (int j = 0; j < nz; j++)
            {
                for (int i = 0; i < nx; i++)
                {
                    Vector2 p = origin + new Vector2(i * spacing, j * spacing);
                    float d = Sample(p);
                    depth[j * nx + i] = d;
                    ids[j * nx + i] = d >= r.MinDepth ? net.AddNode(p, d, 0, i == 0 || j == 0 || i == nx - 1 || j == nz - 1) : -1;
                }
            }

            net.Grid = new DepthGrid(origin, spacing, nx, nz, depth);

            // East, north, and both diagonals forward: each pair once, in a fixed order.
            int[] di = { 1, 0, 1, -1 };
            int[] dj = { 0, 1, 1, 1 };
            for (int j = 0; j < nz; j++)
            {
                for (int i = 0; i < nx; i++)
                {
                    int a = ids[j * nx + i];
                    if (a < 0) continue;
                    for (int k = 0; k < 4; k++)
                    {
                        int i2 = i + di[k], j2 = j + dj[k];
                        if (i2 < 0 || i2 >= nx || j2 >= nz) continue;
                        int b = ids[j2 * nx + i2];
                        if (b < 0) continue;
                        Vector2 pa = net.Nodes[a].Position, pb = net.Nodes[b].Position;
                        float mid = Sample((pa + pb) * 0.5f);
                        if (mid < r.MinDepth) continue;
                        float least = Math.Min(mid, Math.Min(depth[j * nx + i], depth[j2 * nx + i2]));
                        net.AddLane(a, b, WaterwayKind.Open, spacing, least);
                    }
                }
            }

            if (rivers != null)
            {
                AddRivers(net, rivers, spacing);
            }

            return net;
        }

        static void AddRivers(WaterwayNetwork net, IEnumerable<WaterwayCentreline> rivers, float spacing)
        {
            WaterwayRules r = net.Rules;
            int gridNodes = net.Nodes.Count;
            var ends = new List<int>();
            foreach (WaterwayCentreline line in rivers)
            {
                if (line.Points == null || line.Points.Length < 2 || line.Width < r.MinRiverWidth || line.Depth < r.MinDepth)
                {
                    continue;
                }

                Vector2 first = line.Points[0], last = line.Points[line.Points.Length - 1];
                float joinEnds = Math.Max(line.Width, 30f);
                int a = EndNode(net, ends, first, line.Depth, joinEnds);
                int b = EndNode(net, ends, last, line.Depth, joinEnds);
                if (a == b) continue;
                var via = new Vector2[line.Points.Length - 2];
                Array.Copy(line.Points, 1, via, 0, via.Length);
                float limit = line.Kind == WaterwayKind.Canal ? r.CanalSpeed : r.RiverSpeed;
                net.AddLane(a, b, line.Kind == WaterwayKind.Canal ? WaterwayKind.Canal : WaterwayKind.River, line.Width, line.Depth, limit, via);
            }

            // Each river end to the open water near it, when the water reaches.
            float reach = spacing * r.JoinReach;
            foreach (int end in ends)
            {
                WaterwayNode e = net.Nodes[end];
                int best = -1;
                float bestD = reach;
                for (int g = 0; g < gridNodes; g++)
                {
                    WaterwayNode n = net.Nodes[g];
                    float d = Vector2.Distance(n.Position, e.Position);
                    if (d < bestD || (best < 0 && d <= bestD))
                    {
                        best = g;
                        bestD = d;
                    }
                }

                if (best >= 0)
                {
                    WaterwayNode n = net.Nodes[best];
                    float between = net.Grid.LeastDepth(e.Position, n.Position, skipEnds: true);
                    if (between < r.MinDepth) continue;
                    float least = Math.Min(Math.Min(e.Depth, n.Depth), float.IsPositiveInfinity(between) ? e.Depth : between);
                    float width = 0f;
                    foreach (int l in e.Lanes) width = Math.Max(width, net.Lanes[l].Width);
                    net.AddLane(end, best, WaterwayKind.Fairway, width, least);
                }
            }
        }

        static int EndNode(WaterwayNetwork net, List<int> ends, Vector2 p, float depth, float join)
        {
            foreach (int e in ends)
            {
                WaterwayNode n = net.Nodes[e];
                if (Vector2.Distance(n.Position, p) <= join)
                {
                    n.Depth = Math.Max(n.Depth, depth);
                    return e;
                }
            }

            int id = net.AddNode(p, depth);
            ends.Add(id);
            return id;
        }
    }
}
