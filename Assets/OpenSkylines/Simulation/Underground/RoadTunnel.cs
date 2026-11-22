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
    }
}
