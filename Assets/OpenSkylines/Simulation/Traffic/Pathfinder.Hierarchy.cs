using System;
using System.Collections.Generic;
using OpenSkylines.Core.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// The hierarchical route layer for large maps (issue #165). On a network of at
    /// least <see cref="HierarchyMinLanes"/> lanes, a vehicle trip whose ends are at
    /// least <see cref="HierarchyMinMetres"/> apart searches lanes only in the cells
    /// of its two ends (and beside its start lane) and crosses every other cell in one
    /// step, from where it enters the cell to where it leaves, at the cheapest cost
    /// inside the cell (a <see cref="RouteOverlay"/> on the lane graph, one per travel
    /// mode and speed: cells of <see cref="HierarchyCellMetres"/>, grouped four by four
    /// into <see cref="HierarchyLevels"/> levels, so the middle of a long trip crosses
    /// 8 km cells). Inside a crossed cell, congestion counts in steps
    /// (<see cref="CongestionSteps"/>, each costing about 12 % more time than the one before), so a
    /// cell's crossings last until a lane's congestion moves a whole step; otherwise
    /// costs are the plain search's, so routes cost what it finds, within about 6 % where
    /// they cross congested cells.
    /// Whether the layer is used depends only on the query, never on what was searched
    /// before, and a crossing is a pure function of today's costs, so runs stay
    /// deterministic. The layer is a cache, not saved: a cell's crossings are worked
    /// out again, the next time a route crosses it, after congestion on one of its
    /// lanes moved a step, water on a street in or beside it, or any junction
    /// control changed.
    /// Trips with banned turns or a lane filter (trams, trains, trolleybuses), vehicles
    /// of a class some turn is closed to (a turn ban for lorries, say: issue #161; a ban
    /// for every vehicle takes the turn out of the network, which the layer follows) and
    /// people on foot keep the plain search.
    /// </summary>
    public sealed partial class Pathfinder
    {
        /// <summary><see cref="m_ViaTurn"/> of a state reached across a cell in one step.</summary>
        const int ViaClique = -2;

        /// <summary>Overlays kept at once (one per travel mode and speed); the least recently used goes first.</summary>
        const int MaxOverlays = 8;

        /// <summary>
        /// The shares of their free speed congested lanes count at inside a crossed cell, fastest
        /// first: each step costs about 12 % more time than the one before, down to the lowest share.
        /// </summary>
        public static readonly IReadOnlyList<float> CongestionSteps = new[]
        {
            1f, 0.89f, 0.79f, 0.7f, 0.63f, 0.56f, 0.5f, 0.44f, 0.39f, 0.35f, 0.31f, 0.28f, 0.25f, 0.22f, LaneCongestion.MinShare,
        };

        /// <summary>Whether long trips on large networks use the hierarchical layer (tests turn it off to compare).</summary>
        public bool UseHierarchy { get; set; } = true;

        /// <summary>Lanes a network needs before the layer is used: below it the plain search is quick enough.</summary>
        public int HierarchyMinLanes { get; set; } = 6000;

        /// <summary>Straight-line metres between a trip's ends before the layer is used.</summary>
        public float HierarchyMinMetres { get; set; } = 3000f;

        /// <summary>Levels of cells (each four by four cells of the level below). Changing it drops the overlays built so far.</summary>
        public int HierarchyLevels
        {
            get => m_Levels;
            set
            {
                if (value != m_Levels)
                {
                    m_Levels = value;
                    m_Overlays.Clear();
                }
            }
        }

        /// <summary>Side of the layer's smallest cells, metres. Changing it drops the overlays built so far.</summary>
        public float HierarchyCellMetres
        {
            get => m_CellMetres;
            set
            {
                if (value != m_CellMetres)
                {
                    m_CellMetres = value;
                    m_Overlays.Clear();
                }
            }
        }

        /// <summary>Whether the last search crossed cells in one step (for tests and profiling).</summary>
        public bool LastUsedHierarchy { get; private set; }

        float m_CellMetres = RouteOverlay.DefaultCellMetres;
        int m_Levels = RouteOverlay.DefaultLevels;
        int m_LeaveLevel; // the level whose cell Expand and ExpandChanges are leaving
        readonly List<LaneOverlay> m_Overlays = new();
        RouteOverlay m_Overlay; // the overlay the search under way crosses cells with, or null
        long m_OverlayUse;
        readonly List<int> m_UnpackLanes = new();
        readonly List<int> m_UnpackTags = new();

        /// <summary>The lane graph of one travel mode at one speed, as the overlay sees it: lanes are nodes, turns and lane changes arcs.</summary>
        sealed class LaneOverlay : IRouteGraph
        {
            readonly Pathfinder m_Finder;
            public readonly TravelMode Mode;
            public readonly float Speed;

            /// <summary>For lorries, buses and coaches: lanes at their heavy-vehicle limits (#563).</summary>
            public readonly bool Heavy;
            public readonly RouteOverlay Overlay;
            public long LastUse;

            // What the cliques were worked out under.
            public uint ControlRevision;
            public uint WaterRevision;
            public int[] LaneWater;
            public int[] JunctionWater;
            public LaneCongestion Congestion;
            public uint CongestionRevision;
            public float[] Shares;

            public LaneOverlay(Pathfinder finder, TravelMode mode, float speed, bool heavy, float cellMetres, int levels)
            {
                m_Finder = finder;
                Mode = mode;
                Speed = speed;
                Heavy = heavy;
                Overlay = new RouteOverlay(this, cellMetres, levels);
            }

            public int NodeCount => m_Finder.m_Network.Lanes.Count;

            public void PositionOf(int node, out float x, out float z)
            {
                Lane lane = m_Finder.m_Network.Lanes[node];
                float3 middle = lane.Path.PointAt(lane.Length * 0.5f);
                x = middle.x;
                z = middle.z;
            }

            public void ArcsOf(int node, List<RouteArc> arcs) => m_Finder.LaneArcs(Mode, Speed, Heavy, node, arcs);
        }

        /// <summary>
        /// Arcs out of a lane for a vehicle, with the costs <see cref="Expand"/> and
        /// <see cref="ExpandChanges"/> give them: the lane's time plus the turn's, or a lane
        /// change's penalty, except that congestion counts in steps (<see cref="SteppedShare"/>).
        /// Closed ways (water) stay in the list at an infinite cost.
        /// </summary>
        void LaneArcs(TravelMode mode, float speed, bool heavy, int laneId, List<RouteArc> arcs)
        {
            Lane lane = m_Network.Lanes[laneId];
            if (!TrafficNetwork.Allows(lane, mode))
            {
                return;
            }

            bool wet = m_Network.IsWet;
            float v = LaneSpeed(lane, speed, mode, heavy); // the overlay's own, never the search's (#563)
            if (Congestion != null && FeelsCongestion(mode))
            {
                float share = Congestion.CostShareOf(laneId);
                float stepped = SteppedShare(share);
                if (stepped != share)
                {
                    v = math.max(0.1f, v * stepped / share);
                }
            }

            float exitCost = lane.Length / v;
            IReadOnlyList<int> turns = lane.TurnsAtEnd;
            for (int i = 0; i < turns.Count; i++)
            {
                int turnId = turns[i];
                Turn turn = m_Network.Turns[turnId];
                if (turn.FromLane != laneId || !turn.FromLaneEnd || !turn.ToLaneStart || !m_Network.Allows(turn, mode))
                {
                    continue;
                }

                int nextLane = turn.ToLane;
                int turnTraversable = m_Network.Lanes.Count + turnId;
                float cost = float.PositiveInfinity;
                if (!wet || !m_Network.IsFloodedFor(nextLane, mode) && !m_Network.IsFloodedFor(turnTraversable, mode))
                {
                    float turnSpeed = wet ? m_Network.SpeedLimitOf(turnTraversable, mode) : turn.SpeedLimit;
                    cost = exitCost + turn.Length / math.min(speed, turnSpeed) + Penalty(turn, false);
                }

                arcs.Add(new RouteArc(nextLane, cost, turnId));
            }

            if (!m_Network.HasLaneChanges)
            {
                return;
            }

            for (int side = 0; side < 2; side++)
            {
                int nextLane = side == 0 ? lane.LeftLane : lane.RightLane;
                if (!m_Network.MayChange(laneId, nextLane, mode))
                {
                    continue;
                }

                float cost = m_Network.WetLanes > 0 && m_Network.IsFloodedFor(nextLane, mode)
                    ? float.PositiveInfinity
                    : LaneChangePenalty + (lane.Length < ShortLaneMetres ? ShortLaneChangePenalty : 0f);
                arcs.Add(new RouteArc(nextLane, cost, -1));
            }
        }

        /// <summary>A lane's congestion share as crossed cells count it: the nearest of <see cref="CongestionSteps"/> by ratio.</summary>
        static float SteppedShare(float share)
        {
            IReadOnlyList<float> steps = CongestionSteps;
            for (int i = 0; i < steps.Count - 1; i++)
            {
                // Above the geometric middle of two steps, the higher one.
                if (share * share >= steps[i] * steps[i + 1])
                {
                    return steps[i];
                }
            }

            return steps[steps.Count - 1];
        }

        /// <summary>Picks the overlay for this search, or none (<see cref="m_Overlay"/>).</summary>
        void BeginHierarchy(TravelMode mode, float speed, Func<Lane, bool> laneOk, ICollection<int> bannedTurns,
            int startLane, float3 from, int endLane, float3 goal)
        {
            m_Overlay = null;
            LastUsedHierarchy = false;
            if (!UseHierarchy || mode == TravelMode.Walk || laneOk != null || bannedTurns != null || m_ClassCost != null || (m_Network.ClosedClasses & m_Class) != 0
                || m_Network.Lanes.Count < HierarchyMinLanes || math.distance(from.xz, goal.xz) < HierarchyMinMetres)
            {
                return;
            }

            LaneOverlay lanes = null;
            foreach (LaneOverlay o in m_Overlays)
            {
                if (o.Mode == mode && o.Speed == speed && o.Heavy == m_Heavy)
                {
                    lanes = o;
                    break;
                }
            }

            if (lanes == null)
            {
                if (m_Overlays.Count >= MaxOverlays)
                {
                    int oldest = 0;
                    for (int i = 1; i < m_Overlays.Count; i++)
                    {
                        if (m_Overlays[i].LastUse < m_Overlays[oldest].LastUse)
                        {
                            oldest = i;
                        }
                    }

                    m_Overlays.RemoveAt(oldest);
                }

                lanes = new LaneOverlay(this, mode, speed, m_Heavy, m_CellMetres, m_Levels);
                Remember(lanes);
                m_Overlays.Add(lanes);
            }
            else
            {
                Refresh(lanes);
            }

            lanes.LastUse = ++m_OverlayUse;
            m_Overlay = lanes.Overlay;
            m_Overlay.SetEnds(startLane, endLane);
            LastUsedHierarchy = m_Overlay.CellOf(1, startLane) != m_Overlay.CellOf(1, endLane);
        }

        /// <summary>Notes the costs a new overlay's cliques will be worked out under.</summary>
        void Remember(LaneOverlay o)
        {
            o.ControlRevision = m_Network.ControlRevision;
            o.WaterRevision = m_Network.WaterRevision;
            o.LaneWater = new int[m_Network.Lanes.Count];
            for (int l = 0; l < o.LaneWater.Length; l++)
            {
                o.LaneWater[l] = m_Network.WaterOn(l);
            }

            o.JunctionWater = new int[m_Network.Intersections.Count];
            for (int j = 0; j < o.JunctionWater.Length; j++)
            {
                o.JunctionWater[j] = m_Network.JunctionWaterOn(j);
            }

            o.Congestion = Congestion;
            o.CongestionRevision = Congestion?.Revision ?? 0;
            o.Shares = new float[m_Network.Lanes.Count];
            for (int l = 0; l < o.Shares.Length; l++)
            {
                o.Shares[l] = Congestion != null ? SteppedShare(Congestion.CostShareOf(l)) : 1f;
            }
        }

        /// <summary>Marks stale the cells whose arcs changed cost since the overlay last looked.</summary>
        void Refresh(LaneOverlay o)
        {
            RouteOverlay overlay = o.Overlay;
            if (o.ControlRevision != m_Network.ControlRevision)
            {
                // A junction's control or toll changed (a player's edit): rare, so every cell.
                overlay.InvalidateAll();
                o.ControlRevision = m_Network.ControlRevision;
            }

            if (o.WaterRevision != m_Network.WaterRevision)
            {
                o.WaterRevision = m_Network.WaterRevision;
                for (int l = 0; l < o.LaneWater.Length; l++)
                {
                    int water = m_Network.WaterOn(l);
                    if (water == o.LaneWater[l])
                    {
                        continue;
                    }

                    // Water on a lane slows it, and may close it to the arcs that lead into it.
                    o.LaneWater[l] = water;
                    Lane lane = m_Network.Lanes[l];
                    overlay.InvalidateNode(l);
                    overlay.InvalidateNode(lane.LeftLane);
                    overlay.InvalidateNode(lane.RightLane);
                    foreach (int t in lane.TurnsAtStart)
                    {
                        overlay.InvalidateNode(m_Network.Turns[t].FromLane);
                    }
                }

                for (int j = 0; j < o.JunctionWater.Length; j++)
                {
                    int water = m_Network.JunctionWaterOn(j);
                    if (water == o.JunctionWater[j])
                    {
                        continue;
                    }

                    o.JunctionWater[j] = water;
                    foreach (int t in m_Network.Intersections[j].Turns)
                    {
                        overlay.InvalidateNode(m_Network.Turns[t].FromLane);
                    }
                }
            }

            if (!FeelsCongestion(o.Mode))
            {
                return;
            }

            LaneCongestion congestion = Congestion;
            if (congestion != o.Congestion)
            {
                overlay.InvalidateAll();
                Remember(o);
                return;
            }

            if (congestion == null || congestion.Revision == o.CongestionRevision)
            {
                return;
            }

            // A new measure: only the cells of lanes whose cost share moved a step.
            o.CongestionRevision = congestion.Revision;
            for (int l = 0; l < o.Shares.Length; l++)
            {
                float share = SteppedShare(congestion.CostShareOf(l));
                if (share != o.Shares[l])
                {
                    o.Shares[l] = share;
                    overlay.InvalidateNode(l);
                }
            }
        }

        /// <summary>
        /// For a state in a cell neither end is in (at the highest such level), reached by
        /// entering the cell or across it: crosses the cell in one step (to each of its exits)
        /// and leaves it from here when this lane is an exit. False for every other state,
        /// which the plain search expands.
        /// </summary>
        bool CrossCell(int state, int laneId, float g, TravelMode mode, float speed, float maxSpeed, float3 goal)
        {
            int level = m_Overlay.LevelOf(laneId);
            if (level == 0)
            {
                return false;
            }

            bool across = m_ViaTurn[state] == ViaClique;
            if (!across && !m_Overlay.IsEntry(level, laneId))
            {
                return false;
            }

            int cell = m_Overlay.CellOf(level, laneId);
            if (!across)
            {
                m_Overlay.Customize(level, cell);
                int exits = m_Overlay.ExitCount(level, cell);
                for (int x = 0; x < exits; x++)
                {
                    float c = m_Overlay.CliqueCost(level, laneId, x);
                    if (float.IsPositiveInfinity(c))
                    {
                        continue;
                    }

                    int exitLane = m_Overlay.ExitOf(level, cell, x);
                    int next = exitLane * 2;
                    float cost = g + c;
                    if (m_Stamp[next] != m_Search)
                    {
                        m_Stamp[next] = m_Search;
                        m_Closed[next] = false;
                        m_Cost[next] = float.PositiveInfinity;
                    }

                    if (m_Closed[next] || cost >= m_Cost[next])
                    {
                        continue;
                    }

                    m_Cost[next] = cost;
                    m_Parent[next] = state;
                    m_ViaTurn[next] = ViaClique;
                    m_ViaForward[next] = true;
                    float h = math.distance(m_Network.Lanes[exitLane].Path.Start, goal) / maxSpeed;
                    m_Open.Push(cost + h, next, next);
                }
            }

            if (m_Overlay.IsExit(level, laneId))
            {
                m_LeaveLevel = level;
                Lane lane = m_Network.Lanes[laneId];
                Expand(state, laneId, true, g + lane.Length / LaneSpeed(lane, speed, mode), mode, speed, maxSpeed, goal, null, cell);
                ExpandChanges(state, laneId, g, mode, maxSpeed, goal, false, cell);
            }

            return true;
        }

        /// <summary>Adds, last first, the steps of the way across a cell from <paramref name="entryLane"/> to <paramref name="exitLane"/>.</summary>
        void UnpackClique(int entryLane, int exitLane, List<RouteStep> reversed)
        {
            // The step was taken at the level the search crossed the entry's cell at.
            m_Overlay.Unpack(m_Overlay.LevelOf(entryLane), entryLane, exitLane, m_UnpackLanes, m_UnpackTags);
            for (int i = m_UnpackTags.Count - 1; i >= 0; i--)
            {
                int turn = m_UnpackTags[i];
                if (turn < 0)
                {
                    continue; // a lane change: the route keeps the lane before it, as the plain search's routes do
                }

                reversed.Add(new RouteStep(m_Network.LaneTraversable(m_UnpackLanes[i + 1]), true));
                reversed.Add(new RouteStep(m_Network.TurnTraversable(turn), true));
            }
        }
    }
}
