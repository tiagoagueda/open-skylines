using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>What parking has done since the game started (saved with the traffic).</summary>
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
    /// of a private garage or drive. These trips never use buildings' own
    /// bays (<see cref="ParkingPlaceKind.Building"/>, in the supply too):
    /// households' cars do, through <c>People.HouseholdTraffic</c>, which keeps
    /// each car where it was parked.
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

        /// <summary>Farthest a driver low on charge walks from a charger to the door, metres.</summary>
        public const float UrgentChargerWalkMetres = 1000f;

        /// <summary>Time for a recovery truck to reach a car that ran flat and take it away.</summary>
        public static readonly ulong RecoveryTicks = 90UL * 60 * (ulong)SimConstants.TicksPerSecond;

        /// <summary>Stays not in any bay (no bay found, or the rest of an errand after a charger's time limit) use this key.</summary>
        const long NoPlace = long.MinValue;

        sealed class CarTrip
        {
            public long PlaceKey;
            public bool HasBay;
            public float2 Destination;
            public ulong StayTicks;

            /// <summary>Electric cars: the car; whether this leg is a charging stop on the way to <see cref="FinalTo"/>; whether it runs flat before the end.</summary>
            public EvCar Car;
            public bool EnRoute;
            public float2 FinalTo;
            public bool Strands;
        }

        /// <summary>An electric car's stay: plugged in or in an ordinary bay.</summary>
        sealed class EvStay
        {
            public EvCar Car;
            public bool Charging;
            public ChargerKind Kind;
            public long LaneKey;
            public long Watts;
            public bool EnRoute;
            public float2 At;
            public float2 FinalTo;
            public ulong FinalStay;

            /// <summary>Errand time left when the charger's time limit moved the car on.</summary>
            public ulong RemainingTicks;
        }

        readonly Dictionary<int, CarTrip> m_Trips = new Dictionary<int, CarTrip>();
        readonly SortedSet<(ulong tick, long seq, long key, ulong stay)> m_Stays = new SortedSet<(ulong, long, long, ulong)>();
        readonly List<(int agent, bool arrived)> m_Ended = new List<(int, bool)>();
        readonly Dictionary<long, EvStay> m_EvStays = new Dictionary<long, EvStay>();
        readonly SortedSet<(ulong tick, long seq, int car)> m_Recoveries = new SortedSet<(ulong, long, int)>();
        TransportRules m_Rules = TransportRules.Default();
        long m_Sequence;
        TrafficSim m_Sim;
        LaneLocator m_Locator;

        /// <summary>A loaded game's parked cars by place key, until the supply is built on the loaded traffic.</summary>
        List<(long key, int parked)> m_SavedParked;

        public ParkingSupply Supply { get; private set; } = new ParkingSupply();

        /// <summary>The districts' on-street parking rules (issue #183) and what they did; saved by <see cref="ParkingRulesSaveSection"/>.</summary>
        public ParkingZoneSet Zones { get; } = new ParkingZoneSet();

        /// <summary>The district at a map point (0 for none); null when there are no districts. Set by <see cref="TransportSystem"/> from the map's district layer.</summary>
        public System.Func<double, double, byte> DistrictAt { get; set; }

        /// <summary>The rules in force in a district: <see cref="Zones"/>' own under the parking policies in force there (set by <see cref="TransportSystem"/>); null for the district's own alone.</summary>
        public System.Func<byte, ParkingZoneRules> RulesOf { get; set; }

        /// <summary>Gives the supply's places their districts and rules again: after the districts, their land, their rules or the policies changed.</summary>
        public void RefreshZones() => Supply.ApplyZones(DistrictAt, RulesOf ?? Zones.Of);

        /// <summary>Hours of a stay of <paramref name="ticks"/> on the movement clock.</summary>
        public static double Hours(ulong ticks) => ticks / (3600.0 * SimConstants.TicksPerSecond);

        /// <summary>The traffic the supply was built for; car trips go into it.</summary>
        public TrafficSim Traffic => m_Sim;
        public ParkingStats Stats { get; } = new ParkingStats();

        /// <summary>The electric cars: their batteries carry from one trip to the next.</summary>
        public EvFleet Fleet { get; private set; } = new EvFleet();

        /// <summary>Whether a traffic agent is an electric car on a trip through parking (to draw it as one).</summary>
        public bool IsElectric(int agent) => m_Trips.TryGetValue(agent, out CarTrip t) && t.Car != null;

        /// <summary>A car trip through parking, as the vehicle inspect panel shows it (read only).</summary>
        public readonly struct CarTripView
        {
            /// <summary>Whether a bay is booked where it goes; where that is.</summary>
            public readonly bool HasBay;
            public readonly float2 Destination;

            /// <summary>Electric cars: the car (null for a fuel car); a charging stop on the way; runs flat before the end.</summary>
            public readonly EvCar Car;
            public readonly bool ChargingStop;
            public readonly bool Strands;

            public CarTripView(bool hasBay, float2 destination, EvCar car, bool chargingStop, bool strands)
            {
                HasBay = hasBay;
                Destination = destination;
                Car = car;
                ChargingStop = chargingStop;
                Strands = strands;
            }
        }

        /// <summary>The trip of a car agent driving through parking; false for other agents.</summary>
        public bool TryCarTrip(int agent, out CarTripView trip)
        {
            if (m_Trips.TryGetValue(agent, out CarTrip t))
            {
                trip = new CarTripView(t.HasBay, t.Destination, t.Car, t.EnRoute, t.Strands);
                return true;
            }

            trip = default;
            return false;
        }

        /// <summary>Electric cars plugged in at kerb chargers now.</summary>
        public int CarsCharging
        {
            get
            {
                int n = 0;
                foreach (EvStay s in m_EvStays.Values)
                {
                    if (s.Charging) n++;
                }

                return n;
            }
        }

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
        public void Rebuild(TrafficSim sim, IReadOnlyList<(long key, TransportFacility facility)> carParks, TransportRules rules,
            IReadOnlyList<BuildingBays> buildings = null)
        {
            if (m_Sim != null)
            {
                m_Sim.TripEnded -= OnTripEnded;
            }

            bool sameTraffic = sim != null && (sim == m_Sim || sim.Predecessor == m_Sim);
            m_Rules = rules ?? TransportRules.Default();
            ChargingGrid.Live = sim != null;

            // The same traffic (only buildings or car parks changed): the lanes are the same, so is the locator.
            if (sim == null || sim != m_Sim || m_Locator == null)
            {
                m_Locator = sim == null ? null : new LaneLocator(sim.Network);
            }

            m_Sim = sim;
            ParkingSupply old = Supply;
            Supply = Build(sim?.Network, m_Locator, carParks, rules, buildings);
            m_CarParks = carParks;
            RefreshZones();
            RefreshClosures();
            if (m_SavedParked != null && sim != null)
            {
                // A loaded game: the parked cars go back to the places they were saved in.
                foreach ((long key, int parked) in m_SavedParked)
                {
                    ParkingPlace place = Supply.ByKey(key);
                    int kept = 0;
                    while (kept < parked && Supply.Park(place, reserved: false))
                    {
                        kept++;
                    }

                    Stats.Displaced += parked - kept;
                }

                m_SavedParked = null;
            }
            else
            {
                Stats.Displaced += Supply.CarryFrom(old);
            }

            // Cars still driving keep their bays where the bays still are.
            var trips = new List<int>(m_Trips.Keys);
            trips.Sort();
            foreach (int agent in trips)
            {
                CarTrip trip = m_Trips[agent];
                bool alive = sameTraffic && agent < sim.Agents.Count && !sim.Agents[agent].Finished;
                if (!alive)
                {
                    if (trip.Car != null)
                    {
                        Fleet.Release(trip.Car, m_Sim?.Tick ?? 0);
                    }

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

        /// <summary>How far from a building's entrance (the front of its plot) its driveway may meet a road, and its door a sidewalk, metres.</summary>
        public const float BuildingDriveReach = 30f;
        public const float BuildingWalkReach = 40f;

        /// <summary>
        /// The kerbs of a traffic network's parking lanes, in stretches, the car
        /// parks and the buildings' yards and basements (private: see
        /// <see cref="ParkingPlace.Private"/>), with where each is reached.
        /// <paramref name="buildings"/> are added in the order given (persistent id order keeps it the same on every run).
        /// </summary>
        public static ParkingSupply Build(TrafficNetwork network, LaneLocator locator, IReadOnlyList<(long key, TransportFacility facility)> carParks, TransportRules rules,
            IReadOnlyList<BuildingBays> buildings = null)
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
                    reserved.Charger = kerb.Charger;
                    reserved.LaneKey = lane.RoadId;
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

            if (buildings != null)
            {
                foreach (BuildingBays b in buildings)
                {
                    (ParkingPlace yard, ParkingPlace basement) = supply.AddBuilding(b);
                    var entrance = new float2((float)b.EntranceX, (float)b.EntranceZ);
                    if (yard != null)
                    {
                        Locate(yard, locator, entrance, BuildingDriveReach, BuildingWalkReach);
                    }

                    if (basement != null)
                    {
                        Locate(basement, locator, entrance, BuildingDriveReach, BuildingWalkReach);
                    }
                }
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
        /// <para>
        /// An electric car (<paramref name="car"/>, from <see cref="Fleet"/>)
        /// drives on its battery. Low after the trip, it parks at a free,
        /// powered kerb charger near the destination instead of an ordinary bay
        /// (walking up to <see cref="UrgentChargerWalkMetres"/> when under the
        /// reserve); too low for the trip, it stops at a charger on the way and
        /// carries on when charged; with no charger in reach it drives anyway
        /// and runs flat where the battery ends.
        /// </para>
        /// </summary>
        public int AddCarTrip(float2 from, float2 to, ulong departTick, ulong stayTicks, EvCar car = null) =>
            AddCarTrip(from, to, departTick, stayTicks, car, afterCharging: false);

        /// <summary>Stops on the way are at least this far from where a car that has just charged sets off, so it never goes round the same charger.</summary>
        const float NextStopMetres = 500f;

        int AddCarTrip(float2 from, float2 to, ulong departTick, ulong stayTicks, EvCar car, bool afterCharging)
        {
            if (m_Sim == null || !m_Locator.TryNearest(from, TravelMode.Car, MaxRoadMetres, out _, out _, out float startAway))
            {
                if (car != null)
                {
                    Fleet.Release(car, departTick);
                }

                return -1;
            }

            double range = car == null ? double.PositiveInfinity : car.RangeMetres;
            EvNeed need = car == null ? EvNeed.None : EvBattery.Need(car, math.distance(from, to) * EvBattery.DetourFactor);
            int agent;
            bool strands;

            // Too far for the battery: a charger on the way, within reach of where the car is.
            if (need == EvNeed.OutOfRange)
            {
                ParkingPlace stop = Supply.ChargingStop(from.x, from.y, to.x, to.y, range / EvBattery.DetourFactor,
                    p => p.CanCharge && (!afterCharging || math.distance(from, new float2((float)p.X, (float)p.Z)) > NextStopMetres));
                if (stop != null && (agent = AddFrom(from, startAway, stop.DriveLane, stop.DriveDistance, departTick, range, out strands)) >= 0)
                {
                    if (!strands)
                    {
                        Supply.Reserve(stop);
                        Stats.TripsWithBay++;
                    }

                    m_Trips[agent] = new CarTrip
                    {
                        PlaceKey = stop.Key, HasBay = !strands, Destination = new float2((float)stop.X, (float)stop.Z), StayTicks = stayTicks,
                        Car = car, EnRoute = true, FinalTo = to, Strands = strands,
                    };
                    return agent;
                }
            }

            agent = -1;
            strands = false;
            ParkingPlace place = null;
            var tried = new HashSet<long>();

            // Low after the trip: a charger near the destination, further on foot when it is urgent.
            if (need != EvNeed.None)
            {
                float walk = need == EvNeed.TopUp ? MaxWalkMetres : UrgentChargerWalkMetres;
                for (int attempt = 0; attempt < MaxBayAttempts && agent < 0; attempt++)
                {
                    place = Supply.Nearest(to.x, to.y, walk, p => p.CanCharge && !tried.Contains(p.Key));
                    if (place == null)
                    {
                        break;
                    }

                    tried.Add(place.Key);
                    agent = AddFrom(from, startAway, place.DriveLane, place.DriveDistance, departTick, range, out strands);
                }

                if (agent < 0)
                {
                    Fleet.Stats.NoFreeCharger++;
                }
            }

            // The nearest free bay may be on the far side of the road with no way to turn round: try the next ones.
            // These drivers are visitors: a kerb kept for its district's residents, or with a time limit shorter
            // than the stay, is passed over (issue #183).
            double stayHours = Hours(stayTicks);
            bool skippedPermit = false, skippedLimit = false;
            bool Usable(ParkingPlace p)
            {
                if (!p.Reachable || p.Free <= 0 || p.Use != BayUse.General || p.Private || tried.Contains(p.Key))
                {
                    return false;
                }

                if (p.OpenTo(resident: false, stayHours))
                {
                    return true;
                }

                if (p.Zone.Permits == ParkingPermits.ResidentsOnly) skippedPermit = true;
                else skippedLimit = true;
                return false;
            }

            for (int attempt = 0; attempt < MaxBayAttempts && agent < 0; attempt++)
            {
                place = Supply.Nearest(to.x, to.y, MaxWalkMetres, Usable);
                if (place == null)
                {
                    break;
                }

                tried.Add(place.Key);
                agent = AddFrom(from, startAway, place.DriveLane, place.DriveDistance, departTick, range, out strands);
            }

            if (skippedPermit) Zones.Stats.SkippedPermits++;
            if (skippedLimit) Zones.Stats.SkippedTimeLimit++;

            if (agent < 0)
            {
                place = null;
                if (!m_Locator.TryNearest(to, TravelMode.Car, MaxRoadMetres, out int endLane, out float endDist, out _) ||
                    (agent = AddFrom(from, startAway, endLane, endDist, departTick, range, out strands)) < 0)
                {
                    if (car != null)
                    {
                        Fleet.Release(car, departTick);
                    }

                    return -1;
                }
            }

            // A car that will run flat never reaches the bay: it does not hold one.
            if (strands)
            {
                place = null;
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

            m_Trips[agent] = new CarTrip { PlaceKey = place?.Key ?? 0, HasBay = place != null, Destination = to, StayTicks = stayTicks, Car = car, Strands = strands };
            return agent;
        }

        /// <summary>
        /// A car trip from the lanes of the road nearest <paramref name="from"/> (the nearest may lead away into a dead end), or -1.
        /// When the route is longer than <paramref name="maxMetres"/> (an electric car's range), the trip ends where the car runs flat.
        /// </summary>
        int AddFrom(float2 from, float startAway, int endLane, float endDist, ulong departTick, double maxMetres, out bool strands)
        {
            strands = false;
            foreach ((int lane, float along, float _) in m_Locator.Nearby(from, TravelMode.Car, startAway + StartLaneSpread))
            {
                // Ask the pathfinder first, so trips that will not be made do not count as trips without a route.
                Route route = m_Sim.Pathfinder.Find(TravelMode.Car, AgentProfile.Car.MaxSpeed, lane, along, endLane, endDist);
                if (route == null)
                {
                    continue;
                }

                if (maxMetres < RouteMetres(route) && Cut(route, maxMetres, out int flatLane, out float flatAt))
                {
                    int stranded = m_Sim.AddTrip(TravelMode.Car, lane, along, flatLane, flatAt, departTick);
                    if (stranded >= 0)
                    {
                        strands = true;
                        return stranded;
                    }
                }

                return m_Sim.AddTrip(TravelMode.Car, lane, along, endLane, endDist, departTick);
            }

            return -1;
        }

        /// <summary>Metres a route drives, from where it starts on its first step to where it ends on its last.</summary>
        public double RouteMetres(Route route)
        {
            if (route == null || route.Steps.Count == 0)
            {
                return 0;
            }

            double metres = 0;
            foreach (RouteStep step in route.Steps)
            {
                metres += m_Sim.Network.LengthOf(step.Traversable);
            }

            RouteStep last = route.Steps[route.Steps.Count - 1];
            return math.max(0.0, metres - route.StartOffset - (m_Sim.Network.LengthOf(last.Traversable) - route.EndOffset));
        }

        /// <summary>The lane and metres along it where a route has driven <paramref name="metres"/>, at the end of a lane if that falls in a junction.</summary>
        bool Cut(Route route, double metres, out int lane, out float along)
        {
            TrafficNetwork network = m_Sim.Network;
            double left = metres + route.StartOffset;
            int lastLane = -1;
            for (int i = 0; i < route.Steps.Count; i++)
            {
                int t = route.Steps[i].Traversable;
                bool isLane = !network.IsTurnTraversable(t);
                double length = i == route.Steps.Count - 1 ? route.EndOffset : network.LengthOf(t);
                if (left <= length)
                {
                    if (isLane)
                    {
                        lane = t;
                        along = (float)math.max(0.0, left);
                        return true;
                    }

                    if (lastLane >= 0)
                    {
                        lane = lastLane;
                        along = math.max(0f, network.LengthOf(lastLane) - 0.5f);
                        return true;
                    }

                    break;
                }

                if (isLane)
                {
                    lastLane = t;
                }

                left -= length;
            }

            lane = -1;
            along = 0;
            return false;
        }

        void OnTripEnded(TrafficAgent agent)
        {
            if (m_Trips.ContainsKey(agent.Id))
            {
                m_Ended.Add((agent.Id, agent.Arrived));
            }
        }

        /// <summary>After the traffic step: parks the cars that arrived, sends their drivers on foot, and lets cars whose stay is over leave.</summary>
        /// <summary>The car parks the supply was last built with, for their closures.</summary>
        IReadOnlyList<(long key, TransportFacility facility)> m_CarParks;

        /// <summary>How long a car stuck in a closed car park waits before it tries to leave again (an hour of movement).</summary>
        public static readonly ulong StuckTicks = 3600UL * (ulong)SimConstants.TicksPerSecond;

        /// <summary>
        /// Closes the underground car parks standing flooded and opens those
        /// pumped dry (issue #572, <see cref="Underground.UndergroundMitigation.CarParkFlooded"/>):
        /// a closed one takes no cars, and those in it stay until it opens.
        /// </summary>
        public void RefreshClosures()
        {
            if (m_CarParks == null)
            {
                return;
            }

            foreach ((long key, TransportFacility f) in m_CarParks)
            {
                ParkingPlace place = Supply.ByKey(key);
                if (place != null && place.Kind == ParkingPlaceKind.CarPark)
                {
                    place.Closed = Underground.UndergroundMitigation.CarParkFlooded(f);
                }
            }
        }

        public void Update(ulong tick)
        {
            if (m_Sim == null)
            {
                return;
            }

            // Every tick, so a machine that has just loaded the game agrees with the others at once.
            RefreshClosures();

            foreach ((int agent, bool arrived) in m_Ended)
            {
                CarTrip trip = m_Trips[agent];
                m_Trips.Remove(agent);
                ParkingPlace place = trip.HasBay ? Supply.ByKey(trip.PlaceKey) : null;
                if (!arrived)
                {
                    Supply.Unreserve(place);
                    if (trip.Car != null)
                    {
                        Fleet.Release(trip.Car, tick);
                    }

                    continue;
                }

                EvCar car = trip.Car;
                if (car != null)
                {
                    EvBattery.Drive(car, RouteMetres(m_Sim.Agents[agent].Route));
                    if (trip.Strands)
                    {
                        // Flat at the roadside: the recovery truck takes it to a charger.
                        Fleet.Stats.Stranded++;
                        car.ChargeWh = 0;
                        car.State = EvState.Stranded;
                        m_Recoveries.Add((tick + RecoveryTicks, m_Sequence++, car.Id));
                        continue;
                    }
                }

                if (!trip.HasBay || !Supply.Park(place, reserved: true))
                {
                    if (trip.HasBay)
                    {
                        Stats.BayLost++;
                    }

                    if (car != null)
                    {
                        // Left at the roadside for the errand, or on its way on if it was only stopping to charge.
                        AddEvStay(tick, NoPlace, trip.EnRoute ? 0 : trip.StayTicks, new EvStay
                        {
                            Car = car, EnRoute = trip.EnRoute, At = trip.Destination, FinalTo = trip.FinalTo, FinalStay = trip.StayTicks,
                        });
                    }

                    continue;
                }

                Stats.Parked++;
                ulong stay = trip.StayTicks;
                if (car != null)
                {
                    var ev = new EvStay { Car = car, EnRoute = trip.EnRoute, At = trip.Destination, FinalTo = trip.FinalTo, FinalStay = trip.StayTicks };
                    if (place.Use == BayUse.EvCharging && ChargingGrid.IsPowered(place.LaneKey))
                    {
                        long errand = (long)(trip.StayTicks / (ulong)SimConstants.TicksPerSecond);
                        stay = (ulong)EvBattery.DwellSeconds(car, place.Charger, errand, trip.EnRoute) * (ulong)SimConstants.TicksPerSecond;
                        ev.Charging = true;
                        ev.Kind = place.Charger;
                        ev.LaneKey = place.LaneKey;
                        ev.Watts = EvBattery.DrawWatts(place.Charger);
                        ev.RemainingTicks = trip.EnRoute || stay >= trip.StayTicks ? 0 : trip.StayTicks - stay;
                        car.State = EvState.Charging;
                        ChargingGrid.Plug(ev.LaneKey, ev.Watts);
                        if (trip.EnRoute)
                        {
                            Fleet.Stats.ChargingStops++;
                        }
                        else
                        {
                            Fleet.Stats.DestinationCharges++;
                        }
                    }
                    else
                    {
                        car.State = EvState.Parked;
                        stay = trip.EnRoute ? 0 : stay;
                    }

                    AddEvStay(tick, place.Key, stay, ev);
                }
                else
                {
                    m_Stays.Add((tick + stay, m_Sequence++, place.Key, stay));
                }

                if (!trip.EnRoute)
                {
                    WalkToDoor(place, trip.Destination, tick + (ulong)(place.Kind == ParkingPlaceKind.Kerb ? KerbParkTicks : CarParkParkTicks));
                }
            }

            m_Ended.Clear();

            while (m_Stays.Count > 0 && m_Stays.Min.tick <= tick)
            {
                (ulong _, long seq, long key, ulong stay) = m_Stays.Min;
                m_Stays.Remove(m_Stays.Min);
                ParkingPlace place = key == NoPlace ? null : Supply.ByKey(key);
                if (place != null && place.Closed)
                {
                    // Under water (issue #572): the car cannot be driven out until the car park is pumped dry.
                    m_Stays.Add((tick + StuckTicks, seq, key, stay));
                    continue;
                }

                bool left = Supply.Leave(place);
                if (m_EvStays.TryGetValue(seq, out EvStay ev))
                {
                    m_EvStays.Remove(seq);
                    EndEvStay(ev, stay, tick);
                }

                if (!left)
                {
                    continue;
                }

                Stats.Left++;

                // Charging bays charge for the energy, not the time; a zoned kerb charges its district's price (issue #183).
                long cents = place.Municipal && place.Use != BayUse.EvCharging ? place.HourlyFee(resident: false) * (long)stay / (3600L * SimConstants.TicksPerSecond) : 0;
                if (cents > 0)
                {
                    Stats.FeesCents += cents;
                    EconomySession.Current?.Budget?.Receive("fee:parking", cents);
                }
            }

            while (m_Recoveries.Count > 0 && m_Recoveries.Min.tick <= tick)
            {
                (ulong _, long _, int id) = m_Recoveries.Min;
                m_Recoveries.Remove(m_Recoveries.Min);
                if (Fleet[id] is EvCar car && car.State == EvState.Stranded)
                {
                    Fleet.Recover(car, tick);
                }
            }
        }

        void AddEvStay(ulong tick, long key, ulong stay, EvStay ev)
        {
            long seq = m_Sequence++;
            m_EvStays[seq] = ev;
            m_Stays.Add((tick + stay, seq, key, stay));
        }

        /// <summary>An electric car's stay is over: the energy it took and the fee, then on with its trip, the rest of its errand, or home.</summary>
        void EndEvStay(EvStay ev, ulong stayTicks, ulong tick)
        {
            EvCar car = ev.Car;
            long seconds = (long)(stayTicks / (ulong)SimConstants.TicksPerSecond);
            if (ev.Charging)
            {
                ChargingGrid.Unplug(ev.LaneKey, ev.Watts);

                // A charger whose power was cut while the car stood there gave nothing.
                if (ChargingGrid.IsPowered(ev.LaneKey))
                {
                    int target = ev.EnRoute && (ev.Kind == ChargerKind.DcFast || ev.Kind == ChargerKind.DcHigh) ? EvBattery.FastChargeTargetPermille : 1000;
                    long wh = EvBattery.Charge(car.ChargeWh, car.CapacityWh, ev.Kind, seconds, target);
                    car.ChargeWh += wh;
                    Fleet.Stats.PublicWh += wh;
                    long cents = EvBattery.FeeCents(wh, ev.Kind, m_Rules);
                    if (cents > 0)
                    {
                        Fleet.Stats.FeesCents += cents;
                        EconomySession.Current?.Budget?.Receive("fee:charging", cents);
                    }
                }
            }
            else if (!ev.EnRoute)
            {
                Fleet.ChargeAtWork(car, seconds);
            }

            if (ev.EnRoute)
            {
                car.State = EvState.Driving;
                AddCarTrip(ev.At, ev.FinalTo, tick, ev.FinalStay, car, afterCharging: true);
            }
            else if (ev.RemainingTicks > 0)
            {
                // Moved off the charger at its time limit; parked on for the rest of the errand.
                car.State = EvState.Parked;
                AddEvStay(tick, NoPlace, ev.RemainingTicks, new EvStay { Car = car, At = ev.At });
            }
            else
            {
                Fleet.Release(car, tick);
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

        // ---------------------------------------------------------------- saved games

        /// <summary>
        /// Writes the cars for a save (see <see cref="Traffic.TrafficSaveSection"/>): the electric
        /// fleet and every battery's charge, the car trips on their way to a bay, the stays of
        /// parked cars, the cars waiting for the recovery truck and how many cars stand in each
        /// place, in a fixed order. Held bays are not written: the trips hold them again.
        /// </summary>
        internal void WriteState(System.IO.BinaryWriter w)
        {
            w.Write(Stats.TripsWithBay);
            w.Write(Stats.NoBayFound);
            w.Write(Stats.Parked);
            w.Write(Stats.BayLost);
            w.Write(Stats.Left);
            w.Write(Stats.Displaced);
            w.Write(Stats.WalksStarted);
            w.Write(Stats.FeesCents);
            w.Write(m_Sequence);

            IReadOnlyList<(long capacityWh, int whPerKm)> models = Fleet.Models;
            w.Write(models.Count);
            foreach ((long capacityWh, int whPerKm) m in models)
            {
                w.Write(m.capacityWh);
                w.Write(m.whPerKm);
            }

            EvStats ev = Fleet.Stats;
            w.Write(ev.Trips);
            w.Write(ev.DestinationCharges);
            w.Write(ev.ChargingStops);
            w.Write(ev.NoFreeCharger);
            w.Write(ev.Stranded);
            w.Write(ev.PublicWh);
            w.Write(ev.HomeWh);
            w.Write(ev.WorkWh);
            w.Write(ev.ElsewhereWh);
            w.Write(ev.FeesCents);
            w.Write(Fleet.Cars.Count);
            foreach (EvCar car in Fleet.Cars)
            {
                w.Write(car.CapacityWh);
                w.Write(car.WhPerKm);
                w.Write(car.ChargeWh);
                w.Write(car.HomeCharger);
                w.Write(car.WorkCharger);
                w.Write((byte)car.State);
                w.Write(car.IdleSince);
                w.Write(car.Trips);
                w.Write(car.MetresDriven);
            }

            var agents = new List<int>(m_Trips.Keys);
            agents.Sort();
            w.Write(agents.Count);
            foreach (int agent in agents)
            {
                CarTrip t = m_Trips[agent];
                w.Write(agent);
                w.Write(t.PlaceKey);
                w.Write(t.HasBay);
                w.Write(t.Destination.x);
                w.Write(t.Destination.y);
                w.Write(t.StayTicks);
                w.Write(t.Car?.Id ?? -1);
                w.Write(t.EnRoute);
                w.Write(t.FinalTo.x);
                w.Write(t.FinalTo.y);
                w.Write(t.Strands);
            }

            w.Write(m_Stays.Count);
            foreach ((ulong tick, long seq, long key, ulong stay) s in m_Stays)
            {
                w.Write(s.tick);
                w.Write(s.seq);
                w.Write(s.key);
                w.Write(s.stay);
            }

            var seqs = new List<long>(m_EvStays.Keys);
            seqs.Sort();
            w.Write(seqs.Count);
            foreach (long seq in seqs)
            {
                EvStay s = m_EvStays[seq];
                w.Write(seq);
                w.Write(s.Car.Id);
                w.Write(s.Charging);
                w.Write((int)s.Kind);
                w.Write(s.LaneKey);
                w.Write(s.Watts);
                w.Write(s.EnRoute);
                w.Write(s.At.x);
                w.Write(s.At.y);
                w.Write(s.FinalTo.x);
                w.Write(s.FinalTo.y);
                w.Write(s.FinalStay);
                w.Write(s.RemainingTicks);
            }

            w.Write(m_Recoveries.Count);
            foreach ((ulong tick, long seq, int car) rec in m_Recoveries)
            {
                w.Write(rec.tick);
                w.Write(rec.seq);
                w.Write(rec.car);
            }

            var parked = m_SavedParked;
            if (parked == null)
            {
                parked = new List<(long key, int parked)>();
                foreach (ParkingPlace p in Supply.Places)
                {
                    if (p.Parked > 0) parked.Add((p.Key, p.Parked));
                }

                parked.Sort((a, b) => a.key.CompareTo(b.key));
            }

            w.Write(parked.Count);
            foreach ((long key, int count) in parked)
            {
                w.Write(key);
                w.Write(count);
            }
        }

        /// <summary>
        /// Reads what <see cref="WriteState"/> wrote. The cars go back into their places when the
        /// supply is next built (<see cref="Rebuild"/>, on the loaded traffic); trips whose car
        /// the traffic no longer has end there, as after a road edit.
        /// </summary>
        internal void ReadState(System.IO.BinaryReader r)
        {
            m_Trips.Clear();
            m_Stays.Clear();
            m_Ended.Clear();
            m_EvStays.Clear();
            m_Recoveries.Clear();

            Stats.TripsWithBay = r.ReadInt32();
            Stats.NoBayFound = r.ReadInt32();
            Stats.Parked = r.ReadInt32();
            Stats.BayLost = r.ReadInt32();
            Stats.Left = r.ReadInt32();
            Stats.Displaced = r.ReadInt32();
            Stats.WalksStarted = r.ReadInt32();
            Stats.FeesCents = r.ReadInt64();
            m_Sequence = r.ReadInt64();

            Fleet = new EvFleet();
            int modelCount = r.ReadInt32();
            var models = new List<(long, int)>();
            for (int i = 0; i < modelCount; i++)
            {
                long capacity = r.ReadInt64();
                models.Add((capacity, r.ReadInt32()));
            }

            Fleet.SetModels(models);
            EvStats ev = Fleet.Stats;
            ev.Trips = r.ReadInt32();
            ev.DestinationCharges = r.ReadInt32();
            ev.ChargingStops = r.ReadInt32();
            ev.NoFreeCharger = r.ReadInt32();
            ev.Stranded = r.ReadInt32();
            ev.PublicWh = r.ReadInt64();
            ev.HomeWh = r.ReadInt64();
            ev.WorkWh = r.ReadInt64();
            ev.ElsewhereWh = r.ReadInt64();
            ev.FeesCents = r.ReadInt64();
            int cars = r.ReadInt32();
            TransportRules defaults = TransportRules.Default();
            for (int i = 0; i < cars; i++)
            {
                // A car of the fleet (its id is its place), with the saved battery and state.
                EvCar car = Fleet.Add(defaults);
                car.CapacityWh = r.ReadInt64();
                car.WhPerKm = r.ReadInt32();
                car.ChargeWh = r.ReadInt64();
                car.HomeCharger = r.ReadBoolean();
                car.WorkCharger = r.ReadBoolean();
                car.State = (EvState)r.ReadByte();
                car.IdleSince = r.ReadUInt64();
                car.Trips = r.ReadInt32();
                car.MetresDriven = r.ReadInt64();
            }

            int trips = r.ReadInt32();
            for (int i = 0; i < trips; i++)
            {
                int agent = r.ReadInt32();
                var t = new CarTrip { PlaceKey = r.ReadInt64(), HasBay = r.ReadBoolean() };
                float x = r.ReadSingle();
                t.Destination = new float2(x, r.ReadSingle());
                t.StayTicks = r.ReadUInt64();
                t.Car = Fleet[r.ReadInt32()];
                t.EnRoute = r.ReadBoolean();
                x = r.ReadSingle();
                t.FinalTo = new float2(x, r.ReadSingle());
                t.Strands = r.ReadBoolean();
                m_Trips[agent] = t;
            }

            int stays = r.ReadInt32();
            for (int i = 0; i < stays; i++)
            {
                m_Stays.Add((r.ReadUInt64(), r.ReadInt64(), r.ReadInt64(), r.ReadUInt64()));
            }

            // Cars on charge are plugged in again.
            ChargingGrid.ClearLoad();
            int evStays = r.ReadInt32();
            for (int i = 0; i < evStays; i++)
            {
                long seq = r.ReadInt64();
                var s = new EvStay
                {
                    Car = Fleet[r.ReadInt32()],
                    Charging = r.ReadBoolean(),
                    Kind = (ChargerKind)r.ReadInt32(),
                    LaneKey = r.ReadInt64(),
                    Watts = r.ReadInt64(),
                    EnRoute = r.ReadBoolean(),
                };
                float x = r.ReadSingle();
                s.At = new float2(x, r.ReadSingle());
                x = r.ReadSingle();
                s.FinalTo = new float2(x, r.ReadSingle());
                s.FinalStay = r.ReadUInt64();
                s.RemainingTicks = r.ReadUInt64();
                m_EvStays[seq] = s;
                if (s.Charging)
                {
                    ChargingGrid.Plug(s.LaneKey, s.Watts);
                }
            }

            int recoveries = r.ReadInt32();
            for (int i = 0; i < recoveries; i++)
            {
                m_Recoveries.Add((r.ReadUInt64(), r.ReadInt64(), r.ReadInt32()));
            }

            int places = global::OpenSkylines.Core.Saving.BoundedRead.Count(r, 12, what: "the parked cars");
            m_SavedParked = new List<(long key, int parked)>(places);
            for (int i = 0; i < places; i++)
            {
                long key = r.ReadInt64();
                m_SavedParked.Add((key, r.ReadInt32()));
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
            m_EvStays.Clear();
            m_Recoveries.Clear();
            Fleet = new EvFleet();
            ChargingGrid.Clear();
            Supply = new ParkingSupply();
        }
    }
}
