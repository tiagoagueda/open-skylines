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
    }
}
