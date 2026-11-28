using OpenSkylines.Core.Roads.Lanes;
using Unity.Entities;

namespace OpenSkylines.Core.Roads
{
    /// <summary>
    /// What the player set at a road node: who goes first, signal timings, a toll.
    /// Absent (or <see cref="JunctionSettings.Auto"/>) means the game chooses.
    /// Saved by the core.junctions section.
    /// </summary>
    public struct RoadJunctionSettings : IComponentData
    {
        public JunctionSettings Settings;
    }

    /// <summary>What the player set for one road where it meets this node: its priority and crossing.</summary>
    [InternalBufferCapacity(4)]
    public struct JunctionArmSetting : IBufferElementData
    {
        /// <summary>The road segment the setting is for; ignored once that segment is gone (a split or a bulldozer).</summary>
        public Entity Segment;

        public ArmSettings Arm;
    }

    /// <summary>
    /// One stage of the player's own signal plan at this node (issue #162), in order: its
    /// green. Absent means the game's stages. Its movements are <see cref="JunctionStageMovement"/>.
    /// Saved by the core.junctions section.
    /// </summary>
    [InternalBufferCapacity(0)]
    public struct JunctionSignalStage : IBufferElementData
    {
        /// <summary>Green time in milliseconds; 0 for the junction's.</summary>
        public int GreenMs;
    }

    /// <summary>A movement in one of the player's signal stages at this node: from one road to another, or across one.</summary>
    [InternalBufferCapacity(0)]
    public struct JunctionStageMovement : IBufferElementData
    {
        /// <summary>Index in the node's <see cref="JunctionSignalStage"/> buffer.</summary>
        public byte Stage;

        /// <summary>The roads it comes from and goes to; the same road for a crossing. Ignored once either is gone.</summary>
        public Entity From;
        public Entity To;

        public bool Crossing;

        /// <summary>Allowed but giving way to the stage's protected movements.</summary>
        public bool Yield;
    }

    /// <summary>
    /// One of the player's lane rules at this node, in order (<see cref="LaneRule"/>):
    /// the lane connector's connections (issue #160), and movement rules such as turn
    /// bans (issue #161). Absent means the game's connections. Saved by the
    /// core.junctions section (version 6).
    /// </summary>
    [InternalBufferCapacity(0)]
    public struct JunctionLaneRule : IBufferElementData
    {
        /// <summary>For any lane of the road.</summary>
        public const byte AnyLane = byte.MaxValue;

        /// <summary>The road the lanes come from; <see cref="Entity.Null"/> for any. A rule on a road that is gone is ignored.</summary>
        public Entity FromSegment;

        /// <summary>Lane index in that road's cross-section (<see cref="NetLane.Index"/>), or <see cref="AnyLane"/>.</summary>
        public byte FromLane;

        /// <summary>The road the lanes go to; <see cref="Entity.Null"/> for any.</summary>
        public Entity ToSegment;

        public byte ToLane;

        public LaneRuleKind Kind;

        /// <summary>Who the rule is for; none for every vehicle.</summary>
        public VehicleMask Vehicles;
    }

    /// <summary>
    /// Modal filters on a road segment (issue #168, <see cref="ModalFilters"/>): bollards, a
    /// bus gate or a closure where it meets its start node and its end node, as the vehicles
    /// each stops (none for no filter there). Absent means none. Saved by the
    /// core.modal-filters section.
    /// </summary>
    public struct RoadModalFilter : IComponentData
    {
        public VehicleMask AtStart;
        public VehicleMask AtEnd;
    }
}
