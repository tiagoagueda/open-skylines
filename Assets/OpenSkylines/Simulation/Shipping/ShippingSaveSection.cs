using OpenSkylines.Core.Saving;

namespace OpenSkylines.Simulation.Shipping
{
    /// <summary>
    /// The water network's additions in the game and the boats on the water
    /// (issue #214, <see cref="ShippingSession"/>): the nodes and lanes
    /// facilities added (<see cref="Core.Shipping.WaterwayNetwork.WriteAdded"/>,
    /// as a length-prefixed block), then every boat with its route
    /// (<see cref="Core.Shipping.BoatTraffic.Write"/>). The map's own network
    /// and the bridges over it are rebuilt, never saved. A save without this
    /// section opens with no boats.
    /// </summary>
    [SaveSection]
    public sealed class ShippingSaveSection : SaveSection
    {
        public override string Id => "shipping.boats";
        public override int Version => 1;

        /// <summary>After the roads (whose bridges boats pass under) and the transport facilities (160), so the ports reading after it find the boats.</summary>
        public override int Order => 175;

        public override void Write(SaveWriter w) => ShippingSession.Write(w.Out);

        public override void Read(SaveReader r)
        {
            ShippingSession.Read(r.In, out int dropped);
            if (dropped > 0)
            {
                r.Warnings?.Add($"{dropped} boat(s) of types this game does not have were left out.");
            }
        }

        public override void ReadMissing(SaveReader r) => ShippingSession.Reset();
    }
}
