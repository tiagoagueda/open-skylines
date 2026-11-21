using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Freight for the economy: road shipments become trucks driving on the
    /// traffic network and are delivered when the truck arrives. Shipments the
    /// network can't carry (no network yet, no route, or rail, sea, air and
    /// pipelines, which don't exist yet) arrive after a travel time estimated
    /// from the distance. Times run on the movement clock, like the trucks.
    /// </summary>
    public sealed class TrafficFreightCarrier : IFreightCarrier
    {
        /// <summary>Furthest a firm may be from the road it ships from, in metres.</summary>
        public const float MaxAccessMetres = 2000f;

        readonly Func<TrafficSim> m_Sim;
        readonly Func<ulong> m_Tick;
        readonly Dictionary<int, long> m_InTransit = new();
        readonly List<(ulong tick, long sequence, long id)> m_Arrivals = new();
        TrafficSim m_Bound;
        LaneLocator m_Locator;
        long m_Sequence;

        public TrafficFreightCarrier(Func<TrafficSim> sim, Func<ulong> tick)
        {
            m_Sim = sim;
            m_Tick = tick;
        }

        /// <summary>Shipments on a truck right now.</summary>
        public int TrucksOnTheRoad => m_InTransit.Count;

        public void Dispatch(in Shipment shipment)
        {
            Bind();
            ulong now = m_Tick();
            if (shipment.Mode == TransportMode.Road && m_Bound != null && m_Locator != null)
            {
                float2 from = new(shipment.From.X, shipment.From.Z);
                float2 to = new(shipment.To.X, shipment.To.Z);
                if (m_Locator.TryNearest(from, TravelMode.Car, MaxAccessMetres, out int fromLane, out float fromAlong, out _)
                    && m_Locator.TryNearest(to, TravelMode.Car, MaxAccessMetres, out int toLane, out float toAlong, out _))
                {
                    int agent = m_Bound.AddTrip(TravelMode.Car, fromLane, fromAlong, toLane, toAlong, now, AgentProfile.Truck);
                    if (agent >= 0)
                    {
                        m_InTransit[agent] = shipment.Id;
                        return;
                    }
                }
            }

            float seconds = EstimateSeconds(shipment.From, shipment.To, shipment.Mode);
            m_Arrivals.Add((now + (ulong)math.ceil(seconds * SimConstants.TicksPerSecond), m_Sequence++, shipment.Id));
        }

        public void CollectDelivered(long calendarMs, List<long> deliveredIds)
        {
            Bind();
            ulong now = m_Tick();
            m_Arrivals.Sort((a, b) => a.tick != b.tick ? a.tick.CompareTo(b.tick) : a.sequence.CompareTo(b.sequence));
            int count = 0;
            while (count < m_Arrivals.Count && m_Arrivals[count].tick <= now)
            {
                deliveredIds.Add(m_Arrivals[count].id);
                count++;
            }

            m_Arrivals.RemoveRange(0, count);
        }

        /// <summary>Door-to-door estimate when no truck drives it: 1.3 times the straight line at a typical speed per mode.</summary>
        public static float EstimateSeconds(MapPoint from, MapPoint to, TransportMode mode)
        {
            float kmh = mode switch
            {
                TransportMode.Rail => 70f,
                TransportMode.Sea => 25f,
                TransportMode.Air => 500f,
                TransportMode.Pipeline => 8f,
                _ => 40f,
            };
            return math.max(60f, from.DistanceTo(to) * 1.3f / (kmh / 3.6f));
        }

        void Bind()
        {
            TrafficSim sim = m_Sim();
            if (sim == m_Bound)
            {
                return;
            }

            // The network was replaced. After a road edit the trucks keep their ids in the new
            // traffic and stay on the road; goods on trucks that no longer exist arrive now.
            ulong now = m_Tick();
            if (m_Bound != null)
            {
                m_Bound.TripEnded -= OnTripEnded;
                bool followed = sim != null && sim.Predecessor == m_Bound;
                var agents = new List<int>(m_InTransit.Keys);
                agents.Sort();
                foreach (int agent in agents)
                {
                    if (followed && agent < sim.Agents.Count && !sim.Agents[agent].Finished)
                    {
                        continue;
                    }

                    m_Arrivals.Add((now, m_Sequence++, m_InTransit[agent]));
                    m_InTransit.Remove(agent);
                }

                if (!followed)
                {
                    m_InTransit.Clear();
                }
            }

            m_Bound = sim;
            m_Locator = sim == null ? null : new LaneLocator(sim.Network);
            if (sim != null)
            {
                sim.TripEnded += OnTripEnded;
            }
        }

        // A truck taken off in a gridlock still delivers: goods never vanish.
        void OnTripEnded(TrafficAgent agent)
        {
            if (m_InTransit.TryGetValue(agent.Id, out long shipment))
            {
                m_InTransit.Remove(agent.Id);
                m_Arrivals.Add((m_Bound.Tick, m_Sequence++, shipment));
            }
        }
    }

    /// <summary>
    /// Commute times for the economy, from the traffic network: walk to the
    /// nearest driving lane, drive the quickest route, walk from the lane to the
    /// door. Without a network, an estimate from the straight-line distance.
    /// Free-flow times for now; congestion comes with live route costs.
    /// </summary>
    public sealed class TrafficTravelTimes : ITravelTimes
    {
        const float WalkSpeed = 1.4f;
        const float AccessMetres = 1000f;

        readonly Func<TrafficSim> m_Sim;
        readonly Dictionary<(int, int), float> m_Cache = new();
        TrafficSim m_Bound;
        LaneLocator m_Locator;

        public TrafficTravelTimes(Func<TrafficSim> sim)
        {
            m_Sim = sim;
        }

        public int CommuteSeconds(MapPoint from, MapPoint to)
        {
            TrafficSim sim = m_Sim();
            if (sim != m_Bound)
            {
                m_Bound = sim;
                m_Locator = sim == null ? null : new LaneLocator(sim.Network);
                m_Cache.Clear();
            }

            if (sim == null)
            {
                return (int)math.ceil(TrafficFreightCarrier.EstimateSeconds(from, to, TransportMode.Road));
            }

            float2 a = new(from.X, from.Z);
            float2 b = new(to.X, to.Z);
            if (!m_Locator.TryNearest(a, TravelMode.Car, AccessMetres, out int fromLane, out float fromAlong, out float fromAway)
                || !m_Locator.TryNearest(b, TravelMode.Car, AccessMetres, out int toLane, out float toAlong, out float toAway))
            {
                return -1;
            }

            // Cached per pair of lanes: within a lane the position changes the time by seconds at most.
            // On the same lane, it decides between a few metres and a drive round the block.
            if (fromLane == toLane || !m_Cache.TryGetValue((fromLane, toLane), out float drive))
            {
                Route route = sim.Pathfinder.Find(TravelMode.Car, AgentProfile.Car.MaxSpeed, fromLane, fromAlong, toLane, toAlong);
                drive = route?.Seconds ?? -1f;
                if (fromLane != toLane)
                {
                    m_Cache[(fromLane, toLane)] = drive;
                }
            }

            return drive < 0f ? -1 : (int)math.ceil(drive + (fromAway + toAway) / WalkSpeed);
        }
    }

    /// <summary>
    /// Where roads leave the map, for the economy's external trade: every road
    /// node within <see cref="EdgeMetres"/> of the map edge is a link to the
    /// outside world (region 0). Capacity is a placeholder until links have
    /// road classes: a two-lane road's daily truck capacity.
    /// </summary>
    public sealed class RoadExternalConnections : IExternalConnections
    {
        public const float EdgeMetres = 40f;

        /// <summary>About 4 000 trucks of 10 t a day each way on a two-lane road.</summary>
        public const long DefaultCapacityKgPerDay = 40_000_000;

        readonly Unity.Entities.World m_World;

        public RoadExternalConnections(Unity.Entities.World world)
        {
            m_World = world;
        }

        public int Version
        {
            get
            {
                if (m_World == null || !m_World.IsCreated)
                {
                    return 0;
                }

                using var query = m_World.EntityManager.CreateEntityQuery(typeof(OpenSkylines.Core.Roads.RoadNetwork));
                int map = OpenSkylines.Core.Terrain.MapSession.Current == null ? 0 : OpenSkylines.Core.Terrain.MapSession.Current.GetHashCode();
                return query.TryGetSingleton(out OpenSkylines.Core.Roads.RoadNetwork network) ? (int)network.Version * 31 + map : map;
            }
        }

        public void GetLinks(List<ExternalLinkView> into)
        {
            if (m_World == null || !m_World.IsCreated)
            {
                return;
            }

            float2 min;
            float2 max;
            var map = OpenSkylines.Core.Terrain.MapSession.Current;
            if (map != null)
            {
                min = map.Definition.Min;
                max = map.Definition.Max;
            }
            else
            {
                min = new float2(-SimConstants.MapHalfSize);
                max = new float2(SimConstants.MapHalfSize);
            }

            using var query = m_World.EntityManager.CreateEntityQuery(typeof(OpenSkylines.Core.Roads.RoadNode));
            using var nodes = query.ToComponentDataArray<OpenSkylines.Core.Roads.RoadNode>(Unity.Collections.Allocator.Temp);
            var points = new List<MapPoint>();
            foreach (OpenSkylines.Core.Roads.RoadNode node in nodes)
            {
                float2 p = node.Position.xz;
                float edge = math.cmin(new float4(p - min, max - p));
                if (edge <= EdgeMetres)
                {
                    points.Add(new MapPoint((int)math.round(p.x), (int)math.round(p.y)));
                }
            }

            // Entity order isn't stable across edits; position order is.
            points.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Z.CompareTo(b.Z));
            for (int i = 0; i < points.Count; i++)
            {
                into.Add(new ExternalLinkView
                {
                    Id = i,
                    Mode = TransportMode.Road,
                    Position = points[i],
                    RegionId = 0,
                    CapacityKgPerDay = DefaultCapacityKgPerDay,
                });
            }
        }
    }
}
