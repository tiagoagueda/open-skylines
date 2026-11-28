using OpenSkylines.Core.Saving;
using Unity.Entities;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Cargo ships in saved games (issue #216): the sea services, each ship's
    /// phase and when it began and ends, the ports' totals, and the goods
    /// waiting at the sea links and port gates, aboard each ship and on lorries
    /// to the ports (<see cref="Core.Transit.SeaFreightFleet.Write"/>). Read
    /// after the traffic (520), whose vans and lorries the lorries to the ports
    /// are, and the lines in motion (530). A save without it opens with no
    /// ship at sea: the services start from the next sea shipment.
    /// </summary>
    [SaveSection]
    public sealed class SeaFreightSaveSection : SaveSection
    {
        public override string Id => "freight.sea";
        public override int Version => 1;

        /// <summary>After the traffic and the lines in motion.</summary>
        public override int Order => 531;

        public override void Write(SaveWriter w)
        {
            TrafficFreightCarrier freight = w.EntityManager.World?.GetExistingSystemManaged<TrafficSystem>()?.Freight;
            w.Out.Write(freight != null);
            freight?.WriteSea(w.Out);
        }

        public override void Read(SaveReader r)
        {
            if (!r.In.ReadBoolean())
            {
                return;
            }

            TrafficFreightCarrier freight = r.EntityManager.World?.GetExistingSystemManaged<TrafficSystem>()?.Freight;
            if (freight != null)
            {
                freight.ReadSea(r.In);
            }
            else
            {
                new Core.Transit.SeaFreightFleet().Read(r.In);
            }
        }
    }
}
