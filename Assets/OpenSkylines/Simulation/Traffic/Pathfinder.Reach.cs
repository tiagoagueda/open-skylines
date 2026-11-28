using System.Collections.Generic;
using OpenSkylines.Core.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Seconds to one place from everywhere near it (issue #550): one search
    /// backwards from the place, so the economy asks once for every home of a
    /// workplace's candidates, or of a road link's out-commuters, instead of once
    /// a home. Made by <see cref="Pathfinder.ReachTo"/>; read with
    /// <see cref="SecondsFrom"/>.
    /// </summary>
    public sealed class LaneReach
    {
        internal float[] FromStart;
        internal float[] AfterEnd;
        internal float[] ByChange;
        internal int GoalLane;
        internal float GoalDist;
        internal Pathfinder Finder;
        internal TravelMode Mode;
        internal float Speed;

        /// <summary>For lorries, buses and coaches: lanes at their heavy-vehicle limits (#563).</summary>
        internal bool Heavy;

        /// <summary>Lanes the search settled (for tests and profiling).</summary>
        public int Settled { get; internal set; }

        /// <summary>
        /// Seconds from <paramref name="along"/> metres along <paramref name="lane"/>
        /// to the place, as <see cref="Pathfinder.Find"/> costs them without the
        /// route hierarchy; +infinity when there is no way within the search's reach.
        /// </summary>
        public float SecondsFrom(int lane, float along) => Finder.ReachSeconds(this, lane, along);
    }

    public sealed partial class Pathfinder
    {
        /// <summary>Seconds of a single lane a reach search is allowed beyond its limit, so a long lane that starts out of reach but passes in reach is still answered.</summary>
        public const float ReachSlackSeconds = 600f;

        List<int>[] m_ChangedInto;
        int m_ChangedIntoLanes = -1;

        /// <summary>
        /// Every lane's seconds to <paramref name="endDist"/> metres along
        /// <paramref name="endLane"/> for <paramref name="mode"/> (a road vehicle:
        /// it never reverses), up to <paramref name="maxSeconds"/> (and
        /// <see cref="ReachSlackSeconds"/> more): a search backwards from the
        /// place over the same costs as <see cref="Find"/> (lanes at their
        /// congestion and speed, turns, junction penalties, lane changes, water,
        /// closed turns and lanes, roads for access only), without the route
        /// hierarchy, so the times are the plain search's. Deterministic: ties go to
        /// the lower lane. Null when the place's lane does not take the mode.
        /// </summary>
        public LaneReach ReachTo(TravelMode mode, float speed, int endLane, float endDist, float maxSeconds, VehicleClasses vehicle = VehicleClasses.None)
        {
            Lane end = m_Network.Lanes[endLane];
            if (mode == TravelMode.Walk || !TrafficNetwork.Allows(end, mode))
            {
                return null;
            }

            m_Overlay = null;
            m_ClassCost = null;
            m_LaneOk = null;
            m_Class = TrafficNetwork.ClassOf(mode, vehicle);
            m_Heavy = IsHeavy(m_Class); // heavy-vehicle limits, as Find (#563)
            int n = m_Network.Lanes.Count;
            var reach = new LaneReach
            {
                FromStart = new float[n],
                AfterEnd = new float[n],
                ByChange = new float[n],
                GoalLane = endLane,
                GoalDist = endDist,
                Finder = this,
                Mode = mode,
                Speed = speed,
                Heavy = m_Heavy,
            };
            for (int i = 0; i < n; i++)
            {
                reach.FromStart[i] = reach.AfterEnd[i] = reach.ByChange[i] = float.PositiveInfinity;
            }

            ChangedInto();
            var done = new bool[n];
            var open = new MinHeap<float, int>();
            reach.FromStart[endLane] = endDist / LaneSpeed(end, speed, mode);
            open.Push(reach.FromStart[endLane], endLane, endLane);
            bool wet = m_Network.IsWet;
            float limit = maxSeconds + ReachSlackSeconds;
            while (open.Count > 0)
            {
                int x = open.Pop(out float s);
                if (done[x] || s > reach.FromStart[x])
                {
                    continue;
                }

                if (s > limit)
                {
                    break;
                }

                done[x] = true;
                reach.Settled++;
                Lane into = m_Network.Lanes[x];
                if (wet && m_Network.IsFloodedFor(x, mode))
                {
                    continue; // nobody drives into it (a search only leaves the flooded lane it starts on), so nothing comes by it
                }

                // Turns into the start of x, from the end of the lane before.
                IReadOnlyList<int> turns = into.TurnsAtStart;
                for (int k = 0; k < turns.Count; k++)
                {
                    int turnId = turns[k];
                    Turn turn = m_Network.Turns[turnId];
                    if (turn.ToLane != x || !turn.ToLaneStart || !turn.FromLaneEnd || !m_Network.Allows(turn, mode, m_Class))
                    {
                        continue;
                    }

                    int turnTraversable = n + turnId;
                    if (wet && m_Network.IsFloodedFor(turnTraversable, mode))
                    {
                        continue;
                    }

                    int p = turn.FromLane;
                    if (done[p])
                    {
                        continue;
                    }

                    Lane from = m_Network.Lanes[p];
                    float turnSpeed = wet ? m_Network.SpeedLimitOf(turnTraversable, mode) : turn.SpeedLimit;
                    float afterEnd = turn.Length / math.min(speed, turnSpeed) + Penalty(turn, false)
                        + LorryBans.EntryPenalty((from.AccessOnlyFor & m_Class) != 0, (into.AccessOnlyFor & m_Class) != 0) + s;
                    if (afterEnd < reach.AfterEnd[p])
                    {
                        reach.AfterEnd[p] = afterEnd;
                    }

                    Relax(reach, open, p, from.Length / LaneSpeed(from, speed, mode) + afterEnd);
                }

                // Lane changes onto x from the lanes beside it.
                if (m_Network.HasLaneChanges)
                {
                    List<int> beside = m_ChangedInto[x];
                    for (int k = 0; beside != null && k < beside.Count; k++)
                    {
                        int p = beside[k];
                        if (done[p] || !m_Network.MayChange(p, x, mode, m_Class))
                        {
                            continue;
                        }

                        Lane from = m_Network.Lanes[p];
                        float change = LaneChangePenalty + (from.Length < ShortLaneMetres ? ShortLaneChangePenalty : 0f)
                            + LorryBans.EntryPenalty((from.AccessOnlyFor & m_Class) != 0, (into.AccessOnlyFor & m_Class) != 0) + s;
                        if (change < reach.ByChange[p])
                        {
                            reach.ByChange[p] = change;
                        }

                        Relax(reach, open, p, change);
                    }
                }
            }

            return reach;
        }

        static void Relax(LaneReach reach, MinHeap<float, int> open, int lane, float cost)
        {
            if (cost < reach.FromStart[lane])
            {
                reach.FromStart[lane] = cost;
                open.Push(cost, lane, lane);
            }
        }

        /// <summary>For each lane, the lanes whose left or right neighbour it is (lane changes, backwards).</summary>
        void ChangedInto()
        {
            int n = m_Network.Lanes.Count;
            if (m_ChangedInto != null && m_ChangedIntoLanes == n)
            {
                return;
            }

            m_ChangedInto = new List<int>[n];
            m_ChangedIntoLanes = n;
            for (int p = 0; p < n; p++)
            {
                Lane lane = m_Network.Lanes[p];
                foreach (int x in new[] { lane.LeftLane, lane.RightLane })
                {
                    if (x < 0 || x >= n)
                    {
                        continue;
                    }

                    (m_ChangedInto[x] ??= new List<int>()).Add(p);
                }
            }
        }

        /// <summary>
        /// <see cref="LaneReach.SecondsFrom"/>: from a point on a lane, as a search
        /// starting there goes: along to the lane's end and on, to the place ahead on
        /// the same lane, or across to a lane beside it.
        /// </summary>
        internal float ReachSeconds(LaneReach reach, int laneId, float along)
        {
            if ((uint)laneId >= (uint)reach.FromStart.Length || reach.FromStart.Length != m_Network.Lanes.Count)
            {
                return float.PositiveInfinity;
            }

            Lane lane = m_Network.Lanes[laneId];
            if (!TrafficNetwork.Allows(lane, reach.Mode))
            {
                return float.PositiveInfinity;
            }

            float v = LaneSpeed(lane, reach.Speed, reach.Mode, reach.Heavy); // the reach's vehicle, not the last search's
            float best = float.PositiveInfinity;
            if (laneId == reach.GoalLane && reach.GoalDist >= along)
            {
                best = (reach.GoalDist - along) / v;
            }

            best = math.min(best, (lane.Length - along) / v + reach.AfterEnd[laneId]);
            best = math.min(best, reach.ByChange[laneId] - along / v);
            return best;
        }
    }
}
