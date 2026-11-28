using System.Collections.Generic;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// How vehicles keep from driving into each other (see docs/design/TRAFFIC.md,
    /// "Collisions"). The Intelligent Driver Model keeps a comfortable gap, but it
    /// brakes at most 9 m/s² and works from where everyone was at the start of the
    /// tick, so a vehicle that finds a stopped one just ahead (one that spawned or
    /// came round a corner in front of it, or one that was coarse a moment ago)
    /// could still run into it. This is the hard limit under it: a vehicle never
    /// moves past the rear of the vehicle ahead on its route, less
    /// <see cref="CollisionMargin"/>, and when it is held back it drops to that
    /// vehicle's speed (an emergency stop). In junctions, turns that cross or merge
    /// are never in use at once (<c>CanGo</c>), and a turn stays in use until the
    /// tail of the last vehicle off it has cleared it (<see cref="TailOnTurn"/>).
    /// Vehicles never overlap and never crash.
    /// </summary>
    public sealed partial class TrafficSim
    {
        /// <summary>Bumper gap a vehicle keeps at the very least, in metres, after an emergency stop.</summary>
        public const float CollisionMargin = 0.25f;

        /// <summary>
        /// How far along its route a vehicle looks for the vehicle ahead, in metres.
        /// Longer than a vehicle plus a tick at top speed, so the rear of a long one
        /// whose front is far on is still seen.
        /// </summary>
        const float CollisionLookahead = 250f;

        /// <summary>A tail this close to the end of the turn (metres) no longer holds the junction.</summary>
        const float TailTolerance = 1f;

        /// <summary>
        /// Bumper gap from a vehicle's front to the rear of the next vehicle ahead on its
        /// route: on its own lane or turn, or on the steps after it within
        /// <see cref="CollisionLookahead"/>. Positive infinity when there is none (or for
        /// pedestrians, who never block each other). Negative when they overlap.
        /// </summary>
        public float GapToVehicleAhead(TrafficAgent agent)
        {
            if (!agent.IsVehicle || !agent.Spawned || agent.Finished)
            {
                return float.PositiveInfinity;
            }

            int trav = agent.CurrentStep.Traversable;
            List<int> queue = m_Queues[trav];
            int index = QueueIndexOf(agent, trav);
            float distance = CurrentDistance(agent);
            if (index > 0)
            {
                TrafficAgent leader = m_Agents[queue[index - 1]];
                return CurrentDistance(leader) - leader.Profile.Length - distance;
            }

            // The front of its queue: the last vehicle on the first busy step ahead.
            float ahead = m_Network.LengthOf(trav) - distance;
            IReadOnlyList<RouteStep> steps = agent.Route.Steps;
            for (int step = agent.Step + 1; step < steps.Count && ahead < CollisionLookahead; step++)
            {
                int next = steps[step].Traversable;
                List<int> nextQueue = m_Queues[next];
                if (nextQueue.Count > 0)
                {
                    TrafficAgent last = m_Agents[nextQueue[nextQueue.Count - 1]];
                    return ahead + CurrentDistance(last) - last.Profile.Length;
                }

                ahead += m_Network.LengthOf(next);
            }

            return float.PositiveInfinity;
        }

        /// <summary>
        /// Limits a vehicle's move this tick to the room behind the vehicle ahead; when it
        /// is held back, it takes that vehicle's speed, or stops if they touch.
        /// </summary>
        float KeepClear(TrafficAgent agent, float dx)
        {
            if (!agent.IsVehicle || dx <= 0f)
            {
                return dx;
            }

            float gap = GapToVehicleAhead(agent);
            float room = gap - CollisionMargin;
            if (dx <= room)
            {
                return dx;
            }

            room = math.max(0f, room);
            agent.Speed = room < 0.05f ? 0f : math.min(agent.Speed, LeaderSpeedAhead(agent));
            return room;
        }

        /// <summary>
        /// Whether a vehicle that has left a turn still has its tail on it: the front is on
        /// the lane after the turn, less than its length along. A turn counts as in use
        /// until then, so nobody crosses or merges into the back of a long vehicle (a bus,
        /// a lorry, a tram) still in the junction.
        /// </summary>
        public bool TailOnTurn(int turn)
        {
            int turnTrav = m_Network.TurnTraversable(turn);
            int lane = m_Network.Turns[turn].ToLane;
            float laneLength = m_Network.LengthOf(lane);
            List<int> queue = m_Queues[lane];

            // The newest arrivals are at the back of the queue, nearest the start of the lane;
            // the last one that came off this turn is the only one whose tail can be on it.
            for (int i = queue.Count - 1; i >= 0; i--)
            {
                TrafficAgent other = m_Agents[queue[i]];
                if (other.Step == 0 || other.Route.Steps[other.Step - 1].Traversable != turnTrav)
                {
                    continue;
                }

                // A queue stops a bumper's breadth short of the room reserved for it, and a lane
                // shorter than the vehicle never gets its tail out: neither holds the junction.
                return CurrentDistance(other) < other.Profile.Length - TailTolerance && laneLength >= other.Profile.Footprint;
            }

            return false;
        }

        /// <summary>
        /// Whether a vehicle may appear on a lane with its rear <paramref name="rear"/> metres
        /// along it, behind everyone already there: not while a vehicle on a turn into the
        /// lane is about to come onto it, unless the newcomer's rear is clear of the lane's start.
        /// </summary>
        bool ClearOfTurnsInto(int lane, float rear)
        {
            if (rear >= CollisionMargin)
            {
                return true;
            }

            foreach (int turn in m_Network.Lanes[lane].TurnsAtStart)
            {
                if (m_Network.Turns[turn].ToLane == lane && m_Queues[m_Network.TurnTraversable(turn)].Count > 0)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Speed of the vehicle <see cref="GapToVehicleAhead"/> measured to (0 when none).</summary>
        float LeaderSpeedAhead(TrafficAgent agent)
        {
            List<int> queue = m_Queues[agent.CurrentStep.Traversable];
            int index = QueueIndexOf(agent, agent.CurrentStep.Traversable);
            if (index > 0)
            {
                return LeaderSpeed(m_Agents[queue[index - 1]]);
            }

            IReadOnlyList<RouteStep> steps = agent.Route.Steps;
            for (int step = agent.Step + 1; step < steps.Count; step++)
            {
                List<int> nextQueue = m_Queues[steps[step].Traversable];
                if (nextQueue.Count > 0)
                {
                    return LeaderSpeed(m_Agents[nextQueue[nextQueue.Count - 1]]);
                }
            }

            return 0f;
        }
    }
}
