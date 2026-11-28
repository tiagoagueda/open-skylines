using OpenSkylines.Core.Saving;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Traffic in saved games: vehicles and pedestrians on the road or about
    /// to leave, each with its route and where it is on it (<see cref="TrafficSim.WriteState"/>),
    /// the vans and lorries carrying the economy's goods, the parked cars in
    /// their places and every electric car's charge (<see cref="ParkingTraffic"/>).
    /// Read at once: the lanes are built from the loaded roads, the traffic
    /// is put back on them, and the parking and lines are built on that
    /// traffic, so the first tick of the loaded game is the tick the saved one
    /// would have run. Buses and riders follow in <see cref="TransitRunsSaveSection"/>.
    /// A save without this section opens with empty roads, as before traffic was saved.
    /// </summary>
    [SaveSection]
    public sealed class TrafficSaveSection : SaveSection
    {
        public override string Id => "traffic.agents";
        /// <summary>2: trips queued to go again after a gridlock, and the gridlock spots; 3: the measured lane speeds route costs use; 4: lane changes; 5: only the agents kept (on their way, or finished within the hour), by id (issue #143); 6: traffic beyond the governed municipality, summed (issue #158); 7: the cycling totals (issue #174); 8: the congestion commuters expect (issue #179); 9: each profile's vehicle class, lorries apart from cars (issue #166); 10: vans and lorries standing in their lane to load at the kerb, and the freight's delivery-window totals (issue #182); 11: a traffic demo grid started by its command, its options and its traffic, after the traffic on the roads (before, a demo grid was never saved, so a machine that loaded the game, a multiplayer joiner too, ran without it; issue #373); 12: the day's copy of the expected congestion commute times route on (issue #550) (<see cref="TrafficSim.StateVersion"/>). Versions 1 to 11 still load.</summary>
        public override int Version => TrafficSim.StateVersion;

        /// <summary>After the roads, junctions, facilities and lines, the economy and the rules it runs under.</summary>
        public override int Order => 520;

        public override void Write(SaveWriter w)
        {
            World world = w.EntityManager.World;
            TrafficSystem traffic = world?.GetExistingSystemManaged<TrafficSystem>();
            w.Out.Write(traffic != null);
            if (traffic == null)
            {
                return;
            }

            traffic.WriteState(w.Out);
            ParkingTraffic parking = TransportSystem.Of(world)?.Parking;
            w.Out.Write(parking != null);
            parking?.WriteState(w.Out);
        }

        public override void Read(SaveReader r)
        {
            World world = r.EntityManager.World;
            TrafficSystem traffic = world?.GetExistingSystemManaged<TrafficSystem>();
            if (!r.In.ReadBoolean() || traffic == null)
            {
                return;
            }

            traffic.ReadState(r.In, r.Warnings, r.Version);
            TransportSystem transport = TransportSystem.Of(world);
            if (r.In.ReadBoolean() && transport != null)
            {
                transport.Parking.ReadState(r.In);
            }

            // Car parks, kerbs and lines on the loaded traffic, now, so nothing sees them missing on the first tick.
            transport?.Refresh();
        }
    }
}
