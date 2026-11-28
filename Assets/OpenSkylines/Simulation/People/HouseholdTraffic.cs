using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using Unity.Mathematics;
using AgentMode = OpenSkylines.Core.Traffic.TravelMode;
using PeopleMode = OpenSkylines.Core.People.TravelMode;

namespace OpenSkylines.Simulation.People
{
    /// <summary>What household trips in traffic have done since the game started (saved with them).</summary>
    public sealed class HouseholdTrafficStats
    {
        /// <summary>Trips that went into traffic as agents, by people's <see cref="PeopleMode"/> (Walk, Bike, Car).</summary>
        public readonly int[] Sent = new int[5];

        /// <summary>Trips that ended in traffic: arrived, and taken off for good (stuck, gave up after gridlocks).</summary>
        public int Arrived;
        public int GaveUp;

        /// <summary>Trips on foot that arrived (counted in <see cref="Arrived"/> too), for the statistics' trips by mode (#590).</summary>
        public int WalksArrived;

        /// <summary>Trips left to the stand-in: no lane near either end, or no route.</summary>
        public int NoRoad;
        public int NoRoute;

        /// <summary>Car trips whose household had no car free (all on the road already): they walked, or went by the stand-in's public transport.</summary>
        public int NoFreeCar;

        /// <summary>Trips on the road when the roads changed under them so that their way went, settled by an estimate.</summary>
        public int Estimated;

        /// <summary>Tolls the sampled trips stand for beyond the one car on the road, cents (booked to the budget).</summary>
        public long SampledTollCents;

        /// <summary>Car trips that parked in a building's own bays (yard or basement), and in public ones (kerb or car park).</summary>
        public int ParkedInBuildings;
        public int ParkedPublic;

        /// <summary>
        /// Car trips that set off with no free bay at or near where they went: they
        /// drive to the road by the door and cruise for a space from there (issue #173).
        /// </summary>
        public int NoBay;

        /// <summary>Car trips that cruised for a space (reached the door with no bay), and of those, the ones that found a bay.</summary>
        public int Cruised;
        public int CruiseFoundBay;

        /// <summary>Cruising cars that gave up and were left at the roadside unlawfully (fines: issues #176, #183).</summary>
        public int ParkedIllegally;

        /// <summary>Time and distance cruising, summed over the trips that cruised (seconds, metres; per trip, not times its weight).</summary>
        public double CruiseSeconds;
        public double CruiseMetres;

        /// <summary>Share of car trips sent that cruised (0-1).</summary>
        public double CruiseShare => ParkingCruise.Share(Cruised, Sent[(int)PeopleMode.Car]);

        /// <summary>Average time and distance a trip that cruised spent cruising.</summary>
        public double AverageCruiseSeconds => ParkingCruise.Average(CruiseSeconds, Cruised);
        public double AverageCruiseMetres => ParkingCruise.Average(CruiseMetres, Cruised);

        /// <summary>Cars that arrived to find their held bay gone (the roads or buildings changed while they drove).</summary>
        public int BayLost;

        /// <summary>Cars left away from home a whole day, or whose way home was gone, fetched home by estimate.</summary>
        public int CarsFetched;
    }

    /// <summary>A household's cars as traffic needs them: how many it owns and where home is.</summary>
    public struct HouseholdCars
    {
        public int Cars;

        /// <summary>The home's number (<see cref="Household.HomeId"/>): cars parked for another home move with the household.</summary>
        public int HomeId;

        /// <summary>The home building's persistent id, 0 for none (a stand-in flat): its yard and basement are the household's to park in.</summary>
        public ulong HomeBuilding;

        /// <summary>Where the home's door is, map metres.</summary>
        public float2 Home;
    }

    /// <summary>
    /// Household trips as agents in traffic (see docs/PEOPLE.md, "Trips in
    /// traffic"): walking, cycling and car trips whose mode is chosen go onto
    /// the traffic network from the lane nearest their start to the lane
    /// nearest their end; when the agent arrives (or is taken off for good),
    /// a <see cref="TripOutcome"/> with the request's weight goes back to the
    /// people systems, with the time on the movement clock from leaving the
    /// door plus the walk between door and lane. A car trip needs one of the
    /// household's cars free: no more of its cars are on the road at once than
    /// it owns (<see cref="Household.Cars"/>), on top of the day planner's
    /// allocation (<see cref="TripRequest.CarAvailable"/>). Trips traffic can't
    /// carry stay with the stand-in.
    ///
    /// <para>Parking (issue #172): every car a household owns stands somewhere.
    /// At home it takes a bay of the home building (basement, then yard: see
    /// <see cref="ParkingPlaceKind.Building"/>), else the public bay nearest
    /// the door, else it stands at the door. A car trip starts from where its
    /// car stands and ends in a held bay at or near where it goes: that
    /// building's own bays first, then the nearest kerb or car park within
    /// <see cref="ParkingTraffic.MaxWalkMetres"/>; the walks between bays and
    /// doors count in the trip's time. A car that went somewhere waits there
    /// for its driver's trip home, which drives it back whatever mode was
    /// chosen. Bays come from <see cref="Parking"/>'s supply when it is built
    /// on the traffic followed; without it cars stand at the roadside.</para>
    ///
    /// <para>Follows the traffic across road edits as freight does: trips keep
    /// their agents in the rebuilt traffic, and trips whose way went are settled
    /// with an estimate. Events from the traffic are kept in order and handed
    /// over at the next update, so runs replay the same; everything is saved by
    /// <see cref="HouseholdTrafficSaveSection"/>.</para>
    /// </summary>
    public sealed class HouseholdTraffic
    {
        /// <summary>Walking speed between the door and the lane, metres per second.</summary>
        public const float WalkSpeed = 1.4f;

        /// <summary>Farthest a door may be from the lane a trip starts or ends on, metres.</summary>
        public const float MaxAccessMetres = 500f;

        /// <summary>A car trip with no car free walks up to this far; further, it goes by public transport (the stand-in).</summary>
        public const float NoCarWalkMetres = 3000f;

        /// <summary>Lanes this much further than the nearest are tried too, metres (the far side of a wide road).</summary>
        const float LaneSpread = 15f;

        /// <summary>Lanes tried at each end, nearest first.</summary>
        const int MaxLaneTries = 4;

        /// <summary>Layout of <see cref="WriteState"/>: 2 added parking (held bays, where every car stands); 3 cruising for a space; 4 trips on foot that arrived (#590).</summary>
        public const int SaveVersion = 4;

        /// <summary>Bays tried at the end of a car trip (the building's own, then public ones nearest the door) before it gives up on parking.</summary>
        const int MaxBayTries = 4;

        /// <summary>A car not in any bay: at the roadside, or in a garage the map does not show.</summary>
        const long NoPlace = long.MinValue;

        sealed class Journey
        {
            public TripRequest Trip;
            public PeopleMode Mode;
            public ulong DepartTick;
            public float AccessSeconds;

            /// <summary>Car trips: the bay held where it goes, the home its car belongs to and where that is.</summary>
            public long BayKey = NoPlace;
            public bool HasBay;
            public int HomeId;
            public float2 Home;

            /// <summary>Car trips: the building it goes to (its own bays are tried first), 0 for none.</summary>
            public ulong Building;

            /// <summary>Car trips with no bay held: when the car next stops it looks for one (it cruises).</summary>
            public bool Seeking;

            /// <summary>Whether it has cruised (reached the door with no bay); from when, how many loops and how far since.</summary>
            public bool Cruised;
            public ulong CruiseTick;
            public int Loops;
            public float CruiseMetres;

            /// <summary>The part of <see cref="AccessSeconds"/> at the far end: parking and the walk from the car to the door.</summary>
            public float EndAccess;
        }

        /// <summary>A cruising car that just stopped (at the door, or at the end of a loop): next update it looks for a bay again, or drives another loop.</summary>
        sealed class Circling
        {
            public Journey Journey;
            public int Lane;
            public float Along;
        }

        /// <summary>A household car standing still: at home, or where its driver went.</summary>
        sealed class StandingCar
        {
            /// <summary>The bay it stands in (<see cref="ParkingPlace.Key"/>), or <see cref="NoPlace"/>.</summary>
            public long PlaceKey = NoPlace;
            public float2 At;

            /// <summary>Cars at home: the home they are parked for.</summary>
            public int HomeId;

            /// <summary>Cars away: who drove it there, and when they left (calendar ms).</summary>
            public ulong PersonId;
            public long SinceMs;
        }

        readonly Dictionary<int, Journey> m_OnTheWay = new Dictionary<int, Journey>();
        readonly Dictionary<uint, int> m_CarsOut = new Dictionary<uint, int>();
        readonly List<TripOutcome> m_Ended = new List<TripOutcome>();

        /// <summary>Cruising cars between two legs, in the order they stopped (their cars count as out).</summary>
        readonly List<Circling> m_Circling = new List<Circling>();

        /// <summary>Cars standing at home, and cars left where their drivers went, by household.</summary>
        readonly Dictionary<uint, List<StandingCar>> m_Home = new Dictionary<uint, List<StandingCar>>();
        readonly Dictionary<uint, List<StandingCar>> m_Away = new Dictionary<uint, List<StandingCar>>();

        /// <summary>The supply the held bays and parked cars were last checked against.</summary>
        ParkingSupply m_Supply;

        /// <summary>Calendar day of the last <see cref="Sweep"/>.</summary>
        long m_SweptDay = long.MinValue;

        TrafficSim m_Bound;
        LaneLocator m_Locator;

        /// <summary>Loaded games: not yet following the loaded traffic; trips stay on it only if the traffic next seen is <see cref="m_FollowTo"/>.</summary>
        bool m_Stale;
        TrafficSim m_FollowTo;

        public HouseholdTrafficStats Stats { get; private set; } = new HouseholdTrafficStats();

        /// <summary>What each household's car trips drove this month, for its car bill (issue #575); saved by <see cref="CarMileageSaveSection"/>.</summary>
        public CarMileage Mileage { get; } = new CarMileage();

        /// <summary>The traffic trips go into now, or null.</summary>
        public TrafficSim Traffic => m_Bound;

        /// <summary>Household trips on the road (or about to leave, or cruising between two loops) now.</summary>
        public int OnTheWay => m_OnTheWay.Count + m_Circling.Count;

        /// <summary>Household cars cruising for a space now (they take up road like any other car).</summary>
        public int CruisingNow
        {
            get
            {
                int n = m_Circling.Count;
                foreach (Journey j in m_OnTheWay.Values)
                {
                    if (j.Cruised) n++;
                }

                return n;
            }
        }

        /// <summary>Cars of a household on the road now.</summary>
        public int CarsOut(uint householdId) => m_CarsOut.TryGetValue(householdId, out int n) ? n : 0;

        /// <summary>Whether a traffic agent is a household's trip (to draw it, or for the info panel).</summary>
        public bool IsHouseholdTrip(int agent) => m_OnTheWay.ContainsKey(agent);

        /// <summary>The real trips a traffic agent stands for: its household trip's weight, else 1 (the phones travelling, #578).</summary>
        public int WeightOf(int agent) => m_OnTheWay.TryGetValue(agent, out Journey j) ? System.Math.Max(1, (int)j.Trip.Weight) : 1;

        /// <summary>Who a traffic agent carries when it is a household's trip (issue #580: the people of a crash or a stall in flood water): its household and traveller.</summary>
        public bool TryTravellerOf(int agent, out Unity.Entities.Entity household, out ulong personId)
        {
            if (m_OnTheWay.TryGetValue(agent, out Journey j))
            {
                household = j.Trip.Household;
                personId = j.Trip.PersonId;
                return true;
            }

            household = Unity.Entities.Entity.Null;
            personId = 0;
            return false;
        }

        /// <summary>The city's parking (kerbs, car parks, buildings' yards and basements); null: cars stand at the roadside.</summary>
        public ParkingTraffic Parking { get; set; }

        /// <summary>Cars of a household standing at home, and left where their drivers went.</summary>
        public int CarsAtHome(uint householdId) => m_Home.TryGetValue(householdId, out List<StandingCar> cars) ? cars.Count : 0;
        public int CarsAway(uint householdId) => m_Away.TryGetValue(householdId, out List<StandingCar> cars) ? cars.Count : 0;

        /// <summary>Whether a person drove a car somewhere and it waits there for their trip home.</summary>
        public bool HasCarAway(uint householdId, ulong personId) => FindAway(householdId, personId) >= 0;

        /// <summary>Where a household's cars stand: the bay's key (<see cref="ParkingPlace.Key"/>, <see cref="long.MinValue"/> when in none), and whether at home.</summary>
        public List<(long place, bool home)> CarsOf(uint householdId)
        {
            var found = new List<(long, bool)>();
            if (m_Home.TryGetValue(householdId, out List<StandingCar> home))
            {
                foreach (StandingCar c in home) found.Add((c.PlaceKey, true));
            }

            if (m_Away.TryGetValue(householdId, out List<StandingCar> away))
            {
                foreach (StandingCar c in away) found.Add((c.PlaceKey, false));
            }

            return found;
        }

        int FindAway(uint householdId, ulong personId)
        {
            if (m_Away.TryGetValue(householdId, out List<StandingCar> cars))
            {
                for (int i = 0; i < cars.Count; i++)
                {
                    if (cars[i].PersonId == personId) return i;
                }
            }

            return -1;
        }

        /// <summary>The parking supply when it is built on the traffic trips follow, else null (no bays: cars stand at the roadside).</summary>
        ParkingSupply Bays => m_Bound != null && !m_Stale && Parking != null && Parking.Traffic == m_Bound ? Parking.Supply : null;

        /// <summary>
        /// A new supply (rebuilt after an edit, or a loaded game's): trips on the road
        /// hold their bays again where the bays still are, and cars whose bay went
        /// stand where they were, in none.
        /// </summary>
        void SyncBays()
        {
            ParkingSupply bays = Bays;
            if (bays == null || bays == m_Supply)
            {
                return;
            }

            m_Supply = bays;
            var agents = new List<int>(m_OnTheWay.Keys);
            agents.Sort();
            foreach (int agent in agents)
            {
                Journey j = m_OnTheWay[agent];
                if (j.HasBay && !bays.Rereserve(j.BayKey))
                {
                    j.HasBay = false;
                }
            }

            Unplace(m_Home, bays);
            Unplace(m_Away, bays);
        }

        /// <summary>Takes the bays of the trips on the road again if the supply was rebuilt (or a game loaded) since the last look. Every update, after <see cref="Follow"/>.</summary>
        public void HoldBays() => SyncBays();

        static void Unplace(Dictionary<uint, List<StandingCar>> cars, ParkingSupply bays)
        {
            foreach (List<StandingCar> list in cars.Values)
            {
                foreach (StandingCar c in list)
                {
                    if (c.PlaceKey != NoPlace && bays.ByKey(c.PlaceKey) == null)
                    {
                        c.PlaceKey = NoPlace;
                    }
                }
            }
        }

        /// <summary>A car leaves the bay it stood in.</summary>
        void Release(StandingCar car)
        {
            if (car.PlaceKey != NoPlace)
            {
                ParkingSupply supply = Parking?.Supply;
                supply?.Leave(supply.ByKey(car.PlaceKey));
                car.PlaceKey = NoPlace;
            }
        }

        /// <summary>Takes a standing car off its household's list (it drives off, or is gone), out of its bay.</summary>
        void TakeStanding(uint householdId, StandingCar car, bool away)
        {
            Dictionary<uint, List<StandingCar>> where = away ? m_Away : m_Home;
            if (where.TryGetValue(householdId, out List<StandingCar> cars))
            {
                cars.Remove(car);
                if (cars.Count == 0)
                {
                    where.Remove(householdId);
                }
            }

            Release(car);
        }

        static float2 PositionOf(ParkingPlace p) => new float2((float)p.X, (float)p.Z);

        static ParkingPlace FreeOrNull(ParkingPlace p) => p != null && p.Free > 0 ? p : null;

        /// <summary>From arriving to setting off on foot: parallel parking on the kerb or in a yard, finding a bay and the stairs below ground.</summary>
        static float ParkSeconds(ParkingPlace p) =>
            (p.Kind == ParkingPlaceKind.Kerb || (p.Kind == ParkingPlaceKind.Building && !p.Basement) ? ParkingTraffic.KerbParkTicks : ParkingTraffic.CarParkParkTicks)
            / (float)SimConstants.TicksPerSecond;

        /// <summary>
        /// Brings a household's cars at home up to date: as many as it owns, less
        /// those on the road and those left where their drivers went (a car bought
        /// stands at home, one sold goes), parked for its present home (cars follow
        /// a move), each in a bay when one is free: the home building's basement,
        /// then its yard, then the public bay nearest the door; otherwise at the
        /// door (a garage or drive the map does not show).
        /// </summary>
        public void KeepHome(uint householdId, in HouseholdCars owner)
        {
            int target = math.max(0, owner.Cars - CarsOut(householdId) - CarsAway(householdId));
            if (!m_Home.TryGetValue(householdId, out List<StandingCar> cars))
            {
                if (target == 0)
                {
                    return;
                }

                m_Home[householdId] = cars = new List<StandingCar>();
            }

            SyncBays();
            foreach (StandingCar car in cars)
            {
                if (car.HomeId != owner.HomeId)
                {
                    Release(car);
                    car.HomeId = owner.HomeId;
                    car.At = owner.Home;
                }
            }

            while (cars.Count > target)
            {
                Release(cars[cars.Count - 1]);
                cars.RemoveAt(cars.Count - 1);
            }

            while (cars.Count < target)
            {
                cars.Add(new StandingCar { HomeId = owner.HomeId, At = owner.Home });
            }

            ParkingSupply bays = Bays;
            if (bays != null)
            {
                // On the kerb, the zones' rules hold (issue #183): a resident's permit, else a time limit that allows a night.
                byte homeDistrict = HomeDistrict(bays, owner.Home);
                foreach (StandingCar car in cars)
                {
                    if (car.PlaceKey == NoPlace)
                    {
                        ParkingPlace place = FreeOrNull(bays.BuildingPlace(owner.HomeBuilding, true)) ?? FreeOrNull(bays.BuildingPlace(owner.HomeBuilding, false))
                            ?? bays.Nearest(owner.Home.x, owner.Home.y, ParkingTraffic.MaxWalkMetres,
                                p => p.Reachable && p.Free > 0 && p.Use == BayUse.General && !p.Private && p.OpenTo(p.IsResident(homeDistrict), HomeStayHours));
                        if (place != null && bays.Park(place, reserved: false))
                        {
                            car.PlaceKey = place.Key;
                            car.At = PositionOf(place);
                        }
                    }
                }
            }

            if (cars.Count == 0)
            {
                m_Home.Remove(householdId);
            }
        }

        /// <summary>Whether the daily round (<see cref="Sweep"/>) is due on this calendar day.</summary>
        public bool SweepDue(long day) => day != m_SweptDay;

        /// <summary>
        /// Once a day: households that are gone take their cars with them; cars
        /// left away from home a whole day (their driver's trip home never drove)
        /// are fetched home; and every household's cars at home are brought up to
        /// date (<see cref="KeepHome"/>). <paramref name="households"/> holds
        /// every household, in id order.
        /// </summary>
        public void Sweep(long day, long calendarMs, IReadOnlyList<(uint id, HouseholdCars cars)> households)
        {
            m_SweptDay = day;
            SyncBays();
            // People from outside keep their parked cars until they drive out (or a day has gone by).
            var alive = new HashSet<uint> { OutsideVisitors.HouseholdId };
            foreach ((uint id, HouseholdCars cars) household in households)
            {
                alive.Add(household.id);
            }

            foreach (uint id in SortedKeys(m_Home))
            {
                if (!alive.Contains(id))
                {
                    foreach (StandingCar car in m_Home[id]) Release(car);
                    m_Home.Remove(id);
                }
            }

            foreach (uint id in SortedKeys(m_Away))
            {
                List<StandingCar> cars = m_Away[id];
                bool gone = !alive.Contains(id);
                for (int i = 0; i < cars.Count;)
                {
                    if (gone || cars[i].SinceMs + GameCalendar.MsPerDay <= calendarMs)
                    {
                        Release(cars[i]);
                        if (!gone) Stats.CarsFetched++;
                        cars.RemoveAt(i);
                    }
                    else
                    {
                        i++;
                    }
                }

                if (cars.Count == 0)
                {
                    m_Away.Remove(id);
                }
            }

            foreach ((uint id, HouseholdCars cars) in households)
            {
                if (cars.Cars > 0 || m_Home.ContainsKey(id))
                {
                    KeepHome(id, cars);
                }
            }

            PayPermits(day, households);
        }

        /// <summary>
        /// Residents' permits (issue #183): every car standing at home on a kerb of its own district where a
        /// permit scheme has a price pays a day of it into the municipality's budget, once a calendar day.
        /// </summary>
        void PayPermits(long day, IReadOnlyList<(uint id, HouseholdCars cars)> households)
        {
            ParkingSupply bays = Bays;
            if (bays == null)
            {
                return;
            }

            long cents = 0;
            foreach ((uint id, HouseholdCars owner) in households)
            {
                if (!m_Home.TryGetValue(id, out List<StandingCar> cars))
                {
                    continue;
                }

                byte homeDistrict = 0;
                bool looked = false;
                foreach (StandingCar car in cars)
                {
                    ParkingPlace place = car.PlaceKey == NoPlace ? null : bays.ByKey(car.PlaceKey);
                    if (place == null || !place.Zoned || !place.Zone.HasPermits || place.Zone.PermitCentsPerYear <= 0)
                    {
                        continue;
                    }

                    if (!looked)
                    {
                        homeDistrict = HomeDistrict(bays, owner.Home);
                        looked = true;
                    }

                    if (place.Zone.Exempt(place.IsResident(homeDistrict)))
                    {
                        cents += place.Zone.PermitCentsOnDay(day);
                    }
                }
            }

            if (cents <= 0)
            {
                return;
            }

            ParkingRuleStats stats = RuleStats;
            if (stats != null) stats.PermitCents += cents;
            EconomySession.Current?.Budget?.Receive("fee:parking-permits", cents);
        }

        static List<uint> SortedKeys(Dictionary<uint, List<StandingCar>> cars)
        {
            var keys = new List<uint>(cars.Keys);
            keys.Sort();
            return keys;
        }

        /// <summary>
        /// Follows <paramref name="sim"/> (null: no traffic). After a road edit
        /// (<see cref="TrafficSim.Predecessor"/>) trips keep their agents; trips
        /// whose agent arrived meanwhile are reported, and those the new roads
        /// dropped, or on traffic that is gone, are settled with an estimate.
        /// </summary>
        public void Follow(TrafficSim sim, ulong tick)
        {
            if (sim == m_Bound && !m_Stale)
            {
                return;
            }

            if (m_Bound != null)
            {
                m_Bound.TripEnded -= OnTripEnded;
            }

            bool followed = sim != null && (m_Stale ? sim == m_FollowTo : m_Bound != null && sim.Predecessor == m_Bound);
            m_Stale = false;
            m_FollowTo = null;

            // Cars between two loops stopped on lanes of the traffic being left: they give up and stand where they are.
            // (Cars whose leg ended on the followed traffic, below, cruise on there.)
            TrafficNetwork left = m_Bound?.Network;
            foreach (Circling c in m_Circling)
            {
                StopCruising(c, tick, left);
            }

            m_Circling.Clear();
            var agents = new List<int>(m_OnTheWay.Keys);
            agents.Sort();
            foreach (int agent in agents)
            {
                if (followed && agent < sim.Agents.Count)
                {
                    TrafficAgent a = sim.Agents[agent];
                    if (!a.Finished)
                    {
                        continue;
                    }

                    if (a.Arrived)
                    {
                        End(agent, true, tick, a, sim.Network);
                        continue;
                    }
                }

                Settle(agent, tick);
            }

            m_Bound = sim;
            m_Locator = sim == null ? null : new LaneLocator(sim.Network);
            if (sim != null)
            {
                sim.TripEnded += OnTripEnded;
            }
        }

        /// <summary>
        /// Puts a trip into traffic, leaving at <paramref name="tick"/>, if it is a
        /// walk, a bike ride or a drive traffic can carry. <paramref name="householdCars"/>
        /// is how many cars the household owns. False leaves the trip to the stand-in;
        /// a car trip with no car free comes back with its mode changed.
        /// </summary>
        public bool TryHandOver(ref TripRequest trip, int householdCars, ulong tick) => TryHandOver(ref trip, CarsFor(trip, householdCars), tick);

        /// <summary>A household's cars as far as a trip tells: home is whichever end of it is home; no home building.</summary>
        public static HouseholdCars CarsFor(in TripRequest trip, int cars)
        {
            PlaceRef home = trip.To.Kind == PlaceKind.Home ? trip.To : trip.From;
            return new HouseholdCars { Cars = cars, HomeId = home.Kind == PlaceKind.Home ? home.Id : -1, Home = home.Position.xz };
        }

        /// <summary>
        /// As <see cref="TryHandOver(ref TripRequest, int, ulong)"/>, with where the
        /// household's cars live. A car trip from home takes a car standing at home;
        /// a trip home by someone whose car waits where they are drives it home,
        /// whatever mode was chosen; any other car trip has no car where it starts.
        /// </summary>
        public bool TryHandOver(ref TripRequest trip, in HouseholdCars owner, ulong tick)
        {
            if (m_Bound == null || m_Stale)
            {
                return false;
            }

            SyncBays();
            float2 from = trip.From.Position.xz;
            float2 to = trip.To.Position.xz;
            PeopleMode mode = trip.Mode;
            StandingCar car = null;
            // People from outside (issue #212) head back to where they came in; their car, if they parked one, goes with them.
            bool visitor = OutsideVisitors.IsOutsideTrip(trip.HouseholdId, trip.PersonId);
            bool goingBack = trip.To.Kind == PlaceKind.Home || (visitor && trip.To.Kind == PlaceKind.Outside);
            int away = goingBack ? FindAway(trip.HouseholdId, trip.PersonId) : -1;
            if (away >= 0)
            {
                mode = PeopleMode.Car;
                trip.Mode = mode;
                car = m_Away[trip.HouseholdId][away];
            }
            else if (mode == PeopleMode.Car)
            {
                if (visitor)
                {
                    // A car from beyond the map comes in at the road it starts from (or the visitor's car never parked in town).
                    if (trip.CarAvailable != 0) car = new StandingCar { HomeId = -1, At = from };
                }
                else if (trip.From.Kind == PlaceKind.Home && trip.CarAvailable != 0)
                {
                    KeepHome(trip.HouseholdId, owner);
                    car = m_Home.TryGetValue(trip.HouseholdId, out List<StandingCar> home) && home.Count > 0 ? home[0] : null;
                }

                if (car == null)
                {
                    Stats.NoFreeCar++;
                    mode = math.distance(from, to) <= NoCarWalkMetres ? PeopleMode.Walk : PeopleMode.PublicTransport;
                    trip.Mode = mode;
                }
            }

            AgentMode agentMode;
            switch (mode)
            {
                case PeopleMode.Walk: agentMode = AgentMode.Walk; break;
                case PeopleMode.Bike: agentMode = AgentMode.Bike; break;
                case PeopleMode.Car: return Drive(ref trip, owner, car, away >= 0, tick);
                default: return false;
            }

            if (!m_Locator.TryNearest(from, agentMode, MaxAccessMetres, out _, out _, out float nearFrom)
                || !m_Locator.TryNearest(to, agentMode, MaxAccessMetres, out _, out _, out float nearTo))
            {
                Stats.NoRoad++;
                return false;
            }

            // The nearest lane may lead nowhere (the far carriageway of a dead end): lanes a little
            // further are tried too, nearest first, asking the pathfinder before adding the trip.
            List<(int lane, float along, float away)> starts = m_Locator.Nearby(from, agentMode, nearFrom + LaneSpread);
            List<(int lane, float along, float away)> ends = m_Locator.Nearby(to, agentMode, nearTo + LaneSpread);
            float maxSpeed = AgentProfile.For(agentMode).MaxSpeed;
            int agent = -1;
            float access = 0f;
            for (int a = 0; a < starts.Count && a < MaxLaneTries && agent < 0; a++)
            {
                for (int b = 0; b < ends.Count && b < MaxLaneTries; b++)
                {
                    if (m_Bound.Pathfinder.Find(agentMode, maxSpeed, starts[a].lane, starts[a].along, ends[b].lane, ends[b].along) == null)
                    {
                        continue;
                    }

                    agent = m_Bound.AddTrip(agentMode, starts[a].lane, starts[a].along, ends[b].lane, ends[b].along, tick);
                    access = (starts[a].away + ends[b].away) / WalkSpeed;
                    break;
                }
            }

            if (agent < 0)
            {
                Stats.NoRoute++;
                return false;
            }

            Stats.Sent[(int)mode]++;
            Add(agent, new Journey { Trip = trip, Mode = mode, DepartTick = tick, AccessSeconds = access });
            return true;
        }

        /// <summary>
        /// Puts a car trip on the road: from the bay its car stands in (or the road
        /// nearest it) to a free bay at or near where it goes, held for it until it
        /// arrives. Without one it drives to the road nearest the door
        /// (<see cref="NoBayNear"/>). The walks from the door to the car and from
        /// the bay to the door, and parking, count in the trip's time.
        /// </summary>
        bool Drive(ref TripRequest trip, in HouseholdCars owner, StandingCar car, bool fromAway, ulong tick)
        {
            ParkingSupply bays = Bays;
            float2 from = trip.From.Position.xz;
            float2 to = trip.To.Position.xz;
            ParkingPlace carBay = car.PlaceKey != NoPlace && bays != null ? bays.ByKey(car.PlaceKey) : null;
            if (carBay != null && !carBay.Reachable)
            {
                carBay = null;
            }

            float2 carAt = carBay != null ? PositionOf(carBay) : car.At;
            List<(int lane, float along, float away)> starts;
            if (carBay != null)
            {
                starts = new List<(int lane, float along, float away)> { (carBay.DriveLane, carBay.DriveDistance, 0f) };
            }
            else if (m_Locator.TryNearest(carAt, AgentMode.Car, MaxAccessMetres, out _, out _, out float near))
            {
                starts = m_Locator.Nearby(carAt, AgentMode.Car, near + LaneSpread);
            }
            else
            {
                return NoWay(trip.HouseholdId, car, fromAway, noRoad: true);
            }

            float maxSpeed = AgentProfile.For(AgentMode.Car).MaxSpeed;
            int agent = -1;
            float startAway = 0f, endAway = 0f;
            ParkingPlace bay = null;
            ulong building = BuildingOf(trip, owner, bays);
            // Someone from outside driving back out of town parks nowhere: the car leaves by the road at the edge (issue #212).
            bool leaving = trip.To.Kind == PlaceKind.Outside && OutsideVisitors.IsOutsideTrip(trip.HouseholdId, trip.PersonId);
            foreach (ParkingPlace candidate in leaving ? new List<ParkingPlace>() : BaysFor(trip, building, bays, HomeDistrict(bays, owner.Home), RuleStats))
            {
                if (TryRoute(starts, candidate.DriveLane, candidate.DriveDistance, maxSpeed, tick, out agent, out startAway))
                {
                    bay = candidate;
                    break;
                }
            }

            if (bay == null && !NoBayNear(to, starts, maxSpeed, tick, out agent, out startAway, out endAway, out bool noRoad))
            {
                return NoWay(trip.HouseholdId, car, fromAway, noRoad);
            }

            // The car leaves where it stood (paying for its stay on a zoned kerb, issue #183).
            if (fromAway)
            {
                PayForStay(car, trip, owner.Home);
            }

            TakeStanding(trip.HouseholdId, car, fromAway);
            if (bay != null)
            {
                bays.Reserve(bay);
            }
            else if (!leaving)
            {
                Stats.NoBay++;
            }

            float startWalk = math.distance(from, carAt) + (carBay == null ? startAway : 0f);
            float endAccess = bay != null ? math.distance(PositionOf(bay), to) / WalkSpeed + ParkSeconds(bay) : endAway / WalkSpeed;
            Stats.Sent[(int)PeopleMode.Car]++;
            Add(agent, new Journey
            {
                Trip = trip, Mode = PeopleMode.Car, DepartTick = tick, AccessSeconds = startWalk / WalkSpeed + endAccess, EndAccess = endAccess,
                BayKey = bay?.Key ?? NoPlace, HasBay = bay != null, HomeId = owner.HomeId, Home = owner.Home, Building = building,
                // Without a supply there are no bays to look for: the car stands at the roadside as before.
                Seeking = bay == null && bays != null && !leaving,
            });
            return true;
        }

        /// <summary>
        /// Where a car trip may park, best first: the bays of the building it goes
        /// to (going home, the home's basement and then its yard; elsewhere, the
        /// building's yard and then its basement), then the public bays nearest the
        /// door within <see cref="ParkingTraffic.MaxWalkMetres"/>. Only bays with
        /// room that a road reaches.
        /// </summary>
        static ulong BuildingOf(in TripRequest trip, in HouseholdCars owner, ParkingSupply bays) =>
            trip.To.Kind == PlaceKind.Home ? owner.HomeBuilding : bays?.BuildingAt(trip.To.Position.x, trip.To.Position.z) ?? 0UL;

        /// <summary>
        /// As above, for a trip going to <paramref name="building"/>, public bays within <paramref name="maxMetres"/> of the door (wider while cruising).
        /// The zones' parking rules (issue #183) shape the public ones: bays the driver may not use (a residents' zone
        /// of a district not theirs, a time limit shorter than the stay) are passed over, and the rest are taken
        /// cheapest first, the charge for the stay weighed against the walk (<see cref="ParkingChoice"/>); a
        /// resident's permit makes their own district's kerbs free. <paramref name="homeDistrict"/> is the district of
        /// the driver's home; skipped bays are counted in <paramref name="stats"/>.
        /// </summary>
        static List<ParkingPlace> BaysFor(in TripRequest trip, ulong building, ParkingSupply bays, byte homeDistrict, ParkingRuleStats stats,
            double maxMetres = ParkingTraffic.MaxWalkMetres)
        {
            var found = new List<ParkingPlace>();
            if (bays == null)
            {
                return found;
            }

            double x = trip.To.Position.x, z = trip.To.Position.z;
            bool home = trip.To.Kind == PlaceKind.Home;
            AddBay(found, bays.BuildingPlace(building, home));
            AddBay(found, bays.BuildingPlace(building, !home));
            if (found.Count >= MaxBayTries)
            {
                return found;
            }

            double stay = StayHours(trip);
            bool skippedPermit = false, skippedLimit = false;
            bool Usable(ParkingPlace q)
            {
                if (!q.Reachable || q.Free <= 0 || q.Use != BayUse.General || q.Private)
                {
                    return false;
                }

                if (q.OpenTo(q.IsResident(homeDistrict), stay))
                {
                    return true;
                }

                if (q.Zone.Permits == ParkingPermits.ResidentsOnly) skippedPermit = true;
                else skippedLimit = true;
                return false;
            }

            found.AddRange(bays.Cheapest(x, z, maxMetres, Usable, q => q.ChargeFor(q.IsResident(homeDistrict), stay), MaxBayTries - found.Count));
            if (stats != null)
            {
                if (skippedPermit) stats.SkippedPermits++;
                if (skippedLimit) stats.SkippedTimeLimit++;
            }

            return found;
        }

        /// <summary>How long a car stands where it is parked at home, hours, as far as time limits go: overnight.</summary>
        public const double HomeStayHours = 12;

        /// <summary>
        /// How long a driver expects to leave the car where a trip ends, hours, by why
        /// it is made (as mode choice reckons the charge, <see cref="Core.Routing.CarCharges.WorkStayHours"/>
        /// and the others); going home, <see cref="HomeStayHours"/>.
        /// </summary>
        public static double StayHours(in TripRequest trip)
        {
            if (trip.To.Kind == PlaceKind.Home)
            {
                return HomeStayHours;
            }

            return trip.Purpose switch
            {
                TripPurpose.Work => Core.Routing.CarCharges.WorkStayHours,
                TripPurpose.School => Core.Routing.CarCharges.SchoolStayHours,
                TripPurpose.Shopping => Core.Routing.CarCharges.ShoppingStayHours,
                TripPurpose.Leisure => Core.Routing.CarCharges.LeisureStayHours,
                TripPurpose.Escort => Core.Routing.CarCharges.EscortStayHours,
                _ => Core.Routing.CarCharges.LeisureStayHours,
            };
        }

        /// <summary>The parking rules' statistics, when there is parking.</summary>
        ParkingRuleStats RuleStats => Parking?.Zones.Stats;

        /// <summary>The district of a household's home (0 for none): its residents' permits are good there.</summary>
        static byte HomeDistrict(ParkingSupply bays, float2 home) => bays?.DistrictAt(home.x, home.y) ?? 0;

        /// <summary>
        /// A household's car leaves the public bay it was left in where its driver went: on a zoned kerb it pays the
        /// district's charge for the time it stood there (calendar hours; nothing on a resident's permit), into the
        /// municipality's budget, times the trips it stands for (issue #183).
        /// </summary>
        void PayForStay(StandingCar car, in TripRequest trip, float2 home)
        {
            ParkingSupply bays = Bays;
            ParkingPlace place = car.PlaceKey != NoPlace ? bays?.ByKey(car.PlaceKey) : null;
            if (place == null || !place.Zoned)
            {
                return;
            }

            bool resident = place.IsResident(HomeDistrict(bays, home));
            ParkingRuleStats stats = RuleStats;
            if (place.Zone.Exempt(resident))
            {
                if (stats != null) stats.PermitParkings++;
                return;
            }

            double hours = System.Math.Max(0L, trip.DepartCalendarMs - car.SinceMs) / 3_600_000.0;
            long cents = place.Municipal ? place.ChargeFor(resident, hours) * math.max(1, (int)trip.Weight) : 0;
            if (cents <= 0)
            {
                return;
            }

            if (stats != null)
            {
                stats.CarsCharged++;
                stats.ChargesCents += cents;
            }

            EconomySession.Current?.Budget?.Receive("fee:parking", cents);
        }

        static void AddBay(List<ParkingPlace> found, ParkingPlace p)
        {
            if (p != null && p.Reachable && p.Free > 0)
            {
                found.Add(p);
            }
        }

        /// <summary>
        /// A car with no free bay at or near where it goes drives to the lane
        /// nearest the door (<see cref="HouseholdTrafficStats.NoBay"/>); there it
        /// starts cruising for a space (<see cref="Cruise"/>). False when no road
        /// is near the door (<paramref name="noRoad"/>) or none leads there.
        /// </summary>
        bool NoBayNear(float2 to, List<(int lane, float along, float away)> starts, float maxSpeed, ulong tick,
            out int agent, out float startAway, out float endAway, out bool noRoad)
        {
            agent = -1;
            startAway = endAway = 0f;
            noRoad = !m_Locator.TryNearest(to, AgentMode.Car, MaxAccessMetres, out _, out _, out float near);
            if (noRoad)
            {
                return false;
            }

            List<(int lane, float along, float away)> ends = m_Locator.Nearby(to, AgentMode.Car, near + LaneSpread);
            for (int b = 0; b < ends.Count && b < MaxLaneTries; b++)
            {
                if (TryRoute(starts, ends[b].lane, ends[b].along, maxSpeed, tick, out agent, out startAway))
                {
                    endAway = ends[b].away;
                    return true;
                }
            }

            return false;
        }

        /// <summary>A car agent from the first of <paramref name="starts"/> (nearest first, up to <see cref="MaxLaneTries"/>) the pathfinder finds a way from.</summary>
        bool TryRoute(List<(int lane, float along, float away)> starts, int endLane, float endAlong, float maxSpeed, ulong tick, out int agent, out float startAway)
        {
            for (int a = 0; a < starts.Count && a < MaxLaneTries; a++)
            {
                if (m_Bound.Pathfinder.Find(AgentMode.Car, maxSpeed, starts[a].lane, starts[a].along, endLane, endAlong) == null)
                {
                    continue;
                }

                agent = m_Bound.AddTrip(AgentMode.Car, starts[a].lane, starts[a].along, endLane, endAlong, tick);
                startAway = starts[a].away;
                if (agent >= 0)
                {
                    return true;
                }
            }

            agent = -1;
            startAway = 0f;
            return false;
        }

        // ---------------------------------------------------------------- cruising for a space (issue #173)

        /// <summary>
        /// Cars cruising for a space that stopped since the last call (at the
        /// door, or at the end of a loop) look again for a free bay, within a
        /// walk that widens each loop (<see cref="ParkingCruise.SearchMetres"/>):
        /// the building's own bays, then the public ones nearest the door. With
        /// one, they drive to it and park; with none, they drive another loop round
        /// the destination (<see cref="ParkingCruise.LoopTarget"/>); after too many
        /// loops or too long (<see cref="ParkingCruise.GivesUp"/>), or with no road
        /// for a loop, they give up and stand at the roadside where they are,
        /// unlawfully (<see cref="HouseholdTrafficStats.ParkedIllegally"/>). Every
        /// leg is a car agent like any other, so cruising cars fill lanes and slow
        /// traffic. Every update, after <see cref="HoldBays"/>, in the order the cars stopped.
        /// </summary>
        public void Cruise(ulong tick)
        {
            if (m_Circling.Count == 0 || m_Bound == null || m_Stale)
            {
                return;
            }

            SyncBays();
            var stopped = new List<Circling>(m_Circling);
            m_Circling.Clear();
            foreach (Circling c in stopped)
            {
                CruiseOn(c, tick);
            }
        }

        void CruiseOn(Circling c, ulong tick)
        {
            Journey j = c.Journey;
            ParkingSupply bays = Bays;
            if (bays == null)
            {
                StopCruising(c, tick, m_Bound.Network);
                return;
            }

            // The zones' rules (#183): a bay the driver may not use (a residents' zone, a time limit) is skipped, the rest taken cheapest first.
            var here = new List<(int lane, float along, float away)> { (c.Lane, c.Along, 0f) };
            float maxSpeed = AgentProfile.For(AgentMode.Car).MaxSpeed;
            double search = ParkingCruise.SearchMetres(ParkingTraffic.MaxWalkMetres, j.Loops);
            foreach (ParkingPlace candidate in BaysFor(j.Trip, j.Building, bays, HomeDistrict(bays, j.Home), RuleStats, search))
            {
                if (TryRoute(here, candidate.DriveLane, candidate.DriveDistance, maxSpeed, tick, out int agent, out _))
                {
                    bays.Reserve(candidate);
                    j.Seeking = false;
                    j.HasBay = true;
                    j.BayKey = candidate.Key;
                    Stats.CruiseFoundBay++;
                    SetEndAccess(j, math.distance(PositionOf(candidate), j.Trip.To.Position.xz) / WalkSpeed + ParkSeconds(candidate));
                    Drove(j, agent);
                    Add(agent, j, carOut: false);
                    return;
                }
            }

            if (!ParkingCruise.GivesUp(j.Loops, Elapsed(j.CruiseTick, tick)))
            {
                float3 to = j.Trip.To.Position;
                for (int attempt = 0; attempt < ParkingCruise.DirectionsTried; attempt++)
                {
                    (double x, double z) = ParkingCruise.LoopTarget(to.x, to.z, ParkingTraffic.MaxWalkMetres, j.Trip.TripId, j.Loops, attempt);
                    var point = new float2((float)x, (float)z);
                    if (!m_Locator.TryNearest(point, AgentMode.Car, MaxAccessMetres, out _, out _, out float near))
                    {
                        continue;
                    }

                    List<(int lane, float along, float away)> ends = m_Locator.Nearby(point, AgentMode.Car, near + LaneSpread);
                    for (int b = 0; b < ends.Count && b < MaxLaneTries; b++)
                    {
                        if (ends[b].lane != c.Lane && TryRoute(here, ends[b].lane, ends[b].along, maxSpeed, tick, out int agent, out _))
                        {
                            j.Loops++;
                            Drove(j, agent);
                            Add(agent, j, carOut: false);
                            return;
                        }
                    }
                }
            }

            StopCruising(c, tick, m_Bound.Network);
        }

        /// <summary>A cruising car gives up: it stands at the roadside where it stopped, unlawfully, and its driver walks from there.</summary>
        void StopCruising(Circling c, ulong tick, TrafficNetwork network)
        {
            Journey j = c.Journey;
            j.Seeking = false;
            float2 door = j.Trip.To.Position.xz;
            float2 at = network != null && c.Lane >= 0 && c.Lane < network.Lanes.Count ? network.PathOf(c.Lane).PointAt(c.Along).xz : door;
            SetEndAccess(j, math.distance(at, door) / WalkSpeed);
            Stats.ParkedIllegally++;
            Stats.Arrived++;
            CarBack(j.Trip.HouseholdId);
            EndCruise(j, tick);
            StandCar(j, arrived: true, estimated: false);
            m_Ended.Add(Outcome(j, (int)math.ceil(Elapsed(j, tick) + j.AccessSeconds), true));
        }

        /// <summary>The far end of a trip changed (a bay found while cruising, or the car left by the road): its walk and parking time follow.</summary>
        static void SetEndAccess(Journey j, float seconds)
        {
            j.AccessSeconds += seconds - j.EndAccess;
            j.EndAccess = seconds;
        }

        /// <summary>A cruising leg set off: its length counts in the cruise.</summary>
        void Drove(Journey j, int agent)
        {
            Route route = agent >= 0 && agent < m_Bound.Agents.Count ? m_Bound.Agents[agent].Route : null;
            if (route != null)
            {
                j.CruiseMetres += RouteMetres(route, m_Bound.Network);
            }
        }

        static float RouteMetres(Route route, TrafficNetwork network)
        {
            if (route.Steps.Count == 0)
            {
                return 0f;
            }

            float metres = 0f;
            foreach (RouteStep step in route.Steps)
            {
                metres += network.LengthOf(step.Traversable);
            }

            metres -= route.StartOffset;
            metres -= network.LengthOf(route.Steps[route.Steps.Count - 1].Traversable) - route.EndOffset;
            return math.max(0f, metres);
        }

        /// <summary>A trip that cruised ended (parked, gave up, or was settled): its cruise counts in the totals.</summary>
        void EndCruise(Journey j, ulong tick)
        {
            if (!j.Cruised)
            {
                return;
            }

            Stats.CruiseSeconds += Elapsed(j.CruiseTick, tick);
            Stats.CruiseMetres += j.CruiseMetres;
        }

        /// <summary>
        /// A car trip traffic cannot carry stays with the stand-in. A car on its way
        /// home is fetched home by estimate then, so it is not left behind.
        /// </summary>
        bool NoWay(uint householdId, StandingCar car, bool fromAway, bool noRoad)
        {
            if (noRoad)
            {
                Stats.NoRoad++;
            }
            else
            {
                Stats.NoRoute++;
            }

            if (fromAway)
            {
                TakeStanding(householdId, car, away: true);
                Stats.CarsFetched++;
            }

            return false;
        }

        /// <summary>Hands over the outcomes of the trips that ended since the last call, in the order they ended.</summary>
        public void TakeEnded(List<TripOutcome> into)
        {
            into.AddRange(m_Ended);
            m_Ended.Clear();
        }

        /// <summary>Forgets every trip (a new game).</summary>
        public void Clear()
        {
            if (m_Bound != null)
            {
                m_Bound.TripEnded -= OnTripEnded;
            }

            m_Bound = null;
            m_Locator = null;
            m_Stale = false;
            m_FollowTo = null;
            m_OnTheWay.Clear();
            m_CarsOut.Clear();
            m_Ended.Clear();
            m_Circling.Clear();
            m_Home.Clear();
            m_Away.Clear();
            m_Supply = null;
            m_SweptDay = long.MinValue;
            Stats = new HouseholdTrafficStats();
            Mileage.Clear();
        }

        /// <summary>A trip goes on the road as <paramref name="agent"/>; <paramref name="carOut"/> false: its car is out already (a cruising car's next leg).</summary>
        void Add(int agent, Journey j, bool carOut = true)
        {
            m_OnTheWay[agent] = j;
            if (j.Mode == PeopleMode.Car && carOut)
            {
                m_CarsOut[j.Trip.HouseholdId] = CarsOut(j.Trip.HouseholdId) + 1;
            }
        }

        /// <summary>A trip's agent is done; <paramref name="carBack"/> false: its car stays out (a cruising car between two legs).</summary>
        Journey Take(int agent, bool carBack = true)
        {
            Journey j = m_OnTheWay[agent];
            m_OnTheWay.Remove(agent);
            if (j.Mode == PeopleMode.Car && carBack)
            {
                CarBack(j.Trip.HouseholdId);
            }

            return j;
        }

        void CarBack(uint householdId)
        {
            int left = CarsOut(householdId) - 1;
            if (left > 0)
            {
                m_CarsOut[householdId] = left;
            }
            else
            {
                m_CarsOut.Remove(householdId);
            }
        }

        void OnTripEnded(TrafficAgent agent)
        {
            if (m_OnTheWay.ContainsKey(agent.Id))
            {
                End(agent.Id, agent.Arrived, m_Bound.Tick, agent, m_Bound.Network);
            }
        }

        void End(int agentId, bool arrived, ulong tick, TrafficAgent agent, TrafficNetwork network)
        {
            Journey seeking = m_OnTheWay[agentId];
            if (arrived && seeking.Mode == PeopleMode.Car && seeking.Seeking && agent != null)
            {
                // No bay yet: the car stops where its leg ended and cruises on at the next update (Cruise).
                Take(agentId, carBack: false);
                if (!seeking.Cruised)
                {
                    seeking.Cruised = true;
                    seeking.CruiseTick = tick;
                    Stats.Cruised++;
                }

                BookSampledTolls(seeking, agent, network);
                m_Circling.Add(new Circling { Journey = seeking, Lane = agent.EndLane, Along = agent.EndDistance });
                return;
            }

            Journey j = Take(agentId);
            EndCruise(j, tick);
            if (arrived)
            {
                Stats.Arrived++;
                if (j.Mode == PeopleMode.Walk) Stats.WalksArrived++;
                BookSampledTolls(j, agent, network);
            }
            else
            {
                Stats.GaveUp++;
            }

            if (j.Mode == PeopleMode.Car)
            {
                StandCar(j, arrived, estimated: false);
            }

            int seconds = (int)math.ceil(Elapsed(j, tick) + j.AccessSeconds);
            m_Ended.Add(Outcome(j, seconds, arrived));
        }

        /// <summary>A trip whose agent went with the roads under it: it finds another way, in about the time the trip takes.</summary>
        void Settle(int agentId, ulong tick)
        {
            Journey j = Take(agentId);
            EndCruise(j, tick);
            Stats.Estimated++;
            if (j.Mode == PeopleMode.Car)
            {
                StandCar(j, arrived: true, estimated: true);
            }

            float metres = math.distance(j.Trip.From.Position.xz, j.Trip.To.Position.xz);
            int seconds = math.max((int)math.ceil(Elapsed(j, tick) + j.AccessSeconds), DayPlanner.EstimateTravelSeconds(metres, j.Mode));
            m_Ended.Add(Outcome(j, seconds, true));
        }

        /// <summary>
        /// Where a household car stops: in its held bay when it arrived (at the
        /// roadside by the door when it had none or lost it); a trip settled by
        /// estimate stands at the roadside where it was going; a trip given up
        /// takes the car home. Cars home join those at home; the others wait for
        /// their driver's trip home.
        /// </summary>
        void StandCar(Journey j, bool arrived, bool estimated)
        {
            // The trip is off the list already: on a supply new since the last look, its bay is not held for it.
            bool held = Bays != null && Bays == m_Supply;
            SyncBays();
            ParkingSupply bays = Bays;
            ParkingPlace bay = j.HasBay && bays != null ? bays.ByKey(j.BayKey) : null;
            bool parked = false;
            if (arrived && !estimated)
            {
                parked = bay != null && bays.Park(bay, reserved: held);
                if (j.HasBay && !parked)
                {
                    Stats.BayLost++;
                }
            }
            else if (held)
            {
                bays.Unreserve(bay);
            }

            if (parked)
            {
                if (bay.Private) Stats.ParkedInBuildings++;
                else Stats.ParkedPublic++;
            }

            // A car from outside that drove back out, or gave up, is gone beyond the map (issue #212).
            if (OutsideVisitors.IsOutsideTrip(j.Trip.HouseholdId, j.Trip.PersonId) && (!arrived || j.Trip.To.Kind == PlaceKind.Outside))
            {
                if (parked) Release(new StandingCar { PlaceKey = bay.Key });
                return;
            }

            bool home = !arrived || j.Trip.To.Kind == PlaceKind.Home;
            var car = new StandingCar
            {
                PlaceKey = parked ? bay.Key : NoPlace,
                At = parked ? PositionOf(bay) : arrived ? j.Trip.To.Position.xz : j.Home,
                HomeId = j.HomeId,
                PersonId = home ? 0UL : j.Trip.PersonId,
                SinceMs = j.Trip.DepartCalendarMs,
            };
            Dictionary<uint, List<StandingCar>> where = home ? m_Home : m_Away;
            if (!where.TryGetValue(j.Trip.HouseholdId, out List<StandingCar> cars))
            {
                where[j.Trip.HouseholdId] = cars = new List<StandingCar>();
            }

            cars.Add(car);
        }

        static double Elapsed(Journey j, ulong tick) => Elapsed(j.DepartTick, tick);

        static double Elapsed(ulong since, ulong tick) =>
            tick > since ? (tick - since) / (double)SimConstants.TicksPerSecond : 0d;

        TripOutcome Outcome(Journey j, int seconds, bool arrived)
        {
            // A car trip's road metres go on its household's car bill (issue #575): the way between its ends and any cruising, for every trip it stands for.
            if (j.Mode == PeopleMode.Car)
            {
                Mileage.AddTrip(j.Trip.HouseholdId, math.distance(j.Trip.From.Position.xz, j.Trip.To.Position.xz), j.CruiseMetres, j.Trip.Weight);
            }

            return NewOutcome(j, seconds, arrived);
        }

        static TripOutcome NewOutcome(Journey j, int seconds, bool arrived) => new TripOutcome
        {
            TripId = j.Trip.TripId,
            Household = j.Trip.Household,
            HouseholdId = j.Trip.HouseholdId,
            PersonId = j.Trip.PersonId,
            Purpose = j.Trip.Purpose,
            Mode = j.Mode,
            TravelSeconds = seconds,
            Arrived = (byte)(arrived ? 1 : 0),
            Weight = j.Trip.Weight,
        };

        /// <summary>
        /// The car on the road paid the tolls on its way once (the traffic books
        /// those); a sampled trip stands for <see cref="TripRequest.Weight"/> cars,
        /// so the others' tolls are booked here. The tolls are counted on the
        /// route the car finished on (after a reroute, the part from where it rerouted).
        /// </summary>
        void BookSampledTolls(Journey j, TrafficAgent agent, TrafficNetwork network)
        {
            int others = j.Trip.Weight - 1;
            if (others <= 0 || j.Mode != PeopleMode.Car || agent?.Route == null || network == null)
            {
                return;
            }

            long cents = 0;
            foreach (RouteStep step in agent.Route.Steps)
            {
                if (network.IsTurnTraversable(step.Traversable))
                {
                    int turn = network.TurnOf(step.Traversable);
                    if (turn >= 0 && turn < network.Turns.Count)
                    {
                        cents += network.Intersections[network.Turns[turn].Intersection].TollCents;
                    }
                }
            }

            if (cents > 0)
            {
                cents *= others;
                Stats.SampledTollCents += cents;
                EconomySession.Current?.Budget?.Receive("fee:tolls", cents);
            }
        }

        // ---------------------------------------------------------------- saved games

        /// <summary>
        /// Writes the trips on the road, the outcomes not yet handed over and the
        /// totals, in a fixed order. <paramref name="current"/> is the traffic being saved.
        /// </summary>
        public void WriteState(System.IO.BinaryWriter w, System.Action<Unity.Entities.Entity> writeEntity, System.Action<float3> writeFloat3, TrafficSim current)
        {
            // 0 not following any traffic, 1 following the saved one, 2 one road edit behind it, 3 further behind.
            byte binding = m_Stale
                ? (byte)(current != null && m_FollowTo == current ? 2 : 3)
                : m_Bound == null ? (byte)0 : m_Bound == current ? (byte)1 : (byte)(current != null && current.Predecessor == m_Bound ? 2 : 3);
            w.Write(binding);
            for (int i = 0; i < Stats.Sent.Length; i++) w.Write(Stats.Sent[i]);
            w.Write(Stats.Arrived);
            w.Write(Stats.GaveUp);
            w.Write(Stats.NoRoad);
            w.Write(Stats.NoRoute);
            w.Write(Stats.NoFreeCar);
            w.Write(Stats.Estimated);
            w.Write(Stats.SampledTollCents);

            var agents = new List<int>(m_OnTheWay.Keys);
            agents.Sort();
            w.Write(agents.Count);
            foreach (int agent in agents)
            {
                Journey j = m_OnTheWay[agent];
                w.Write(agent);
                w.Write((byte)j.Mode);
                w.Write(j.DepartTick);
                w.Write(j.AccessSeconds);
                WriteTrip(w, writeEntity, writeFloat3, j.Trip);
            }

            w.Write(m_Ended.Count);
            foreach (TripOutcome o in m_Ended)
            {
                w.Write(o.TripId);
                writeEntity(o.Household);
                w.Write(o.HouseholdId);
                w.Write(o.PersonId);
                w.Write((byte)o.Purpose);
                w.Write((byte)o.Mode);
                w.Write(o.TravelSeconds);
                w.Write(o.Arrived);
                w.Write(o.Weight);
            }

            // Version 2: parking. Held bays are written with their trips and taken again on the loaded supply.
            w.Write(Stats.ParkedInBuildings);
            w.Write(Stats.ParkedPublic);
            w.Write(Stats.NoBay);
            w.Write(Stats.BayLost);
            w.Write(Stats.CarsFetched);
            w.Write(m_SweptDay);
            foreach (int agent in agents)
            {
                Journey j = m_OnTheWay[agent];
                w.Write(j.BayKey);
                w.Write(j.HasBay);
                w.Write(j.HomeId);
                w.Write(j.Home.x);
                w.Write(j.Home.y);
            }

            WriteCars(w, m_Home);
            WriteCars(w, m_Away);

            // Version 3: cruising for a space; the cars between two loops, with where they stopped.
            w.Write(Stats.Cruised);
            w.Write(Stats.CruiseFoundBay);
            w.Write(Stats.ParkedIllegally);
            w.Write(Stats.CruiseSeconds);
            w.Write(Stats.CruiseMetres);
            foreach (int agent in agents)
            {
                WriteCruise(w, m_OnTheWay[agent]);
            }

            w.Write(m_Circling.Count);
            foreach (Circling c in m_Circling)
            {
                Journey j = c.Journey;
                w.Write((byte)j.Mode);
                w.Write(j.DepartTick);
                w.Write(j.AccessSeconds);
                WriteTrip(w, writeEntity, writeFloat3, j.Trip);
                w.Write(j.BayKey);
                w.Write(j.HasBay);
                w.Write(j.HomeId);
                w.Write(j.Home.x);
                w.Write(j.Home.y);
                WriteCruise(w, j);
                w.Write(c.Lane);
                w.Write(c.Along);
            }

            // Version 4 (#590): trips on foot that arrived.
            w.Write(Stats.WalksArrived);
        }

        static void WriteCruise(System.IO.BinaryWriter w, Journey j)
        {
            w.Write(j.Building);
            w.Write(j.Seeking);
            w.Write(j.Cruised);
            w.Write(j.CruiseTick);
            w.Write(j.Loops);
            w.Write(j.CruiseMetres);
            w.Write(j.EndAccess);
        }

        static void ReadCruise(System.IO.BinaryReader r, Journey j)
        {
            j.Building = r.ReadUInt64();
            j.Seeking = r.ReadBoolean();
            j.Cruised = r.ReadBoolean();
            j.CruiseTick = r.ReadUInt64();
            j.Loops = r.ReadInt32();
            j.CruiseMetres = r.ReadSingle();
            j.EndAccess = r.ReadSingle();
        }

        static void WriteCars(System.IO.BinaryWriter w, Dictionary<uint, List<StandingCar>> cars)
        {
            List<uint> ids = SortedKeys(cars);
            w.Write(ids.Count);
            foreach (uint id in ids)
            {
                w.Write(id);
                w.Write(cars[id].Count);
                foreach (StandingCar c in cars[id])
                {
                    w.Write(c.PlaceKey);
                    w.Write(c.At.x);
                    w.Write(c.At.y);
                    w.Write(c.HomeId);
                    w.Write(c.PersonId);
                    w.Write(c.SinceMs);
                }
            }
        }

        static void ReadCars(System.IO.BinaryReader r, Dictionary<uint, List<StandingCar>> into)
        {
            int households = r.ReadInt32();
            for (int i = 0; i < households; i++)
            {
                uint id = r.ReadUInt32();
                int count = global::OpenSkylines.Core.Saving.BoundedRead.Count(r, 28, what: "a household's cars");
                var cars = new List<StandingCar>(count);
                for (int c = 0; c < count; c++)
                {
                    var car = new StandingCar { PlaceKey = r.ReadInt64() };
                    float x = r.ReadSingle();
                    car.At = new float2(x, r.ReadSingle());
                    car.HomeId = r.ReadInt32();
                    car.PersonId = r.ReadUInt64();
                    car.SinceMs = r.ReadInt64();
                    cars.Add(car);
                }

                if (cars.Count > 0)
                {
                    into[id] = cars;
                }
            }
        }

        /// <summary>
        /// Reads what <see cref="WriteState"/> wrote, onto the loaded traffic <paramref name="sim"/>
        /// (null when none was saved or could be put back). Trips the traffic no longer
        /// has are settled with an estimate, as after a road edit.
        /// </summary>
        public void ReadState(System.IO.BinaryReader r, System.Func<Unity.Entities.Entity> readEntity, System.Func<float3> readFloat3, TrafficSim sim, ulong tick,
            int version = SaveVersion)
        {
            Clear();
            byte binding = r.ReadByte();
            for (int i = 0; i < Stats.Sent.Length; i++) Stats.Sent[i] = r.ReadInt32();
            Stats.Arrived = r.ReadInt32();
            Stats.GaveUp = r.ReadInt32();
            Stats.NoRoad = r.ReadInt32();
            Stats.NoRoute = r.ReadInt32();
            Stats.NoFreeCar = r.ReadInt32();
            Stats.Estimated = r.ReadInt32();
            Stats.SampledTollCents = r.ReadInt64();

            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                int agent = r.ReadInt32();
                var j = new Journey
                {
                    Mode = (PeopleMode)r.ReadByte(),
                    DepartTick = r.ReadUInt64(),
                    AccessSeconds = r.ReadSingle(),
                };
                j.Trip = ReadTrip(r, readEntity, readFloat3);
                Add(agent, j);
            }

            int ended = r.ReadInt32();
            for (int i = 0; i < ended; i++)
            {
                m_Ended.Add(new TripOutcome
                {
                    TripId = r.ReadUInt64(),
                    Household = readEntity(),
                    HouseholdId = r.ReadUInt32(),
                    PersonId = r.ReadUInt64(),
                    Purpose = (TripPurpose)r.ReadByte(),
                    Mode = (PeopleMode)r.ReadByte(),
                    TravelSeconds = r.ReadInt32(),
                    Arrived = r.ReadByte(),
                    Weight = r.ReadUInt16(),
                });
            }

            if (version >= 2)
            {
                Stats.ParkedInBuildings = r.ReadInt32();
                Stats.ParkedPublic = r.ReadInt32();
                Stats.NoBay = r.ReadInt32();
                Stats.BayLost = r.ReadInt32();
                Stats.CarsFetched = r.ReadInt32();
                m_SweptDay = r.ReadInt64();
                var saved = new List<int>(m_OnTheWay.Keys);
                saved.Sort();
                foreach (int agent in saved)
                {
                    Journey j = m_OnTheWay[agent];
                    j.BayKey = r.ReadInt64();
                    j.HasBay = r.ReadBoolean();
                    j.HomeId = r.ReadInt32();
                    float x = r.ReadSingle();
                    j.Home = new float2(x, r.ReadSingle());
                }

                ReadCars(r, m_Home);
                ReadCars(r, m_Away);
            }

            if (version >= 3)
            {
                Stats.Cruised = r.ReadInt32();
                Stats.CruiseFoundBay = r.ReadInt32();
                Stats.ParkedIllegally = r.ReadInt32();
                Stats.CruiseSeconds = r.ReadDouble();
                Stats.CruiseMetres = r.ReadDouble();
                var saved = new List<int>(m_OnTheWay.Keys);
                saved.Sort();
                foreach (int agent in saved)
                {
                    ReadCruise(r, m_OnTheWay[agent]);
                }

                int circling = r.ReadInt32();
                for (int i = 0; i < circling; i++)
                {
                    var j = new Journey
                    {
                        Mode = (PeopleMode)r.ReadByte(),
                        DepartTick = r.ReadUInt64(),
                        AccessSeconds = r.ReadSingle(),
                    };
                    j.Trip = ReadTrip(r, readEntity, readFloat3);
                    j.BayKey = r.ReadInt64();
                    j.HasBay = r.ReadBoolean();
                    j.HomeId = r.ReadInt32();
                    float x = r.ReadSingle();
                    j.Home = new float2(x, r.ReadSingle());
                    ReadCruise(r, j);
                    var c = new Circling { Journey = j, Lane = r.ReadInt32() };
                    c.Along = r.ReadSingle();
                    m_Circling.Add(c);
                    m_CarsOut[j.Trip.HouseholdId] = CarsOut(j.Trip.HouseholdId) + 1;
                }
            }

            // Before version 3 nobody cruised: a trip with no bay stands at the roadside by the door, as it did then.
            else
            {
                // Before parking: cars drove door to door and nobody's car waits anywhere; those on the road go home to their own.
                foreach (Journey j in m_OnTheWay.Values)
                {
                    PlaceRef home = j.Trip.To.Kind == PlaceKind.Home ? j.Trip.To : j.Trip.From;
                    j.HomeId = home.Kind == PlaceKind.Home ? home.Id : -1;
                    j.Home = home.Position.xz;
                }
            }

            // Version 4 (#590): trips on foot that arrived. Older saves count them from nought.
            if (version >= 4)
            {
                Stats.WalksArrived = r.ReadInt32();
            }

            if (binding == 1 && sim != null)
            {
                // Following the loaded traffic from its first step, as the saved trips were.
                var agents = new List<int>(m_OnTheWay.Keys);
                agents.Sort();
                foreach (int agent in agents)
                {
                    if (agent >= sim.Agents.Count || sim.Agents[agent].Finished)
                    {
                        Settle(agent, tick);
                    }
                }

                m_Bound = sim;
                m_Locator = new LaneLocator(sim.Network);
                sim.TripEnded += OnTripEnded;
            }
            else if (binding != 0)
            {
                m_Stale = true;
                m_FollowTo = binding == 2 ? sim : null;
            }
        }

        static void WriteTrip(System.IO.BinaryWriter w, System.Action<Unity.Entities.Entity> writeEntity, System.Action<float3> writeFloat3, in TripRequest t)
        {
            w.Write(t.TripId);
            writeEntity(t.Household);
            w.Write(t.HouseholdId);
            w.Write(t.PersonId);
            w.Write(t.DepartCalendarMs);
            w.Write((byte)t.From.Kind);
            w.Write(t.From.Id);
            writeFloat3(t.From.Position);
            w.Write((byte)t.To.Kind);
            w.Write(t.To.Id);
            writeFloat3(t.To.Position);
            w.Write((byte)t.Purpose);
            w.Write(t.CarAvailable);
            w.Write((byte)t.Mode);
            w.Write(t.Weight);
        }

        static TripRequest ReadTrip(System.IO.BinaryReader r, System.Func<Unity.Entities.Entity> readEntity, System.Func<float3> readFloat3)
        {
            var t = new TripRequest
            {
                TripId = r.ReadUInt64(),
                Household = readEntity(),
                HouseholdId = r.ReadUInt32(),
                PersonId = r.ReadUInt64(),
                DepartCalendarMs = r.ReadInt64(),
            };
            var fromKind = (PlaceKind)r.ReadByte();
            int fromId = r.ReadInt32();
            t.From = new PlaceRef(fromKind, fromId, readFloat3());
            var toKind = (PlaceKind)r.ReadByte();
            int toId = r.ReadInt32();
            t.To = new PlaceRef(toKind, toId, readFloat3());
            t.Purpose = (TripPurpose)r.ReadByte();
            t.CarAvailable = r.ReadByte();
            t.Mode = (PeopleMode)r.ReadByte();
            t.Weight = r.ReadUInt16();
            return t;
        }
    }
}
