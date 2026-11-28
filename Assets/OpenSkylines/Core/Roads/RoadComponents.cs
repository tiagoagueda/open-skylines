using OpenSkylines.Core.Roads.Lanes;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Core.Roads
{
    /// <summary>
    /// Dimensions of the one road type that exists so far: two lanes, one each
    /// way, with a pavement on both sides. Part of the save format.
    /// </summary>
    public static class RoadSpec
    {
        /// <summary>Full width, kerb to kerb including pavements, in metres.</summary>
        public const float Width = 12f;
        public const float HalfWidth = Width * 0.5f;

        /// <summary>Half the width of the carriageway (the asphalt between the kerbs).</summary>
        public const float AsphaltHalfWidth = 3.5f;

        /// <summary>Distance from the centre line to the middle of each lane.</summary>
        public const float LaneOffset = 1.75f;

        /// <summary>Shortest segment the road tool will build.</summary>
        public const float MinSegmentLength = 8f;

        /// <summary>
        /// A new road end within this distance of a node joins that node; within
        /// this distance of a segment it splits the segment and joins it there.
        /// </summary>
        public const float SnapRadius = 8f;

        /// <summary>
        /// A crossing this close to an existing junction joins that junction
        /// instead of making a second one with a sliver of road between them.
        /// </summary>
        public const float JunctionMergeRadius = 16f;

        /// <summary>Speed limit of the road type, in metres per second (50 km/h).</summary>
        public const float SpeedLimit = 13.9f;

        /// <summary>Speed limit inside junctions, in metres per second.</summary>
        public const float JunctionSpeedLimit = 8f;
    }

    /// <summary>
    /// Singleton describing the road network as a whole. <see cref="Version"/>
    /// changes on every edit; views and derived data (meshes, lanes) rebuild when
    /// it differs from the version they were built from.
    /// </summary>
    public struct RoadNetwork : IComponentData
    {
        public uint Version;
    }

    /// <summary>A point where segments meet, or where a road ends.</summary>
    public struct RoadNode : IComponentData
    {
        public float3 Position;

        /// <summary><see cref="RoadNetwork.Version"/> of the last edit that changed this node's shape.</summary>
        public uint Revision;
    }

    /// <summary>Segments connected to a node, in no particular order.</summary>
    [InternalBufferCapacity(4)]
    public struct NodeSegment : IBufferElementData
    {
        public Entity Segment;
    }

    /// <summary>A stretch of road between two nodes, shaped by a Bezier curve.</summary>
    public struct RoadSegment : IComponentData
    {
        public Entity Start;
        public Entity End;

        /// <summary>Centre line, from Start's position to End's position.</summary>
        public Bezier3 Curve;

        /// <summary>Arc length of the curve in metres.</summary>
        public float Length;

        /// <summary>
        /// Metres cut off each end of the segment to make room for the junction
        /// at that node. Lanes and the segment mesh cover only the part between.
        /// </summary>
        public float StartTrim;
        public float EndTrim;

        /// <summary><see cref="RoadNetwork.Version"/> of the last edit that changed this segment's shape.</summary>
        public uint Revision;

        /// <summary>
        /// How the road meets the ground. For constant-slope roads the curve's
        /// heights are the road's heights; an elevated one is on a viaduct
        /// wherever it is <see cref="RoadEngineering.ViaductFrom"/> or more above the ground,
        /// and a tunnelled one in a tunnel wherever it is <see cref="RoadEngineering.TunnelFrom"/> or more below it.
        /// </summary>
        public RoadVerticalMode Vertical;

        /// <summary>True where this road is carried on a structure, given the ground height under it.</summary>
        public readonly bool OnStructureAt(float t, float ground) =>
            Vertical.Elevates() && Curve.Position(t).y - ground >= RoadEngineering.ViaductFrom;

        /// <summary>True where this road runs in a tunnel, given the ground height above it and its class.</summary>
        public readonly bool InTunnelAt(float t, float ground, RoadClass roadClass) =>
            Vertical.Tunnels() && ground - Curve.Position(t).y >= RoadEngineering.TunnelFrom(roadClass);

        public readonly float StartT => Length > 0f ? math.saturate(StartTrim / Length) : 0f;
        public readonly float EndT => Length > 0f ? math.saturate(1f - EndTrim / Length) : 1f;

        /// <summary>The centre line between the two junctions.</summary>
        public readonly Bezier3 TrimmedCurve => Curve.Sub(StartT, EndT);
    }

    /// <summary>
    /// When a segment was built, in calendar milliseconds: demolishing it soon
    /// after gives its price back (<see cref="RoadCostRules.RefundDays"/>).
    /// Segments without it are old. Split pieces keep the original's. Saved by core.roads.
    /// </summary>
    public struct RoadBuilt : IComponentData
    {
        public long CalendarMs;

        /// <summary>
        /// What its owner paid for the road as built (issue #543), in cents, over
        /// <see cref="PaidMetres"/> of it: refunds come from this, never from the
        /// price list, so a road built free (the scenario editor, a console demo)
        /// gives nothing back. Split pieces keep both, so each gets back its share
        /// by length. Below 0: not known (saved before this), priced as built.
        /// </summary>
        public long PaidCents;

        /// <summary>The length <see cref="PaidCents"/> paid for, metres.</summary>
        public float PaidMetres;

        /// <summary>What a piece of <paramref name="lengthMetres"/> of it was paid; -1 when not known.</summary>
        public readonly long PaidFor(float lengthMetres)
        {
            if (PaidCents < 0)
            {
                return -1;
            }

            if (PaidCents == 0 || PaidMetres <= 0f)
            {
                return 0;
            }

            return (long)math.round(PaidCents * (double)math.min(1f, math.max(0f, lengthMetres) / PaidMetres));
        }
    }
}
