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

        /// <summary>Free-flow travel time, in seconds, that the pathfinder estimated.</summary>
        public float Seconds;
    }

    /// <summary>
    /// A* over the lane graph: states are lanes (and, for pedestrians, the way
    /// they walk along them), edges are turns, costs are free-flow travel times
    /// plus small penalties for turning left, U-turns and controlled junctions.
    /// Water on a street slows it, and closes it to whoever cannot wade that
    /// deep (<see cref="TrafficNetwork.IsFloodedFor"/>).
    /// Ties are broken by state number, so the same query always gives the same
    /// route. A hierarchical layer for 200 km maps comes later.
    /// </summary>
    public sealed class Pathfinder
    {
        const float LeftTurnPenalty = 3f;
        const float UTurnPenalty = 20f;
        const float SignalPenalty = 6f;
        const float StopPenalty = 4f;
        const float GiveWayPenalty = 2f;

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

        /// <summary>Number of lane states the last search settled, for tests and profiling.</summary>
        public int LastSettled { get; private set; }

        /// <summary>
        /// The quickest route for <paramref name="mode"/> from <paramref name="startDist"/>
        /// metres along <paramref name="startLane"/> to <paramref name="endDist"/> metres
        /// along <paramref name="endLane"/> (both from the lane's start), or null.
        /// <paramref name="laneOk"/>, when given, narrows the lanes it may use
        /// further: under the wire, track of the right gauge, slopes it climbs.
        /// </summary>
        public Route Find(TravelMode mode, float speed, int startLane, float startDist, int endLane, float endDist,
            ICollection<int> bannedTurns = null, Func<Lane, bool> laneOk = null)
        {
            Lane start = m_Network.Lanes[startLane];
            Lane end = m_Network.Lanes[endLane];
            if (!TrafficNetwork.Allows(start.Kind, mode) || !TrafficNetwork.Allows(end.Kind, mode))
            {
                return null;
            }

            if (laneOk != null && (!laneOk(start) || !laneOk(end)))
            {
                return null;
            }

            m_LaneOk = laneOk;

            m_Search++;
            m_Open.Clear();
            LastSettled = 0;
            bool walking = mode == TravelMode.Walk;
            float maxSpeed = walking ? speed : math.min(speed, m_Network.MaxSpeed);
            float3 goal = end.Path.PointAt(endDist);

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
                bool forward = (state & 1) == 0;
                Lane lane = m_Network.Lanes[laneId];
                float v = LaneSpeed(lane, speed, mode);
                float g = m_Cost[state];
                if (laneId == endLane)
                {
                    float endOffset = forward ? endDist : lane.Length - endDist;
                    float candidate = g + endOffset / v;
                    if (candidate < best)
                    {
                        best = candidate;
                        bestState = state;
                        bestDirect = false;
                    }
                }

                Expand(state, laneId, forward, g + lane.Length / v, mode, speed, maxSpeed, goal, bannedTurns);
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
                    reversed.Add(new RouteStep(m_Network.LaneTraversable(s >> 1), (s & 1) == 0));
                    reversed.Add(new RouteStep(m_Network.TurnTraversable(m_ViaTurn[s]), m_ViaForward[s]));
                    int parent = m_Parent[s];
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
            float3 goal, ICollection<int> bannedTurns)
        {
            Lane lane = m_Network.Lanes[laneId];
            bool walking = mode == TravelMode.Walk;
            bool wet = m_Network.WetLanes > 0;
            IReadOnlyList<int> turns = forward ? lane.TurnsAtEnd : lane.TurnsAtStart;
            for (int i = 0; i < turns.Count; i++)
            {
                int turnId = turns[i];
                Turn turn = m_Network.Turns[turnId];
                if (bannedTurns != null && bannedTurns.Contains(turnId) || !m_Network.Allows(turn, mode))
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

                if (!walking && !nextForward)
                {
                    continue;
                }

                if (m_LaneOk != null && !m_LaneOk(m_Network.Lanes[nextLane]))
                {
                    continue;
                }

                // Streets under too much water for this mode are closed; the agent's own street is not (it is already on it).
                if (wet && m_Network.IsFloodedFor(nextLane, mode))
                {
                    continue;
                }

                float cost = exitCost + turn.Length / math.min(speed, turn.SpeedLimit) + Penalty(turn, walking);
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

        float LaneSpeed(Lane lane, float speed, TravelMode mode) =>
            math.max(0.1f, math.min(speed, m_Network.WetLanes > 0 ? m_Network.SpeedLimitOf(lane.Id, mode) : lane.SpeedLimit));
    }
}
