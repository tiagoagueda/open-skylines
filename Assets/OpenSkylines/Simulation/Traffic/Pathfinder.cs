using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>One piece of a route: a lane or a turn, and the way it is travelled.</summary>
    public readonly struct RouteStep
    {
        public readonly int Traversable;

        /// <summary>False only for pedestrians walking a sidewalk or crossing from its far end.</summary>
        public readonly bool Forward;

        public RouteStep(int traversable, bool forward)
        {
            Traversable = traversable;
            Forward = forward;
        }

        public override string ToString() => Forward ? Traversable.ToString() : $"{Traversable}<";
    }

    /// <summary>
    /// A path from a point on one lane to a point on another, through turns.
    /// Distances are along each step in its direction of travel.
    /// </summary>
    public sealed class Route
    {
        public readonly List<RouteStep> Steps = new();

        /// <summary>Metres already behind the agent on the first step.</summary>
        public float StartOffset;

        /// <summary>Metres along the last step where the trip ends.</summary>
        public float EndOffset;

        /// <summary>Travel time, in seconds, that the pathfinder estimated (free-flow, slowed by measured congestion for road vehicles).</summary>
        public float Seconds;
    }

    /// <summary>
    /// A* over the lane graph: states are lanes (and, for pedestrians, the way
    /// they walk along them), edges are turns (and, for cars and buses, lane changes
    /// between neighbouring lanes of a street; see <see cref="TrafficSim"/>, lane
    /// changes), costs are free-flow travel times
    /// plus small penalties for turning left, U-turns and controlled junctions.
    /// For cars, buses and bikes a lane's time is divided by the share of its free
    /// speed its traffic kept at the last measure (<see cref="Congestion"/>), so
    /// routes go round jams.
    /// Water on a street slows it, and closes it to whoever cannot wade that
    /// deep (<see cref="TrafficNetwork.IsFloodedFor"/>).
    /// Ties are broken by state number, so the same query always gives the same
    /// route. On large maps, long trips cross whole cells of the map in one step
    /// (Pathfinder.Hierarchy.cs, <see cref="RouteOverlay"/>).
    /// </summary>
    public sealed partial class Pathfinder
    {
        const float LeftTurnPenalty = 3f;
        const float UTurnPenalty = 20f;
        const float SignalPenalty = 6f;
        const float StopPenalty = 4f;
        const float GiveWayPenalty = 2f;

        /// <summary>Seconds a lane change costs a route, so routes change only when it pays.</summary>
        public const float LaneChangePenalty = 2f;

        /// <summary>Changing on a lane shorter than this costs <see cref="ShortLaneChangePenalty"/> more: there is little room to find a gap.</summary>
        const float ShortLaneMetres = 30f;
        const float ShortLaneChangePenalty = 8f;

        readonly TrafficNetwork m_Network;
        readonly float[] m_Cost;
        readonly int[] m_Parent;
        readonly int[] m_ViaTurn;
        readonly bool[] m_ViaForward;
        readonly int[] m_Stamp;
        readonly bool[] m_Closed;
        readonly MinHeap<float, int> m_Open = new();
        int m_Search;
        Func<Lane, bool> m_LaneOk;

        /// <summary>The searching vehicle's cost factor by road class (<see cref="AgentProfile.RoadClassCost"/>), or null.</summary>
        float[] m_ClassCost;

        /// <summary>The searching vehicle's class, for turns and lanes closed to some (<see cref="Turn.ClosedTo"/>, <see cref="Lane.ClosedTo"/>).</summary>
        VehicleClasses m_Class;

        public Pathfinder(TrafficNetwork network)
        {
            m_Network = network;
            int states = network.Lanes.Count * 2;
            m_Cost = new float[states];
            m_Parent = new int[states];
            m_ViaTurn = new int[states];
            m_ViaForward = new bool[states];
            m_Stamp = new int[states];
            m_Closed = new bool[states];
        }

        /// <summary>
        /// Measured lane speeds that slow road vehicles' lane costs, or null for free-flow
        /// costs. Set by the traffic simulation, which measures it at fixed ticks.
        /// </summary>
        public LaneCongestion Congestion { get; set; }

        /// <summary>
        /// When true, routes make no lane change on the lane they start on (a vehicle that
        /// waited at the line for a gap it never got looks for a way from the lane it is on).
        /// Set around one search, then cleared.
        /// </summary>
        public bool StayOnStartLane { get; set; }

        /// <summary>Number of lane states the last search settled, for tests and profiling.</summary>
        public int LastSettled { get; private set; }

        /// <summary>
        /// The quickest route for <paramref name="mode"/> from <paramref name="startDist"/>
        /// metres along <paramref name="startLane"/> to <paramref name="endDist"/> metres
        /// along <paramref name="endLane"/> (both from the lane's start), or null.
        /// <paramref name="laneOk"/>, when given, narrows the lanes it may use
        /// further: under the wire, track of the right gauge, slopes it climbs.
        /// <paramref name="vehicle"/> is the kind of vehicle, for turns banned to some
        /// (<see cref="Turn.ClosedTo"/>, issue #161) and lanes they keep out of (<see cref="Lane.ClosedTo"/>,
        /// issue #166: never entered by a turn or a lane change); none for the mode's usual one (a lorry
        /// drives as a car: pass <see cref="VehicleClasses.Lorry"/>, <see cref="AgentProfile.ClassFor"/>).
        /// <paramref name="classCost"/>, when given, makes a second on a road of each class count
        /// that many (each at least 1; <see cref="AgentProfile.RoadClassCost"/>, coaches keeping to
        /// motorways and main roads, issue #431); the route's <see cref="Route.Seconds"/> stay the real ones.
        /// </summary>
        public Route Find(TravelMode mode, float speed, int startLane, float startDist, int endLane, float endDist,
            ICollection<int> bannedTurns = null, Func<Lane, bool> laneOk = null, VehicleClasses vehicle = VehicleClasses.None,
            float[] classCost = null)
        {
            m_ClassCost = classCost;
            try
            {
                Route found = FindRoute(mode, speed, startLane, startDist, endLane, endDist, bannedTurns, laneOk, vehicle);
                if (found != null && classCost != null)
                {
                    // Chosen by the weighted costs; its seconds are the real ones.
                    m_ClassCost = null;
                    found.Seconds = DrySecondsAhead(mode, speed, found, 0, found.StartOffset, vehicle);
                }

                if (found != null)
                {
                    found.Seconds /= WeatherShareOf(mode); // in today's weather (#563); the way chosen is the same
                }

                return found;
            }
            finally
            {
                m_ClassCost = null;
            }
        }

        Route FindRoute(TravelMode mode, float speed, int startLane, float startDist, int endLane, float endDist,
            ICollection<int> bannedTurns, Func<Lane, bool> laneOk, VehicleClasses vehicle)
        {
            Lane start = m_Network.Lanes[startLane];
            Lane end = m_Network.Lanes[endLane];
            if (!TrafficNetwork.Allows(start, mode) || !TrafficNetwork.Allows(end, mode))
            {
                return null;
            }

            if (laneOk != null && (!laneOk(start) || !laneOk(end)))
            {
                return null;
            }

            m_LaneOk = laneOk;
            m_Class = TrafficNetwork.ClassOf(mode, vehicle);
            m_Heavy = IsHeavy(m_Class);

            m_Search++;
            m_Open.Clear();
            LastSettled = 0;
            bool walking = mode == TravelMode.Walk;
            float maxSpeed = walking ? speed : math.min(speed, m_Network.MaxSpeed);
            float3 goal = end.Path.PointAt(endDist);
            BeginHierarchy(mode, speed, laneOk, bannedTurns, startLane, start.Path.PointAt(startDist), endLane, goal);

            float best = float.PositiveInfinity;
            int bestState = -1;
            bool bestDirect = false;
            bool bestDirectForward = true;

            for (int d = 0; d < (walking ? 2 : 1); d++)
            {
                bool forward = d == 0;
                float v = LaneSpeed(start, speed, mode);
                float offset = forward ? startDist : start.Length - startDist;
                if (startLane == endLane)
                {
                    float endOffset = forward ? endDist : end.Length - endDist;
                    if (endOffset >= offset && (endOffset - offset) / v < best)
                    {
                        best = (endOffset - offset) / v;
                        bestDirect = true;
                        bestDirectForward = forward;
                    }
                }

                Expand(-1 - d, startLane, forward, (start.Length - offset) / v, mode, speed, maxSpeed, goal, bannedTurns);
                if (!walking)
                {
                    // Lane changes on the start lane, as if the vehicle had entered there (it is already offset along).
                    ExpandChanges(-1 - d, startLane, -offset / v, mode, maxSpeed, goal, true);
                }
            }

            while (m_Open.Count > 0)
            {
                int state = m_Open.Pop(out float f);
                if (f >= best)
                {
                    break;
                }

                if (m_Closed[state] && m_Stamp[state] == m_Search)
                {
                    continue;
                }

                m_Closed[state] = true;
                LastSettled++;
                int laneId = state >> 1;
                // Vehicles only go forward; their odd states are lanes reached by changing lanes from the start lane.
                bool forward = !walking || (state & 1) == 0;
                bool startSegment = !walking && (state & 1) == 1;
                Lane lane = m_Network.Lanes[laneId];
                float v = LaneSpeed(lane, speed, mode);
                float g = m_Cost[state];
                if (laneId == endLane)
                {
                    float endOffset = forward ? endDist : lane.Length - endDist;
                    float candidate = g + endOffset / v;
                    // Beside the start, the destination must still be ahead.
                    bool ahead = !startSegment || endOffset >= startDist * lane.Length / math.max(start.Length, 0.01f);
                    if (ahead && candidate < best)
                    {
                        best = candidate;
                        bestState = state;
                        bestDirect = false;
                    }
                }

                if (m_Overlay != null && !startSegment && CrossCell(state, laneId, g, mode, speed, maxSpeed, goal))
                {
                    continue;
                }

                Expand(state, laneId, forward, g + lane.Length / v, mode, speed, maxSpeed, goal, bannedTurns);
                if (!walking)
                {
                    ExpandChanges(state, laneId, g, mode, maxSpeed, goal, startSegment);
                }
            }

            if (float.IsPositiveInfinity(best))
            {
                return null;
            }

            var route = new Route { Seconds = best };
            if (bestDirect)
            {
                route.Steps.Add(new RouteStep(m_Network.LaneTraversable(startLane), bestDirectForward));
            }
            else
            {
                var reversed = new List<RouteStep>();
                int s = bestState;
                while (true)
                {
                    int parent = m_Parent[s];
                    if (m_ViaTurn[s] == ViaClique)
                    {
                        // Across a cell in one step: the overlay gives back the lanes and turns.
                        UnpackClique(parent >> 1, s >> 1, reversed);
                        s = parent;
                        continue;
                    }

                    if (m_ViaTurn[s] < 0)
                    {
                        // A lane change: the route keeps the lane the vehicle came onto this street by,
                        // and the vehicle changes to the lane of its next turn on the way (TrafficSim.LaneChanges).
                        if (parent < 0)
                        {
                            reversed.Add(new RouteStep(m_Network.LaneTraversable(startLane), parent == -1));
                            break;
                        }

                        s = parent;
                        continue;
                    }

                    reversed.Add(new RouteStep(m_Network.LaneTraversable(s >> 1), walking ? (s & 1) == 0 : true));
                    reversed.Add(new RouteStep(m_Network.TurnTraversable(m_ViaTurn[s]), m_ViaForward[s]));
                    if (parent < 0)
                    {
                        reversed.Add(new RouteStep(m_Network.LaneTraversable(startLane), parent == -1));
                        break;
                    }

                    s = parent;
                }

                reversed.Reverse();
                route.Steps.AddRange(reversed);
            }

            RouteStep first = route.Steps[0];
            route.StartOffset = first.Forward ? startDist : start.Length - startDist;
            RouteStep last = route.Steps[route.Steps.Count - 1];
            route.EndOffset = last.Forward ? endDist : end.Length - endDist;
            return route;
        }

        void Expand(int fromState, int laneId, bool forward, float exitCost, TravelMode mode, float speed, float maxSpeed,
            float3 goal, ICollection<int> bannedTurns, int leaveCell = -1)
        {
            Lane lane = m_Network.Lanes[laneId];
            bool walking = mode == TravelMode.Walk;
            bool wet = m_Network.IsWet;
            IReadOnlyList<int> turns = forward ? lane.TurnsAtEnd : lane.TurnsAtStart;
            for (int i = 0; i < turns.Count; i++)
            {
                int turnId = turns[i];
                Turn turn = m_Network.Turns[turnId];
                if (bannedTurns != null && bannedTurns.Contains(turnId) || !m_Network.Allows(turn, mode, m_Class))
                {
                    continue;
                }

                int nextLane;
                bool nextForward;
                bool turnForward;
                if (turn.FromLane == laneId && turn.FromLaneEnd == forward)
                {
                    turnForward = true;
                    nextLane = turn.ToLane;
                    nextForward = turn.ToLaneStart;
                }
                else if (walking && turn.ToLane == laneId && turn.ToLaneStart == !forward)
                {
                    turnForward = false;
                    nextLane = turn.FromLane;
                    nextForward = !turn.FromLaneEnd;
                }
                else
                {
                    continue;
                }

                if (!walking && !nextForward || leaveCell >= 0 && m_Overlay.CellOf(m_LeaveLevel, nextLane) == leaveCell)
                {
                    continue;
                }

                if (m_LaneOk != null && !m_LaneOk(m_Network.Lanes[nextLane]))
                {
                    continue;
                }

                // Streets and junctions under too much water for this mode are closed; the agent's own street is not (it is already on it).
                int turnTraversable = m_Network.Lanes.Count + turnId;
                if (wet && (m_Network.IsFloodedFor(nextLane, mode) || m_Network.IsFloodedFor(turnTraversable, mode)))
                {
                    continue;
                }

                float turnSpeed = wet ? m_Network.SpeedLimitOf(turnTraversable, mode) : turn.SpeedLimit;
                float cost = exitCost + turn.Length / math.min(speed, turnSpeed) + Penalty(turn, walking)
                    // Driving into a road the vehicle may use for access only (a lorry ban "except for access", issue #167).
                    + LorryBans.EntryPenalty((lane.AccessOnlyFor & m_Class) != 0, (m_Network.Lanes[nextLane].AccessOnlyFor & m_Class) != 0);
                int next = nextLane * 2 + (nextForward ? 0 : 1);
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
                m_Parent[next] = fromState;
                m_ViaTurn[next] = turnId;
                m_ViaForward[next] = turnForward;
                Lane nl = m_Network.Lanes[nextLane];
                float3 entry = nextForward ? nl.Path.Start : nl.Path.End;
                float h = math.distance(entry, goal) / maxSpeed;
                m_Open.Push(cost + h, next, next);
            }
        }

        /// <summary>
        /// Lane changes from <paramref name="laneId"/> to its neighbours, for vehicles that change
        /// lanes: the neighbour is entered at the cost of this lane's entry plus a penalty. Changes
        /// beside the start lane go to the neighbours' odd states, so a route that comes back
        /// round to them later is still found.
        /// </summary>
        void ExpandChanges(int fromState, int laneId, float entryCost, TravelMode mode, float maxSpeed, float3 goal, bool startSegment,
            int leaveCell = -1)
        {
            if (!m_Network.HasLaneChanges || startSegment && StayOnStartLane)
            {
                return;
            }

            Lane lane = m_Network.Lanes[laneId];
            bool wet = m_Network.WetLanes > 0;
            for (int side = 0; side < 2; side++)
            {
                int nextLane = side == 0 ? lane.LeftLane : lane.RightLane;
                if (!m_Network.MayChange(laneId, nextLane, mode, m_Class) || leaveCell >= 0 && m_Overlay.CellOf(m_LeaveLevel, nextLane) == leaveCell)
                {
                    continue;
                }

                Lane nl = m_Network.Lanes[nextLane];
                if (m_LaneOk != null && !m_LaneOk(nl) || wet && m_Network.IsFloodedFor(nextLane, mode))
                {
                    continue;
                }

                float cost = entryCost + LaneChangePenalty + (lane.Length < ShortLaneMetres ? ShortLaneChangePenalty : 0f)
                    + LorryBans.EntryPenalty((lane.AccessOnlyFor & m_Class) != 0, (nl.AccessOnlyFor & m_Class) != 0);
                int next = nextLane * 2 + (startSegment ? 1 : 0);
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
                m_Parent[next] = fromState;
                m_ViaTurn[next] = -1;
                m_ViaForward[next] = true;
                float h = math.distance(nl.Path.Start, goal) / maxSpeed;
                m_Open.Push(cost + h, next, next);
            }
        }

        /// <summary>Seconds of travel a driver would trade for one cent of toll (12 euros an hour).</summary>
        public const float SecondsPerTollCent = 3f;

        float Penalty(Turn turn, bool walking)
        {
            if (walking)
            {
                return 0f;
            }

            float penalty = turn.Kind == TurnKind.Left ? LeftTurnPenalty : turn.Kind == TurnKind.UTurn ? UTurnPenalty : 0f;
            Intersection node = m_Network.Intersections[turn.Intersection];
            if (node.Control == IntersectionControl.Signal)
            {
                penalty += SignalPenalty;
            }
            else if (node.Control == IntersectionControl.StopSign && node.MustStop(turn.FromLane))
            {
                penalty += node.StopTicks > 0 ? node.StopTicks / (float)SimConstants.TicksPerSecond : StopPenalty;
            }
            else if (node.Control == IntersectionControl.Roundabout && node.MustYield(turn.FromLane))
            {
                penalty += GiveWayPenalty;
            }

            // Drivers weigh a toll against the time it saves, at about 12 euros an hour.
            penalty += node.TollCents * SecondsPerTollCent;
            return penalty;
        }

        // Cyclists count a metre among cars as more than one on a cycle lane (BikeRules.MixedTrafficFactor), so their
        // routes take cycle lanes and quiet streets where the detour is modest. Only the cost: they ride at their own speed.
        float LaneSpeed(Lane lane, float speed, TravelMode mode) => LaneSpeed(lane, speed, mode, m_Heavy);

        // Lorries, buses and coaches keep to the road class's lower limit for them (#563, as movement does).
        float LaneSpeed(Lane lane, float speed, TravelMode mode, bool heavy) =>
            math.max(0.1f, math.min(heavy && lane.HeavySpeedLimit > 0f ? math.min(speed, lane.HeavySpeedLimit) : speed,
                    m_Network.WetLanes > 0 ? m_Network.SpeedLimitOf(lane.Id, mode) : lane.SpeedLimit)
                * (Congestion != null && FeelsCongestion(mode) ? Congestion.CostShareOf(lane.Id) : 1f)
                / (mode == TravelMode.Bike ? BikeRules.MixedTrafficFactor(lane.Kind == LaneKind.Bike, lane.SpeedLimit) : 1f)
                / ClassFactor(lane));

        /// <summary>The searching vehicle's factor for the lane's road class (issue #431): 1 without one, never below 1.</summary>
        float ClassFactor(Lane lane)
        {
            int c = (int)lane.RoadClass;
            return m_ClassCost == null || c < 0 || c >= m_ClassCost.Length ? 1f : math.max(1f, m_ClassCost[c]);
        }

        /// <summary>Whether a mode's route costs follow the measured congestion: road vehicles (trams and trains run to signals, people walk).</summary>
        public static bool FeelsCongestion(TravelMode mode) => mode is TravelMode.Car or TravelMode.Bus or TravelMode.Bike;

        /// <summary>
        /// Seconds the rest of a route takes under today's costs (the same ones <see cref="Find"/>
        /// uses), from <paramref name="travelled"/> metres along step <paramref name="from"/>,
        /// which must be a lane, to the route's end. <paramref name="vehicle"/> is the vehicle's
        /// class, for the roads it may use for access only (<see cref="Lane.AccessOnlyFor"/>, issue #167).
        /// </summary>
        public float SecondsAhead(TravelMode mode, float speed, Route route, int from, float travelled, VehicleClasses vehicle = VehicleClasses.None) =>
            DrySecondsAhead(mode, speed, route, from, travelled, vehicle) / WeatherShareOf(mode);

        /// <summary>
        /// The weather's share of free speed the city-wide weather leaves a mode, as movement has it
        /// (#563: all of it for cars, buses and bikes, half the loss for people on foot, none for trams
        /// and trains): route estimates divide their seconds by it. It scales every way alike, so
        /// which route is quickest does not change, nor do the cached cells of the route layer.
        /// </summary>
        public float WeatherShareOf(TravelMode mode) => mode switch
        {
            TravelMode.Car or TravelMode.Bus or TravelMode.Bike => WeatherSpeedFactor,
            TravelMode.Walk => 1f - 0.5f * (1f - WeatherSpeedFactor),
            _ => 1f,
        };

        /// <summary>The city-wide weather's speed factor (1 on dry roads), set by the traffic with its own (<c>TrafficSim.SetWeather</c>).</summary>
        public float WeatherSpeedFactor
        {
            get => m_WeatherSpeedFactor;
            set => m_WeatherSpeedFactor = math.clamp(value, 0.3f, 1f);
        }

        float m_WeatherSpeedFactor = 1f;

        /// <summary>Whether a vehicle class keeps to heavy-vehicle limits: lorries, buses and coaches.</summary>
        static bool IsHeavy(VehicleClasses c) => (c & (VehicleClasses.Lorry | VehicleClasses.Bus)) != 0;

        /// <summary>The searching vehicle keeps to heavy-vehicle speed limits (<see cref="IsHeavy"/>).</summary>
        bool m_Heavy;

        float DrySecondsAhead(TravelMode mode, float speed, Route route, int from, float travelled, VehicleClasses vehicle)
        {
            VehicleClasses c = TrafficNetwork.ClassOf(mode, vehicle);
            bool heavy = IsHeavy(c);
            int previousLane = -1;
            bool walking = mode == TravelMode.Walk;
            float seconds = 0f;
            List<RouteStep> steps = route.Steps;
            for (int i = from; i < steps.Count; i++)
            {
                int trav = steps[i].Traversable;
                if (m_Network.IsTurnTraversable(trav))
                {
                    Turn turn = m_Network.Turns[m_Network.TurnOf(trav)];
                    seconds += turn.Length / math.min(speed, turn.SpeedLimit) + Penalty(turn, walking);
                    continue;
                }

                Lane lane = m_Network.Lanes[trav];
                if (previousLane >= 0)
                {
                    seconds += LorryBans.EntryPenalty((m_Network.Lanes[previousLane].AccessOnlyFor & c) != 0, (lane.AccessOnlyFor & c) != 0);
                }

                previousLane = trav;
                float start = i == from ? travelled : 0f;
                float end = i == steps.Count - 1 ? route.EndOffset : lane.Length;
                seconds += math.max(0f, end - start) / LaneSpeed(lane, speed, mode, heavy);
            }

            return seconds;
        }
    }
}
