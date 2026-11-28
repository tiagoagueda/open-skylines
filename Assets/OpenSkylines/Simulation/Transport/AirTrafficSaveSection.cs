using OpenSkylines.Core.Air;
using OpenSkylines.Core.Saving;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// The planes (issue #220): the air traffic's clock, counters and seed;
    /// each airport's runways (the way each is used, the last take-off and
    /// arrival, the noise of its take-offs and landings and what the noise
    /// layer last heard of it); and every plane with its type, airport,
    /// runway, stand, air route, phase, place and speed on the phase's path
    /// and time left parked (<see cref="AirTraffic.Write"/>). The paths are
    /// derived. A save without the section opens with no planes; airports
    /// then fill their stands as a new one does.
    /// </summary>
    [SaveSection]
    public sealed class AirTrafficSaveSection : SaveSection
    {
        public override string Id => "air.flights";
        public override int Version => AirTraffic.FormatVersion;

        /// <summary>After the transport facilities and the noise; it keeps no entities.</summary>
        public override int Order => 170;

        public override void Write(SaveWriter w) => AirTrafficSession.Traffic.Write(w.Out);

        public override void Read(SaveReader r)
        {
            AirTrafficSession.Traffic.Read(r.In, r.Version);
            AirTrafficSession.Loaded();
        }

        public override void ReadMissing(SaveReader r)
        {
            AirTrafficSession.Reset();
        }
    }
}
