using System;
using System.Collections.Generic;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// The people travelling when the networks are solved (issue #578), for the
    /// telecom solve to load the cells with: every agent on the move in traffic
    /// where it last stood on its lane or turn, in agent id order. A pedestrian, cyclist or car
    /// stands for its trip's weight when it is a household's sampled trip (one
    /// otherwise); a bus, tram or train for the riders on board (each standing
    /// for <c>TripsPerRider</c> real trips), its crew left out. Lorries, vans and
    /// service vehicles count one. Read only: rebuilt at every solve from the
    /// traffic as it stands (which is saved), so nothing of it is saved, and it
    /// changes no motion. The demonstration traffic is left out.
    /// </summary>
    public static class TelecomTravellers
    {
        public static List<TelecomTraveller> Gather(World world)
        {
            var list = new List<TelecomTraveller>();
            TrafficSystem traffic = world?.GetExistingSystemManaged<TrafficSystem>();
            TrafficSim sim = traffic != null && !traffic.DemoActive ? traffic.Sim : null;
            if (sim == null) return list;

            HouseholdTraffic households = HouseholdTrafficSystem.Of(world);
            BusService buses = TransportSystem.Of(world)?.Buses;
            int tripsPerRider = Math.Max(1, buses?.Book.TripsPerRider ?? 1);

            var ids = new List<int>(sim.Active);
            ids.Sort();
            foreach (int id in ids)
            {
                TrafficAgent agent = sim.Agents[id];
                if (agent == null || agent.Finished || !agent.Spawned || agent.Beyond) continue;

                long people;
                if (agent.Mode == TravelMode.Bus || agent.Mode == TravelMode.Tram || agent.Mode == TravelMode.Train)
                {
                    people = buses == null ? 0 : (long)buses.LoadOf(id) * tripsPerRider;
                }
                else
                {
                    people = households?.WeightOf(id) ?? 1;
                }

                if (people <= 0) continue;
                // Where it last stood on its step (a coarse agent's last event): cheap, and near enough for cells hundreds of metres wide.
                RouteStep step = agent.CurrentStep;
                Polyline path = sim.Network.PathOf(step.Traversable);
                float d = math.clamp(agent.Distance, 0f, path.Length);
                float3 position = path.PointAt(step.Forward ? d : path.Length - d);
                list.Add(new TelecomTraveller { X = position.x, Z = position.z, People = people });
            }

            return list;
        }
    }
}
