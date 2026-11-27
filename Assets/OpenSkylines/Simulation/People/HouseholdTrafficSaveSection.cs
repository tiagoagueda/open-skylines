using OpenSkylines.Core.Saving;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;

namespace OpenSkylines.Simulation.People
{
    /// <summary>
    /// Household trips in traffic in saved games: each trip on the road with
    /// the agent that carries it, the outcomes not yet handed to the people
    /// systems, and the totals (<see cref="HouseholdTraffic.WriteState"/>).
    /// Read after <see cref="TrafficSaveSection"/>, which put the traffic back,
    /// so the trips follow their agents from the loaded game's first tick.
    /// A save without this section had no household trips in traffic. Version 2
    /// adds parking: the bay each car trip holds and where every household car stands.
    /// Version 3 adds cruising for a space: each car trip's cruise so far and the
    /// cars stopped between two loops.
    /// </summary>
    [SaveSection]
    public sealed class HouseholdTrafficSaveSection : SaveSection
    {
        public override string Id => "people.trips-in-traffic";
        /// <summary>2: parking (held bays, where every household car stands); 3: cruising for a space (<see cref="HouseholdTraffic.SaveVersion"/>). Versions 1 and 2 still load.</summary>
        public override int Version => HouseholdTraffic.SaveVersion;

        /// <summary>After the households (450), the traffic (520) and the transit riders (530).</summary>
        public override int Order => 540;

        public override void Write(SaveWriter w)
        {
            World world = w.EntityManager.World;
            HouseholdTraffic trips = HouseholdTrafficSystem.Of(world);
            w.Out.Write(trips != null);
            if (trips == null)
            {
                return;
            }

            TrafficSystem traffic = world.GetExistingSystemManaged<TrafficSystem>();
            TrafficSim current = traffic != null && !traffic.DemoActive ? traffic.Sim : null;
            trips.WriteState(w.Out, w.WriteEntity, w.Write, current);
        }

        public override void Read(SaveReader r)
        {
            World world = r.EntityManager.World;
            HouseholdTraffic trips = HouseholdTrafficSystem.Of(world);
            if (!r.In.ReadBoolean() || trips == null)
            {
                trips?.Clear();
                return;
            }

            TrafficSystem traffic = world.GetExistingSystemManaged<TrafficSystem>();
            TrafficSim sim = traffic != null && !traffic.DemoActive ? traffic.Sim : null;
            trips.ReadState(r.In, r.ReadEntity, r.ReadFloat3, sim, traffic?.Tick ?? 0, r.Version);
        }

        /// <summary>A save from before household trips went into traffic: none are on the road.</summary>
        public override void ReadMissing(SaveReader r) => HouseholdTrafficSystem.Of(r.EntityManager.World)?.Clear();
    }
}
