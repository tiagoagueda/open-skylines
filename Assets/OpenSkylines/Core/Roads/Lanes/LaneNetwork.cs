using System.Collections.Generic;
using OpenSkylines.Core.Setup;
using Unity.Mathematics;

namespace OpenSkylines.Core.Roads.Lanes
{
    /// <summary>
    /// Everything the lane builder needs about the road graph, with no ECS
    /// types, so the model can be built and tested on its own. The ECS adapter
    /// (Simulation/Roads/LaneNetworkSystem) fills it from the road entities.
    /// </summary>
    public sealed class NetworkInput
    {
        public sealed class Segment
        {
            /// <summary>Stable identity of the segment (entity index and version).</summary>
            public ulong Key;

            /// <summary>Indices into <see cref="Nodes"/>.</summary>
            public int Start;
            public int End;

            public Bezier3 Curve;
            public float StartTrim;
            public float EndTrim;
            public CrossSection Section;

            /// <summary>
            /// The segment runs in a road tunnel: its traffic keeps to its lanes and
            /// keeps longer gaps (<see cref="Underground.TunnelRules"/>). The whole
            /// segment counts while tunnel stretches are not split from their approaches.
            /// </summary>
            public bool Tunnel;

            /// <summary>
            /// The heavy-traffic ban on the segment (issue #167, <see cref="Core.Traffic.LorryBans"/>):
            /// its own or its district's, whichever is stricter. Its lanes lose lorries
            /// (<see cref="Core.Traffic.LorryBan.All"/>) or take them for access only.
            /// </summary>
            public Core.Traffic.LorryBan Lorries;

            /// <summary>
            /// A road tunnel's dangerous-goods category (issue #235, <see cref="Underground.TunnelDangerousGoods"/>),
            /// resolved: its lanes are closed to the loads it keeps out. <see cref="Underground.TunnelAdr.Auto"/>
            /// or <see cref="Underground.TunnelAdr.A"/> (and any segment not in a tunnel): no restriction.
            /// </summary>
            public Underground.TunnelAdr DangerousGoods;

            /// <summary>
            /// The vehicles a modal filter stops where the segment meets its start node and its
            /// end node (issue #168, <see cref="ModalFilters"/>); none for no filter.
            /// </summary>
            public VehicleMask FilterAtStart;
            public VehicleMask FilterAtEnd;

            /// <summary>
            /// What drivers are asked to keep on it, m/s (issue #591: a landmark bridge's
            /// advisory speed in wind, below its limit); road traffic takes it as its target
            /// as on a tight curve. 0 for none; railway track keeps its limit.
            /// </summary>
            public float AdvisorySpeed;
        }

        public sealed class Node
        {
            public float3 Position;

            /// <summary>Junction outline from the road editor, counter-clockwise; null to compute it here.</summary>
            public List<float2> Outline;

            /// <summary>What the player set at this junction; null for the game's own choices.</summary>
            public JunctionInput Junction;
        }

        public readonly List<Segment> Segments = new List<Segment>();
        public readonly List<Node> Nodes = new List<Node>();
        public TrafficSide Side = TrafficSide.Right;

        /// <summary>The track trams keep to on a road with track both ways; normally the road's side.</summary>
        public TrafficSide TramSide = TrafficSide.Right;

        /// <summary>The <c>RoadNetwork.Version</c> this input was read from.</summary>
        public uint RoadVersion;

        /// <summary>
        /// Sets every segment's trims and every node's outline from the widths of the
        /// roads that meet, as the road editor does. For inputs made by hand (tests,
        /// imports); the editor's own data already has them.
        /// </summary>
        public void ShapeJunctions()
        {
            for (int n = 0; n < Nodes.Count; n++)
            {
                var arms = new List<IntersectionGeometry.Arm>();
                var ends = new List<(Segment segment, bool atStart)>();
                foreach (Segment s in Segments)
                {
                    if (s.Start == n)
                    {
                        ends.Add((s, true));
                    }

                    if (s.End == n)
                    {
                        ends.Add((s, false));
                    }
                }

                foreach ((Segment s, bool atStart) in ends)
                {
                    arms.Add(new IntersectionGeometry.Arm
                    {
                        Centre = IntersectionGeometry.Sample(s.Curve, !atStart),
                        LeftHalfWidth = s.Section.HalfWidth,
                        RightHalfWidth = s.Section.HalfWidth,
                    });
                }

                IntersectionGeometry.Result shape = IntersectionGeometry.Compute(arms);
                for (int i = 0; i < ends.Count; i++)
                {
                    if (ends[i].atStart)
                    {
                        ends[i].segment.StartTrim = shape.Trims[i];
                    }
                    else
                    {
                        ends[i].segment.EndTrim = shape.Trims[i];
                    }
                }

                Nodes[n].Outline = shape.Polygon;
            }
        }
    }

    /// <summary>
    /// The lane network: lanes, turns through junctions, the conflicts between
    /// turns, movements, and how each junction is controlled. Derived data,
    /// rebuilt from the road graph whenever it changes, in a deterministic order.
    /// Movement code (traffic, pathfinding) reads it and never changes it; it
    /// is the interface between roads and traffic. Flat arrays of plain structs,
    /// so they copy straight into NativeArrays or blobs for jobs.
    /// </summary>
    public sealed class LaneNetwork
    {
        public uint RoadVersion;
        public TrafficSide Side;

        public NetLane[] Lanes;
        public NetTurn[] Turns;

        /// <summary>Turn indices grouped by the lane they leave from (see <see cref="NetLane.TurnStart"/>).</summary>
        public int[] LaneTurns;

        /// <summary>Turn indices, grouped per turn (see <see cref="NetTurn.ConflictStart"/>).</summary>
        public int[] Conflicts;

        public NetMovement[] Movements;
        public NetArm[] Arms;
        public NetJunction[] Junctions;
        public float2[] Outlines;
        public SignalStage[] Stages;

        /// <summary>First lane of each input segment: lanes of segment s are SegmentLaneStart[s] .. SegmentLaneStart[s + 1].</summary>
        public int[] SegmentLaneStart;

        public static LaneNetwork Empty => LaneNetworkBuilder.Build(new NetworkInput());

        public int LaneCount => Lanes.Length;

        /// <summary>Turns leaving a lane.</summary>
        public System.ArraySegment<int> TurnsFrom(int lane) => new System.ArraySegment<int>(LaneTurns, Lanes[lane].TurnStart, Lanes[lane].TurnCount);

        public System.ArraySegment<int> ConflictsOf(int turn) => new System.ArraySegment<int>(Conflicts, Turns[turn].ConflictStart, Turns[turn].ConflictCount);

        /// <summary>The lane with this key, or -1.</summary>
        public int FindLane(ulong key)
        {
            for (int i = 0; i < Lanes.Length; i++)
            {
                if (Lanes[i].Key == key)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>The lane closest to p on XZ that allows any of the given users, or -1. t is the curve parameter there.</summary>
        public int NearestLane(float3 p, VehicleMask users, out float t)
        {
            int best = -1;
            float bestSq = float.MaxValue;
            t = 0f;
            for (int i = 0; i < Lanes.Length; i++)
            {
                if ((Lanes[i].Allowed & users) == 0)
                {
                    continue;
                }

                float4 b = Lanes[i].Curve.BoundsXZ();
                float dx = math.max(0f, math.max(b.x - p.x, p.x - b.z));
                float dz = math.max(0f, math.max(b.y - p.z, p.z - b.w));
                if (dx * dx + dz * dz > bestSq)
                {
                    continue;
                }

                float ct = Lanes[i].Curve.ClosestT(p, 16);
                float d = Bezier3.DistanceSqXZ(Lanes[i].Curve.Position(ct), p);
                if (d < bestSq)
                {
                    bestSq = d;
                    best = i;
                    t = ct;
                }
            }

            return best;
        }

        /// <summary>The junction's signal stage at a movement time (milliseconds since the start of the game), or -1 if unsignalled.</summary>
        public int StageAt(int junction, long movementMs)
        {
            NetJunction j = Junctions[junction];
            if (j.Control != IntersectionControl.Signal || j.StageCount == 0)
            {
                return -1;
            }

            long cycle = 0;
            for (int s = 0; s < j.StageCount; s++)
            {
                cycle += Stages[j.StageStart + s].TotalMs;
            }

            long local = ((movementMs + j.SignalOffsetMs) % cycle + cycle) % cycle;
            for (int s = 0; s < j.StageCount; s++)
            {
                int total = Stages[j.StageStart + s].TotalMs;
                if (local < total)
                {
                    return s;
                }

                local -= total;
            }

            return j.StageCount - 1;
        }
    }
}
