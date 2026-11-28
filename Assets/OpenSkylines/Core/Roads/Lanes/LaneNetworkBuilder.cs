// Turn generation is ported from A/B Street (https://github.com/a-b-street/abstreet):
// map_model/src/make/turns.rs (vehicle turns, curvey_turn, remove_merging_turns,
// verify_vehicle_connectivity), make/walking_turns.rs (crosswalks and sidewalk
// corners), objects/turn.rs (conflicts_with), map.rs (turn_type_from_angles) and
// make/traffic_signals/mod.rs (greedy_assignment, expand_all_stages). Copyright
// the A/B Street contributors, licensed under the Apache License, Version 2.0
// (see Assets/ThirdParty/ABStreet/LICENSE.txt). Changed: translated from Rust to
// C#; lanes are matched by their geometric side rather than OSM tags, so the
// same code serves both traffic sides; turns carry vehicle masks instead of
// path constraints; bends (two roads) get no crossings; junction control is
// chosen from road classes; stage timings are integer milliseconds.

using System;
using System.Collections.Generic;
using OpenSkylines.Core.Setup;
using Unity.Mathematics;

namespace OpenSkylines.Core.Roads.Lanes
{
    /// <summary>Builds a <see cref="LaneNetwork"/> from a <see cref="NetworkInput"/>. Pure and deterministic.</summary>
    public static partial class LaneNetworkBuilder
    {
        /// <summary>Turn angle below which a movement counts as straight on, in degrees (A/B Street: 30).</summary>
        public const float StraightDegrees = 30f;

        /// <summary>Walking speed used to give crossings enough green, in m/s.</summary>
        public const float CrossingWalkSpeed = 1.2f;

        public const int DefaultGreenMs = 25_000;
        public const int AmberMs = 3_000;
        public const int AllRedMs = 2_000;

        const int TurnSamples = 8;

        /// <summary>Per junction, while building.</summary>
        sealed class ArmInfo
        {
            public int Segment;
            public bool AtStart;
            public float2 Direction;
            public float3 Centre;
            public float Angle;
            public CrossSection Section;
            public float LeftHalf, RightHalf;

            /// <summary>The vehicles a modal filter stops where this road meets the junction (issue #168); none for no filter.</summary>
            public VehicleMask Filter;

            /// <summary>Lanes of the segment in left-to-right order looking away from the junction.</summary>
            public readonly List<int> LanesAway = new List<int>();
        }

        public static LaneNetwork Build(NetworkInput input)
        {
            var lanes = new List<NetLane>();
            var segmentStart = new int[input.Segments.Count + 1];
            List<ArmInfo>[] sketch = SketchArms(input);

            // ---------------------------------------------------------------- lanes
            for (int s = 0; s < input.Segments.Count; s++)
            {
                segmentStart[s] = lanes.Count;
                NetworkInput.Segment seg = input.Segments[s];
                float length = seg.Curve.Length();
                float t0 = length > 0f ? math.saturate(seg.StartTrim / length) : 0f;
                float t1 = length > 0f ? math.saturate(1f - seg.EndTrim / length) : 1f;
                Bezier3 centre = seg.Curve.Sub(t0, math.max(t0, t1));
                // Road traffic keeps to the advised speed on a curve tighter than the class's least radius (m/s, +inf for none).
                float curveSpeed = RailSections.RailOf(seg.Section) == null
                    ? RoadCurves.AdvisedSpeedKmh(seg.Section.Class, RailSections.MinRadius(centre, 16), seg.Section.SpeedLimit * 3.6f) / 3.6f
                    : float.PositiveInfinity;
                // A structure's advisory speed (#591) is a target as a curve's is.
                if (seg.AdvisorySpeed > 0f && RailSections.RailOf(seg.Section) == null)
                {
                    curveSpeed = math.min(curveSpeed, seg.AdvisorySpeed);
                }

                // Lorries and buses keep to the class's heavy-vehicle limit where it is lower (m/s, 0 for none).
                float heavyLimit = RailSections.RailOf(seg.Section) == null && RoadSpeedRules.Current != null
                    ? RoadSpeedRules.Current.HeavyLimitFor(seg.Section.Class, seg.Section.SpeedLimit)
                    : 0f;

                for (int i = 0; i < seg.Section.Lanes.Count; i++)
                {
                    LaneSpec spec = seg.Section.Lanes[i];
                    float offset = seg.Section.LaneOffset(i);

                    // Trams keep to their own side: where it is not the road's, each track carries the other direction.
                    if (spec.Type == LaneType.LightRail && input.TramSide != input.Side && spec.Direction != LaneDirection.Both)
                    {
                        spec.Direction = spec.Direction == LaneDirection.Forward ? LaneDirection.Backward : LaneDirection.Forward;
                    }

                    bool backward = spec.Direction == LaneDirection.Backward;
                    Bezier3 curve = backward ? centre.Reversed().Offset(-offset) : centre.Offset(offset);
                    int fromOffside = FromOffside(seg.Section.Lanes, i, input.Side, out int lanesThatWay);
                    // Bicycles off motorways; lorries out of the overtaking lane where the rules say (issue #166),
                    // and off the road or in for access only under a heavy-traffic ban (issue #167).
                    VehicleMask allowed = Core.Traffic.LorryRules.AllowedOn(Core.Traffic.BikeRules.AllowedOn(spec.Type, seg.Section.Class),
                        spec.Type, seg.Section.Class, fromOffside, lanesThatWay);
                    allowed = Core.Traffic.LorryBans.AllowedOn(allowed, seg.Lorries);
                    lanes.Add(new NetLane
                    {
                        Segment = s,
                        Index = i,
                        Key = LaneKey(seg.Key, i),
                        Type = spec.Type,
                        Direction = spec.Direction,
                        Surface = spec.Surface,
                        Allowed = allowed,
                        AccessOnly = Core.Traffic.LorryBans.AccessOnlyOn(allowed, seg.Lorries),
                        Turns = spec.Turns,
                        Change = spec.Change, // issue #566
                        Kerb =spec.Type == LaneType.Parking ? seg.Section.Kerb : default,
                        Overhead = seg.Section.Overhead,
                        GaugeMm = spec.Type.IsTrack() ? seg.Section.TrackGaugeMm : 0,
                        RailKind = spec.Type == LaneType.Rail && RailSections.RailOf(seg.Section) is Rail.RailCrossSection rail ? (byte)(rail.Kind + 1) : (byte)0,
                        GaugeChanger = spec.Type == LaneType.Rail && seg.Section.Id == RailSections.GaugeChangerId,
                        Curve = curve,
                        Length = math.max(0.1f, curve.Length()),
                        Width = spec.Width,
                        SpeedLimit = seg.Section.SpeedLimit,
                        HeavySpeedLimit = spec.Type.IsTrack() ? 0f : heavyLimit,
                        CurveSpeed = spec.Type.IsTrack() ? float.PositiveInfinity : curveSpeed,
                        Tunnel = seg.Tunnel,
                        Class = seg.Section.Class, // issue #431
                        DangerousGoods = seg.DangerousGoods, // issue #235
                        FromJunction = backward ? seg.End : seg.Start,
                        ToJunction = backward ? seg.Start : seg.End,
                        PocketParent = -1,
                    });
                }

                // Turn pockets before its junctions, after the segment's own lanes (LaneNetworkBuilder.Pockets.cs).
                AddPockets(input, s, sketch, lanes, segmentStart[s]);
            }

            segmentStart[input.Segments.Count] = lanes.Count;

            // ---------------------------------------------------------------- arms per node
            var nodeArms = new List<ArmInfo>[input.Nodes.Count];
            for (int n = 0; n < nodeArms.Length; n++)
            {
                nodeArms[n] = new List<ArmInfo>();
            }

            for (int s = 0; s < input.Segments.Count; s++)
            {
                NetworkInput.Segment seg = input.Segments[s];
                AddArm(nodeArms[seg.Start], s, seg, true, segmentStart, lanes);
                if (seg.End != seg.Start)
                {
                    AddArm(nodeArms[seg.End], s, seg, false, segmentStart, lanes);
                }
            }

            var turns = new List<NetTurn>();
            var turnLines = new List<float2[]>();
            var movements = new List<NetMovement>();
            var arms = new List<NetArm>();
            var junctions = new List<NetJunction>();
            var outlines = new List<float2>();
            var stages = new List<SignalStage>();
            var conflictLists = new List<List<int>>();

            for (int n = 0; n < input.Nodes.Count; n++)
            {
                List<ArmInfo> armList = nodeArms[n];
                armList.Sort((a, b) =>
                {
                    int byAngle = a.Angle.CompareTo(b.Angle);
                    return byAngle != 0 ? byAngle : a.Segment.CompareTo(b.Segment);
                });

                var junction = new NetJunction
                {
                    Node = n,
                    Position = input.Nodes[n].Position,
                    ArmStart = arms.Count,
                    ArmCount = armList.Count,
                    TurnStart = turns.Count,
                    MovementStart = movements.Count,
                    OutlineStart = outlines.Count,
                    StageStart = stages.Count,
                };

                JunctionInput settings = input.Nodes[n].Junction;
                List<float2> outline = input.Nodes[n].Outline ?? ComputeOutline(input, armList);
                outlines.AddRange(outline);
                junction.OutlineCount = outline.Count;

                foreach (ArmInfo a in armList)
                {
                    arms.Add(new NetArm
                    {
                        Segment = a.Segment,
                        AtStart = a.AtStart,
                        Direction = a.Direction,
                        Class = a.Section.Class,
                        TurnOnRed = settings != null ? settings.Arm(a.Segment).TurnOnRed : default, // #563
                    });
                }

                int firstTurn = turns.Count;
                MakeVehicleTurns(n, armList, lanes, outline, turns, settings?.LaneRules, out LaneConnectionProblem laneProblem);
                junction.LaneProblem = laneProblem; // the player's lane connections (issue #160)
                junction.PlayerLanes = settings?.LaneRules != null && settings.LaneRules.Count > 0 && !LaneConnections.IsFatal(laneProblem);
                MakeWalkingTurns(n, armList, lanes, turns, settings);
                junction.TurnCount = turns.Count - firstTurn;

                for (int t = firstTurn; t < turns.Count; t++)
                {
                    turnLines.Add(SampleXZ(turns[t].Curve));
                }

                // Conflicts between turns of this junction.
                for (int t = firstTurn; t < turns.Count; t++)
                {
                    conflictLists.Add(new List<int>());
                }

                for (int a = firstTurn; a < turns.Count; a++)
                {
                    for (int b = a + 1; b < turns.Count; b++)
                    {
                        if (ConflictsWith(turns[a], turns[b], turnLines[a], turnLines[b]))
                        {
                            conflictLists[a].Add(b);
                            conflictLists[b].Add(a);
                        }
                    }
                }

                MakeMovements(n, armList, turns, firstTurn, conflictLists, movements);
                junction.MovementCount = movements.Count - junction.MovementStart;

                ChooseControl(ref junction, armList, arms, movements, settings);
                if (junction.Control == IntersectionControl.Signal)
                {
                    int greenMs = settings != null && settings.Settings.GreenMs > 0 ? settings.Settings.GreenMs : 0;
                    if (settings?.Stages != null && settings.Stages.Count > 0)
                    {
                        junction.PlayerStages = MakePlayerStages(junction, armList, turns, movements, stages, greenMs, settings.Stages); // issue #162
                    }

                    if (!junction.PlayerStages)
                    {
                        MakeSignalStages(junction, turns, movements, stages, greenMs);
                    }

                    junction.StageCount = stages.Count - junction.StageStart;
                    junction.SignalMode = settings != null ? settings.Settings.Mode : default;
                    junction.SignalOffsetMs = settings != null && settings.Settings.OffsetMs >= 0
                        ? settings.Settings.OffsetMs
                        : (int)(math.hash(new int2(n, 0x5161)) % 30_000u);
                }

                junction.TransitPriority = settings != null ? settings.Settings.TransitPriority : default; // #430
                junctions.Add(junction);
            }

            // ---------------------------------------------------------------- flatten
            var laneTurnLists = new List<int>[lanes.Count];
            for (int t = 0; t < turns.Count; t++)
            {
                (laneTurnLists[turns[t].From] ??= new List<int>()).Add(t);
                if (turns[t].Bidirectional)
                {
                    (laneTurnLists[turns[t].To] ??= new List<int>()).Add(t);
                }
            }

            var laneTurns = new List<int>();
            NetLane[] laneArray = lanes.ToArray();
            for (int l = 0; l < laneArray.Length; l++)
            {
                laneArray[l].TurnStart = laneTurns.Count;
                if (laneTurnLists[l] != null)
                {
                    laneTurns.AddRange(laneTurnLists[l]);
                }

                laneArray[l].TurnCount = laneTurns.Count - laneArray[l].TurnStart;
            }

            var conflicts = new List<int>();
            NetTurn[] turnArray = turns.ToArray();
            for (int t = 0; t < turnArray.Length; t++)
            {
                turnArray[t].ConflictStart = conflicts.Count;
                conflictLists[t].Sort();
                conflicts.AddRange(conflictLists[t]);
                turnArray[t].ConflictCount = conflictLists[t].Count;
            }

            return new LaneNetwork
            {
                RoadVersion = input.RoadVersion,
                Side = input.Side,
                Lanes = laneArray,
                Turns = turnArray,
                LaneTurns = laneTurns.ToArray(),
                Conflicts = conflicts.ToArray(),
                Movements = movements.ToArray(),
                Arms = arms.ToArray(),
                Junctions = junctions.ToArray(),
                Outlines = outlines.ToArray(),
                Stages = stages.ToArray(),
                SegmentLaneStart = segmentStart,
            };
        }

        static void AddArm(List<ArmInfo> list, int s, NetworkInput.Segment seg, bool atStart, int[] segmentStart, List<NetLane> lanes)
        {
            float length = seg.Curve.Length();
            float trim = atStart ? seg.StartTrim : seg.EndTrim;
            float t = length > 0f ? math.saturate(atStart ? trim / length : 1f - trim / length) : (atStart ? 0f : 1f);
            float3 direction = RoadGeometry.ArmDirection(seg.Curve, atStart);
            var arm = new ArmInfo
            {
                Segment = s,
                AtStart = atStart,
                Direction = math.normalizesafe(direction.xz, new float2(1f, 0f)),
                Centre = seg.Curve.Position(t),
                Section = atStart ? seg.Section : seg.Section.Reversed(),
                LeftHalf = seg.Section.HalfWidth,
                RightHalf = seg.Section.HalfWidth,
                Filter = ModalFilters.Normalize(atStart ? seg.FilterAtStart : seg.FilterAtEnd),
            };
            arm.Angle = math.atan2(arm.Direction.y, arm.Direction.x);
            int count = seg.Section.Lanes.Count;
            for (int k = 0; k < count; k++)
            {
                arm.LanesAway.Add(segmentStart[s] + (atStart ? k : count - 1 - k));
            }

            InsertPockets(arm, atStart ? seg.Start : seg.End, segmentStart[s], segmentStart[s] + count, segmentStart[s + 1], lanes);

            list.Add(arm);
        }

        static List<float2> ComputeOutline(NetworkInput input, List<ArmInfo> armList)
        {
            var geometryArms = new List<IntersectionGeometry.Arm>();
            foreach (ArmInfo a in armList)
            {
                NetworkInput.Segment seg = input.Segments[a.Segment];
                geometryArms.Add(new IntersectionGeometry.Arm
                {
                    Centre = IntersectionGeometry.Sample(seg.Curve, !a.AtStart),
                    LeftHalfWidth = a.LeftHalf,
                    RightHalfWidth = a.RightHalf,
                });
            }

            return IntersectionGeometry.Compute(geometryArms).Polygon;
        }

        // ---------------------------------------------------------------- vehicle turns

        static bool IsIncoming(in NetLane lane, int node) => lane.ToJunction == node && lane.Direction != LaneDirection.Both;

        static bool IsOutgoing(in NetLane lane, int node) => lane.FromJunction == node && lane.Direction != LaneDirection.Both;

        /// <summary>
        /// For a driving lane of a cross-section: its place among the driving lanes going its way,
        /// counted from the drivers' offside (the overtaking side: left where traffic keeps right),
        /// and how many those are (<paramref name="lanesThatWay"/>). Lanes are listed left to right
        /// looking from the segment's start, so a forward lane's left is a lower index. Other
        /// lanes give 0 and 0 (<see cref="Core.Traffic.LorryRules"/>, issue #166).
        /// </summary>
        static int FromOffside(IReadOnlyList<LaneSpec> lanes, int index, TrafficSide side, out int lanesThatWay)
        {
            lanesThatWay = 0;
            LaneSpec lane = lanes[index];
            if (lane.Type != LaneType.Driving || lane.Direction == LaneDirection.Both)
            {
                return 0;
            }

            // Offside is to the left for a forward lane where traffic keeps right; each flip mirrors it.
            bool offsideIsLowerIndex = (lane.Direction == LaneDirection.Forward) == (side == TrafficSide.Right);
            int before = 0;
            for (int i = 0; i < lanes.Count; i++)
            {
                if (lanes[i].Type != LaneType.Driving || lanes[i].Direction != lane.Direction)
                {
                    continue;
                }

                lanesThatWay++;
                if (offsideIsLowerIndex ? i < index : i > index)
                {
                    before++;
                }
            }

            return before;
        }

        /// <summary>A single or reversible railway track: one lane that trains run either way (the traffic gets a lane each way).</summary>
        public static bool IsTwoWayTrack(in NetLane lane) => lane.Type == LaneType.Rail && lane.Direction == LaneDirection.Both && lane.FromJunction != lane.ToJunction;

        /// <summary>Whether a lane comes into the node, and its curve as driven that way (a two-way track comes in from either end).</summary>
        static bool Arrives(in NetLane lane, int node, out Bezier3 curve)
        {
            curve = lane.Curve;
            if (IsIncoming(lane, node)) return true;
            if (!IsTwoWayTrack(lane)) return false;
            if (lane.ToJunction == node) return true;
            curve = lane.Curve.Reversed();
            return lane.FromJunction == node;
        }

        /// <summary>Whether a lane leaves the node, and its curve as driven that way (a two-way track leaves by either end).</summary>
        static bool Leaves(in NetLane lane, int node, out Bezier3 curve)
        {
            curve = lane.Curve;
            if (IsOutgoing(lane, node)) return true;
            if (!IsTwoWayTrack(lane)) return false;
            if (lane.FromJunction == node) return true;
            curve = lane.Curve.Reversed();
            return lane.ToJunction == node;
        }

        static void MakeVehicleTurns(int node, List<ArmInfo> armList, List<NetLane> lanes, List<float2> outline, List<NetTurn> output,
            List<LaneRule> laneRules, out LaneConnectionProblem laneProblem)
        {
            int drivingArms = 0, tramArms = 0, tramArm = -1;
            for (int a = 0; a < armList.Count; a++)
            {
                bool driving = false, tram = false;
                foreach (int l in armList[a].LanesAway)
                {
                    driving |= lanes[l].Type == LaneType.Driving;
                    tram |= lanes[l].Type == LaneType.LightRail;
                }

                if (driving) drivingArms++;
                if (tram)
                {
                    tramArms++;
                    tramArm = a;
                }
            }

            bool deadEnd = drivingArms <= 1;
            var all = new List<(NetTurn turn, int srcArm, int dstArm)>();

            for (int sa = 0; sa < armList.Count; sa++)
            {
                foreach (int src in armList[sa].LanesAway)
                {
                    NetLane from = lanes[src];
                    if (!from.Type.IsForMovingVehicles() || !Arrives(from, node, out Bezier3 fromCurve))
                    {
                        continue;
                    }

                    for (int da = 0; da < armList.Count; da++)
                    {
                        // Where tram track ends and the street goes on without it, the track ends in a
                        // turning loop: trams come round onto the track the other way (#193).
                        bool tramLoop = sa == da && !deadEnd && tramArms == 1 && tramArm == sa && from.Type == LaneType.LightRail;
                        if (sa == da && !deadEnd && !tramLoop)
                        {
                            continue; // U-turns only at dead ends.
                        }

                        foreach (int dst in armList[da].LanesAway)
                        {
                            NetLane to = lanes[dst];
                            if (!to.Type.IsForMovingVehicles() || !Leaves(to, node, out Bezier3 toCurve) || (src == dst && IsTwoWayTrack(from)))
                            {
                                continue;
                            }

                            if (tramLoop && to.Type != LaneType.LightRail)
                            {
                                continue;
                            }

                            // A train never U-turns at a junction: it changes ends at a stop instead.
                            if (from.Type == LaneType.Rail && sa == da)
                            {
                                continue;
                            }

                            // Track joins only track of its own kind, and railway track only through a
                            // switch: a turn of at most SwitchDegrees (trains do not turn street corners).
                            if ((from.Type.IsTrack() || to.Type.IsTrack()) &&
                                (from.Type != to.Type || (from.Type == LaneType.Rail && sa != da && TurnDegrees(fromCurve, toCurve) > SwitchDegrees)))
                            {
                                continue;
                            }

                            // Railway track of one gauge never runs into another, except through a gauge changer.
                            if (from.Type == LaneType.Rail && to.Type == LaneType.Rail && !from.GaugeChanger && !to.GaugeChanger &&
                                Transit.Traction.TrackGauge(from.GaugeMm) != Transit.Traction.TrackGauge(to.GaugeMm))
                            {
                                continue;
                            }

                            VehicleMask allowed = from.Allowed & to.Allowed;
                            if (allowed == VehicleMask.None)
                            {
                                continue;
                            }

                            // Two roads in line meet without a junction box: the turn between them has
                            // no length, but it is still the way through (and where tolls and lights act).
                            if (math.distancesq(fromCurve.D.xz, toCurve.A.xz) < 1e-6f && sa == da)
                            {
                                continue;
                            }

                            TurnType type = sa == da ? TurnType.UTurn : TurnTypeBetween(armList, sa, da);
                            Bezier3 curve = CurveyTurn(fromCurve, toCurve, outline);
                            all.Add((new NetTurn
                            {
                                Junction = node,
                                From = src,
                                To = dst,
                                Type = type,
                                Allowed = allowed,
                                Curve = curve,
                                Length = math.max(0.1f, curve.Length()),
                                Key = TurnKey(from.Key, to.Key),
                            }, sa, da));
                        }
                    }
                }
            }

            // A turn pocket takes the turns across the oncoming traffic from the lanes beside it.
            SplitForPockets(all, lanes, node);

            // Turn bans for every vehicle (issue #161) take their movements away first; a lane
            // marked only for banned movements is treated as unmarked (LaneNetworkBuilder.LaneRules.cs).
            HashSet<int> unmarked = RemoveBannedMovements(all, laneRules, lanes);

            // Lane markings first, then no merging left and right turns; keep the result only if it orphans no lane.
            var filtered = all.FindAll(t => PermittedByLane(lanes[t.turn.From], t.turn.Type) || unmarked != null && unmarked.Contains(t.turn.From));
            filtered = RemoveMergingTurns(filtered, lanes, armList, TurnType.Right);
            filtered = RemoveMergingTurns(filtered, lanes, armList, TurnType.Left);
            filtered = KeepToRingLanes(filtered, lanes, armList, node);
            var chosen = VerifyConnectivity(filtered, node, armList, lanes) ? filtered : all;

            // Then the player's lane connections (issue #160, LaneNetworkBuilder.LaneRules.cs).
            chosen = ApplyLaneRules(all, chosen, laneRules, lanes, armList, out laneProblem);

            // Last, modal filters (issue #168, LaneNetworkBuilder.Filters.cs): they win over markings and the player's connections.
            chosen = ApplyFilters(chosen, lanes, armList, node, outline);
            foreach (var t in chosen)
            {
                output.Add(t.turn);
            }
        }

        static bool PermittedByLane(in NetLane lane, TurnType type) =>
            lane.Turns == TurnMask.None || (lane.Turns & type.AsMask()) != 0;

        /// <summary>
        /// Straight, left, right or U-turn from the angle between arriving and leaving
        /// (A/B Street's turn_type_from_angles), corrected by order at four-way junctions.
        /// </summary>
        static TurnType TurnTypeBetween(List<ArmInfo> armList, int sa, int da)
        {
            float2 arriving = -armList[sa].Direction;
            float2 leaving = armList[da].Direction;
            float diff = math.degrees(math.atan2(arriving.x * leaving.y - arriving.y * leaving.x, math.dot(arriving, leaving)));
            TurnType type;
            if (math.abs(diff) < StraightDegrees)
            {
                type = TurnType.Straight;
            }
            else
            {
                // Counter-clockwise on XZ (seen from above) is a left turn. Between two
                // different roads even a very sharp turn (over 135 degrees) is a left or
                // a right, never a U-turn, as in A/B Street when road names differ.
                type = diff < 0f ? TurnType.Right : TurnType.Left;
            }

            if (armList.Count == 4)
            {
                // Arms are counter-clockwise: the next one is to the right, then straight on, then left.
                int offset = (da - sa + 4) % 4;
                type = offset switch
                {
                    1 => TurnType.Right,
                    2 => TurnType.Straight,
                    3 => TurnType.Left,
                    _ => type,
                };
            }

            return type;
        }

        /// <summary>
        /// A/B Street's curvey_turn: a quadratic curve through the point where the lane
        /// lines meet when that is inside the junction, otherwise a cubic with tangents
        /// half the gap long.
        /// </summary>
        static Bezier3 CurveyTurn(in Bezier3 from, in Bezier3 to, List<float2> outline)
        {
            float3 p0 = from.D;
            float3 p3 = to.A;
            float3 d0 = from.Direction(1f);
            float3 d3 = to.Direction(0f);
            float gap = math.distance(p0.xz, p3.xz);

            bool parallel = math.abs(d0.x * d3.z - d0.z * d3.x) < math.sin(math.radians(5f));
            if (!parallel && LineIntersection(p0.xz, d0.xz, p3.xz, d3.xz, out float2 meet))
            {
                bool nearEnds = math.distancesq(meet, p0.xz) < 1e-4f || math.distancesq(meet, p3.xz) < 1e-4f;
                bool inside = outline.Count < 3 || IntersectionGeometry.Contains(outline, meet);
                bool ahead = math.dot(meet - p0.xz, d0.xz) > 0f && math.dot(p3.xz - meet, d3.xz) > 0f;
                if (!nearEnds && inside && ahead)
                {
                    float3 control = new float3(meet.x, (p0.y + p3.y) * 0.5f, meet.y);
                    return Bezier3.FromQuadratic(p0, control, p3);
                }
            }

            float tangent = math.max(gap * 0.5f, 1f);
            return new Bezier3(p0, p0 + d0 * tangent, p3 - d3 * tangent, p3);
        }

        static bool LineIntersection(float2 p, float2 r, float2 q, float2 s, out float2 hit)
        {
            float denominator = r.x * s.y - r.y * s.x;
            hit = default;
            if (math.abs(denominator) < 1e-9f)
            {
                return false;
            }

            float2 qp = q - p;
            float u = (qp.x * s.y - qp.y * s.x) / denominator;
            hit = p + r * u;
            return true;
        }

        /// <summary>
        /// Position of a lane across its road, left to right in its own travel direction,
        /// at the junction. Used to match lanes in order.
        /// </summary>
        static float Lateral(in NetLane lane, ArmInfo arm, bool incoming)
        {
            float2 travel = incoming ? -arm.Direction : arm.Direction;
            float2 right = new float2(travel.y, -travel.x);
            float2 p = incoming ? lane.Curve.D.xz : lane.Curve.A.xz;
            return math.dot(p - arm.Centre.xz, right);
        }

        /// <summary>A/B Street's remove_merging_turns, for driving lanes.</summary>
        static List<(NetTurn turn, int srcArm, int dstArm)> RemoveMergingTurns(
            List<(NetTurn turn, int srcArm, int dstArm)> input, List<NetLane> lanes, List<ArmInfo> armList, TurnType type)
        {
            var result = new List<(NetTurn, int, int)>();
            var groups = new SortedDictionary<long, List<(NetTurn turn, int srcArm, int dstArm)>>();
            foreach (var t in input)
            {
                bool driving = lanes[t.turn.From].Type == LaneType.Driving && lanes[t.turn.To].Type == LaneType.Driving;
                if (!driving || t.turn.Type != type)
                {
                    result.Add(t);
                    continue;
                }

                long key = ((long)t.srcArm << 32) | (uint)t.dstArm;
                if (!groups.TryGetValue(key, out var group))
                {
                    groups[key] = group = new List<(NetTurn, int, int)>();
                }

                group.Add(t);
            }

            foreach (var group in groups.Values)
            {
                var srcLanes = new List<int>();
                var dstLanes = new List<int>();
                foreach (var t in group)
                {
                    if (!srcLanes.Contains(t.turn.From)) srcLanes.Add(t.turn.From);
                    if (!dstLanes.Contains(t.turn.To)) dstLanes.Add(t.turn.To);
                }

                if (group.Count == 1 || srcLanes.Count == 1 || srcLanes.Count < dstLanes.Count)
                {
                    result.AddRange(group);
                    continue;
                }

                ArmInfo srcArm = armList[group[0].srcArm];
                ArmInfo dstArm = armList[group[0].dstArm];
                srcLanes.Sort((a, b) => Lateral(lanes[a], srcArm, true).CompareTo(Lateral(lanes[b], srcArm, true)));
                dstLanes.Sort((a, b) => Lateral(lanes[a], dstArm, false).CompareTo(Lateral(lanes[b], dstArm, false)));

                if (srcLanes.Count == dstLanes.Count)
                {
                    // Match in order, without crossing: leftmost to leftmost.
                    foreach (var t in group)
                    {
                        if (srcLanes.IndexOf(t.turn.From) == dstLanes.IndexOf(t.turn.To))
                        {
                            result.Add(t);
                        }
                    }

                    continue;
                }

                // More source lanes than destination lanes: only the outermost source lane turns.
                int keep = type == TurnType.Right ? srcLanes[srcLanes.Count - 1] : srcLanes[0];
                foreach (var t in group)
                {
                    if (t.turn.From == keep)
                    {
                        result.Add(t);
                    }
                }
            }

            // Keep the original order so the output does not depend on grouping.
            result.Sort((a, b) => input.IndexOf(a).CompareTo(input.IndexOf(b)));
            return result;
        }

        /// <summary>A/B Street's verify_vehicle_connectivity: every vehicle lane in and out still has a turn.</summary>
        static bool VerifyConnectivity(List<(NetTurn turn, int srcArm, int dstArm)> turns, int node, List<ArmInfo> armList, List<NetLane> lanes)
        {
            var incomingMissing = new HashSet<int>();
            var outgoingMissing = new HashSet<int>();
            foreach (ArmInfo a in armList)
            {
                foreach (int l in a.LanesAway)
                {
                    if (!lanes[l].Type.IsForMovingVehicles())
                    {
                        continue;
                    }

                    if (IsIncoming(lanes[l], node)) incomingMissing.Add(l);
                    if (IsOutgoing(lanes[l], node)) outgoingMissing.Add(l);
                }
            }

            // A lane with nowhere to go at all (a lone tram track) cannot be orphaned by filtering.
            foreach (var t in turns)
            {
                LaneType src = lanes[t.turn.From].Type;
                LaneType dst = lanes[t.turn.To].Type;
                if (src == dst)
                {
                    incomingMissing.Remove(t.turn.From);
                    outgoingMissing.Remove(t.turn.To);
                }

                if (src == LaneType.Biking || src == LaneType.Bus) incomingMissing.Remove(t.turn.From);
                if (dst == LaneType.Biking || dst == LaneType.Bus) outgoingMissing.Remove(t.turn.To);
            }

            return incomingMissing.Count == 0 && outgoingMissing.Count == 0;
        }

        // ---------------------------------------------------------------- walking turns

        /// <summary>
        /// A/B Street's make_walking_turns: going counter-clockwise round the junction,
        /// sidewalks next to each other are joined round the corner, and a sidewalk is
        /// joined across a road to the next one along with a crossing.
        /// </summary>
        static void MakeWalkingTurns(int node, List<ArmInfo> armList, List<NetLane> lanes, List<NetTurn> output, JunctionInput settings)
        {
            // For each arm counter-clockwise: its right-hand sidewalk (met first), then its left-hand one.
            var sidewalks = new List<(int lane, int arm)>();
            for (int a = 0; a < armList.Count; a++)
            {
                int right = -1, left = -1;
                List<int> away = armList[a].LanesAway;
                for (int k = away.Count - 1; k >= 0; k--)
                {
                    if (lanes[away[k]].Type.IsWalkable())
                    {
                        right = away[k];
                        break;
                    }
                }

                for (int k = 0; k < away.Count; k++)
                {
                    if (lanes[away[k]].Type.IsWalkable())
                    {
                        left = away[k];
                        break;
                    }
                }

                if (left == right && left >= 0)
                {
                    // One walkable strip (a footway): it is both sides.
                    sidewalks.Add((left, a));
                    continue;
                }

                sidewalks.Add((right, a));
                sidewalks.Add((left, a));
            }

            int present = 0;
            foreach (var s in sidewalks)
            {
                if (s.lane >= 0) present++;
            }

            if (present <= 1)
            {
                return;
            }

            int first = output.Count;
            if (armList.Count == 1)
            {
                // A dead end: round the end of the road from one side to the other.
                int r = sidewalks[0].lane, l = sidewalks[1].lane;
                output.Add(WalkingTurn(node, r, l, TurnType.SidewalkCorner, lanes, armList[0], armList[0]));
                return;
            }

            // Start on a sidewalk.
            int start = 0;
            while (sidewalks[start].lane < 0)
            {
                start++;
            }

            int count = sidewalks.Count;
            (int lane, int arm) from = sidewalks[start];
            bool adjacent = true;
            for (int step = 1; step <= count; step++)
            {
                var next = sidewalks[(start + step) % count];
                if (next.lane < 0)
                {
                    adjacent = false;
                    continue;
                }

                if (adjacent && next.arm != from.arm)
                {
                    output.Add(WalkingTurn(node, from.lane, next.lane, TurnType.SidewalkCorner, lanes, armList[from.arm], armList[next.arm]));
                }
                else if (next.lane != from.lane)
                {
                    output.Add(WalkingTurn(node, from.lane, next.lane, TurnType.Crosswalk, lanes, armList[from.arm], armList[next.arm]));
                }

                from = next;
                adjacent = true;
            }

            // A bend between two roads needs no crossing (the corners join the sidewalks)
            // unless the player marked one or put up lights; the player can also mark
            // crossings as unmarked or remove them at any junction.
            bool bend = armList.Count == 2;
            bool signalled = settings != null && settings.Settings.Override && settings.Settings.Control == IntersectionControl.Signal;
            for (int t = output.Count - 1; t >= first; t--)
            {
                NetTurn turn = output[t];
                if (!turn.Type.IsCrossing())
                {
                    continue;
                }

                CrossingRule rule = settings?.Arm(lanes[turn.From].Segment).Crossing ?? CrossingRule.Auto;
                if (rule == CrossingRule.None || rule == CrossingRule.Auto && bend && !signalled)
                {
                    output.RemoveAt(t);
                }
                else if (rule == CrossingRule.Unmarked)
                {
                    turn.Type = TurnType.UnmarkedCrossing;
                    output[t] = turn;
                }
            }
        }

        static NetTurn WalkingTurn(int node, int from, int to, TurnType type, List<NetLane> lanes, ArmInfo fromArm, ArmInfo toArm)
        {
            float3 p0 = SidewalkEnd(lanes[from], node);
            float3 p3 = SidewalkEnd(lanes[to], node);
            Bezier3 curve;
            if (type.IsCrossing())
            {
                // Jut a little into the junction, cross, and come back (A/B Street's make_crosswalk).
                float3 inward0 = new float3(-fromArm.Direction.x, 0f, -fromArm.Direction.y) * (lanes[from].Width * 0.5f);
                float3 inward3 = new float3(-toArm.Direction.x, 0f, -toArm.Direction.y) * (lanes[to].Width * 0.5f);
                curve = new Bezier3(p0, p0 + inward0, p3 + inward3, p3);
            }
            else if (fromArm == toArm)
            {
                float3 back = new float3(-fromArm.Direction.x, 0f, -fromArm.Direction.y) * math.max(1f, math.distance(p0, p3) * 0.5f);
                curve = new Bezier3(p0, p0 + back, p3 + back, p3);
            }
            else
            {
                // Round the corner, bending through the point where the sidewalk lines meet.
                float2 d0 = -fromArm.Direction;
                float2 d3 = toArm.Direction;
                if (LineIntersection(p0.xz, d0, p3.xz, d3, out float2 meet) &&
                    math.dot(meet - p0.xz, d0) > 0f && math.dot(p3.xz - meet, d3) > 0f)
                {
                    curve = Bezier3.FromQuadratic(p0, new float3(meet.x, (p0.y + p3.y) * 0.5f, meet.y), p3);
                }
                else
                {
                    curve = Bezier3.Line(p0, p3);
                }
            }

            return new NetTurn
            {
                Junction = node,
                From = from,
                To = to,
                Type = type,
                Allowed = VehicleMask.Pedestrian,
                Bidirectional = true,
                Curve = curve,
                Length = math.max(0.1f, curve.Length()),
                Key = TurnKey(lanes[from].Key, lanes[to].Key) ^ (ulong)node,
            };
        }

        /// <summary>The end of a sidewalk at the junction (sidewalks run Start to End).</summary>
        static float3 SidewalkEnd(in NetLane lane, int node) => lane.ToJunction == node ? lane.Curve.D : lane.Curve.A;

        // ---------------------------------------------------------------- conflicts and movements

        static float2[] SampleXZ(in Bezier3 curve)
        {
            var points = new float2[TurnSamples + 1];
            for (int i = 0; i <= TurnSamples; i++)
            {
                points[i] = curve.Position(i / (float)TurnSamples).xz;
            }

            return points;
        }

        /// <summary>A/B Street's Turn::conflicts_with.</summary>
        static bool ConflictsWith(in NetTurn a, in NetTurn b, float2[] lineA, float2[] lineB)
        {
            if (a.Type == TurnType.SidewalkCorner || b.Type == TurnType.SidewalkCorner)
            {
                return false;
            }

            if (a.Type.IsPedestrian() && b.Type.IsPedestrian())
            {
                return false;
            }

            if (math.distancesq(lineA[0], lineB[0]) < 1e-4f)
            {
                return false; // Same start: one waits behind the other, they do not cross.
            }

            if (math.distancesq(lineA[lineA.Length - 1], lineB[lineB.Length - 1]) < 1e-4f)
            {
                return true; // They merge into the same lane.
            }

            return PolylinesCross(lineA, lineB);
        }

        static bool PolylinesCross(float2[] a, float2[] b)
        {
            for (int i = 1; i < a.Length; i++)
            {
                for (int j = 1; j < b.Length; j++)
                {
                    if (RoadGeometry.SegmentsIntersect(a[i - 1], a[i], b[j - 1], b[j], out _, out _))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        static void MakeMovements(int node, List<ArmInfo> armList, List<NetTurn> turns, int firstTurn,
            List<List<int>> conflictLists, List<NetMovement> movements)
        {
            int start = movements.Count;
            var index = new Dictionary<(int, int, TurnType, bool), int>();
            for (int t = firstTurn; t < turns.Count; t++)
            {
                NetTurn turn = turns[t];
                if (turn.Type == TurnType.SidewalkCorner)
                {
                    turn.Movement = -1;
                    turns[t] = turn;
                    continue;
                }

                int fromArm = ArmOfLane(armList, turn.From);
                int toArm = ArmOfLane(armList, turn.To);
                bool crossing = turn.Type.IsCrossing();
                var key = crossing ? (fromArm, fromArm, turn.Type, true) : (fromArm, toArm, turn.Type, false);
                if (!index.TryGetValue(key, out int m))
                {
                    m = movements.Count;
                    index[key] = m;
                    movements.Add(new NetMovement { Junction = node, FromArm = key.Item1, ToArm = key.Item2, Type = turn.Type });
                }

                turn.Movement = m;
                turns[t] = turn;
            }

            for (int t = firstTurn; t < turns.Count; t++)
            {
                int m = turns[t].Movement;
                if (m < 0)
                {
                    continue;
                }

                foreach (int other in conflictLists[t])
                {
                    int om = turns[other].Movement;
                    if (om < 0 || om == m)
                    {
                        continue;
                    }

                    NetMovement movement = movements[m];
                    int bit = om - start;
                    movement.ConflictMask |= bit < 64 ? 1ul << bit : ulong.MaxValue;
                    movements[m] = movement;
                }
            }
        }

        static int ArmOfLane(List<ArmInfo> armList, int lane)
        {
            for (int a = 0; a < armList.Count; a++)
            {
                if (armList[a].LanesAway.Contains(lane))
                {
                    return a;
                }
            }

            return -1;
        }

        // ---------------------------------------------------------------- control

        static int Rank(RoadClass c) => c switch
        {
            RoadClass.Motorway => 6,
            RoadClass.Trunk => 5,
            RoadClass.Arterial => 4,
            RoadClass.Rural => 3,
            RoadClass.Collector => 2,
            RoadClass.Local => 1,
            _ => 0,
        };

        /// <summary>
        /// Default control from the classes of the roads that meet: give way to the ring
        /// on a roundabout, signals where two main roads cross, priority to the bigger road
        /// where a smaller one joins it, and the ruleset's rule (priority to the right by
        /// default) between equals.
        /// </summary>
        static void ChooseControl(ref NetJunction junction, List<ArmInfo> armList, List<NetArm> arms, List<NetMovement> movements,
            JunctionInput settings)
        {
            int vehicleArms = 0;
            foreach (ArmInfo a in armList)
            {
                if (HasVehicleLanes(a.Section))
                {
                    vehicleArms++;
                }
            }

            if (settings != null && settings.Settings.Override && JunctionSettings.Allowed(settings.Settings.Control, vehicleArms))
            {
                PlayerControl(ref junction, armList, arms, settings);
                return;
            }

            if (LevelCrossing(ref junction, armList, arms))
            {
                return;
            }

            AutoControl(ref junction, armList, arms, movements, vehicleArms);
            if (junction.Control == IntersectionControl.Priority && settings != null)
            {
                ApplyArmRules(junction, armList, arms, settings);
            }
        }

        /// <summary>The control the player chose, with each approach's rule.</summary>
        static void PlayerControl(ref NetJunction junction, List<ArmInfo> armList, List<NetArm> arms, JunctionInput settings)
        {
            JunctionSettings s = settings.Settings;
            junction.Control = s.Control;
            junction.PlayerControl = true;
            switch (s.Control)
            {
                case IntersectionControl.Priority:
                {
                    // The player's majors, or else the biggest roads; if all are equal, the straightest pair.
                    bool[] major = DefaultMajors(armList);
                    for (int a = 0; a < armList.Count; a++)
                    {
                        SetRule(arms, junction.ArmStart + a, major[a] ? ApproachRule.Major : ApproachRule.Yield);
                    }

                    ApplyArmRules(junction, armList, arms, settings);
                    return;
                }

                case IntersectionControl.AllWayStop:
                case IntersectionControl.TollBarrier:
                    SetAllRules(junction, armList, arms, ApproachRule.Stop);
                    break;
                case IntersectionControl.Uncontrolled:
                    SetAllRules(junction, armList, arms, ApproachRule.Yield);
                    break;
                case IntersectionControl.Roundabout:
                    for (int a = 0; a < armList.Count; a++)
                    {
                        SetRule(arms, junction.ArmStart + a, RoundaboutDesign.IsRing(armList[a].Section) ? ApproachRule.Major : ApproachRule.Yield);
                    }

                    break;
                default:
                    SetAllRules(junction, armList, arms, ApproachRule.Major);
                    break;
            }

            if (s.Control == IntersectionControl.TollBarrier || s.Control == IntersectionControl.TollGantry)
            {
                junction.TollCents = math.max(0, s.TollCents);
                junction.TollStopMs = s.Control == IntersectionControl.TollBarrier ? s.TollStopMs : 0;
            }
        }

        static void SetAllRules(NetJunction junction, List<ArmInfo> armList, List<NetArm> arms, ApproachRule rule)
        {
            for (int a = 0; a < armList.Count; a++)
            {
                SetRule(arms, junction.ArmStart + a, rule);
            }
        }

        /// <summary>The player's per-road rules at a priority junction.</summary>
        static void ApplyArmRules(NetJunction junction, List<ArmInfo> armList, List<NetArm> arms, JunctionInput settings)
        {
            for (int a = 0; a < armList.Count; a++)
            {
                ArmSettings arm = settings.Arm(armList[a].Segment);
                if (arm.OverrideRule)
                {
                    SetRule(arms, junction.ArmStart + a, arm.Rule);
                }
            }
        }

        /// <summary>
        /// Which roads have priority when nobody said: those of the highest class;
        /// where all are equal, the two that line up best (the road that goes straight through).
        /// </summary>
        static bool[] DefaultMajors(List<ArmInfo> armList)
        {
            var major = new bool[armList.Count];
            int top = 0, topCount = 0;
            foreach (ArmInfo a in armList)
            {
                int r = HasVehicleLanes(a.Section) ? Rank(a.Section.Class) : -1;
                if (r > top)
                {
                    top = r;
                    topCount = 1;
                }
                else if (r == top)
                {
                    topCount++;
                }
            }

            if (topCount < armList.Count && topCount >= 2)
            {
                for (int a = 0; a < armList.Count; a++)
                {
                    major[a] = HasVehicleLanes(armList[a].Section) && Rank(armList[a].Section.Class) == top;
                }

                return major;
            }

            int bestA = -1, bestB = -1;
            float straightest = float.MaxValue;
            for (int a = 0; a < armList.Count; a++)
            {
                for (int b = a + 1; b < armList.Count; b++)
                {
                    if (!HasVehicleLanes(armList[a].Section) || !HasVehicleLanes(armList[b].Section) ||
                        Rank(armList[a].Section.Class) != top || Rank(armList[b].Section.Class) != top && topCount >= 2)
                    {
                        continue;
                    }

                    // Opposite directions have a dot product of -1.
                    float d = math.dot(armList[a].Direction, armList[b].Direction);
                    if (d < straightest)
                    {
                        straightest = d;
                        bestA = a;
                        bestB = b;
                    }
                }
            }

            if (bestA < 0)
            {
                // A single top road: it and the straightest road opposite it.
                for (int a = 0; a < armList.Count; a++)
                {
                    major[a] = HasVehicleLanes(armList[a].Section) && Rank(armList[a].Section.Class) == top;
                }

                return major;
            }

            major[bestA] = true;
            major[bestB] = true;
            return major;
        }

        /// <summary>The game's own choice, from the classes of the roads that meet.</summary>
        static void AutoControl(ref NetJunction junction, List<ArmInfo> armList, List<NetArm> arms, List<NetMovement> movements, int vehicleArms)
        {
            if (vehicleArms <= 2)
            {
                junction.Control = junction.MovementCount > 0 && HasCrossing(movements, junction) && vehicleArms == 2 && armList.Count > 2
                    ? IntersectionControl.Uncontrolled
                    : IntersectionControl.None;
                for (int a = 0; a < armList.Count; a++)
                {
                    SetRule(arms, junction.ArmStart + a, ApproachRule.Major);
                }

                return;
            }

            // A node on a roundabout's ring: traffic on the ring goes first, every road joining it gives way.
            bool onRing = false;
            foreach (ArmInfo a in armList)
            {
                onRing |= RoundaboutDesign.IsRing(a.Section);
            }

            if (onRing && SignalisedRingEntry(armList))
            {
                // A signalised ring: lights on the entry and on the ring before it, stages as at any junction.
                junction.Control = IntersectionControl.Signal;
                SetAllRules(junction, armList, arms, ApproachRule.Major);
                return;
            }

            if (onRing)
            {
                junction.Control = IntersectionControl.Roundabout;
                for (int a = 0; a < armList.Count; a++)
                {
                    SetRule(arms, junction.ArmStart + a, RoundaboutDesign.IsRing(armList[a].Section) ? ApproachRule.Major : ApproachRule.Yield);
                }

                return;
            }

            // Signals where three or more arms are main roads (two avenues crossing).
            int top = 0, topCount = 0, mainRoads = 0;
            foreach (ArmInfo a in armList)
            {
                int r = Rank(a.Section.Class);
                if (r > top)
                {
                    top = r;
                    topCount = 1;
                }
                else if (r == top)
                {
                    topCount++;
                }

                if (r >= Rank(RoadClass.Arterial))
                {
                    mainRoads++;
                }
            }

            if (mainRoads >= 3)
            {
                junction.Control = IntersectionControl.Signal;
                for (int a = 0; a < armList.Count; a++)
                {
                    SetRule(arms, junction.ArmStart + a, ApproachRule.Major);
                }

                return;
            }

            if (topCount < armList.Count)
            {
                junction.Control = IntersectionControl.Priority;
                for (int a = 0; a < armList.Count; a++)
                {
                    bool major = Rank(armList[a].Section.Class) == top;
                    // A minor road joining a fast road stops rather than yields.
                    bool fast = false;
                    foreach (ArmInfo other in armList)
                    {
                        if (Rank(other.Section.Class) == top && other.Section.SpeedLimit >= 70f / 3.6f - 0.01f)
                        {
                            fast = true;
                        }
                    }

                    SetRule(arms, junction.ArmStart + a, major ? ApproachRule.Major : fast ? ApproachRule.Stop : ApproachRule.Yield);
                }

                return;
            }

            junction.Control = IntersectionControl.Uncontrolled;
            for (int a = 0; a < armList.Count; a++)
            {
                SetRule(arms, junction.ArmStart + a, ApproachRule.Yield);
            }
        }

        static bool HasCrossing(List<NetMovement> movements, NetJunction junction)
        {
            for (int m = junction.MovementStart; m < junction.MovementStart + junction.MovementCount; m++)
            {
                if (movements[m].Type.IsCrossing())
                {
                    return true;
                }
            }

            return false;
        }

        static bool HasVehicleLanes(CrossSection section)
        {
            foreach (LaneSpec lane in section.Lanes)
            {
                if (lane.Type == LaneType.Driving || lane.Type == LaneType.Bus)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Sharpest a railway may change direction at a junction (a switch or a junction of lines), degrees.</summary>
        public const float SwitchDegrees = 30f;

        /// <summary>How far a vehicle turns going from one lane into the next, degrees (0 straight on).</summary>
        static float TurnDegrees(in Bezier3 from, in Bezier3 to)
        {
            float2 a = math.normalizesafe(from.Direction(1f).xz), b = math.normalizesafe(to.Direction(0f).xz);
            return math.degrees(math.acos(math.clamp(math.dot(a, b), -1f, 1f)));
        }

        /// <summary>
        /// Where railway or tram track of its own meets a road: a level crossing.
        /// The track goes first; road traffic gives way to it.
        /// </summary>
        static bool LevelCrossing(ref NetJunction junction, List<ArmInfo> armList, List<NetArm> arms)
        {
            bool track = false, road = false;
            foreach (ArmInfo a in armList)
            {
                if (a.Section == null) continue;
                if (a.Section.Network == TrackNetwork.Road) road = true;
                else track = true;
            }

            if (!track || !road) return false;
            junction.Control = IntersectionControl.Priority;
            for (int a = 0; a < armList.Count; a++)
            {
                bool isTrack = armList[a].Section != null && armList[a].Section.Network != TrackNetwork.Road;
                SetRule(arms, junction.ArmStart + a, isTrack ? ApproachRule.Major : ApproachRule.Yield);
            }

            return true;
        }

        static void SetRule(List<NetArm> arms, int index, ApproachRule rule)
        {
            NetArm arm = arms[index];
            arm.Rule = rule;
            arms[index] = arm;
        }

        /// <summary>
        /// A/B Street's greedy_assignment and expand_all_stages: fill a stage with
        /// movements that do not conflict, start a new one when nothing more fits,
        /// then add to every stage whatever else fits. Crossings get enough green to
        /// walk across.
        /// </summary>
        static void MakeSignalStages(NetJunction junction, List<NetTurn> turns, List<NetMovement> movements, List<SignalStage> stages,
            int greenMs)
        {
            int count = math.min(junction.MovementCount, 64);
            if (count == 0)
            {
                return;
            }

            var remaining = new List<int>();
            for (int m = 0; m < count; m++)
            {
                remaining.Add(m);
            }

            var masks = new List<ulong>();
            ulong current = 0;
            while (true)
            {
                int add = remaining.FindIndex(m => CouldBeProtected(current, m, junction, movements));
                if (add >= 0)
                {
                    current |= 1ul << remaining[add];
                    remaining.RemoveAt(add);
                    continue;
                }

                if (current == 0)
                {
                    break; // A movement conflicting with itself cannot happen; guard anyway.
                }

                masks.Add(current);
                current = 0;
                if (remaining.Count == 0)
                {
                    break;
                }
            }

            for (int s = 0; s < masks.Count; s++)
            {
                ulong mask = masks[s];
                for (int m = 0; m < count; m++)
                {
                    if ((mask & (1ul << m)) == 0 && CouldBeProtected(mask, m, junction, movements))
                    {
                        mask |= 1ul << m;
                    }
                }

                stages.Add(Stage(junction, turns, movements, mask, 0, greenMs > 0 ? greenMs : DefaultGreenMs));
            }
        }

        /// <summary>Shortest green under actuated or adaptive control, unless people need longer to cross (issue #162).</summary>
        public const int DefaultMinGreenMs = 7_000;

        /// <summary>
        /// A stage with its timings: the green given, raised to let people on its
        /// protected crossings walk across; the shortest green <see cref="DefaultMinGreenMs"/>
        /// (or the walk, if longer), the longest twice the green.
        /// </summary>
        static SignalStage Stage(NetJunction junction, List<NetTurn> turns, List<NetMovement> movements, ulong mask, ulong yield, int green)
        {
            int count = math.min(junction.MovementCount, 64);
            int walk = 0;
            for (int m = 0; m < count; m++)
            {
                if ((mask & (1ul << m)) != 0 && movements[junction.MovementStart + m].Type.IsCrossing())
                {
                    walk = math.max(walk, CrossingMs(junction, turns, junction.MovementStart + m));
                }
            }

            green = math.max(green, walk);
            int min = math.min(green, math.max(DefaultMinGreenMs, walk));
            return new SignalStage
            {
                ProtectedMask = mask, YieldMask = yield, GreenMs = green, AmberMs = AmberMs, AllRedMs = AllRedMs,
                MinGreenMs = min, MaxGreenMs = math.max(green, math.min(2 * green, JunctionSettings.MaxGreenMs)),
            };
        }

        /// <summary>
        /// The player's stages (issue #162): each movement named by its roads is found
        /// among the junction's; a protected one that conflicts with one already protected
        /// in the stage gives way instead, so no stage lets crossing traffic both have
        /// right of way. Movements that are gone (a road removed) are skipped, and stages
        /// left empty dropped. Returns false, adding nothing, when no stage is left, so
        /// the game's stages are used.
        /// </summary>
        static bool MakePlayerStages(NetJunction junction, List<ArmInfo> armList, List<NetTurn> turns, List<NetMovement> movements,
            List<SignalStage> stages, int greenMs, List<SignalStageInput> input)
        {
            int count = math.min(junction.MovementCount, 64);
            var made = new List<SignalStage>();
            foreach (SignalStageInput stage in input)
            {
                ulong mask = 0, yield = 0;
                foreach (StageMovementInput movement in stage.Movements)
                {
                    int m = FindMovement(junction, armList, movements, count, movement);
                    if (m < 0)
                    {
                        continue;
                    }

                    ulong bit = 1ul << m;
                    if (!movement.Yield && CouldBeProtected(mask, m, junction, movements))
                    {
                        mask |= bit;
                        yield &= ~bit;
                    }
                    else if ((mask & bit) == 0)
                    {
                        yield |= bit;
                    }
                }

                if ((mask | yield) == 0)
                {
                    continue;
                }

                int green = stage.GreenMs > 0 ? stage.GreenMs : greenMs > 0 ? greenMs : DefaultGreenMs;
                made.Add(Stage(junction, turns, movements, mask, yield, green));
            }

            stages.AddRange(made);
            return made.Count > 0;
        }

        /// <summary>The junction's movement (index from its first) a player's stage names, or -1.</summary>
        static int FindMovement(NetJunction junction, List<ArmInfo> armList, List<NetMovement> movements, int count, StageMovementInput wanted)
        {
            int from = -1, to = -1;
            for (int a = 0; a < armList.Count; a++)
            {
                if (armList[a].Segment == wanted.FromSegment) from = a;
                if (armList[a].Segment == wanted.ToSegment) to = a;
            }

            if (from < 0 || to < 0)
            {
                return -1;
            }

            for (int m = 0; m < count; m++)
            {
                NetMovement movement = movements[junction.MovementStart + m];
                if (movement.FromArm == from && movement.ToArm == to && movement.Type.IsCrossing() == wanted.Crossing)
                {
                    return m;
                }
            }

            return -1;
        }

        static bool CouldBeProtected(ulong stage, int m, NetJunction junction, List<NetMovement> movements) =>
            (movements[junction.MovementStart + m].ConflictMask & stage) == 0;

        static int CrossingMs(NetJunction junction, List<NetTurn> turns, int movement)
        {
            float longest = 0f;
            for (int t = junction.TurnStart; t < junction.TurnStart + junction.TurnCount; t++)
            {
                if (turns[t].Movement == movement)
                {
                    longest = math.max(longest, turns[t].Length);
                }
            }

            return (int)math.ceil(longest / CrossingWalkSpeed * 1000f);
        }

        /// <summary>Lane identity: the segment's key and the lane's index in its cross-section.</summary>
        public static ulong LaneKey(ulong segmentKey, int index) =>
            ((ulong)math.hash(new uint4((uint)segmentKey, (uint)(segmentKey >> 32), (uint)index, 0x1A4Eu)) << 32) |
            math.hash(new uint4((uint)index, (uint)segmentKey, (uint)(segmentKey >> 32), 0x7F4Au));

        static ulong TurnKey(ulong from, ulong to)
        {
            uint high = math.hash(new uint4((uint)from, (uint)(from >> 32), (uint)to, (uint)(to >> 32)));
            uint low = math.hash(new uint4((uint)to, (uint)(to >> 32), (uint)from, (uint)(from >> 32)) ^ 0x9E3779B9u);
            return ((ulong)high << 32) | low;
        }
    }
}
