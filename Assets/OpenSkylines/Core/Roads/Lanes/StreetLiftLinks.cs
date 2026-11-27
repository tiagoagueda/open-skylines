using System.Collections.Generic;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transit;
using Unity.Mathematics;
using Vector3 = System.Numerics.Vector3;

namespace OpenSkylines.Core.Roads.Lanes
{
    /// <summary>
    /// Puts the street lifts into the walking network (docs/TRANSIT.md, "Street
    /// lifts"). Each lift becomes one walkway from the street corner nearest its
    /// foot (at the lower street's level) to the corner nearest its top landing
    /// (at the upper street's), along the way a person goes: to the foot, up the
    /// shaft, over the footbridge, to the corner. Its pace is slowed so that
    /// walking it takes as long as the wait, the ride and the walks
    /// (<see cref="StreetLifts.PathSpeed"/>), so walkers' routes, the traffic's
    /// pedestrians and the accessibility layers all take the lift when it saves
    /// time. Sidewalk corners join it to every sidewalk at both corners. Its
    /// lane is keyed by the lift's persistent id, so saved traffic finds it again.
    /// A lift with no corner in reach at either end stands unlinked.
    /// </summary>
    public static class StreetLiftLinks
    {
        /// <summary>The high bits of a lift lane's key (<see cref="Lane.RoadId"/>): "LIFT", then the lift's persistent id.</summary>
        public const ulong KeyTag = 0x4C49_4654UL << 32;

        /// <summary>The road key of a lift's walkway.</summary>
        public static long KeyOf(ulong liftId) => unchecked((long)(KeyTag | (liftId & 0xFFFF_FFFFUL)));

        /// <summary>Whether a lane is a street lift's walkway.</summary>
        public static bool IsLift(Lane lane) => lane != null && lane.Kind == LaneKind.Sidewalk && unchecked(((ulong)lane.RoadId & 0xFFFF_FFFF_0000_0000UL) == KeyTag);

        /// <summary>The street corners a lift's landing may be linked to: the junctions with a sidewalk or shoulder, in junction order.</summary>
        public static List<Vector3> CornersOf(LaneNetwork lanes)
        {
            var corners = new List<Vector3>();
            if (lanes?.Junctions == null || lanes.Lanes == null)
            {
                return corners;
            }

            var has = new bool[lanes.Junctions.Length];
            foreach (NetLane lane in lanes.Lanes)
            {
                if (!lane.Type.IsWalkable())
                {
                    continue;
                }

                if (lane.FromJunction >= 0 && lane.FromJunction < has.Length) has[lane.FromJunction] = true;
                if (lane.ToJunction >= 0 && lane.ToJunction < has.Length) has[lane.ToJunction] = true;
            }

            for (int j = 0; j < has.Length; j++)
            {
                if (has[j])
                {
                    float3 p = lanes.Junctions[j].Position;
                    corners.Add(new Vector3(p.x, p.y, p.z));
                }
            }

            return corners;
        }

        /// <summary>
        /// Adds the lifts to a traffic network being built from <paramref name="lanes"/>:
        /// <paramref name="trafficLane"/> is the traffic lane of each lane-network lane
        /// (-1 for none), and intersection ids are junction indices. Returns the walkways added.
        /// </summary>
        public static int Add(TrafficNetworkBuilder builder, LaneNetwork lanes, int[] trafficLane, IReadOnlyList<StreetLiftSpan> lifts)
        {
            if (builder == null || lanes == null || lifts == null || lifts.Count == 0 || lanes.Junctions == null)
            {
                return 0;
            }

            // Sidewalks at each junction, in lane order, and the junctions that have any.
            var walkways = new List<int>[lanes.Junctions.Length];
            for (int i = 0; i < lanes.Lanes.Length; i++)
            {
                NetLane lane = lanes.Lanes[i];
                if (trafficLane[i] < 0 || !lane.Type.IsWalkable())
                {
                    continue;
                }

                foreach (int j in new[] { lane.FromJunction, lane.ToJunction })
                {
                    if (j < 0 || j >= walkways.Length)
                    {
                        continue;
                    }

                    walkways[j] ??= new List<int>();
                    if (!walkways[j].Contains(trafficLane[i]))
                    {
                        walkways[j].Add(trafficLane[i]);
                    }
                }
            }

            var corners = new List<Vector3>();
            var cornerJunction = new List<int>();
            for (int j = 0; j < walkways.Length; j++)
            {
                if (walkways[j] != null)
                {
                    float3 p = lanes.Junctions[j].Position;
                    corners.Add(new Vector3(p.x, p.y, p.z));
                    cornerJunction.Add(j);
                }
            }

            int added = 0;
            foreach (StreetLiftSpan lift in lifts)
            {
                int foot = StreetLifts.Anchor(lift.Bottom, corners);
                int head = foot < 0 ? -1 : StreetLifts.Anchor(lift.Top, corners, foot);
                if (foot < 0 || head < 0)
                {
                    continue;
                }

                int from = cornerJunction[foot], to = cornerJunction[head];
                List<Vector3> points = StreetLifts.Path(corners[foot], lift.Bottom, lift.Top, corners[head]);
                var path = new float3[points.Count];
                for (int k = 0; k < path.Length; k++)
                {
                    path[k] = new float3(points[k].X, points[k].Y, points[k].Z);
                }

                var polyline = new Polyline(path);
                float walk = StreetLifts.Flat(corners[foot], lift.Bottom) + StreetLifts.Flat(lift.Top, corners[head]);
                int lane = builder.AddLane(LaneKind.Sidewalk, from, to, polyline, TrafficNetworkBuilder.WalkSpeedLimit, KeyOf(lift.Key));
                builder.SetWalkSpeedLimit(lane, StreetLifts.PathSpeed(polyline.Length, lift.Seconds, walk, TrafficNetworkBuilder.WalkSpeedLimit));
                foreach (int w in walkways[from])
                {
                    builder.AddWalkingTurn(from, lane, w, TurnKind.SidewalkCorner);
                }

                foreach (int w in walkways[to])
                {
                    builder.AddWalkingTurn(to, lane, w, TurnKind.SidewalkCorner);
                }

                added++;
            }

            return added;
        }
    }
}
