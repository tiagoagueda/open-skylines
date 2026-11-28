// Turn, movement and intersection-control types follow A/B Street's map model
// (https://github.com/a-b-street/abstreet, map_model/src/objects/turn.rs,
// movement.rs and traffic_signals), Copyright the A/B Street contributors,
// licensed under the Apache License, Version 2.0 (see
// Assets/ThirdParty/ABStreet/LICENSE.txt). Changed: translated from Rust to C#
// as plain blittable structs indexed into flat arrays, with vehicle masks,
// approach priorities and millisecond stage timings added.

using System;
using Unity.Mathematics;

namespace OpenSkylines.Core.Roads.Lanes
{
    /// <summary>What a turn does. Part of the save format: append only.</summary>
    public enum TurnType : byte
    {
        Straight,
        Left,
        Right,
        UTurn,
        /// <summary>A marked pedestrian crossing over one road.</summary>
        Crosswalk,
        /// <summary>Walking round the corner from one road's sidewalk to the next; crosses no traffic.</summary>
        SidewalkCorner,
        /// <summary>A crossing with no markings, where people walking do not have priority.</summary>
        UnmarkedCrossing,
    }

    public static class TurnTypes
    {
        public static bool IsPedestrian(this TurnType type) =>
            type == TurnType.Crosswalk || type == TurnType.SidewalkCorner || type == TurnType.UnmarkedCrossing;

        public static bool IsCrossing(this TurnType type) => type == TurnType.Crosswalk || type == TurnType.UnmarkedCrossing;

        public static TurnMask AsMask(this TurnType type) => type switch
        {
            TurnType.Straight => TurnMask.Straight | TurnMask.SlightLeft | TurnMask.SlightRight,
            TurnType.Left => TurnMask.Left | TurnMask.SlightLeft,
            TurnType.Right => TurnMask.Right | TurnMask.SlightRight,
            TurnType.UTurn => TurnMask.UTurn,
            _ => TurnMask.None,
        };
    }

    /// <summary>How a junction decides who goes. Part of the save format: append only.</summary>
    public enum IntersectionControl : byte
    {
        /// <summary>A bend or a dead end: nobody crosses anybody.</summary>
        None,
        /// <summary>No signs: the ruleset's default rule applies (priority to the right in Portugal).</summary>
        Uncontrolled,
        /// <summary>A major road with priority; the other approaches yield or stop.</summary>
        Priority,
        /// <summary>Every approach stops; first to arrive goes first.</summary>
        AllWayStop,
        /// <summary>Traffic lights with stages.</summary>
        Signal,
        /// <summary>Traffic on the ring has priority; entries yield.</summary>
        Roundabout,
        /// <summary>A toll plaza on a road: every vehicle stops at a booth and pays.</summary>
        TollBarrier,
        /// <summary>An electronic toll gantry over a road: vehicles are charged without stopping.</summary>
        TollGantry,
    }

    /// <summary>What an approach must do before entering a junction under <see cref="IntersectionControl.Priority"/>.</summary>
    public enum ApproachRule : byte
    {
        /// <summary>On the major road: goes without stopping, still yields as the rules say for turns across traffic.</summary>
        Major,
        Yield,
        Stop,
    }

    /// <summary>
    /// A lane of the lane network. Vehicle lanes run in their travel direction;
    /// sidewalks run from the segment's Start to its End but are walked both ways.
    /// </summary>
    [Serializable]
    public struct NetLane
    {
        /// <summary>Index of the road segment in the network's segment list.</summary>
        public int Segment;

        /// <summary>Index of the lane in the segment's cross-section (left to right, Start to End).</summary>
        public int Index;

        /// <summary>Identity that survives rebuilding, while the segment exists and its cross-section keeps this lane.</summary>
        public ulong Key;

        public LaneType Type;
        public LaneDirection Direction;
        public Surface Surface;
        public VehicleMask Allowed;

        /// <summary>
        /// Of <see cref="Allowed"/>, the vehicles that may use the lane only to reach or leave a
        /// place on it (lorries under a ban "except for access", issue #167,
        /// <see cref="Core.Traffic.LorryBans"/>); none for most lanes.
        /// </summary>
        public VehicleMask AccessOnly;

        public TurnMask Turns;

        /// <summary>Lane changes it forbids, sides as its drivers see them (issue #566, OSM's change:lanes).</summary>
        public LaneChangeBan Change;

        /// <summary>Parking lanes: the road's bay layout and reservations.</summary>
        public OpenSkylines.Core.Transport.KerbParking Kerb;

        /// <summary>Wires over the lane's road (trolleybus wires over its vehicle lanes, a contact wire over its tram track).</summary>
        public OverheadWires Overhead;

        /// <summary>Tram track: its gauge in millimetres, 0 for standard gauge. Railway track: its gauge.</summary>
        public int GaugeMm;

        /// <summary>Railway track: its kind of line (RailKind + 1), 0 for anything else; and whether it is a gauge changer.</summary>
        public byte RailKind;
        public bool GaugeChanger;

        /// <summary>Centre of the lane in travel direction, between the junctions (trimmed).</summary>
        public Bezier3 Curve;

        public float Length;
        public float Width;

        /// <summary>Speed limit of the road in m/s; movement code also applies the surface's speed factor.</summary>
        public float SpeedLimit;

        /// <summary>
        /// Road lanes: the lower limit heavy goods vehicles and buses keep to, from the
        /// ruleset's road class (<see cref="RoadSpeedRules"/>), m/s; 0 when they keep to <see cref="SpeedLimit"/>.
        /// </summary>
        public float HeavySpeedLimit;

        /// <summary>
        /// Road lanes: the advised speed on the road's tightest curve when it is tighter than
        /// the class's least radius (<see cref="RoadCurves"/>), m/s; 0 or +∞ when none applies.
        /// </summary>
        public float CurveSpeed;

        /// <summary>The lane's road runs in a tunnel (<see cref="NetworkInput.Segment.Tunnel"/>).</summary>
        public bool Tunnel;

        /// <summary>The class of the lane's road (a turn pocket's is its road's), for route preferences by class (#431).</summary>
        public RoadClass Class;

        /// <summary>The dangerous-goods category of the lane's tunnel (<see cref="NetworkInput.Segment.DangerousGoods"/>, issue #235).</summary>
        public Underground.TunnelAdr DangerousGoods;

        /// <summary>
        /// A turn pocket: the extra lane a road widens into before a junction, over
        /// the median or shared turning lane, for the turns across the oncoming
        /// traffic. <see cref="Curve"/> is its full-width stretch, <see cref="Index"/>
        /// the strip it takes the room from, and it has no <see cref="FromJunction"/>:
        /// vehicles reach it from <see cref="PocketParent"/>, the lane beside it,
        /// over <see cref="PocketTaper"/> metres before it.
        /// </summary>
        public bool Pocket;

        /// <summary>Turn pockets: the lane the pocket widens out of; -1 for every other lane.</summary>
        public int PocketParent;

        /// <summary>Turn pockets: length of the taper where the road widens, before <see cref="Curve"/>, in metres.</summary>
        public float PocketTaper;

        /// <summary>Junction at the start and at the end of the lane in travel direction; -1 if none.</summary>
        public int FromJunction;
        public int ToJunction;

        /// <summary>Turns leaving the end of this lane: NetworkTurns.LaneTurns[TurnStart .. TurnStart + TurnCount).</summary>
        public int TurnStart;
        public int TurnCount;
    }

    /// <summary>A way through a junction from the end of one lane to the start of another.</summary>
    [Serializable]
    public struct NetTurn
    {
        public int Junction;
        public int From;
        public int To;
        public TurnType Type;

        /// <summary>Who may make the turn: both lanes must allow them.</summary>
        public VehicleMask Allowed;

        /// <summary>Pedestrian turns can be walked in either direction.</summary>
        public bool Bidirectional;

        public Bezier3 Curve;
        public float Length;

        /// <summary>Index of the movement it belongs to.</summary>
        public int Movement;

        /// <summary>Turns at the same junction whose paths cross or merge: Conflicts[ConflictStart .. +ConflictCount).</summary>
        public int ConflictStart;
        public int ConflictCount;

        /// <summary>Identity that survives rebuilding while both lanes keep theirs.</summary>
        public ulong Key;
    }

    /// <summary>
    /// Turns grouped by the road they come from and the road they go to (or one
    /// crossing): the unit traffic signals give green to, after A/B Street's Movement.
    /// </summary>
    [Serializable]
    public struct NetMovement
    {
        public int Junction;

        /// <summary>Arm indices inside the junction; for a crossing both are the crossed arm.</summary>
        public int FromArm;
        public int ToArm;

        public TurnType Type;

        /// <summary>Bit i set when this movement conflicts with the junction's movement i (at most 64 per junction).</summary>
        public ulong ConflictMask;
    }

    /// <summary>One road end at a junction, counter-clockwise order inside the junction.</summary>
    [Serializable]
    public struct NetArm
    {
        public int Segment;

        /// <summary>True when the junction is the segment's Start.</summary>
        public bool AtStart;

        /// <summary>Unit direction away from the junction, on XZ.</summary>
        public float2 Direction;

        public RoadClass Class;
        public ApproachRule Rule;

        /// <summary>The player's turn-on-red sign at this approach (#563; <see cref="ArmSettings.TurnOnRed"/>).</summary>
        public OpenSkylines.Core.Traffic.TurnOnRedSign TurnOnRed;
    }

    /// <summary>One stage of a signal cycle: the movements that have green, and for how long.</summary>
    [Serializable]
    public struct SignalStage
    {
        /// <summary>Bit i set when the junction's movement i is protected (green, no conflicts) in this stage.</summary>
        public ulong ProtectedMask;

        /// <summary>Movements allowed but yielding to the protected ones (a green with no arrow).</summary>
        public ulong YieldMask;

        /// <summary>Green time, then amber and all-red clearance, in milliseconds of movement time.</summary>
        public int GreenMs;
        public int AmberMs;
        public int AllRedMs;

        /// <summary>Shortest and longest green under actuated or adaptive control, in milliseconds (issue #162).</summary>
        public int MinGreenMs;
        public int MaxGreenMs;

        public readonly int TotalMs => GreenMs + AmberMs + AllRedMs;
    }

    [Serializable]
    public struct NetJunction
    {
        /// <summary>Index of the road node in the network's node list.</summary>
        public int Node;

        public float3 Position;
        public IntersectionControl Control;

        public int ArmStart, ArmCount;
        public int TurnStart, TurnCount;
        public int MovementStart, MovementCount;
        public int OutlineStart, OutlineCount;
        public int StageStart, StageCount;

        /// <summary>Signal cycle offset, so neighbouring signals do not all switch together.</summary>
        public int SignalOffsetMs;

        /// <summary>Fixed-time, actuated or adaptive signals (issue #162).</summary>
        public OpenSkylines.Core.Traffic.SignalMode SignalMode;

        /// <summary>The player's transit priority here (#430; <see cref="JunctionSettings.TransitPriority"/>).</summary>
        public OpenSkylines.Core.Traffic.TransitPrioritySetting TransitPriority;

        /// <summary>True when the stages are the player's (<see cref="JunctionInput.Stages"/>), not the game's.</summary>
        public bool PlayerStages;

        /// <summary>Toll each vehicle pays here, in cents (toll barriers and gantries).</summary>
        public int TollCents;

        /// <summary>How long each vehicle stops at a toll barrier, in milliseconds; 0 elsewhere.</summary>
        public int TollStopMs;

        /// <summary>True when the player chose the control rather than the game.</summary>
        public bool PlayerControl;

        /// <summary>True when the player's lane rules (<see cref="JunctionInput.LaneRules"/>, issue #160) shaped its vehicle turns.</summary>
        public bool PlayerLanes;

        /// <summary>The worst problem of the player's lane rules here; the rules are not used when it is fatal (<see cref="LaneConnections.IsFatal"/>).</summary>
        public LaneConnectionProblem LaneProblem;
    }
}
