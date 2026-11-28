using System.Collections.Generic;
using OpenSkylines.Core.Traffic;
using Unity.Mathematics;
using RoadControl = OpenSkylines.Core.Roads.Lanes.IntersectionControl;
using TrafficControl = OpenSkylines.Core.Traffic.IntersectionControl;
using TrafficSignalStage = OpenSkylines.Core.Traffic.SignalStage;

namespace OpenSkylines.Core.Roads.Lanes
{
    /// <summary>
    /// Turns the road code's <see cref="LaneNetwork"/> into the <see cref="TrafficNetwork"/>
    /// that traffic moves on: one intersection per road node, one lane per strip
    /// that something travels along (medians, verges and turn-waiting lanes are
    /// left out), the same turns, junction control and signal stages. Traffic
    /// calls this whenever the road version changes.
    /// </summary>
    public static class TrafficNetworkAdapter
    {
        /// <summary>Distance between points of a lane's path, in metres.</summary>
        const float Spacing = 2f;

        public sealed class Result
        {
            public TrafficNetwork Network;

            /// <summary>Traffic lane id of each lane-network lane, or -1 where it has none.</summary>
            public int[] TrafficLane;

            /// <summary>Lane-network lane of each traffic lane.</summary>
            public int[] RoadLane;
        }

        /// <summary>The time-gap factor in road tunnels: the ruleset's <c>headway</c> share, never below the open road's.</summary>
        public static float TunnelHeadwayFactor(Underground.TunnelRules rules) =>
            rules == null ? 1f : math.clamp(rules.HeadwayBp / 10_000f, 1f, 3f);

        /// <param name="roundaboutEntriesGiveWay">
        /// The ruleset's roundabout rule: true (the usual rule) when traffic entering a
        /// roundabout gives way to traffic on it; false for the old rule where the ring
        /// gives way to entries, whatever <paramref name="priority"/> says.
        /// </param>
        /// <summary>Set in the key of a two-way track's lane the other way, so a rebuild finds each again (<see cref="Lane.RoadId"/>).</summary>
        public const ulong ReverseKeyBit = 1UL << 62;

        /// <param name="turnOnRed">The ruleset's <c>turn_on_red</c>; the near side follows the lanes' traffic side.</param>
        /// <param name="lifts">Street lifts to join to the walking network (<see cref="StreetLiftLinks"/>), or null.</param>
        public static Result Build(LaneNetwork lanes, PriorityRule priority = PriorityRule.YieldToRight, bool pedestriansFirstAtCrossings = true,
            bool roundaboutEntriesGiveWay = true, TurnOnRedRule turnOnRed = TurnOnRedRule.Never,
            IReadOnlyList<Transit.StreetLiftSpan> lifts = null)
        {
            var builder = new TrafficNetworkBuilder
            {
                Priority = priority,
                PedestriansFirstAtCrossings = pedestriansFirstAtCrossings,
                TurnOnRed = turnOnRed,
                NearSideTurn = lanes.Side == Setup.TrafficSide.Left ? TurnKind.Left : TurnKind.Right,
            };

            foreach (NetJunction j in lanes.Junctions)
            {
                builder.AddIntersection(j.Position);
            }

            var trafficLane = new int[lanes.Lanes.Length];
            // A two-way track's lane the other way (End to Start), -1 for every other lane.
            var reverseLane = new int[lanes.Lanes.Length];
            var roadLane = new List<int>();
            for (int i = 0; i < lanes.Lanes.Length; i++)
            {
                NetLane lane = lanes.Lanes[i];
                reverseLane[i] = -1;
                // A turn pocket starts where its road does: traffic keeps to the lane it widens out of until the taper.
                int fromJunction = lane.Pocket ? lanes.Lanes[lane.PocketParent].FromJunction : lane.FromJunction;
                if (!KindOf(lane.Type, out LaneKind kind) || fromJunction < 0 || lane.ToJunction < 0)
                {
                    trafficLane[i] = -1;
                    continue;
                }

                // Rail vehicles run on their rails whatever lies between them, and slow for curves too tight for the line speed.
                float speed = lane.SpeedLimit * (lane.Type.IsTrack() ? 1f : SurfaceInfo.Of(lane.Surface).SpeedFactor);
                // Road traffic slows to the advised speed on a street curve tighter than its class's least radius.
                if ((kind == LaneKind.Driving || kind == LaneKind.Bus) && lane.CurveSpeed > 0f)
                {
                    speed = math.min(speed, lane.CurveSpeed);
                }

                if (kind == LaneKind.Rail && lane.RailKind > 0)
                {
                    speed = math.min(speed, Rail.RailRules.Current.CurveSpeed((Rail.RailKind)(lane.RailKind - 1), RailSections.MinRadius(lane.Curve, 16)));
                }

                if (LaneNetworkBuilder.IsTwoWayTrack(lane))
                {
                    // A single or reversible track: a traffic lane each way on the same rails (the other way keyed apart).
                    reverseLane[i] = builder.AddLane(kind, lane.ToJunction, lane.FromJunction, ToPolyline(lane.Curve.Reversed(), lane.Length),
                        speed, (long)(lane.Key | ReverseKeyBit));
                    builder.SetTraction(reverseLane[i], (lane.Overhead & OverheadWires.RailCatenary) != 0, lane.GaugeMm);
                    builder.SetRailway(reverseLane[i], lane.RailKind, (lane.Overhead & OverheadWires.ThirdRail) != 0, lane.GaugeChanger);
                }

                // Sidewalks run Start to End; vehicle lanes run in their travel direction. Both match From and To.
                trafficLane[i] = builder.AddLane(kind, fromJunction, lane.ToJunction,
                    lane.Pocket ? PocketPath(lanes, lane) : ToPolyline(lane.Curve, lane.Length), speed, (long)lane.Key);
                if (lane.Pocket && trafficLane[lane.PocketParent] >= 0)
                {
                    // Vehicles change into it from the lane it widens out of, over its taper (#563).
                    float taperStart = math.max(0f, lanes.Lanes[lane.PocketParent].Length - lane.Length - lane.PocketTaper);
                    builder.SetPocket(trafficLane[i], trafficLane[lane.PocketParent], taperStart);
                }

                if (kind == LaneKind.Parking)
                {
                    builder.SetKerbParking(trafficLane[i], lane.Kerb);
                }

                // Cyclists keep off lanes the road's rules close to them (a motorway's carriageway, BikeRules).
                if (kind == LaneKind.Driving && (lane.Allowed & VehicleMask.Bike) == 0)
                {
                    builder.SetNoBikes(trafficLane[i]);
                }

                // Lorries keep out of lanes the road's rules close to them (a motorway's overtaking lane, LorryRules, issue #166).
                // Bicycles keep to NoBikes above, so their routes still use the route hierarchy.
                if (kind == LaneKind.Driving || kind == LaneKind.Bus)
                {
                    VehicleClasses closed = ClassesOf(lane.Type.Allowed() & ~lane.Allowed) & ~VehicleClasses.Bike;
                    // Loads a tunnel's dangerous-goods category keeps out (issue #235, TunnelDangerousGoods).
                    closed |= DangerousGoodsClasses.ClosedIn(lane.DangerousGoods);
                    if (closed != VehicleClasses.None)
                    {
                        builder.SetLaneClosedTo(trafficLane[i], closed);
                    }

                    // Lorries drive in only to reach a place on a road banned to through lorries (issue #167, LorryBans).
                    VehicleClasses accessOnly = ClassesOf(lane.AccessOnly & lane.Allowed) & ~VehicleClasses.Bike;
                    if (accessOnly != VehicleClasses.None)
                    {
                        builder.SetLaneAccessOnlyFor(trafficLane[i], accessOnly);
                    }
                }

                // The road's class, for vehicles that prefer main roads (coaches, issue #431).
                if (kind == LaneKind.Driving || kind == LaneKind.Bus)
                {
                    builder.SetRoadClass(trafficLane[i], lane.Class);
                }

                // Lorries and buses keep to the road class's lower limit for them, slowed by the surface like the rest.
                if ((kind == LaneKind.Driving || kind == LaneKind.Bus) && lane.HeavySpeedLimit > 0f)
                {
                    builder.SetHeavySpeedLimit(trafficLane[i], lane.HeavySpeedLimit * SurfaceInfo.Of(lane.Surface).SpeedFactor);
                }

                // Solid lines on one side or both (OSM's change:lanes, issue #566).
                if (lane.Change != LaneChangeBan.None && (kind == LaneKind.Driving || kind == LaneKind.Bus))
                {
                    builder.SetChangeBan(trafficLane[i], lane.Change);
                }

                // In a road tunnel drivers keep to their lane (solid lines) and keep further apart.
                if (lane.Tunnel && (kind == LaneKind.Driving || kind == LaneKind.Bus || kind == LaneKind.Bike))
                {
                    Underground.TunnelRules tunnel = Underground.TunnelRules.Current;
                    if (tunnel.NoLaneChanges && kind != LaneKind.Bike)
                    {
                        builder.SetNoLaneChange(trafficLane[i]);
                    }

                    builder.SetHeadwayFactor(trafficLane[i], TunnelHeadwayFactor(tunnel));
                }

                bool wired = kind == LaneKind.Tram
                    ? (lane.Overhead & OverheadWires.TramCatenary) != 0
                    : kind == LaneKind.Rail
                        ? (lane.Overhead & OverheadWires.RailCatenary) != 0
                        : (kind == LaneKind.Driving || kind == LaneKind.Bus) && (lane.Overhead & OverheadWires.Trolleybus) != 0;
                if (wired || lane.GaugeMm != 0)
                {
                    builder.SetTraction(trafficLane[i], wired, lane.GaugeMm);
                }

                if (kind == LaneKind.Rail)
                {
                    builder.SetRailway(trafficLane[i], lane.RailKind, (lane.Overhead & OverheadWires.ThirdRail) != 0, lane.GaugeChanger);
                }
                roadLane.Add(i);
            }

            // Each lane's turn pocket with a traffic lane, -1 for none; and the twin of each turn into a lane with one.
            var pocketOf = new int[lanes.Lanes.Length];
            for (int i = 0; i < pocketOf.Length; i++)
            {
                pocketOf[i] = -1;
            }

            for (int i = 0; i < lanes.Lanes.Length; i++)
            {
                if (lanes.Lanes[i].Pocket && trafficLane[i] >= 0)
                {
                    pocketOf[lanes.Lanes[i].PocketParent] = i;
                }
            }

            var trafficTurn = new int[lanes.Turns.Length];
            var pocketTwin = new int[lanes.Turns.Length];
            for (int t = 0; t < lanes.Turns.Length; t++)
            {
                NetTurn turn = lanes.Turns[t];
                pocketTwin[t] = -1;
                // A two-way track arrives by the lane that ends at the junction and leaves by the one that starts there.
                int from = reverseLane[turn.From] >= 0 && lanes.Lanes[turn.From].FromJunction == turn.Junction ? reverseLane[turn.From] : trafficLane[turn.From];
                int to = reverseLane[turn.To] >= 0 && lanes.Lanes[turn.To].ToJunction == turn.Junction ? reverseLane[turn.To] : trafficLane[turn.To];
                trafficTurn[t] = -1;
                if (from < 0 || to < 0)
                {
                    continue;
                }

                Polyline path = ToPolyline(turn.Curve, turn.Length);
                trafficTurn[t] = turn.Type switch
                {
                    TurnType.Crosswalk or TurnType.UnmarkedCrossing => builder.AddWalkingTurn(turn.Junction, from, to, TurnKind.Crosswalk, path,
                        marked: turn.Type == TurnType.Crosswalk),
                    TurnType.SidewalkCorner => builder.AddWalkingTurn(turn.Junction, from, to, TurnKind.SidewalkCorner, path),
                    _ => builder.AddTurn(from, to, path, KindOf(turn.Type)),
                };

                // A turn banned for some vehicles only (issue #161), or past a modal filter that stops
                // some (issue #168), is closed to them.
                VehicleClasses closedTo = VehicleClasses.None;
                if (!turn.Type.IsPedestrian())
                {
                    closedTo = ClassesOf(lanes.Lanes[turn.From].Allowed & lanes.Lanes[turn.To].Allowed & ~turn.Allowed);
                    if (closedTo != VehicleClasses.None)
                    {
                        builder.SetTurnClosedTo(trafficTurn[t], closedTo);
                    }
                }

                // No way into a turn pocket from the junction before (#563): vehicles come in by the lane it
                // widens out of and change into it over its taper (TrafficNetworkBuilder links them).
            }

            // Street lifts last, so the roads' lanes and turns keep their numbers.
            StreetLiftLinks.Add(builder, lanes, trafficLane, lifts);

            TrafficNetwork network = builder.Build();

            for (int j = 0; j < lanes.Junctions.Length; j++)
            {
                ApplyControl(lanes, network, j, trafficLane, trafficTurn, pocketTwin, roundaboutEntriesGiveWay);
                network.SetTransitPriority(j, lanes.Junctions[j].TransitPriority); // #430
            }

            return new Result { Network = network, TrafficLane = trafficLane, RoadLane = roadLane.ToArray() };
        }

        static void ApplyControl(LaneNetwork lanes, TrafficNetwork network, int j, int[] trafficLane, int[] trafficTurn, int[] pocketTwin,
            bool roundaboutEntriesGiveWay)
        {
            NetJunction junction = lanes.Junctions[j];
            switch (junction.Control)
            {
                case RoadControl.Priority:
                case RoadControl.AllWayStop:
                {
                    // Approaches with a stop sign stop at the line, those with a yield sign
                    // slow down, and both give way to the major road.
                    var stop = new List<int>();
                    var yield = new List<int>();
                    for (int a = junction.ArmStart; a < junction.ArmStart + junction.ArmCount; a++)
                    {
                        NetArm arm = lanes.Arms[a];
                        ApproachRule rule = junction.Control == RoadControl.AllWayStop ? ApproachRule.Stop : arm.Rule;
                        if (rule == ApproachRule.Major)
                        {
                            continue;
                        }

                        AddIncoming(lanes, j, arm.Segment, trafficLane, rule == ApproachRule.Stop ? stop : yield);
                    }

                    if (stop.Count > 0 || yield.Count > 0)
                    {
                        network.SetPriority(j, stop, yield);
                    }

                    break;
                }

                case RoadControl.TollBarrier:
                case RoadControl.TollGantry:
                    network.SetToll(j, junction.TollCents, junction.Control == RoadControl.TollBarrier ? Ticks(junction.TollStopMs) : 0);
                    break;

                case RoadControl.Roundabout:
                {
                    // Either the lanes joining the ring give way or the ring's do, as the rules say. A junction
                    // the player set to roundabout with no ring has no major arm: the priority rule decides.
                    var giveWay = new List<int>();
                    bool ring = false;
                    for (int a = junction.ArmStart; a < junction.ArmStart + junction.ArmCount; a++)
                    {
                        NetArm arm = lanes.Arms[a];
                        bool onRing = arm.Rule == ApproachRule.Major;
                        ring |= onRing;
                        if (onRing != roundaboutEntriesGiveWay)
                        {
                            AddIncoming(lanes, j, arm.Segment, trafficLane, giveWay);
                        }
                    }

                    if (ring)
                    {
                        network.SetRoundabout(j, giveWay, ringGivesWay: !roundaboutEntriesGiveWay);
                    }

                    break;
                }

                case RoadControl.Signal when junction.StageCount > 0:
                {
                    var plan = new SignalPlan
                    {
                        AmberTicks = Ticks(LaneNetworkBuilder.AmberMs),
                        AllRedTicks = Ticks(LaneNetworkBuilder.AllRedMs),
                        OffsetTicks = Ticks(junction.SignalOffsetMs),
                        Mode = junction.SignalMode, // issue #162
                    };

                    for (int s = 0; s < junction.StageCount; s++)
                    {
                        Lanes.SignalStage stage = lanes.Stages[junction.StageStart + s];
                        var trafficStage = new TrafficSignalStage
                        {
                            GreenTicks = Ticks(stage.GreenMs), MinGreenTicks = Ticks(stage.MinGreenMs), MaxGreenTicks = Ticks(stage.MaxGreenMs),
                        };
                        for (int t = junction.TurnStart; t < junction.TurnStart + junction.TurnCount; t++)
                        {
                            NetTurn turn = lanes.Turns[t];
                            if (turn.Movement < 0 || trafficTurn[t] < 0)
                            {
                                continue;
                            }

                            int bit = turn.Movement - junction.MovementStart;
                            if (bit >= 64)
                            {
                                continue;
                            }

                            if ((stage.ProtectedMask & (1ul << bit)) != 0)
                            {
                                trafficStage.Protected.Add(trafficTurn[t]);
                                if (pocketTwin[t] >= 0) trafficStage.Protected.Add(pocketTwin[t]);
                            }
                            else if ((stage.YieldMask & (1ul << bit)) != 0)
                            {
                                trafficStage.Permitted.Add(trafficTurn[t]);
                                if (pocketTwin[t] >= 0) trafficStage.Permitted.Add(pocketTwin[t]);
                            }
                        }

                        plan.Stages.Add(trafficStage);
                    }

                    network.SetSignals(j, plan);

                    // The player's turn-on-red signs, approach by approach (#563).
                    for (int a = junction.ArmStart; a < junction.ArmStart + junction.ArmCount; a++)
                    {
                        NetArm arm = lanes.Arms[a];
                        if (arm.TurnOnRed == TurnOnRedSign.None)
                        {
                            continue;
                        }

                        var incoming = new List<int>();
                        AddIncoming(lanes, j, arm.Segment, trafficLane, incoming);
                        foreach (int lane in incoming)
                        {
                            network.SetLaneTurnOnRedSign(lane, arm.TurnOnRed);
                        }
                    }

                    break;
                }
            }
        }

        static void AddIncoming(LaneNetwork lanes, int j, int segment, int[] trafficLane, List<int> into)
        {
            int start = lanes.SegmentLaneStart[segment];
            int end = lanes.SegmentLaneStart[segment + 1];
            for (int l = start; l < end; l++)
            {
                if (lanes.Lanes[l].ToJunction == j && lanes.Lanes[l].Type.IsForMovingVehicles() && trafficLane[l] >= 0)
                {
                    into.Add(trafficLane[l]);
                }
            }
        }

        static int Ticks(int milliseconds) => (int)((long)milliseconds * SimConstants.TicksPerSecond / 1000);

        static bool KindOf(LaneType type, out LaneKind kind)
        {
            switch (type)
            {
                case LaneType.Driving: kind = LaneKind.Driving; return true;
                case LaneType.Bus: kind = LaneKind.Bus; return true;
                case LaneType.Biking: kind = LaneKind.Bike; return true;
                case LaneType.Parking: kind = LaneKind.Parking; return true;
                case LaneType.Sidewalk: kind = LaneKind.Sidewalk; return true;
                case LaneType.Shoulder: kind = LaneKind.Shoulder; return true;
                case LaneType.LightRail: kind = LaneKind.Tram; return true;
                case LaneType.Rail: kind = LaneKind.Rail; return true;
                default: kind = default; return false;
            }
        }

        static TurnKind KindOf(TurnType type) => type switch
        {
            TurnType.Left => TurnKind.Left,
            TurnType.Right => TurnKind.Right,
            TurnType.UTurn => TurnKind.UTurn,
            _ => TurnKind.Straight,
        };

        /// <summary>
        /// A turn pocket's path in traffic: along the lane it widens out of, drifting
        /// across over the taper, then along the pocket to the junction.
        /// </summary>
        static Polyline PocketPath(LaneNetwork lanes, in NetLane pocket)
        {
            NetLane parent = lanes.Lanes[pocket.PocketParent];
            float total = parent.Length;
            float pocketStart = math.max(0f, total - pocket.Length);
            float taperStart = math.max(0f, pocketStart - pocket.PocketTaper);
            float across = math.dot((pocket.Curve.A - parent.Curve.Position(math.saturate(pocketStart / total))).xz,
                parent.Curve.Right(math.saturate(pocketStart / total)).xz);
            int steps = math.clamp((int)math.ceil(total / Spacing), 2, 128);
            var points = new List<float3>(steps + 2);
            bool inPocket = false;
            for (int i = 0; i <= steps; i++)
            {
                float d = total * i / steps;
                if (d >= pocketStart)
                {
                    if (!inPocket && d > pocketStart)
                    {
                        points.Add(pocket.Curve.A);
                    }

                    inPocket = true;
                    points.Add(pocket.Curve.Position(math.saturate((d - pocketStart) / math.max(0.1f, total - pocketStart))));
                    continue;
                }

                float t = d / total;
                float ramp = pocketStart > taperStart ? math.smoothstep(taperStart, pocketStart, d) : 1f;
                points.Add(parent.Curve.Position(t) + parent.Curve.Right(t) * (across * ramp));
            }

            return new Polyline(points.ToArray());
        }

        static Polyline ToPolyline(in Bezier3 curve, float length)
        {
            int steps = math.clamp((int)math.ceil(length / Spacing), 1, 128);
            var points = new float3[steps + 1];
            for (int i = 0; i <= steps; i++)
            {
                points[i] = curve.Position(i / (float)steps);
            }

            return new Polyline(points);
        }

        /// <summary>The traffic network's vehicle classes in a lane mask (taxis route as cars, so only cars count for them).</summary>
        public static VehicleClasses ClassesOf(VehicleMask mask)
        {
            var classes = VehicleClasses.None;
            if ((mask & VehicleMask.Car) != 0) classes |= VehicleClasses.Car;
            if ((mask & VehicleMask.Lorry) != 0) classes |= VehicleClasses.Lorry;
            if ((mask & VehicleMask.Bus) != 0) classes |= VehicleClasses.Bus;
            if ((mask & VehicleMask.Bike) != 0) classes |= VehicleClasses.Bike;
            return classes;
        }
    }
}
