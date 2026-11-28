using OpenSkylines.Core.Shipping;

namespace OpenSkylines.Core.Roads.Bridges
{
    /// <summary>
    /// A movable bridge (#39) as the boats (#214) see it: registered with
    /// <see cref="BoatTraffic.SetGate"/> under the crossing key of each road
    /// segment it carries, it answers a waiting boat through
    /// <see cref="MovableBridges.RequestPassage"/> (with the boat's air draught)
    /// and hears when the boat is through, so the bridge opens for it and shuts
    /// after it.
    /// </summary>
    public sealed class MovableBridgeGate : IBoatGate
    {
        readonly MovableBridges m_Bridges;

        /// <summary>The bridge's number in <see cref="MovableBridges"/>.</summary>
        public readonly int Bridge;

        public MovableBridgeGate(MovableBridges bridges, int bridge)
        {
            m_Bridges = bridges;
            Bridge = bridge;
        }

        public float OpenClearance => m_Bridges.Find(Bridge)?.Site.OpenClearance ?? 0f;

        public bool RequestPassage(long key, Boat boat) =>
            boat != null && m_Bridges.RequestPassage(Bridge, boat.Id, boat.Type?.AirDraughtM ?? 0f) == PassageAnswer.Clear;

        public void Passed(long key, Boat boat)
        {
            if (boat != null) m_Bridges.BoatPassed(Bridge, boat.Id);
        }
    }
}
