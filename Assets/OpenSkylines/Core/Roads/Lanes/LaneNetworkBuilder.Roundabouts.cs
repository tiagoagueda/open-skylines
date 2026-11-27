// Lane discipline and signals on roundabout rings. OpenSkylines' own (MIT); not from A/B Street.

using System.Collections.Generic;
using Unity.Mathematics;

namespace OpenSkylines.Core.Roads.Lanes
{
    public static partial class LaneNetworkBuilder
    {
        /// <summary>
        /// At a node of a ring with spiral markings or turbo lanes (<see cref="RoundaboutDesign.Discipline"/>),
        /// keeps only the turns its markings allow. Where a road leaves the ring, the
        /// outermost ring lane must leave with it and every other lane keeps its place or
        /// moves one lane out (the spiral), so the lane beyond the exit is refilled from
        /// inside; elsewhere every lane keeps its place. The inner lane leaves too only where
        /// the exit has two lanes (A/B Street's lane matching already pairs them). Entries are matched lane to
        /// lane by the merging filter: the near-side lane joins the outer ring lane.
        /// </summary>
        static List<(NetTurn turn, int srcArm, int dstArm)> KeepToRingLanes(
            List<(NetTurn turn, int srcArm, int dstArm)> input, List<NetLane> lanes, List<ArmInfo> armList, int node)
        {
            int ringIn = -1, ringOut = -1;
            bool exit = false;
            var discipline = RingLaneDiscipline.Free;
            for (int a = 0; a < armList.Count; a++)
            {
                bool ring = RoundaboutDesign.IsRing(armList[a].Section);
                if (ring && RoundaboutDesign.Discipline(armList[a].Section) != RingLaneDiscipline.Free)
                {
                    discipline = RoundaboutDesign.Discipline(armList[a].Section);
                }

                foreach (int l in armList[a].LanesAway)
                {
                    if (lanes[l].Type != LaneType.Driving)
                    {
                        continue;
                    }

                    if (ring && IsIncoming(lanes[l], node)) ringIn = a;
                    if (ring && IsOutgoing(lanes[l], node)) ringOut = a;
                    if (!ring && IsOutgoing(lanes[l], node)) exit = true;
                }
            }

            if (discipline == RingLaneDiscipline.Free || ringIn < 0 || ringOut < 0 || ringIn == ringOut)
            {
                return input;
            }

            List<int> inLanes = RingLanesInnerFirst(lanes, armList[ringIn], node, incoming: true);
            List<int> outLanes = RingLanesInnerFirst(lanes, armList[ringOut], node, incoming: false);
            if (inLanes.Count < 2)
            {
                return input;
            }

            var result = new List<(NetTurn turn, int srcArm, int dstArm)>(input.Count);
            foreach (var t in input)
            {
                int i = t.srcArm == ringIn ? inLanes.IndexOf(t.turn.From) : -1;
                if (i < 0)
                {
                    result.Add(t);
                    continue;
                }

                bool outermost = i == inLanes.Count - 1;
                if (t.dstArm == ringOut)
                {
                    int j = outLanes.IndexOf(t.turn.To);
                    bool keep = j < 0 || (exit ? !outermost && (j == i || j == i + 1) : j == i);
                    if (keep) result.Add(t);
                }
                else
                {
                    // Leaving: as A/B Street's lane matching left it (the outer lane only, unless the exit has
                    // as many lanes as the ring; then each ring lane keeps to its own exit lane, or an exit
                    // lane would have nothing feeding it).
                    result.Add(t);
                }
            }

            return result;
        }

        /// <summary>A ring arm's driving lanes arriving at (or leaving) the node, the one nearest the island first.</summary>
        static List<int> RingLanesInnerFirst(List<NetLane> lanes, ArmInfo arm, int node, bool incoming)
        {
            var list = new List<int>();
            foreach (int l in arm.LanesAway)
            {
                if (lanes[l].Type == LaneType.Driving && (incoming ? IsIncoming(lanes[l], node) : IsOutgoing(lanes[l], node)))
                {
                    list.Add(l);
                }
            }

            if (list.Count == 0)
            {
                return list;
            }

            // Left to right across the travel direction; the island is on the side the ring bends to.
            list.Sort((a, b) => Lateral(lanes[a], arm, incoming).CompareTo(Lateral(lanes[b], arm, incoming)));
            if (!BendsLeft(lanes[list[0]].Curve))
            {
                list.Reverse();
            }

            return list;
        }

        /// <summary>Whether a curve bends anticlockwise seen from above (to the left of its travel).</summary>
        static bool BendsLeft(in Bezier3 curve)
        {
            float2 d0 = curve.Direction(0f).xz;
            float2 d1 = curve.Direction(1f).xz;
            return d0.x * d1.y - d0.y * d1.x > 0f;
        }

        /// <summary>
        /// A node of a signalised ring (<see cref="RoundaboutDesign.IsSignalised"/>) where
        /// traffic enters: lights on the entry and on the ring before it.
        /// </summary>
        static bool SignalisedRingEntry(List<ArmInfo> armList)
        {
            bool signalised = false, entry = false;
            foreach (ArmInfo a in armList)
            {
                bool ring = RoundaboutDesign.IsRing(a.Section);
                signalised |= ring && RoundaboutDesign.IsSignalised(a.Section);
                if (ring)
                {
                    continue;
                }

                // An arm's section is laid looking away from the node: its backward lanes arrive.
                foreach (LaneSpec lane in a.Section.Lanes)
                {
                    entry |= lane.Type == LaneType.Driving && lane.Direction == LaneDirection.Backward;
                }
            }

            return signalised && entry;
        }
    }
}
