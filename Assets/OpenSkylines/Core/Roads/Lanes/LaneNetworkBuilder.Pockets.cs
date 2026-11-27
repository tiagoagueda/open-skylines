// Turn pockets before junctions. OpenSkylines' own (MIT); not from A/B Street.

using System.Collections.Generic;
using OpenSkylines.Core.Setup;
using Unity.Mathematics;

namespace OpenSkylines.Core.Roads.Lanes
{
    public static partial class LaneNetworkBuilder
    {
        /// <summary>Length of a turn pocket at full width, where turning vehicles wait (four or five cars), in metres.</summary>
        public const float PocketStorageMetres = 30f;

        /// <summary>Length over which the road widens into a pocket, in metres.</summary>
        public const float PocketTaperMetres = 15f;

        /// <summary>A pocket shorter than this overall (taper and storage) is not built.</summary>
        public const float MinPocketMetres = 20f;

        /// <summary>Added to the parent lane's index for a pocket's key, so it never meets a strip's key.</summary>
        const int PocketKeyBase = 0x4000;

        /// <summary>The turn a pocket is for: across the oncoming traffic, left where traffic keeps right.</summary>
        public static TurnType PocketTurn(TrafficSide side) => side == TrafficSide.Left ? TurnType.Right : TurnType.Left;

        /// <summary>The key of the pocket that widens out of lane <paramref name="parentIndex"/> of a segment.</summary>
        public static ulong PocketKey(ulong segmentKey, int parentIndex) => LaneKey(segmentKey, PocketKeyBase + parentIndex);

        /// <summary>
        /// Per node, the roads meeting it, sorted as <see cref="Build"/> sorts its arms
        /// (without lanes): enough to tell which way a turn goes before the lanes exist.
        /// </summary>
        static List<ArmInfo>[] SketchArms(NetworkInput input)
        {
            var result = new List<ArmInfo>[input.Nodes.Count];
            for (int n = 0; n < result.Length; n++)
            {
                result[n] = new List<ArmInfo>();
            }

            for (int s = 0; s < input.Segments.Count; s++)
            {
                NetworkInput.Segment seg = input.Segments[s];
                result[seg.Start].Add(SketchArm(s, seg, true));
                if (seg.End != seg.Start)
                {
                    result[seg.End].Add(SketchArm(s, seg, false));
                }
            }

            foreach (List<ArmInfo> arms in result)
            {
                arms.Sort((a, b) =>
                {
                    int byAngle = a.Angle.CompareTo(b.Angle);
                    return byAngle != 0 ? byAngle : a.Segment.CompareTo(b.Segment);
                });
            }

            return result;
        }

        static ArmInfo SketchArm(int s, NetworkInput.Segment seg, bool atStart)
        {
            var arm = new ArmInfo
            {
                Segment = s,
                AtStart = atStart,
                Direction = math.normalizesafe(RoadGeometry.ArmDirection(seg.Curve, atStart).xz, new float2(1f, 0f)),
                Section = seg.Section,
            };
            arm.Angle = math.atan2(arm.Direction.y, arm.Direction.x);
            return arm;
        }

        /// <summary>Adds the turn pockets of segment s, one per junction it reaches at most, after its own lanes.</summary>
        static void AddPockets(NetworkInput input, int s, List<ArmInfo>[] sketch, List<NetLane> lanes, int firstLane)
        {
            NetworkInput.Segment seg = input.Segments[s];
            if (seg.Start == seg.End || seg.Section.Class == RoadClass.Motorway || seg.Section.Network != TrackNetwork.Road)
            {
                return;
            }

            AddPocket(input, s, LaneDirection.Forward, sketch[seg.End], lanes, firstLane);
            AddPocket(input, s, LaneDirection.Backward, sketch[seg.Start], lanes, firstLane);
        }

        /// <summary>
        /// A pocket for the lanes going one way, where the innermost driving lane has a
        /// median or a shared turning lane beside it at least a driving lane wide, the
        /// junction it reaches has a road to turn into across the oncoming traffic and
        /// another to go on to, and the lane is long enough.
        /// </summary>
        static void AddPocket(NetworkInput input, int s, LaneDirection direction, List<ArmInfo> arms, List<NetLane> lanes, int firstLane)
        {
            if (arms.Count < 3)
            {
                return; // dead ends and bends have nothing to turn into
            }

            NetworkInput.Segment seg = input.Segments[s];
            List<LaneSpec> specs = seg.Section.Lanes;

            // Towards the middle of the road, in cross-section order (left to right, Start to End).
            int step = (direction == LaneDirection.Forward) == (input.Side != TrafficSide.Left) ? -1 : 1;
            int parent = -1;
            for (int i = 0; i < specs.Count; i++)
            {
                if (specs[i].Type == LaneType.Driving && specs[i].Direction == direction && (parent < 0 || (i - parent) * step > 0))
                {
                    parent = i;
                }
            }

            int strip = parent + step;
            if (parent < 0 || strip < 0 || strip >= specs.Count)
            {
                return;
            }

            LaneSpec room = specs[strip];
            if ((room.Type != LaneType.Median && room.Type != LaneType.SharedLeftTurn) || room.Width < LaneType.Driving.MinWidth() - 1e-3f)
            {
                return;
            }

            TurnType turn = PocketTurn(input.Side);
            NetLane from = lanes[firstLane + parent];
            if (!PermittedByLane(from, turn) || !OffersPocketTurns(arms, s, direction == LaneDirection.Backward, turn))
            {
                return;
            }

            // A median or turning lane serves the junctions at both ends: each pocket takes at most half of it.
            float total = math.min(PocketStorageMetres + PocketTaperMetres, from.Length * 0.5f - 1f);
            if (total < MinPocketMetres)
            {
                return;
            }

            float taper = math.min(PocketTaperMetres, total / 3f);
            float storage = total - taper;
            float width = math.min(room.Width, from.Width);

            // Beside the parent lane, towards the middle: Offset moves right of the lane's own travel direction.
            float across = (from.Width + width) * 0.5f * step;
            float travelAcross = direction == LaneDirection.Forward ? across : -across;
            Bezier3 curve = from.Curve.Sub(math.saturate(1f - storage / from.Length), 1f).Offset(travelAcross);

            NetLane pocket = from;
            pocket.Index = strip;
            pocket.Key = PocketKey(seg.Key, parent);
            pocket.Turns = turn.AsMask();
            pocket.Kerb = default;
            pocket.Curve = curve;
            pocket.Length = math.max(0.1f, curve.Length());
            pocket.Width = width;
            pocket.FromJunction = -1;
            pocket.Pocket = true;
            pocket.PocketParent = firstLane + parent;
            pocket.PocketTaper = taper;
            lanes.Add(pocket);
        }

        /// <summary>
        /// Whether a road arriving at a node (arm of segment s) has a road with driving
        /// lanes out to turn into on the pocket's side, and another to carry on along.
        /// </summary>
        static bool OffersPocketTurns(List<ArmInfo> arms, int s, bool atStart, TurnType turn)
        {
            int sa = -1;
            for (int a = 0; a < arms.Count; a++)
            {
                if (arms[a].Segment == s && arms[a].AtStart == atStart)
                {
                    sa = a;
                }
            }

            if (sa < 0)
            {
                return false;
            }

            bool across = false, onwards = false;
            for (int da = 0; da < arms.Count; da++)
            {
                if (da == sa || !HasDrivingLaneOut(arms[da]))
                {
                    continue;
                }

                if (TurnTypeBetween(arms, sa, da) == turn)
                {
                    across = true;
                }
                else
                {
                    onwards = true;
                }
            }

            return across && onwards;
        }

        /// <summary>Whether a road has a driving lane leaving the node (forward lanes leave the segment's Start).</summary>
        static bool HasDrivingLaneOut(ArmInfo arm)
        {
            LaneDirection leaving = arm.AtStart ? LaneDirection.Forward : LaneDirection.Backward;
            foreach (LaneSpec spec in arm.Section.Lanes)
            {
                if (spec.Type == LaneType.Driving && spec.Direction == leaving)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Puts a segment's pockets that reach this node into the arm's lanes, between
        /// the lane each widens out of and the strip it takes the room from.
        /// </summary>
        static void InsertPockets(ArmInfo arm, int node, int firstLane, int firstPocket, int end, List<NetLane> lanes)
        {
            for (int l = firstPocket; l < end; l++)
            {
                NetLane pocket = lanes[l];
                if (!pocket.Pocket || pocket.ToJunction != node)
                {
                    continue;
                }

                int parent = arm.LanesAway.IndexOf(pocket.PocketParent);
                int strip = arm.LanesAway.IndexOf(firstLane + pocket.Index);
                arm.LanesAway.Insert(math.max(parent, strip), l);
            }
        }

        /// <summary>
        /// At each pocket reaching the node: the pocket keeps only the turns it is for,
        /// and the driving lanes beside it going the same way lose those turns. Left as
        /// it was where that would leave the pocket or a lane with no way on.
        /// </summary>
        static void SplitForPockets(List<(NetTurn turn, int srcArm, int dstArm)> all, List<NetLane> lanes, int node)
        {
            var pockets = new List<int>();
            foreach (var t in all)
            {
                NetLane from = lanes[t.turn.From];
                if (from.Pocket && from.ToJunction == node && !pockets.Contains(t.turn.From))
                {
                    pockets.Add(t.turn.From);
                }
            }

            foreach (int p in pockets)
            {
                NetLane pocket = lanes[p];
                TurnType turn = (pocket.Turns & TurnMask.Left) != 0 ? TurnType.Left : TurnType.Right;
                if (!all.Exists(t => t.turn.From == p && t.turn.Type == turn))
                {
                    continue; // nothing to turn into after all: the pocket keeps every turn
                }

                all.RemoveAll(t => t.turn.From == p && t.turn.Type != turn);

                // The lanes beside it: the same road and direction, driving lanes only (bus lanes keep theirs).
                var beside = new List<int>();
                foreach (var t in all)
                {
                    NetLane from = lanes[t.turn.From];
                    if (t.turn.From != p && !from.Pocket && from.Type == LaneType.Driving && from.Segment == pocket.Segment &&
                        from.Direction == pocket.Direction && from.ToJunction == node && !beside.Contains(t.turn.From))
                    {
                        beside.Add(t.turn.From);
                    }
                }

                foreach (int l in beside)
                {
                    if (all.Exists(t => t.turn.From == l && t.turn.Type != turn))
                    {
                        all.RemoveAll(t => t.turn.From == l && t.turn.Type == turn);
                    }
                }
            }
        }
    }
}
