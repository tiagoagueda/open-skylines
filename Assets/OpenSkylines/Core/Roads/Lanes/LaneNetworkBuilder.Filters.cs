// Modal filters at junctions (issue #168). OpenSkylines' own (MIT); not from A/B Street.

using System.Collections.Generic;
using Unity.Mathematics;

namespace OpenSkylines.Core.Roads.Lanes
{
    public static partial class LaneNetworkBuilder
    {
        /// <summary>
        /// Applies the modal filters where roads meet the junction (<see cref="ArmInfo.Filter"/>,
        /// <see cref="ModalFilters"/>) to its vehicle turns: a turn into or out of a filtered road
        /// no longer carries the vehicles the filter stops (taken away when it carries none), and
        /// a lane coming in that has lost its every way on for some of them gets a U-turn back
        /// onto its own road for those (to the nearest lane the other way), as at a dead end: the
        /// vehicles turn round at the filter. The game's turns are unchanged where no road at
        /// the junction has a filter.
        /// </summary>
        static List<(NetTurn turn, int srcArm, int dstArm)> ApplyFilters(List<(NetTurn turn, int srcArm, int dstArm)> chosen,
            List<NetLane> lanes, List<ArmInfo> armList, int node, List<float2> outline)
        {
            VehicleMask filtered = VehicleMask.None;
            foreach (ArmInfo arm in armList)
            {
                filtered |= arm.Filter;
            }

            if (filtered == VehicleMask.None)
            {
                return chosen;
            }

            var result = new List<(NetTurn turn, int srcArm, int dstArm)>(chosen.Count);
            foreach (var t in chosen)
            {
                var kept = t;
                if (t.srcArm != t.dstArm)
                {
                    kept.turn.Allowed = ModalFilters.Through(t.turn.Allowed, armList[t.srcArm].Filter, armList[t.dstArm].Filter);
                }

                if (ModalFilters.CarriesAny(kept.turn.Allowed))
                {
                    result.Add(kept);
                }
            }

            // What each lane coming in can still carry on, and its U-turn (if any) to widen.
            var served = new Dictionary<int, VehicleMask>();
            var uTurn = new Dictionary<int, int>();
            for (int i = 0; i < result.Count; i++)
            {
                NetTurn turn = result[i].turn;
                served[turn.From] = (served.TryGetValue(turn.From, out VehicleMask s) ? s : VehicleMask.None) | turn.Allowed;
                if (result[i].srcArm == result[i].dstArm && !uTurn.ContainsKey(turn.From))
                {
                    uTurn[turn.From] = i;
                }
            }

            for (int a = 0; a < armList.Count; a++)
            {
                foreach (int src in armList[a].LanesAway)
                {
                    NetLane from = lanes[src];
                    if (!from.Type.IsForMovingVehicles() || from.Type.IsTrack() || !IsIncoming(from, node))
                    {
                        continue;
                    }

                    // Only vehicles a filter here stops, and only those that had a way on before it.
                    VehicleMask before = VehicleMask.None;
                    foreach (var t in chosen)
                    {
                        if (t.turn.From == src)
                        {
                            before |= t.turn.Allowed;
                        }
                    }

                    VehicleMask missing = before & filtered & ~(served.TryGetValue(src, out VehicleMask now) ? now : VehicleMask.None);
                    if (missing == VehicleMask.None)
                    {
                        continue;
                    }

                    if (uTurn.TryGetValue(src, out int existing))
                    {
                        var widened = result[existing];
                        widened.turn.Allowed |= missing & lanes[widened.turn.To].Allowed;
                        result[existing] = widened;
                        continue;
                    }

                    // The nearest lane leaving the junction on the same road that takes them.
                    int best = -1;
                    float bestDistance = float.MaxValue;
                    foreach (int dst in armList[a].LanesAway)
                    {
                        NetLane to = lanes[dst];
                        if (dst == src || !to.Type.IsForMovingVehicles() || to.Type.IsTrack() || !IsOutgoing(to, node) ||
                            (from.Allowed & to.Allowed & missing) == VehicleMask.None)
                        {
                            continue;
                        }

                        float distance = math.distancesq(from.Curve.D.xz, to.Curve.A.xz);
                        if (distance < bestDistance)
                        {
                            best = dst;
                            bestDistance = distance;
                        }
                    }

                    if (best < 0)
                    {
                        continue; // a one-way road: the filter command refuses those
                    }

                    NetLane back = lanes[best];
                    Bezier3 curve = CurveyTurn(from.Curve, back.Curve, outline);
                    result.Add((new NetTurn
                    {
                        Junction = node,
                        From = src,
                        To = best,
                        Type = TurnType.UTurn,
                        Allowed = from.Allowed & back.Allowed & missing,
                        Curve = curve,
                        Length = math.max(0.1f, curve.Length()),
                        Key = TurnKey(from.Key, back.Key),
                    }, a, a));
                }
            }

            return result;
        }
    }
}
