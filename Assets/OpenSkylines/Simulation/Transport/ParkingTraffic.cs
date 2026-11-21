using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>What parking has done since the game started (not saved yet, like traffic).</summary>
    public sealed class ParkingStats
    {
        /// <summary>Car trips that held a bay before they left.</summary>
        public int TripsWithBay;

        /// <summary>Car trips that found no free bay within walking distance of where they were going.</summary>
        public int NoBayFound;

        /// <summary>Cars that arrived and parked.</summary>
        public int Parked;

        /// <summary>Cars that arrived to find their bay gone (the road or car park changed while they drove).</summary>
        public int BayLost;

        /// <summary>Cars that left their bay after their stay.</summary>
        public int Left;

        /// <summary>Parked cars whose bay was removed (a road or car park edit).</summary>
        public int Displaced;

        /// <summary>Walks from the bay to the door that set off.</summary>
        public int WalksStarted;

        /// <summary>Parking charges paid to the municipality, cents.</summary>
        public long FeesCents;
    }

    /// <summary>
    /// Car trips through the parking supply. A car trip holds the nearest free
    /// bay within <see cref="MaxWalkMetres"/> of where it goes (on the kerb or
    /// in a car park), drives to it, parks, and the driver walks the rest of
    /// the way; the car stays for its stay, then leaves (and pays, in a
    /// municipal car park or on a charged kerb). Without a free bay the car
    /// drives to the nearest road, as before parking existed, and is counted.
    /// Trips leave from the road nearest where they start: the car comes out
    /// of a private garage or drive, until households keep their own cars.
    ///
    /// Owned by <see cref="TransportSystem"/>, rebuilt with the traffic network
    /// and with car parks; parked cars and held bays carry across. Events from
    /// the traffic engine are queued and handled after its step, in order,
    /// so runs replay the same.
    /// </summary>
    public sealed class ParkingTraffic
    {
        /// <summary>Farthest a driver walks from the bay to the door, metres (about five minutes).</summary>
        public const float MaxWalkMetres = 400f;

        /// <summary>Free bays tried, nearest first, before a car gives up on parking.</summary>
        const int MaxBayAttempts = 8;

        /// <summary>Kerb stretch numbers from here on are a lane's reserved bays, one per <see cref="BayUse"/>.</summary>
        const int ReservedChunk = 0xF00;

        /// <summary>Start lanes this much further than the nearest are tried too (the far side of a wide road).</summary>
        const float StartLaneSpread = 15f;

        /// <summary>How far a trip end may be from a road, metres.</summary>
        public const float MaxRoadMetres = 1000f;

        /// <summary>Time from arriving to setting off on foot: parallel parking, or finding a bay and the stairs.</summary>
        public static readonly int KerbParkTicks = 30 * SimConstants.TicksPerSecond;
        public static readonly int CarParkParkTicks = 90 * SimConstants.TicksPerSecond;

        sealed class CarTrip
        {
            public long PlaceKey;
            public bool HasBay;
            public float2 Destination;
            public ulong StayTicks;
        }

        readonly Dictionary<int, CarTrip> m_Trips = new Dictionary<int, CarTrip>();
        readonly SortedSet<(ulong tick, long seq, long key, ulong stay)> m_Stays = new SortedSet<(ulong, long, long, ulong)>();
        readonly List<(int agent, bool arrived)> m_Ended = new List<(int, bool)>();
        long m_Sequence;
        TrafficSim m_Sim;
        LaneLocator m_Locator;

        public ParkingSupply Supply { get; private set; } = new ParkingSupply();

        /// <summary>The traffic the supply was built for; car trips go into it.</summary>
        public TrafficSim Traffic => m_Sim;
        public ParkingStats Stats { get; } = new ParkingStats();

        /// <summary>Cars on their way to a bay.</summary>
        public int CarsHeadingToBays
        {
            get
            {
                int n = 0;
                foreach (CarTrip t in m_Trips.Values)
                {
                    if (t.HasBay) n++;
                }

                return n;
            }
        }

        /// <summary>
        /// Builds the supply for a traffic network and the car parks in it, and
        /// takes over the parked cars and the cars on their way from the last
        /// one. <paramref name="sim"/> may be a rebuild of the last traffic
        /// (agents keep their ids) or new traffic altogether.
        /// </summary>
        public void Rebuild(TrafficSim sim, IReadOnlyList<(long key, TransportFacility facility)> carParks, TransportRules rules)
        {
            if (m_Sim != null)
            {
                m_Sim.TripEnded -= OnTripEnded;
            }

            bool sameTraffic = sim != null && (sim == m_Sim || sim.Predecessor == m_Sim);
            m_Sim = sim;
            m_Locator = sim == null ? null : new LaneLocator(sim.Network);
            ParkingSupply old = Supply;
            Supply = Build(sim?.Network, m_Locator, carParks, rules);
            Stats.Displaced += Supply.CarryFrom(old);

            // Cars still driving keep their bays where the bays still are.
            var trips = new List<int>(m_Trips.Keys);
            trips.Sort();
            foreach (int agent in trips)
            {
                CarTrip trip = m_Trips[agent];
                bool alive = sameTraffic && agent < sim.Agents.Count && !sim.Agents[agent].Finished;
                if (!alive)
                {
                    m_Trips.Remove(agent);
                    continue;
                }

                if (trip.HasBay && !Supply.Rereserve(trip.PlaceKey))
                {
                    trip.HasBay = false;
                }
            }

            m_Ended.Clear();
            if (sim != null)
            {
                sim.TripEnded += OnTripEnded;
            }
        }

        /// <summary>The kerbs of a traffic network's parking lanes, in stretches, and the car parks, with where each is reached.</summary>
        public static ParkingSupply Build(TrafficNetwork network, LaneLocator locator, IReadOnlyList<(long key, TransportFacility facility)> carParks, TransportRules rules)
        {
            var supply = new ParkingSupply();
            if (network == null)
            {
                return supply;
            }

            foreach (Lane lane in network.Lanes)
            {
                if (lane.Kind != LaneKind.Parking)
                {
                    continue;
                }

                // Reserved bays (disabled, charging, loading, taxis, police,
                // ambulances) come first along the kerb, general bays after.
                KerbParking kerb = lane.Kerb;
                int[] split = kerb.Split(lane.Length);
                float angle = kerb.Layout == ParkingLayout.Angled ? 45f : kerb.Layout == ParkingLayout.Perpendicular ? 90f : 0f;
                float start = 0f;
                foreach (BayUse use in KerbParking.Reserved)
                {
                    int bays = split[(int)use];
                    if (bays == 0)
                    {
                        continue;
                    }

                    float length = kerb.BayLength(use);
                    float3 spot = lane.Path.PointAt(math.min(start + bays * length * 0.5f, lane.Length));
                    ParkingPlace reserved = supply.Add(ParkingPlaceKind.Kerb, ParkingSupply.KerbKey(lane.RoadId, ReservedChunk + (int)use), spot.x, spot.z, bays);
                    reserved.Use = use;
                    reserved.Municipal = true;
                    reserved.KerbLane = lane.Id;
                    reserved.KerbStart = start;
                    reserved.BayMetres = length;
                    reserved.BayAngle = angle;
                    Locate(reserved, locator, spot.xz, 15f, 15f);
                    start += bays * length;
                }

                float bay = kerb.BayLength(BayUse.General);
                int spaces = split[(int)BayUse.General];
                int chunks = (spaces + ParkingSupply.KerbChunkSpaces - 1) / ParkingSupply.KerbChunkSpaces;
                for (int c = 0; c < chunks; c++)
                {
                    int first = c * ParkingSupply.KerbChunkSpaces;
                    int count = math.min(ParkingSupply.KerbChunkSpaces, spaces - first);
                    float middle = start + (first + count * 0.5f) * bay;
                    float3 at = lane.Path.PointAt(math.min(middle, lane.Length));
                    ParkingPlace place = supply.Add(ParkingPlaceKind.Kerb, ParkingSupply.KerbKey(lane.RoadId, c), at.x, at.z, count);
                    place.Municipal = true;
                    place.FeePerHourCents = rules.StreetParkingFeePerHourCents;
                    place.KerbLane = lane.Id;
                    place.KerbStart = start + first * bay;
                    place.BayMetres = bay;
                    place.BayAngle = angle;
                    Locate(place, locator, at.xz, 15f, 15f);
                }
            }

            foreach ((long key, TransportFacility f) in carParks)
            {
                TransportFacilityType type = TransportCatalog.Type(f.Type.ToString());
                if (type == null || !type.IsParking)
                {
                    continue;
                }

                float2 entrance = f.Entrance(type);
                ParkingPlace place = supply.Add(ParkingPlaceKind.CarPark, key, entrance.x, entrance.y, type.Spaces(f.Levels));
                place.Municipal = rules.ParkingOwner == TransportOwner.Municipal;
                place.FeePerHourCents = rules.ParkingFeePerHourCents;
                Locate(place, locator, entrance, TransportEditor.EntranceReach, 60f);
            }

            return supply;
        }

        static void Locate(ParkingPlace place, LaneLocator locator, float2 at, float driveReach, float walkReach)
        {
            if (locator.TryNearest(at, TravelMode.Car, driveReach, out int lane, out float along, out _))
            {
                place.DriveLane = lane;
                place.DriveDistance = along;
            }

            if (locator.TryNearest(at, TravelMode.Walk, walkReach, out lane, out along, out _))
            {
                place.WalkLane = lane;
                place.WalkDistance = along;
            }
        }

        /// <summary>
        /// Adds a car trip from one point of the map to another, leaving at
        /// <paramref name="departTick"/>; the car stays <paramref name="stayTicks"/>
        /// where it parks. Returns the agent id, or -1 when there is no road or route.
        /// </summary>
        public int AddCarTrip(float2 from, float2 to, ulong departTick, ulong stayTicks)
        {
            if (m_Sim == null || !m_Locator.TryNearest(from, TravelMode.Car, MaxRoadMetres, out _, out _, out float startAway))
            {
                return -1;
            }

            // The nearest free bay may be on the far side of the road with no way to turn round: try the next ones.
            int agent = -1;
            ParkingPlace place = null;
            var tried = new HashSet<long>();
            for (int attempt = 0; attempt < MaxBayAttempts && agent < 0; attempt++)
            {
                place = Supply.Nearest(to.x, to.y, MaxWalkMetres, p => p.Reachable && p.Free > 0 && !tried.Contains(p.Key));
                if (place == null)
                {
                    break;
                }

                tried.Add(place.Key);
                agent = AddFrom(from, startAway, place.DriveLane, place.DriveDistance, departTick);
            }

            if (agent < 0)
            {
                place = null;
                if (!m_Locator.TryNearest(to, TravelMode.Car, MaxRoadMetres, out int endLane, out float endDist, out _) ||
                    (agent = AddFrom(from, startAway, endLane, endDist, departTick)) < 0)
                {
                    return -1;
                }
            }

            if (place != null)
            {
                Supply.Reserve(place);
                Stats.TripsWithBay++;
            }
            else
            {
                Stats.NoBayFound++;
            }

            m_Trips[agent] = new CarTrip { PlaceKey = place?.Key ?? 0, HasBay = place != null, Destination = to, StayTicks = stayTicks };
            return agent;
        }

        /// <summary>A car trip from the lanes of the road nearest <paramref name="from"/> (the nearest may lead away into a dead end), or -1.</summary>
        int AddFrom(float2 from, float startAway, int endLane, float endDist, ulong departTick)
        {
            foreach ((int lane, float along, float _) in m_Locator.Nearby(from, TravelMode.Car, startAway + StartLaneSpread))
            {
                // Ask the pathfinder first, so trips that will not be made do not count as trips without a route.
                if (m_Sim.Pathfinder.Find(TravelMode.Car, AgentProfile.Car.MaxSpeed, lane, along, endLane, endDist) != null)
                {
                    return m_Sim.AddTrip(TravelMode.Car, lane, along, endLane, endDist, departTick);
                }
            }

            return -1;
        }

        void OnTripEnded(TrafficAgent agent)
        {
            if (m_Trips.ContainsKey(agent.Id))
            {
                m_Ended.Add((agent.Id, agent.Arrived));
            }
        }

        /// <summary>After the traffic step: parks the cars that arrived, sends their drivers on foot, and lets cars whose stay is over leave.</summary>
        public void Update(ulong tick)
        {
            if (m_Sim == null)
            {
                return;
            }

            foreach ((int agent, bool arrived) in m_Ended)
            {
                CarTrip trip = m_Trips[agent];
                m_Trips.Remove(agent);
                ParkingPlace place = trip.HasBay ? Supply.ByKey(trip.PlaceKey) : null;
                if (!arrived)
                {
                    Supply.Unreserve(place);
                    continue;
                }

                if (!trip.HasBay)
                {
                    continue;
                }

                if (!Supply.Park(place, reserved: true))
                {
                    Stats.BayLost++;
                    continue;
                }

                Stats.Parked++;
                m_Stays.Add((tick + trip.StayTicks, m_Sequence++, place.Key, trip.StayTicks));
                WalkToDoor(place, trip.Destination, tick + (ulong)(place.Kind == ParkingPlaceKind.Kerb ? KerbParkTicks : CarParkParkTicks));
            }

            m_Ended.Clear();

            while (m_Stays.Count > 0 && m_Stays.Min.tick <= tick)
            {
                (ulong _, long _, long key, ulong stay) = m_Stays.Min;
                m_Stays.Remove(m_Stays.Min);
                ParkingPlace place = Supply.ByKey(key);
                if (!Supply.Leave(place))
                {
                    continue;
                }

                Stats.Left++;
                long cents = place.Municipal ? place.FeePerHourCents * (long)stay / (3600L * SimConstants.TicksPerSecond) : 0;
                if (cents > 0)
                {
                    Stats.FeesCents += cents;
                    EconomySession.Current?.Budget?.Receive("fee:parking", cents);
                }
            }
        }

        void WalkToDoor(ParkingPlace place, float2 door, ulong departTick)
        {
            if (place.WalkLane < 0 || !m_Locator.TryNearest(door, TravelMode.Walk, MaxWalkMetres, out int lane, out float along, out _))
            {
                return;
            }

            if (m_Sim.AddTrip(TravelMode.Walk, place.WalkLane, place.WalkDistance, lane, along, departTick) >= 0)
            {
                Stats.WalksStarted++;
            }
        }

        /// <summary>Forgets every car, parked or driving (a new game).</summary>
        public void Clear()
        {
            if (m_Sim != null)
            {
                m_Sim.TripEnded -= OnTripEnded;
            }

            m_Sim = null;
            m_Locator = null;
            m_Trips.Clear();
            m_Stays.Clear();
            m_Ended.Clear();
            Supply = new ParkingSupply();
        }
    }
}
