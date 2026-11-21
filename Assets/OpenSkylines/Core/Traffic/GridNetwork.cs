using System.Collections.Generic;
using Unity.Mathematics;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>
    /// A small grid of two-way streets with a driving lane each way, sidewalks on
    /// both sides, crosswalks and sidewalk corners at every junction. Used by the
    /// tests and the traffic demo until the road code builds lanes from the real
    /// roads, and a reference for how that code should fill a
    /// <see cref="TrafficNetworkBuilder"/>.
    /// </summary>
    public static class GridNetwork
    {
        public sealed class Options
        {
            public int Columns = 3;
            public int Rows = 3;

            /// <summary>Distance between junction centres, in metres.</summary>
            public float BlockSize = 100f;

            /// <summary>Distance from a junction centre to where its lanes start, in metres.</summary>
            public float JunctionRadius = 8f;

            public float LaneOffset = 1.75f;
            public float SidewalkOffset = 5f;
            public float SpeedLimit = 13.9f;

            /// <summary>Road vehicles drive on the right by default (decided 19 November 2026).</summary>
            public bool DriveOnRight = true;

            /// <summary>Control at junctions where four roads meet.</summary>
            public IntersectionControl FourWayControl = IntersectionControl.Signal;

            /// <summary>Control at junctions where three roads meet (stop signs go on the side road).</summary>
            public IntersectionControl ThreeWayControl = IntersectionControl.Uncontrolled;

            public PriorityRule Priority = PriorityRule.YieldToRight;

            public bool PedestriansFirstAtCrossings = true;

            /// <summary>Map position of the south-west junction.</summary>
            public float3 Origin = float3.zero;
        }

        public static TrafficNetwork Build(Options options = null)
        {
            options ??= new Options();
            var builder = new TrafficNetworkBuilder { Priority = options.Priority, PedestriansFirstAtCrossings = options.PedestriansFirstAtCrossings };
            int cols = options.Columns;
            int rows = options.Rows;
            var nodes = new int[cols, rows];
            for (int x = 0; x < cols; x++)
            {
                for (int z = 0; z < rows; z++)
                {
                    nodes[x, z] = builder.AddIntersection(options.Origin + new float3(x * options.BlockSize, 0f, z * options.BlockSize));
                }
            }

            var roads = new List<Road>();
            for (int x = 0; x < cols; x++)
            {
                for (int z = 0; z < rows; z++)
                {
                    if (x + 1 < cols)
                    {
                        roads.Add(AddRoad(builder, options, nodes[x, z], nodes[x + 1, z], roads.Count));
                    }

                    if (z + 1 < rows)
                    {
                        roads.Add(AddRoad(builder, options, nodes[x, z], nodes[x, z + 1], roads.Count));
                    }
                }
            }

            int intersectionCount = cols * rows;
            var roadsAt = new List<Road>[intersectionCount];
            for (int i = 0; i < intersectionCount; i++)
            {
                roadsAt[i] = new List<Road>();
            }

            foreach (Road road in roads)
            {
                roadsAt[road.A].Add(road);
                roadsAt[road.B].Add(road);
            }

            for (int i = 0; i < intersectionCount; i++)
            {
                AddTurns(builder, options, i, roadsAt[i]);
            }

            TrafficNetwork network = builder.Build();

            for (int i = 0; i < intersectionCount; i++)
            {
                int degree = roadsAt[i].Count;
                IntersectionControl control = degree >= 4 ? options.FourWayControl : degree == 3 ? options.ThreeWayControl : IntersectionControl.Uncontrolled;
                if (control == IntersectionControl.Signal)
                {
                    network.SetSignals(i, SignalPlan.Opposing(network, i));
                }
                else if (control == IntersectionControl.StopSign)
                {
                    network.SetStopSigns(i, network.IncomingLanes(i));
                }
            }

            return network;
        }

        /// <summary>The driving lane from intersection <paramref name="from"/> to <paramref name="to"/>, or -1.</summary>
        public static int DrivingLane(TrafficNetwork network, int from, int to)
        {
            foreach (Lane lane in network.Lanes)
            {
                if (lane.Kind == LaneKind.Driving && lane.From == from && lane.To == to)
                {
                    return lane.Id;
                }
            }

            return -1;
        }

        /// <summary>A sidewalk between intersections <paramref name="a"/> and <paramref name="b"/>, or -1.</summary>
        public static int Sidewalk(TrafficNetwork network, int a, int b)
        {
            foreach (Lane lane in network.Lanes)
            {
                if (lane.Kind == LaneKind.Sidewalk && (lane.From == a && lane.To == b || lane.From == b && lane.To == a))
                {
                    return lane.Id;
                }
            }

            return -1;
        }

        sealed class Road
        {
            public int Index;
            public int A;
            public int B;
            public int ForwardLane;  // A to B
            public int BackwardLane; // B to A
            public int SidewalkRight; // right of A to B
            public int SidewalkLeft;
        }

        static Road AddRoad(TrafficNetworkBuilder builder, Options o, int a, int b, int index)
        {
            float3 pa = o.Origin + Position(o, a);
            float3 pb = o.Origin + Position(o, b);
            float3 h = math.normalize(pb - pa);
            float3 right = new float3(h.z, 0f, -h.x);
            float side = o.DriveOnRight ? 1f : -1f;
            float r = o.JunctionRadius;

            var road = new Road { Index = index, A = a, B = b };
            road.ForwardLane = builder.AddLane(LaneKind.Driving, a, b,
                new Polyline(pa + h * r + right * o.LaneOffset * side, pb - h * r + right * o.LaneOffset * side), o.SpeedLimit, index * 4L);
            road.BackwardLane = builder.AddLane(LaneKind.Driving, b, a,
                new Polyline(pb - h * r - right * o.LaneOffset * side, pa + h * r - right * o.LaneOffset * side), o.SpeedLimit, index * 4L + 1);
            road.SidewalkRight = builder.AddLane(LaneKind.Sidewalk, a, b,
                new Polyline(pa + h * r + right * o.SidewalkOffset, pb - h * r + right * o.SidewalkOffset), 0f, index * 4L + 2);
            road.SidewalkLeft = builder.AddLane(LaneKind.Sidewalk, a, b,
                new Polyline(pa + h * r - right * o.SidewalkOffset, pb - h * r - right * o.SidewalkOffset), 0f, index * 4L + 3);
            return road;
        }

        // Positions are recovered from the grid index, since the builder keeps them.
        static float3 Position(Options o, int node) => new float3(node / o.Rows * o.BlockSize, 0f, node % o.Rows * o.BlockSize);

        static void AddTurns(TrafficNetworkBuilder builder, Options o, int node, List<Road> roads)
        {
            float3 centre = o.Origin + Position(o, node);

            // Vehicles: from every road in to every other road out; a U-turn only at a dead end.
            foreach (Road from in roads)
            {
                int inLane = from.B == node ? from.ForwardLane : from.BackwardLane;
                foreach (Road to in roads)
                {
                    if (to == from && roads.Count > 1)
                    {
                        continue;
                    }

                    int outLane = to.A == node ? to.ForwardLane : to.BackwardLane;
                    builder.AddTurn(inLane, outLane);
                }
            }

            // Pedestrians: a crosswalk across every road, a corner between neighbouring sidewalks.
            var ends = new List<(Road road, int lane, float3 point)>();
            foreach (Road road in roads)
            {
                bool atEnd = road.B == node;
                ends.Add((road, road.SidewalkRight, SidewalkEnd(o, road, road.SidewalkRight, atEnd)));
                ends.Add((road, road.SidewalkLeft, SidewalkEnd(o, road, road.SidewalkLeft, atEnd)));
            }

            for (int i = 0; i < ends.Count; i++)
            {
                for (int j = i + 1; j < ends.Count; j++)
                {
                    var a = ends[i];
                    var b = ends[j];
                    if (a.road == b.road)
                    {
                        if (roads.Count == 1)
                        {
                            continue; // dead end: no junction to cross at
                        }

                        // Cross a little inside the lane ends, so turning vehicles pass over the crosswalk.
                        float3 middle = (a.point + b.point) * 0.5f;
                        float3 inward = math.normalize(new float3(centre.x - middle.x, 0f, centre.z - middle.z)) * 2f;
                        var path = new Polyline(a.point, a.point + inward, b.point + inward, b.point);
                        builder.AddWalkingTurn(node, a.lane, b.lane, TurnKind.Crosswalk, path);
                    }
                    else if (math.distance(a.point, b.point) < o.SidewalkOffset * 1.5f)
                    {
                        builder.AddWalkingTurn(node, a.lane, b.lane, TurnKind.SidewalkCorner);
                    }
                }
            }
        }

        static float3 SidewalkEnd(Options o, Road road, int lane, bool atEnd)
        {
            float3 pa = o.Origin + Position(o, road.A);
            float3 pb = o.Origin + Position(o, road.B);
            float3 h = math.normalize(pb - pa);
            float3 right = new float3(h.z, 0f, -h.x);
            float offset = lane == road.SidewalkRight ? o.SidewalkOffset : -o.SidewalkOffset;
            return atEnd ? pb - h * o.JunctionRadius + right * offset : pa + h * o.JunctionRadius + right * offset;
        }
    }
}
