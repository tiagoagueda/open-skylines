using OpenSkylines.Core.Underground;
using Unity.Entities;

namespace OpenSkylines.Simulation.Underground
{
    /// <summary>
    /// How a tunnelled road segment's tunnel was built: the dig method (which
    /// gives the bore's shape) and the bore layout. On segments whose vertical
    /// mode tunnels; saved in the <c>core.tunnels</c> section. Segments without
    /// it (older saves) are drawn and checked as recommended for their ground.
    /// </summary>
    public struct RoadTunnel : IComponentData
    {
        public DigMethod Method;
        public TunnelLayout Layout;

        /// <summary>
        /// This segment's share (by length) of the tunnel's yearly upkeep before
        /// energy: inspection, cleaning, lamps and the safety equipment, in euro
        /// cents. Added to the road's upkeep (<c>RoadUpkeepSystem</c>), booked to
        /// the road's owner. 0 in saves from before it was kept.
        /// </summary>
        public long UpkeepPerYearCents;

        /// <summary>This segment's share of the tunnel's mean electric load (lighting, ventilation duty), kW.</summary>
        public float LoadKw;

        /// <summary>
        /// The whole segment is in the tunnel: the road was split from its
        /// approaches at the portals when built, and the tunnel's limits (speed,
        /// no lane changes) hold on all of it. False in saves from before
        /// (<c>core.tunnels</c> v1-2), where the segment runs from portal to
        /// approach and its tunnel part is found from the ground above it.
        /// </summary>
        public bool Stretch;

        /// <summary>
        /// Construction (<see cref="TunnelConstruction"/>): the calendar time the
        /// works started, and how many days they take. 0 days once open (or built
        /// at once: the scenario editor, the instant-construction cheat, saves
        /// from before <c>core.tunnels</c> v4). While under construction the
        /// segment carries no traffic, and a cut and cover tunnel closes the
        /// roads over it (<see cref="TunnelConstructionSystem"/>).
        /// </summary>
        public long WorksStartMs;
        public int WorksDays;

        /// <summary>
        /// The tunnel's dangerous-goods category as set by the traffic office (issue #235,
        /// <see cref="TunnelDangerousGoods"/>); <see cref="TunnelAdr.Auto"/> to follow the
        /// tunnel rules by length and water (<see cref="TunnelOperationsSystem.CategoryOf"/>).
        /// The same on every segment of a tunnel. Saved in <c>core.tunnels</c> v5.
        /// </summary>
        public TunnelAdr Adr;

        /// <summary>
        /// A fire that closed the tunnel for hours (issue #235, <see cref="TunnelFires"/>): what
        /// it was, and the calendar time it opens again; 0 when open. A major fire closes it
        /// for repairs as road works instead (<c>RoadWorksKind.TunnelFireRepair</c>).
        /// Saved in <c>core.tunnels</c> v5.
        /// </summary>
        public TunnelFireKind Fire;
        public long ClosedUntilMs;

        /// <summary>
        /// The calendar day the tunnel's next maintenance closure is due
        /// (<see cref="TunnelMaintenance"/>, issue #235); 0 until the first is scheduled.
        /// Saved in <c>core.tunnels</c> v5.
        /// </summary>
        public long NextMaintenanceDay;

        /// <summary>Whether the tunnel is still being built (closed to traffic).</summary>
        public readonly bool UnderConstruction => WorksDays > 0;

        /// <summary>Whether a fire has closed it (for hours; a major fire's repairs are road works).</summary>
        public readonly bool ClosedByFire => ClosedUntilMs > 0;
    }
}
