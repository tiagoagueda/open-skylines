using System.Collections.Generic;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Services
{
    /// <summary>
    /// Service vehicles as traffic agents (issue #281): puts each leg of a run
    /// on the traffic on the player's roads, as a road vehicle of the service's
    /// kind (<see cref="AgentProfile.Role"/>: "refuse", "police", "fire"...),
    /// and tells the <see cref="ServiceDispatcher"/> when the agent's trip
    /// ended. Follows the traffic across road edits as freight does: agents
    /// the rebuilt traffic kept drive on, the others' legs end at once (by
    /// estimate). Trip ends are queued and handed over in the dispatch
    /// system's update, never from inside the traffic step.
    /// </summary>
    public sealed class ServiceTrafficRoads : IServiceRoads
    {
        /// <summary>Furthest a building or a call may be from the road its vehicle uses, metres.</summary>
        public const float MaxAccessMetres = 500f;

        /// <summary>Lanes a little further than the nearest are tried too (the nearest may lead nowhere).</summary>
        const float LaneSpread = 15f;
        const int MaxLaneTries = 4;

        readonly ServiceDispatcher m_Dispatcher;
        readonly List<int> m_Ended = new List<int>();
        readonly Dictionary<ServiceVehicles, AgentProfile> m_Profiles = new Dictionary<ServiceVehicles, AgentProfile>();
        TrafficSim m_Bound;
        LaneLocator m_Locator;

        public ServiceTrafficRoads(ServiceDispatcher dispatcher)
        {
            m_Dispatcher = dispatcher;
        }

        /// <summary>The traffic the vehicles drive on now, or null.</summary>
        public TrafficSim Bound => m_Bound;

        /// <summary>
        /// Follows <paramref name="sim"/> (null: no traffic, every leg by estimate).
        /// After a road edit (<see cref="TrafficSim.Predecessor"/>) agents the new
        /// traffic kept drive on; on any other change their legs end now.
        /// </summary>
        public void Follow(TrafficSim sim, ulong tick)
        {
            if (sim == m_Bound) return;
            bool followed = sim != null && m_Bound != null && sim.Predecessor == m_Bound;
            Bind(sim, tick, followed);
        }

        /// <summary>After a loaded game: drives on <paramref name="sim"/> (null for none), keeping the agents it still has when <paramref name="sameTraffic"/>.</summary>
        public void Adopt(TrafficSim sim, ulong tick, bool sameTraffic)
        {
            m_Ended.Clear();
            Bind(sim, tick, sim != null && sameTraffic, flush: false);
        }

        void Bind(TrafficSim sim, ulong tick, bool keep, bool flush = true)
        {
            if (flush) Flush(tick);
            if (m_Bound != null)
            {
                m_Bound.TripEnded -= OnTripEnded;
                m_Bound.IsEmergency = null;
            }

            System.Predicate<int> kept = null;
            if (keep) kept = a => a >= 0 && a < sim.Agents.Count && !sim.Agents[a].Finished;
            m_Dispatcher.LoseAgents(kept, tick);
            m_Bound = sim;
            m_Locator = sim == null ? null : new LaneLocator(sim.Network);
            if (sim != null)
            {
                sim.TripEnded += OnTripEnded;
                sim.IsEmergency = m_Dispatcher.IsEmergency; // blue lights: signal pre-emption, others give way (issue #157)
            }
        }

        void OnTripEnded(TrafficAgent agent)
        {
            if (m_Dispatcher.VehicleOfAgent(agent.Id) != null) m_Ended.Add(agent.Id);
        }

        /// <summary>Hands the trips that ended since the last call to the dispatcher, in the order they ended.</summary>
        public void Flush(ulong tick)
        {
            foreach (int agent in m_Ended)
            {
                m_Dispatcher.DriveEnded(agent, tick);
            }

            m_Ended.Clear();
        }

        public int Drive(ServiceVehicles vehicles, bool emergency, float fromX, float fromZ, float toX, float toZ, ulong tick)
        {
            if (m_Bound == null || m_Locator == null) return -1;
            var from = new float2(fromX, fromZ);
            var to = new float2(toX, toZ);
            if (!m_Locator.TryNearest(from, TravelMode.Car, MaxAccessMetres, out _, out _, out float nearFrom)
                || !m_Locator.TryNearest(to, TravelMode.Car, MaxAccessMetres, out _, out _, out float nearTo))
            {
                return -1;
            }

            AgentProfile profile = ProfileOf(vehicles);
            List<(int lane, float along, float away)> starts = m_Locator.Nearby(from, TravelMode.Car, nearFrom + LaneSpread);
            List<(int lane, float along, float away)> ends = m_Locator.Nearby(to, TravelMode.Car, nearTo + LaneSpread);
            for (int a = 0; a < starts.Count && a < MaxLaneTries; a++)
            {
                for (int b = 0; b < ends.Count && b < MaxLaneTries; b++)
                {
                    if (m_Bound.Pathfinder.Find(TravelMode.Car, profile.MaxSpeed, starts[a].lane, starts[a].along, ends[b].lane, ends[b].along, null, profile.LaneFilter) == null)
                    {
                        continue;
                    }

                    return m_Bound.AddTrip(TravelMode.Car, starts[a].lane, starts[a].along, ends[b].lane, ends[b].along, tick, profile);
                }
            }

            return -1;
        }

        /// <summary>The traffic profile of a service's vehicles: its length, top speed, role and model; heavy from 7.5 m.</summary>
        public AgentProfile ProfileOf(ServiceVehicles v)
        {
            if (m_Profiles.TryGetValue(v, out AgentProfile p)) return p;
            bool heavy = v.LengthMetres >= AgentProfile.HeavyFromLength;
            p = new AgentProfile
            {
                Length = v.LengthMetres,
                MaxSpeed = v.SpeedMetresPerSecond,
                Accel = heavy ? 0.8f : 1.5f,
                Decel = heavy ? 2f : 2.5f,
                MinGap = heavy ? 2.5f : 2f,
                Headway = heavy ? 1.6f : 1.2f,
                Role = string.IsNullOrEmpty(v.Kind) ? null : v.Kind,
                AssetKey = string.IsNullOrEmpty(v.Asset) ? null : v.Asset,
            };
            m_Profiles[v] = p;
            return p;
        }
    }
}
