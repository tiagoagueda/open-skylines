using OpenSkylines.Core.Roads.Bridges;
using Unity.Entities;

namespace OpenSkylines.Core.Roads
{
    /// <summary>
    /// One span of a bridge carrying a segment, between two supports, as
    /// parameters on the segment's curve (so a split maps it exactly). Spans of
    /// one bridge follow each other; a gap between spans is road on the ground.
    /// Piers stand where one span ends and the next begins. Part of the save format.
    /// </summary>
    [InternalBufferCapacity(0)]
    public struct RoadBridgeSpan : IBufferElementData
    {
        public float T0;
        public float T1;
        public BridgeType Type;

        /// <summary>1 for an arch over the deck (a tied arch); 0 otherwise.</summary>
        public byte Above;
    }

    /// <summary>
    /// A deck carried by another segment's bridge or tunnel (issue #34): a
    /// railway beside a road on one wider deck or in a second cell of its
    /// tunnel, or a second level under or over it. The segment is a road or
    /// railway of its own, with its own ends and approaches; this says whose
    /// structure carries it. A host that no longer exists (demolished) leaves
    /// the deck standing as a structure of its own. Saved by roads.shared-structures.
    /// </summary>
    public struct SharedStructure : IComponentData
    {
        /// <summary>The segment whose bridge or tunnel carries this deck.</summary>
        public Entity Host;

        public StructureLevel Level;

        /// <summary>Beside: metres from the host's centre line to this deck's, positive to the host's right. Above or below: the rise between the decks' running surfaces.</summary>
        public float Offset;
    }

    /// <summary>
    /// How a new road is shaped beyond its curve and slope mode: the bridge type
    /// the player chose, and how high above the ground its ends stand where they
    /// do not join an existing road (constant-slope roads only).
    /// </summary>
    public struct RoadShape
    {
        public BridgeStyle Bridge;

        /// <summary>
        /// Metres above the ground of a new node at the start, and at the end;
        /// negative (below the ground) only for modes that tunnel.
        /// </summary>
        public float StartElevation;
        public float EndElevation;

        /// <summary>
        /// Cuttings and embankments held by retaining walls instead of slopes
        /// (issue #571): the road takes only its own width, at the walls' price.
        /// </summary>
        public bool Walls;

        /// <summary>Highest end the road tool offers, metres above the ground.</summary>
        public const float MaxElevation = 120f;

        /// <summary>Deepest a new end may start below the ground, metres (tunnelling modes only).</summary>
        public const float MaxDepth = 120f;

        public RoadShape(BridgeStyle bridge, float startElevation = 0f, float endElevation = 0f, bool walls = false)
        {
            Bridge = bridge;
            StartElevation = startElevation;
            EndElevation = endElevation;
            Walls = walls;
        }
    }
}
