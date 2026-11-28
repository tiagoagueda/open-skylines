using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Lane changes (see docs/design/TRAFFIC.md, "Lane changes"; the rules are
    /// <see cref="LaneChangeRules"/>). Cars, lorries and buses on a street of several
    /// lanes the same way change lanes for two reasons:
    /// <list type="bullet">
    /// <item><b>Because they must.</b> A route keeps the lane a vehicle came onto the
    /// street by, and its next turn may leave from another lane (the pathfinder plans
    /// lane changes as edges between neighbouring lanes, <see cref="Pathfinder"/>). The
    /// vehicle then has to reach the turn's lane before the end of the street: within
    /// <see cref="LaneChangeRules.MandatoryLookahead"/> of the line it takes the first
    /// safe gap, accepting tighter ones as the line nears, and stops at the line if it
    /// finds none. It asks for its turn only once it is in the right lane. After
    /// <see cref="LaneChangeRules.PatienceSeconds"/> stopped there it looks for a way
    /// on from the lane it is in.</item>
    /// <item><b>Because they choose to.</b> Once a second each, a vehicle moved every
    /// tick weighs moving to a neighbouring lane by MOBIL: to pass a slower vehicle, or
    /// back to the near side when that costs nothing.</item>
    /// </list>
    /// A change is instant in the simulation: the vehicle leaves one lane's queue and
    /// joins the other's in order, taking its room with it, and its route's current step
    /// becomes the new lane. Drawing slides it across over <see cref="LaneChangeRules.BlendSeconds"/>.
    /// Vehicles moved by events change only at the end of their free run, joining the back
    /// of the other lane's queue. Lanes marked <see cref="Lane.NoLaneChange"/> (tunnels) are never
    /// changed into or out of. Everything runs in agent id order, so runs and loaded games agree.
    /// </summary>
    public sealed partial class TrafficSim
    {
        static readonly int LaneChangeCooldownTicks = (int)(LaneChangeRules.CooldownSeconds * SimConstants.TicksPerSecond);
        static readonly int LaneChangeBlendTicks = (int)(LaneChangeRules.BlendSeconds * SimConstants.TicksPerSecond);
        static readonly int LaneChangePatienceTicks = (int)(LaneChangeRules.PatienceSeconds * SimConstants.TicksPerSecond);

        /// <summary>
        /// The lane an agent has to change to before the end of the lane it is on: the lane its
        /// next turn leaves from, or, on its last lane, the lane of its destination if it can get
        /// there. -1 when it is in the right lane, on a turn, or does not change lanes.
        /// </summary>
        public int LaneChangeTarget(TrafficAgent agent)
        {
            if (!m_Network.HasLaneChanges || !agent.IsVehicle || !agent.Spawned || agent.Finished || agent.Standing ||
                !TrafficNetwork.ChangesLanes(agent.Mode) || IsStoppedByIncident(agent)) // a crashed or stalled vehicle stays put (#580)
            {
                return -1;
            }

            int lane = agent.CurrentStep.Traversable;
            if (m_Network.IsTurnTraversable(lane))
            {
                return -1;
            }

            if (agent.OnLastStep)
            {
                int end = agent.EndLane;
                return end >= 0 && end != lane && m_Network.ChangeToward(lane, end, agent.Mode, agent.Profile.ClassFor(agent.Mode)) >= 0 ? end : -1;
            }

            int next = agent.Route.Steps[agent.Step + 1].Traversable;
            if (!m_Network.IsTurnTraversable(next))
            {
                return -1;
            }

            int from = m_Network.Turns[m_Network.TurnOf(next)].FromLane;
            return from == lane ? -1 : from;
        }

        /// <summary>
        /// Called before an agent asks for its next turn: true when it is not yet in the lane
        /// the turn leaves from, so it must not ask. A vehicle moved by events looks again at
        /// the next tick; one whose turn cannot be reached from its lane finds another way.
        /// </summary>
        bool HoldForLaneChange(TrafficAgent agent)
        {
            if (agent.OnLastStep || !agent.IsVehicle)
            {
                return false;
            }

            int target = LaneChangeTarget(agent);
            if (target < 0)
            {
                return false;
            }

            if (m_Network.ChangeToward(agent.CurrentStep.Traversable, target, agent.Mode, agent.Profile.ClassFor(agent.Mode)) < 0)
            {
                KeepToLane(agent);
                if (LaneChangeTarget(agent) < 0)
                {
                    return false;
                }
            }

            if (!agent.Ticked)
            {
                Schedule(agent, Tick + 1);
            }

            return true;
        }

        // ---------------------------------------------------------------- tick mode

        /// <summary>
        /// Vehicles moved every tick, in id order: a change the route needs is tried every tick
        /// near the end of the lane; a change by choice is weighed once a second.
        /// </summary>
        void ChangeLanes()
        {
            if (!m_Network.HasLaneChanges)
            {
                return;
            }

            for (int i = 0; i < m_Active.Count; i++)
            {
                TrafficAgent agent = m_Agents[m_Active[i]];
                if (agent.Finished || !agent.Ticked || !agent.IsVehicle || agent.RequestedTurn >= 0 || agent.Standing || !TrafficNetwork.ChangesLanes(agent.Mode) ||
                    IsStoppedByIncident(agent)) // nor one stopped by a crash or flood water (#580)
                {
                    continue; // (a van or lorry standing at the kerb to load stays put, issue #182)
                }

                int lane = agent.CurrentStep.Traversable;
                if (m_Network.IsTurnTraversable(lane))
                {
                    continue;
                }

                float left = (agent.OnLastStep ? agent.Route.EndOffset : m_Network.LengthOf(lane)) - agent.Distance;
                int target = LaneChangeTarget(agent);
                if (target >= 0 && left <= LaneChangeRules.MandatoryLookahead)
                {
                    MustChange(agent, target, left);
                }
                else if ((Tick + (ulong)agent.Id) % (ulong)SimConstants.TicksPerSecond == 0)
                {
                    MaybeChooseLane(agent, target, left);
                }
            }
        }

        void MustChange(TrafficAgent agent, int target, float left)
        {
            int lane = agent.CurrentStep.Traversable;
            int next = m_Network.ChangeToward(lane, target, agent.Mode, agent.Profile.ClassFor(agent.Mode));
            if (next < 0)
            {
                if (!agent.OnLastStep)
                {
                    KeepToLane(agent);
                }

                return;
            }

            if (!m_Network.ChangeOpenAt(lane, next, agent.Distance))
            {
                return; // into a turn pocket only over its taper (#563): it drives on until it gets there
            }

            float urgency = LaneChangeRules.Urgency(left);
            if (RoomOn(agent, next) && Look(agent, next, out Beside beside) && Safe(agent, beside, urgency))
            {
                DoChange(agent, lane, next, beside.At, beside.Distance);
                return;
            }

            if (SwapWithNeighbour(agent, next))
            {
                return;
            }

            if (!agent.OnLastStep && agent.StoppedSince != ulong.MaxValue && Tick - agent.StoppedSince >= (ulong)LaneChangePatienceTicks)
            {
                KeepToLane(agent);
            }
        }

        /// <summary>
        /// A change by choice (MOBIL): to the neighbour that gains most over what it must beat, if any.
        /// Moving away from the lane the route needs at the end of the street is allowed only with
        /// room to come back (<see cref="LaneChangeRules.MandatoryLookahead"/> and more to go).
        /// </summary>
        void MaybeChooseLane(TrafficAgent agent, int target, float left)
        {
            if (left < LaneChangeRules.NoChoiceWithin ||
                agent.LaneChangedFrom >= 0 && Tick - agent.LaneChangeTick < (ulong)LaneChangeCooldownTicks)
            {
                return;
            }

            int lane = agent.CurrentStep.Traversable;
            AgentProfile p = agent.Profile;
            float v = agent.Speed;
            float d = agent.Distance;

            // Now: behind its leader, and the follower behind it.
            List<int> queue = m_Queues[lane];
            int index = QueueIndexOf(agent, lane);
            TrafficAgent leader = index > 0 ? m_Agents[queue[index - 1]] : null;
            TrafficAgent follower = index + 1 < queue.Count ? m_Agents[queue[index + 1]] : null;
            float leadGap = leader != null ? CurrentDistance(leader) - leader.Profile.Length - d : float.PositiveInfinity;
            float leadSpeed = leader != null ? LeaderSpeed(leader) : 0f;
            float ownNow = Accel(agent, lane, v, leadGap, leadSpeed);
            float oldFollowerNow = 0f, oldFollowerAfter = 0f;
            if (follower != null)
            {
                float fd = CurrentDistance(follower);
                float fv = LeaderSpeed(follower);
                oldFollowerNow = Accel(follower, lane, fv, d - p.Length - fd, v);
                oldFollowerAfter = Accel(follower, lane, fv,
                    leader != null ? CurrentDistance(leader) - leader.Profile.Length - fd : float.PositiveInfinity, leadSpeed);
            }

            Turn turn = agent.OnLastStep ? null : m_Network.Turns[m_Network.TurnOf(agent.Route.Steps[agent.Step + 1].Traversable)];
            int routeLane = target >= 0 ? target : lane;
            int hopsNow = Hops(lane, routeLane, agent.Mode);
            bool nearIsRight = m_Network.NearSideTurn == TurnKind.Right;

            int best = -1;
            int bestSwap = -1;
            float bestMargin = 0f;
            Beside bestBeside = default;
            for (int side = 0; side < 2; side++)
            {
                int to = side == 0 ? m_Network.Lanes[lane].LeftLane : m_Network.Lanes[lane].RightLane;
                if (!m_Network.MayChange(lane, to, agent.Mode, p.ClassFor(agent.Mode)) || m_Network.IsPocketPair(lane, to) || // pockets only when the route needs them (#563)
                    p.LaneFilter != null && !p.LaneFilter(m_Network.Lanes[to]) ||
                    m_Network.WetLanes > 0 && m_Network.IsFloodedFor(to, agent.Mode) || !RoomOn(agent, to))
                {
                    continue;
                }

                // From the new lane: the same move onto the same lane if there is one, or back to the route's lane later.
                int swap = turn != null ? SameMoveFrom(to, turn, agent.Mode) : -1;
                int hopsAfter = swap >= 0 ? 0 : Hops(to, routeLane, agent.Mode);
                if (hopsAfter > hopsNow && left < LaneChangeRules.MandatoryLookahead + LaneChangeRules.NoChoiceWithin)
                {
                    continue; // no room left to come back before the turn
                }

                if (!Look(agent, to, out Beside beside) || !Safe(agent, beside, 0f))
                {
                    continue;
                }

                float incentive = LaneChangeRules.Incentive(beside.OwnAfter, ownNow, beside.FollowerAfter, beside.FollowerNow,
                    oldFollowerAfter, oldFollowerNow);
                bool towardsNearSide = (side == 1) == nearIsRight;
                float needed = LaneChangeRules.Needed(towardsNearSide) +
                               (hopsAfter > hopsNow ? LaneChangeRules.RouteBias : hopsAfter < hopsNow ? -LaneChangeRules.TowardsRouteBias : 0f);
                float margin = incentive - needed;
                if (margin > bestMargin)
                {
                    best = to;
                    bestSwap = swap;
                    bestMargin = margin;
                    bestBeside = beside;
                }
            }

            if (best < 0)
            {
                return;
            }

            DoChange(agent, lane, best, bestBeside.At, bestBeside.Distance);
            if (bestSwap >= 0)
            {
                agent.Route.Steps[agent.Step + 1] = new RouteStep(m_Network.TurnTraversable(bestSwap), true);
            }
        }

        /// <summary>A turn from the end of <paramref name="lane"/> onto the lane <paramref name="turn"/> goes to, for this mode, or -1.</summary>
        int SameMoveFrom(int lane, Turn turn, TravelMode mode)
        {
            foreach (int id in m_Network.Lanes[lane].TurnsAtEnd)
            {
                Turn other = m_Network.Turns[id];
                if (other.FromLane == lane && other.ToLane == turn.ToLane && m_Network.Allows(other, mode))
                {
                    return id;
                }
            }

            return -1;
        }

        /// <summary>Lane changes from one lane to another of the same carriageway (0 for the same lane; many when out of reach).</summary>
        int Hops(int from, int to, TravelMode mode)
        {
            int hops = 0;
            for (int at = from; at != to; hops++)
            {
                at = m_Network.ChangeToward(at, to, mode);
                if (at < 0 || hops > 16)
                {
                    return 99;
                }
            }

            return hops;
        }

        // ---------------------------------------------------------------- the gap beside

        /// <summary>What a vehicle would find on a neighbouring lane if it moved across now.</summary>
        struct Beside
        {
            /// <summary>Its place in the lane's queue, and metres along that lane.</summary>
            public int At;
            public float Distance;

            public TrafficAgent Follower;
            public float LeadGap;
            public float FollowGap;
            public float OwnAfter;
            public float FollowerAfter;
            public float FollowerNow;
        }

        /// <summary>
        /// The gap on lane <paramref name="to"/> beside the agent: where it would join the
        /// queue, the vehicles ahead and behind and how each would accelerate. False when it
        /// would join in front of a vehicle already asking for its turn at the junction.
        /// </summary>
        bool Look(TrafficAgent agent, int to, out Beside beside)
        {
            beside = default;
            int from = agent.CurrentStep.Traversable;
            float lengthFrom = m_Network.LengthOf(from);
            float lengthTo = m_Network.LengthOf(to);
            float distance = CurrentDistance(agent);
            float d = math.clamp(lengthFrom > 0.01f ? distance * lengthTo / lengthFrom : distance, 0f, lengthTo);

            List<int> queue = m_Queues[to];
            int at = queue.Count;
            for (int i = 0; i < queue.Count; i++)
            {
                if (CurrentDistance(m_Agents[queue[i]]) < d)
                {
                    at = i;
                    break;
                }
            }

            TrafficAgent leader = at > 0 ? m_Agents[queue[at - 1]] : null;
            TrafficAgent follower = at < queue.Count ? m_Agents[queue[at]] : null;
            if (at == 0 && follower != null && follower.RequestedTurn >= 0)
            {
                return false; // never jump ahead of a vehicle already at the junction
            }

            AgentProfile p = agent.Profile;
            float v = agent.Ticked ? agent.Speed : LeaderSpeed(agent);
            float leadSpeed = leader != null ? LeaderSpeed(leader) : 0f;
            float leaderRear = leader != null ? CurrentDistance(leader) - leader.Profile.Length : float.PositiveInfinity;
            beside.At = at;
            beside.Distance = d;
            beside.Follower = follower;
            beside.LeadGap = leaderRear - d;
            beside.OwnAfter = Accel(agent, to, v, beside.LeadGap, leadSpeed);
            beside.FollowGap = float.PositiveInfinity;
            if (follower != null)
            {
                float fd = CurrentDistance(follower);
                float fv = LeaderSpeed(follower);
                beside.FollowGap = d - p.Length - fd;
                beside.FollowerAfter = Accel(follower, to, fv, beside.FollowGap, v);
                beside.FollowerNow = Accel(follower, to, fv, leaderRear - fd, leadSpeed);
            }

            return true;
        }

        /// <summary>Gap acceptance, with the safe braking and least gaps for this urgency (0: a change by choice).</summary>
        static bool Safe(TrafficAgent agent, in Beside beside, float urgency)
        {
            float minFollow = beside.Follower != null ? LaneChangeRules.MinSideGap(beside.Follower.Profile.MinGap, urgency) : 0f;
            return LaneChangeRules.Accepts(beside.LeadGap, LaneChangeRules.MinSideGap(agent.Profile.MinGap, urgency),
                beside.FollowGap, minFollow, beside.OwnAfter, beside.Follower != null ? beside.FollowerAfter : 0f,
                LaneChangeRules.SafeDecel(urgency));
        }

        /// <summary>Whether a lane has room left for the vehicle (as for spawning and junctions: nothing promised beyond its length).</summary>
        bool RoomOn(TrafficAgent agent, int lane)
        {
            float reserved = m_Reserved[lane];
            return reserved <= 0f || m_Network.LengthOf(lane) - reserved >= agent.Profile.Footprint;
        }

        /// <summary>IDM acceleration of <paramref name="who"/> on <paramref name="lane"/> at speed <paramref name="v"/> behind a gap.</summary>
        float Accel(TrafficAgent who, int lane, float v, float gap, float leaderSpeed)
        {
            AgentProfile p = who.Profile;
            return LaneChangeRules.Idm(v, FreeSpeed(who, lane), gap, leaderSpeed, p.Accel, p.Decel, p.MinGap, p.Headway * HeadwayOf(who.Mode, lane));
        }

        /// <summary>
        /// Moves the agent from lane <paramref name="from"/> into lane <paramref name="to"/> at
        /// place <paramref name="at"/> of its queue, <paramref name="distance"/> metres along, with
        /// the room it takes. Its route's current step becomes the new lane.
        /// </summary>
        void DoChange(TrafficAgent agent, int from, int to, int at, float distance)
        {
            float footprint = agent.Profile.Footprint;
            List<int> queue = m_Queues[from];
            int index = QueueIndexOf(agent, from);
            QueueRemoveAt(from, index); // TrafficSim.Queues.cs
            m_Reserved[from] = math.max(0f, m_Reserved[from] - footprint);
            if (index == 0 && queue.Count > 0)
            {
                WakeFront(m_Agents[queue[0]]);
            }

            QueueInsert(to, at, agent.Id);
            m_Reserved[to] += footprint;
            agent.Route.Steps[agent.Step] = new RouteStep(m_Network.LaneTraversable(to), true);
            agent.Distance = distance;
            agent.LaneChangedFrom = from;
            agent.LaneChangeTick = Tick;
            agent.LastProgressTick = Tick;
            Stats.LaneChanges++;
        }

        /// <summary>
        /// Gives up on a change the route needs: a new route from where the agent is that
        /// makes no lane change on this lane (<see cref="TrafficStats.LaneChangeReroutes"/>).
        /// With none, it keeps waiting, and its patience starts over.
        /// </summary>
        void KeepToLane(TrafficAgent agent)
        {
            int lane = agent.CurrentStep.Traversable;
            float distance = CurrentDistance(agent);
            Route route;
            m_Pathfinder.StayOnStartLane = true;
            try
            {
                route = m_Pathfinder.Find(agent.Mode, agent.Profile.MaxSpeed, lane, distance, agent.EndLane, agent.EndDistance, null,
                    agent.Profile.LaneFilter, agent.Profile.ClassFor(agent.Mode), agent.Profile.RoadClassCost);
            }
            finally
            {
                m_Pathfinder.StayOnStartLane = false;
            }

            if (route == null || route.Steps[0].Traversable != lane)
            {
                agent.StoppedSince = agent.StoppedSince == ulong.MaxValue ? ulong.MaxValue : Tick;
                return;
            }

            agent.Route = route;
            agent.Step = 0;
            agent.Distance = distance;
            Stats.LaneChangeReroutes++;
        }

        /// <summary>Metres ahead within which a driver lets in a vehicle that must change into its lane.</summary>
        const float LetInRange = 40f;

        /// <summary>
        /// Courtesy: a vehicle moved every tick slows to let in the nearest vehicle just ahead
        /// on a neighbouring lane that has to change into its lane before the end of the street,
        /// treating it as the vehicle ahead, unless that would mean braking harder than
        /// <see cref="LaneChangeRules.ComfortDecel"/>. Positive infinity when there is nobody to let in.
        /// </summary>
        float LetInAccel(TrafficAgent agent)
        {
            if (!m_Network.HasLaneChanges || !agent.Ticked || !TrafficNetwork.ChangesLanes(agent.Mode))
            {
                return float.PositiveInfinity;
            }

            int lane = agent.CurrentStep.Traversable;
            if (m_Network.IsTurnTraversable(lane))
            {
                return float.PositiveInfinity;
            }

            float length = m_Network.LengthOf(lane);
            TrafficAgent nearest = null;
            float nearestGap = float.PositiveInfinity;
            for (int side = 0; side < 2; side++)
            {
                int beside = side == 0 ? m_Network.Lanes[lane].LeftLane : m_Network.Lanes[lane].RightLane;
                if (beside < 0)
                {
                    continue;
                }

                // From the back of that lane's queue forwards, while still within reach.
                List<int> queue = m_Queues[beside];
                float scale = length / math.max(m_Network.LengthOf(beside), 0.01f);
                for (int i = queue.Count - 1; i >= 0; i--)
                {
                    TrafficAgent other = m_Agents[queue[i]];
                    float gap = CurrentDistance(other) * scale - other.Profile.Length - agent.Distance;
                    if (gap > LetInRange)
                    {
                        break;
                    }

                    if (gap <= 0f || gap >= nearestGap || !other.Ticked || other.RequestedTurn >= 0)
                    {
                        continue;
                    }

                    int target = LaneChangeTarget(other);
                    float left = (other.OnLastStep ? other.Route.EndOffset : m_Network.LengthOf(beside)) - other.Distance;
                    if (target >= 0 && left <= LaneChangeRules.MandatoryLookahead && m_Network.ChangeToward(beside, target, other.Mode, other.Profile.ClassFor(other.Mode)) == lane)
                    {
                        nearest = other;
                        nearestGap = gap;
                    }
                }
            }

            if (nearest == null)
            {
                return float.PositiveInfinity;
            }

            float accel = Accel(agent, lane, agent.Speed, nearestGap, nearest.Speed);
            return accel < -LaneChangeRules.ComfortDecel ? float.PositiveInfinity : accel;
        }

        /// <summary>Seconds two vehicles stopped side by side at the line, each needing the other's lane, wait before they swap.</summary>
        const float SwapAfterSeconds = 3f;

        /// <summary>
        /// Two vehicles stopped side by side at the end of the street, each needing the other's
        /// lane, would wait for ever: after <see cref="SwapAfterSeconds"/> they squeeze past each
        /// other, each taking the other's place in the other's queue. False when there is no
        /// such pair.
        /// </summary>
        bool SwapWithNeighbour(TrafficAgent agent, int to)
        {
            if (agent.StoppedSince == ulong.MaxValue || Tick - agent.StoppedSince < (ulong)(SwapAfterSeconds * SimConstants.TicksPerSecond))
            {
                return false;
            }

            int from = agent.CurrentStep.Traversable;
            float myDistance = CurrentDistance(agent);
            if (!m_Network.ChangeOpenAt(from, to, myDistance))
            {
                return false; // short of a turn pocket's taper (#563)
            }

            float d = myDistance * m_Network.LengthOf(to) / math.max(m_Network.LengthOf(from), 0.01f);
            List<int> queue = m_Queues[to];
            for (int i = 0; i < queue.Count; i++)
            {
                TrafficAgent other = m_Agents[queue[i]];
                float od = CurrentDistance(other);
                bool overlaps = od > d - agent.Profile.Length && od - other.Profile.Length < d;
                if (!overlaps || other.RequestedTurn >= 0 || other.CurrentSpeed > 0.5f)
                {
                    continue;
                }

                int otherTarget = LaneChangeTarget(other);
                if (otherTarget < 0 || m_Network.ChangeToward(to, otherTarget, other.Mode, other.Profile.ClassFor(other.Mode)) != from || !m_Network.MayChange(to, from, other.Mode, other.Profile.ClassFor(other.Mode)))
                {
                    continue;
                }

                // Each must clear the vehicle behind its new place (a lorry is longer than the car it swaps with).
                List<int> mine = m_Queues[from];
                int myIndex = QueueIndexOf(agent, from);
                if (!ClearsFollower(queue, i, od - agent.Profile.Length) ||
                    !ClearsFollower(mine, myIndex, myDistance - other.Profile.Length))
                {
                    continue;
                }

                QueueSet(from, myIndex, other.Id); // TrafficSim.Queues.cs
                QueueSet(to, i, agent.Id);
                m_Reserved[from] = math.max(0f, m_Reserved[from] + other.Profile.Footprint - agent.Profile.Footprint);
                m_Reserved[to] = math.max(0f, m_Reserved[to] + agent.Profile.Footprint - other.Profile.Footprint);
                Swapped(agent, from, to, od);
                Swapped(other, to, from, myDistance);
                if (!other.Ticked)
                {
                    StartFreeRun(other, other.Distance);
                }

                return true;
            }

            return false;

            bool ClearsFollower(List<int> lane, int index, float rear) =>
                index + 1 >= lane.Count || CurrentDistance(m_Agents[lane[index + 1]]) <= rear - CollisionMargin;

            void Swapped(TrafficAgent who, int left, int joined, float distance)
            {
                who.Route.Steps[who.Step] = new RouteStep(m_Network.LaneTraversable(joined), true);
                who.Distance = distance;
                who.LaneChangedFrom = left;
                who.LaneChangeTick = Tick;
                who.LastProgressTick = Tick;
                Stats.LaneChanges++;
            }
        }

        // ---------------------------------------------------------------- event mode

        /// <summary>
        /// A vehicle moved by events at the end of its free run, not in the lane it needs: it
        /// joins the back of the next lane's queue where there is room, and runs on along it.
        /// With no room it looks again a second later, and after
        /// <see cref="LaneChangeRules.PatienceSeconds"/> finds a way on from where it is.
        /// </summary>
        void ChangeLanesAtRunEnd(TrafficAgent agent, int target)
        {
            // Queued short of a turn pocket's taper (#563): it may not change yet, and waiting there is no reason to give up.
            int first = m_Network.ChangeToward(agent.CurrentStep.Traversable, target, agent.Mode, agent.Profile.ClassFor(agent.Mode));
            if (first >= 0 && !m_Network.ChangeOpenAt(agent.CurrentStep.Traversable, first, CurrentDistance(agent)))
            {
                Schedule(agent, Tick + (ulong)SimConstants.TicksPerSecond);
                return;
            }

            bool moved = false;
            while (target >= 0)
            {
                int lane = agent.CurrentStep.Traversable;
                int next = m_Network.ChangeToward(lane, target, agent.Mode, agent.Profile.ClassFor(agent.Mode));
                if (next < 0 || !RoomOn(agent, next) || !m_Network.ChangeOpenAt(lane, next, CurrentDistance(agent)))
                {
                    break;
                }

                List<int> queue = m_Queues[next];
                float lengthFrom = m_Network.LengthOf(lane);
                float d = CurrentDistance(agent) * (lengthFrom > 0.01f ? m_Network.LengthOf(next) / lengthFrom : 1f);
                if (queue.Count > 0)
                {
                    TrafficAgent last = m_Agents[queue[queue.Count - 1]];
                    d = math.min(d, CurrentDistance(last) - last.Profile.Footprint);
                }

                if (d < 0f)
                {
                    break;
                }

                DoChange(agent, lane, next, queue.Count, d);
                moved = true;
                target = LaneChangeTarget(agent);
            }

            if (moved)
            {
                agent.StoppedSince = ulong.MaxValue;
                StartFreeRun(agent, agent.Distance);
                return;
            }

            int toward = m_Network.ChangeToward(agent.CurrentStep.Traversable, target, agent.Mode, agent.Profile.ClassFor(agent.Mode));
            bool outOfReach = toward < 0;
            if (!outOfReach && SwapWithNeighbour(agent, toward))
            {
                StartFreeRun(agent, agent.Distance);
                return;
            }

            if (agent.StoppedSince == ulong.MaxValue && !outOfReach)
            {
                agent.StoppedSince = Tick;
            }
            else if (outOfReach || Tick - agent.StoppedSince >= (ulong)LaneChangePatienceTicks)
            {
                KeepToLane(agent);
                if (LaneChangeTarget(agent) < 0)
                {
                    OnFreeRunEnd(agent);
                    return;
                }
            }

            Schedule(agent, Tick + (ulong)SimConstants.TicksPerSecond);
        }

        // ---------------------------------------------------------------- drawing

        /// <summary>Slides a vehicle that has just changed lanes across from the lane it left (drawing only).</summary>
        void SlideAcross(TrafficAgent agent, float distance, ref float3 position)
        {
            if (agent.LaneChangedFrom < 0 || agent.LaneChangedFrom >= m_Network.Lanes.Count || Tick < agent.LaneChangeTick)
            {
                return;
            }

            ulong since = Tick - agent.LaneChangeTick;
            int lane = agent.CurrentStep.Traversable;
            if (since >= (ulong)LaneChangeBlendTicks || m_Network.IsTurnTraversable(lane))
            {
                return;
            }

            Lane now = m_Network.Lanes[lane];
            Lane before = m_Network.Lanes[agent.LaneChangedFrom];
            if (before.From != now.From || before.To != now.To)
            {
                return; // it has driven on since
            }

            float t = since / (float)LaneChangeBlendTicks;
            t = t * t * (3f - 2f * t);
            float3 old = before.Path.PointAt(distance * before.Length / math.max(now.Length, 0.01f));
            position = math.lerp(old, position, t);
        }
    }
}
