using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// The districts' on-street parking rules (issue #183, <see cref="ParkingZoneSet.Write"/>):
    /// each district with rules, by number, with its hourly charge, time limit, permit
    /// scheme and permit price, then what the rules did (bays passed over, charges and
    /// permits paid). Which bays they cover follows from the district layer and the
    /// parking supply, both rebuilt after a load. A save without it had no parking rules.
    /// </summary>
    [SaveSection]
    public sealed class ParkingRulesSaveSection : SaveSection
    {
        public override string Id => "transport.parking-rules";
        public override int Version => ParkingZoneSet.SaveVersion;

        /// <summary>After park-and-ride and the hubs (537); before the household trips (540) that pay the charges.</summary>
        public override int Order => 538;

        public override void Write(SaveWriter w)
        {
            ParkingTraffic parking = TransportSystem.Of(w.EntityManager.World)?.Parking;
            w.Out.Write(parking != null);
            parking?.Zones.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            ParkingTraffic parking = TransportSystem.Of(r.EntityManager.World)?.Parking;
            if (!r.In.ReadBoolean())
            {
                parking?.Zones.Clear();
                parking?.RefreshZones();
                return;
            }

            (parking?.Zones ?? new ParkingZoneSet()).Read(r.In, r.Version);
            parking?.RefreshZones();
        }

        public override void ReadMissing(SaveReader r)
        {
            ParkingTraffic parking = TransportSystem.Of(r.EntityManager.World)?.Parking;
            parking?.Zones.Clear();
            parking?.RefreshZones();
        }
    }
}
