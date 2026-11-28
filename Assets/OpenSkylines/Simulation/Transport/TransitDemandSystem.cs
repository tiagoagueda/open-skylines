using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Routing;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.Accessibility;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Where public transport demand comes from: every trip the people model
    /// hands out chooses how it is made, by <see cref="ModeChoice"/> on
    /// walking, cycling, driving (when the household has a car), a taxi
    /// (when one waits at a rank in reach, <see cref="TaxiSystem"/>) and the best
    /// public transport journey the multi-modal <see cref="RouteSearch"/>
    /// finds on the streets and the lines running now (issue #181). Trips that go by public transport pay their fare;
    /// one in <see cref="TransitSampling.Factor"/> rides the buses as a
    /// <see cref="Rider"/> and is reported back when it arrives, the others
    /// at once with the planned journey time. Walking, cycling and driving
    /// trips keep going to the trip stand-in (or traffic) with their mode set.
    /// Runs between handing out the trips and the stand-in, every tick; all
    /// draws come from the trip's own seeded random number, so it replays the same.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(TripDispatchSystem))]
    [UpdateBefore(typeof(TripStandInSystem))]
    public sealed partial class TransitDemandSystem : SystemBase
    {
        public const uint StreamId = 0x5452414Eu;

        readonly Dictionary<Rider, TripRequest> m_Riding = new Dictionary<Rider, TripRequest>();
        readonly List<TripRequest> m_Keep = new List<TripRequest>();
        readonly RouteNetwork m_Routes = new RouteNetwork();
        Core.Traffic.TrafficNetwork m_RouteStreets;
        TravelGraph m_RouteWalk;

        // Cycling over the streets for mode choice (issue #177): its own route network (walking and cycling layers, no lines).
        readonly RouteNetwork m_BikeRoutes = new RouteNetwork();
        Core.Traffic.TrafficNetwork m_BikeStreets;
        TravelGraph m_BikeWalk, m_BikeLayer;
        BikeComfort m_BikeComfort;
        BikeRouteCosts m_BikeCosts;
        ModeChoiceParams m_BikeCostsFor;

        /// <summary>Riders on their way now.</summary>
        public int Riding => m_Riding.Count;

        /// <summary>For saves: the trip each rider stands for (see <see cref="TransitRunsSaveSection"/>).</summary>
        internal IReadOnlyDictionary<Rider, TripRequest> RidingTrips => m_Riding;

        /// <summary>A loaded game's riders and their trips.</summary>
        internal void RestoreRiding(List<(Rider rider, TripRequest trip)> riding)
        {
            m_Riding.Clear();
            foreach ((Rider rider, TripRequest trip) in riding)
            {
                m_Riding[rider] = trip;
            }
        }

        protected override void OnCreate()
        {
            RequireForUpdate<PeopleSingleton>();
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            Entity singleton = SystemAPI.GetSingletonEntity<PeopleSingleton>();
            BusService buses = TransportSystem.Of(World)?.Buses;
            DynamicBuffer<TripOutcome> inbox = EntityManager.GetBuffer<TripOutcome>(singleton);

            if (buses != null)
            {
                foreach ((Rider rider, bool arrived, ulong tick) in buses.TakeFinished())
                {
                    if (m_Riding.TryGetValue(rider, out TripRequest trip))
                    {
                        m_Riding.Remove(rider);
                        int seconds = (int)math.ceil((tick - rider.StartTick) / (double)SimConstants.TicksPerSecond + rider.EgressSeconds);
                        inbox.Add(Outcome(trip, TravelMode.PublicTransport, seconds, arrived));
                    }
                }
            }
            else if (m_Riding.Count > 0)
            {
                // The buses went (a new game): nobody is riding any more.
                m_Riding.Clear();
            }

            // Taxi rides that ended (issue #184): dropped off, or no taxi came.
            TaxiSystem taxis = TaxiSystem.Of(World);
            taxis?.TakeOutcomes(inbox, buses?.Book.Modes);
            // Shared bikes and scooters (issue #175): the stations' stock as it is now.
            BikeShareFleet sharing = BikeShareSystem.Of(World)?.Fleet;
            // Car ferries (issue #215): a way over the water for drivers.
            FerrySystem ferries = FerrySystem.Of(World);
            // Ride-hailing, robotaxis and shared cars (issues #422 to #424).
            OnDemandSystem onDemand = OnDemandSystem.Of(World);

            DynamicBuffer<TripRequest> outbox = EntityManager.GetBuffer<TripRequest>(singleton);
            if (outbox.Length == 0)
            {
                return;
            }

            TransitRules rules = TransitRules.Current;
            // Rain, snow, ice, heat and wind put people off walking and cycling (issue #339): the simulated weather, saved, so choices replay.
            float walkWeather = 1f, bikeWeather = 1f;
            if (SystemAPI.TryGetSingleton(out Core.Sky.WeatherNow weatherNow))
            {
                walkWeather = Core.Sky.WeatherEffects.WalkWeatherFactor(weatherNow.State);
                bikeWeather = Core.Sky.WeatherEffects.BikeWeatherFactor(weatherNow.State);
            }

            FareRules fares = FaresInForce(rules);
            // Cable cars, funiculars and lifts (IPeopleMover) are planned with the buses, trams and trains.
            List<IPeopleMover> movers = PeopleMoversOf();
            TransitGraph graph = GraphWithMovers(buses, movers);
            // Multimodal hubs (issue #195): their stops change inside the hub, shorter and with a smaller penalty.
            TransitHubSystem.Of(World)?.Hubs.ApplyTo(graph);
            // One route graph for the whole trip (issue #181): the walk through the streets, the waits, rides and changes.
            RouteNetwork routes = RoutesFor(graph);
            RouteCosts routeCosts = RouteCosts.From(rules.ModeChoice);
            // Comfort (issue #178): crowding aboard, the weather on walks and at open stops, hills on foot.
            routeCosts.TravelComfort = ComfortFor(buses, rules.ModeChoice, walkWeather, bikeWeather);
            TrafficTravelTimes driving = World.GetExistingSystemManaged<TrafficSystem>()?.TravelTimes;
            BufferLookup<Person> members = GetBufferLookup<Person>(true);
            // Whose cars are electric: their kilometres cost less (issue #575).
            ComponentLookup<Household> carOwners = GetComponentLookup<Household>(true);
            long day = GameCalendar.DayNumber(clock.CalendarMs);
            HouseholdTraffic inTraffic = HouseholdTrafficSystem.Of(World);
            // Tolls and parking charges for the car (issue #176).
            BeginCarCharges(rules);
            // Park-and-ride and bike-and-ride sites and the vehicles left at them (issue #180).
            BeginParkAndRide(graph, day);
            m_Keep.Clear();
            for (int i = 0; i < outbox.Length; i++)
            {
                TripRequest t = outbox[i];
                if (t.Mode == TravelMode.None && t.Purpose == TripPurpose.Home && inTraffic != null && inTraffic.HasCarAway(t.HouseholdId, t.PersonId))
                {
                    // The car this person drove there is parked where they are: it comes home with them.
                    t.Mode = TravelMode.Car;
                }

                if (t.Mode != TravelMode.None)
                {
                    m_Keep.Add(t);
                    continue;
                }

                // Their car or bike is at a park-and-ride site: back there by public transport, then home in it (issue #180).
                if (ParkAndRideHome(t, routeCosts, fares, graph, members, day, buses, movers, clock, inbox))
                {
                    continue;
                }

                float3 from = t.From.Position, to = t.To.Position;
                float metres = math.distance(from.xz, to.xz);
                Journey journey = routes?.Find(new RouteQuery(from.x, from.z, to.x, to.z, RouteModes.Walk | RouteModes.Transit), routeCosts)?.ToJourney();
                (int age, bool student) = AgeOf(members, t.Household, t.PersonId, (int)day);
                bool commute = t.Purpose == TripPurpose.Work || t.Purpose == TripPurpose.School
                    || (t.Purpose == TripPurpose.Home && (t.From.Kind == PlaceKind.Work || t.From.Kind == PlaceKind.School));
                long fare = journey == null ? 0 : fares.FareFor(journey, fares.GroupOf(age, student), commute, graph);

                // A taxi: the nearest waiting one, if any is free and within reach.
                float taxiWait = 0f;
                bool taxi = taxis != null && taxis.Fleet.Quote(from.x, from.z, out taxiWait);

                float carSeconds = 0f;
                if ((t.CarAvailable != 0 || taxi || onDemand != null) && driving != null)
                {
                    int s = driving.DriveSeconds(new MapPoint((int)math.round(from.x), (int)math.round(from.z)), new MapPoint((int)math.round(to.x), (int)math.round(to.z)));
                    carSeconds = s > 0 ? s : 0f;
                }

                // A car ferry (issue #215): drive to a pier, cross, drive on, when that beats the road or there is no road.
                FerryCarQuote ferryCar = default;
                if (t.CarAvailable != 0 && ferries != null && driving != null)
                {
                    FerryCarQuote q = ferries.QuoteCar(from, to, driving, rules.ModeChoice.ValueOfTimeCentsPerHour, clock.CalendarMs);
                    if (FerryService.BeatsRoad(q, carSeconds, 0, rules.ModeChoice.ValueOfTimeCentsPerHour))
                    {
                        ferryCar = q;
                    }
                }

                var options = new TripOptions
                {
                    Metres = metres,
                    CarAvailable = t.CarAvailable != 0,
                    CarElectricPermille = t.CarAvailable != 0 && carOwners.TryGetComponent(t.Household, out Household carOwner)
                        ? OpenSkylines.Core.Transport.CarCosts.ElectricPermille(new OpenSkylines.Core.Transport.CarOwnership.Fleet(carOwner.Cars, carOwner.ElectricCars)) : 0,
                    CarSeconds = ferryCar.Ok ? ferryCar.Seconds : carSeconds,
                    CarChargesCents = CarChargesFor(t, from, to) + (ferryCar.Ok ? ferryCar.FareCents : 0),
                    Transit = journey,
                    FareCents = fare,
                    WalkWeatherFactor = walkWeather,
                    BikeWeatherFactor = bikeWeather,
                    TaxiAvailable = taxi,
                    TaxiWaitSeconds = taxiWait,
                    TaxiFareCents = taxi ? rules.Taxis.FareCents(metres * TaxiFleet.DetourFactor, carSeconds > 0f ? carSeconds : ModeChoice.EstimateCarSeconds(metres)) : 0,
                    // Bikes are owned by household, ridden by those of cycling age (issue #177).
                    NoOwnBike = !BikeOwnership.HasOwnBike(t.HouseholdId, age, rules.ModeChoice),
                };
                CycleOverStreets(ref options, from, to, rules.ModeChoice);
                options.ClimbMetres = ClimbOf(from, to);
                AddParkAndRideOptions(ref options, t, from, to, routeCosts, fares, graph, age, student, commute);
                // A shared bike or scooter: one at a station in reach, a station with room near the door.
                BikeShareQuote shared = default;
                if (sharing != null && sharing.StationCount > 1 && metres <= rules.ModeChoice.MaxBikeMetres && BikeOwnership.CyclingAge(age, rules.ModeChoice))
                {
                    shared = sharing.QuoteBest(from.x, from.z, to.x, to.z, rules.ModeChoice.ValueOfTimeCentsPerHour);
                    options.SharedAvailable = shared.Ok;
                    options.SharedWalkMetres = shared.WalkMetres;
                    options.SharedRideSeconds = shared.RideSeconds;
                    options.SharedFareCents = shared.FareCents;
                }

                // A ride booked by app or a shared car, under the rules where the trip starts (#422 to #424).
                AddOnDemandOptions(ref options, onDemand, from, to, age, clock.CalendarMs, rules.ModeChoice.ValueOfTimeCentsPerHour,
                    out RideQuote rideQuote, out CarShareQuote carShareQuote, out OnDemandPolicy onDemandAt);

                double draw = SimRandom.ForKey(clock.WorldSeed, StreamId, (long)day, t.TripId ^ (t.PersonId * 0x9E3779B97F4A7C15UL)).NextDouble();
                ModeChoiceResult choice = ModeChoice.Choose(options, rules.ModeChoice, draw);
                int weight = math.max(1, (int)t.Weight);
                buses?.Book.Modes.Add(choice.Mode, weight);
                if (journey == null && metres > 800f && buses != null)
                {
                    buses.Book.Modes.NoTransitJourney += weight;
                }

                if (choice.Mode == TripMode.SharedBike)
                {
                    // As many ride as there are vehicles and docks for them (#541).
                    int taken = sharing.Take(shared, weight, clock.Tick);
                    if (taken > 0)
                    {
                        if (taken < weight)
                        {
                            // The rest choose again, as a trip of their own after these, with the stations' stock as it is now.
                            buses?.Book.Modes.Add(TripMode.SharedBike, taken - weight);
                            // Tagged as split off, so the person's commute counts once (the statistics still count both by weight).
                            TripRequest rest = t;
                            rest.TripId = TripSampling.SplitOff(t.TripId);
                            rest.Weight = (ushort)(weight - taken);
                            outbox.Add(rest);
                            t.Weight = (ushort)taken;
                        }

                        // Not ridden as a traffic agent yet: the vehicles move between stations, the trip takes its planned time.
                        int seconds = (int)math.ceil(JourneyPlanner.WalkSeconds(shared.WalkMetres) + shared.RideSeconds);
                        inbox.Add(Outcome(t, TravelMode.Bike, seconds, true));
                        continue;
                    }

                    // None left after all (those before took them): they choose again without one, and go as that says.
                    buses?.Book.Modes.Add(TripMode.SharedBike, -weight);
                    options.SharedAvailable = false;
                    choice = ModeChoice.Choose(options, rules.ModeChoice, draw);
                    buses?.Book.Modes.Add(choice.Mode, weight);
                }

                if (GoOnDemand(t, choice.Mode, onDemand, options, rideQuote, carShareQuote, onDemandAt, weight, clock.CalendarMs, inbox))
                {
                    continue;
                }

                if (choice.Mode == TripMode.Taxi)
                {
                    // The fleet reports the ride back when it ends (TakeOutcomes above).
                    taxis.Hail(t, clock.Tick);
                    continue;
                }

                if (GoParkAndRide(t, choice.Mode, weight, day, buses, movers, clock, inbox))
                {
                    continue;
                }

                if (choice.Mode == TripMode.PublicTransport && PeopleMovers.Uses(movers, journey))
                {
                    // People movers are not run vehicle by vehicle (a cabin every few seconds): the journey takes its planned time.
                    int first = journey.Legs[0].Line;
                    IPeopleMover owner = PeopleMovers.OwnerOf(movers, first);
                    if (owner != null) owner.ChargeFare(first, fare * weight);
                    else buses?.ChargeFare(first, fare * weight);
                    PeopleMovers.CountRiders(movers, journey, weight);
                    inbox.Add(Outcome(t, TravelMode.PublicTransport, (int)math.ceil(journey.TotalSeconds), true));
                    continue;
                }

                if (choice.Mode == TripMode.Car && ferryCar.Ok)
                {
                    // Over the water on a car ferry: not driven through traffic until boats are agents (#214); the trip takes its planned time.
                    ferries.TakeCar(ferryCar, weight, clock.CalendarMs);
                    inbox.Add(Outcome(t, TravelMode.Car, (int)math.ceil(ferryCar.Seconds), true));
                    continue;
                }

                if (choice.Mode != TripMode.PublicTransport || buses == null)
                {
                    t.Mode = choice.Mode switch
                    {
                        TripMode.Walk => TravelMode.Walk,
                        TripMode.Bike => TravelMode.Bike,
                        TripMode.Car => TravelMode.Car,
                        _ => TravelMode.PublicTransport,
                    };
                    m_Keep.Add(t);
                    continue;
                }

                buses.ChargeFare(journey.Legs[0].Line, fare * weight);
                int factor = TransitSampling.Factor(clock.CalendarMsPerTick, weight);
                buses.Book.TripsPerRider = TransitSampling.RealTripsPerRider(clock.CalendarMsPerTick, weight);
                if (TransitSampling.Rides(t.TripId, t.PersonId, factor))
                {
                    var rider = new Rider
                    {
                        TripId = t.TripId,
                        FarePaidCents = fare,
                        EgressSeconds = journey.AccessSeconds + journey.TransferWalkSeconds + journey.EgressSeconds,
                    };
                    rider.Legs.AddRange(journey.Legs);
                    if (buses.AddRider(rider, clock.Tick))
                    {
                        m_Riding[rider] = t;
                        continue;
                    }
                }

                inbox.Add(Outcome(t, TravelMode.PublicTransport, (int)math.ceil(journey.TotalSeconds), true));
            }

            outbox.Clear();
            foreach (TripRequest t in m_Keep)
            {
                outbox.Add(t);
            }
        }

        /// <summary>The ruleset's fares with the player's over them (<see cref="FareState"/>).</summary>
        FareRules FaresInForce(TransitRules rules) => FareState.Effective(EntityManager, rules.Fares);

        readonly List<IPeopleMover> m_Movers = new List<IPeopleMover>();
        int m_SystemCount = -1;
        TransitGraph m_MergedBuses;
        readonly List<TransitGraph> m_MergedMovers = new List<TransitGraph>();
        TransitGraph m_Merged;

        /// <summary>The world's people movers (systems implementing <see cref="IPeopleMover"/>), by kind.</summary>
        List<IPeopleMover> PeopleMoversOf()
        {
            if (World.Systems.Count != m_SystemCount)
            {
                m_SystemCount = World.Systems.Count;
                m_Movers.Clear();
                foreach (ComponentSystemBase system in World.Systems)
                {
                    if (system is IPeopleMover mover)
                    {
                        m_Movers.Add(mover);
                    }
                }

                m_Movers.Sort((a, b) => a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind) : string.CompareOrdinal(a.GetType().FullName, b.GetType().FullName));
            }

            return m_Movers;
        }

        /// <summary>
        /// Cycling the trip over the streets (issue #177; docs/design/ROUTING.md,
        /// "Cycling for mode choice"): a <c>Walk | Bike</c> search on the cycling
        /// layer (hills in its times, motorways left out) with cycle lanes preferred
        /// (<see cref="BikeRouteCosts"/>), its seconds and generalised seconds into
        /// <paramref name="o"/>. Only for people with a bike of their own and trips
        /// within cycling range. With streets but no route that cycles, cycling is
        /// out (<see cref="TripOptions.NoBikeRoute"/>); without streets (or a walk
        /// beats any ride) the straight-line estimate stays. The layer is rebuilt
        /// from the saved traffic network when it changes, so a loaded game chooses the same.
        /// </summary>
        void CycleOverStreets(ref TripOptions o, float3 from, float3 to, ModeChoiceParams p)
        {
            if (o.NoOwnBike || o.Metres > p.MaxBikeMetres)
            {
                return;
            }

            TrafficSystem traffic = World.GetExistingSystemManaged<TrafficSystem>();
            Core.Traffic.TrafficNetwork streets = traffic != null && !traffic.DemoActive ? traffic.Sim?.Network : null;
            if (streets != m_BikeStreets)
            {
                m_BikeStreets = streets;
                m_BikeComfort = new BikeComfort();
                m_BikeWalk = streets == m_RouteStreets && m_RouteWalk != null ? m_RouteWalk : AccessGraphBuilder.Build(streets, AccessMode.Walk);
                m_BikeLayer = AccessGraphBuilder.Build(streets, AccessMode.Bike, m_BikeComfort);
                m_BikeCosts = null;
            }

            if (m_BikeLayer == null || m_BikeLayer.EdgeCount == 0)
            {
                return;
            }

            if (m_BikeCosts == null || m_BikeCostsFor != p)
            {
                m_BikeCosts = BikeRouteCosts.From(p, m_BikeComfort);
                m_BikeCostsFor = p;
            }

            m_BikeRoutes.Update(m_BikeWalk, m_BikeLayer, null, null);
            var q = new RouteQuery(from.x, from.z, to.x, to.z, RouteModes.Walk | RouteModes.Bike) { MaxCost = 2f * 3600f };
            RouteResult r = m_BikeRoutes.Find(q, m_BikeCosts);
            if (r == null)
            {
                o.NoBikeRoute = true;
            }
            else if (r.UsesBike)
            {
                o.BikeSeconds = r.Seconds;
                o.BikeGeneralisedSeconds = r.GeneralisedSeconds;
            }
        }

        readonly RouteComfort m_Comfort = new RouteComfort();

        /// <summary>
        /// Comfort for this tick's searches (issue #178): each line's crowding from
        /// the riders its vehicles carry now (the mean over those carrying anyone,
        /// against the vehicle type's seats, comfort and crush capacities), the
        /// weather, and ground heights for hills. All from saved state (the runs
        /// and their riders, the weather, the terrain), so choices replay.
        /// </summary>
        RouteComfort ComfortFor(BusService buses, ModeChoiceParams p, float walkWeather, float bikeWeather)
        {
            RouteComfort c = m_Comfort;
            c.Params = p.Comfort ?? c.Params;
            c.WalkWeather = walkWeather;
            c.BikeWeather = bikeWeather;
            c.HeightAt = Core.Terrain.MapSession.HasMap ? Core.Terrain.MapSession.GroundHeight : null;
            c.ClearHeights();
            c.ClearCrowding();
            if (buses != null)
            {
                foreach (BusService.Line line in buses.Lines)
                {
                    if (line.Type == null) continue;
                    int carrying = 0, riders = 0, seats = 0, comfort = 0, capacity = 0;
                    foreach (BusService.Run run in line.Runs)
                    {
                        int n = run.Load.Passengers;
                        if (n <= 0) continue;
                        carrying++;
                        riders += n;

                        // A mixed fleet (#190): the vehicles carrying people, as they are.
                        Core.Transit.TransitVehicleType type = line.TypeOf(run);
                        seats += type.Seats;
                        comfort += type.ComfortCapacity;
                        capacity += type.Capacity;
                    }

                    if (carrying > 0)
                    {
                        c.SetLineLoad(line.Number, riders / (float)carrying, seats / carrying, comfort / carrying, capacity / carrying);
                    }
                }
            }

            return c;
        }

        /// <summary>Metres a trip climbs from its start's ground to its end's (0 going down, or without a map).</summary>
        static float ClimbOf(float3 from, float3 to) =>
            Core.Terrain.MapSession.HasMap
                ? TripComfort.Climb(Core.Terrain.MapSession.GroundHeight(from.x, from.z), Core.Terrain.MapSession.GroundHeight(to.x, to.z))
                : 0f;

        // ---------------- Commute times by public transport (issue #179) ----------------

        /// <summary>Minute of a weekday whose headways a commute waits for: 8 in the morning.</summary>
        public const int CommuteMinute = 8 * 60;

        readonly TransitCommuteTable m_CommuteTable = new TransitCommuteTable();
        readonly Dictionary<int, int> m_CommuteHeadways = new Dictionary<int, int>();
        CommuteRouteCosts m_CommuteCosts;
        ModeChoiceParams m_CommuteCostsOf;

        /// <summary>
        /// Door-to-door seconds from <paramref name="from"/> to <paramref name="to"/> by
        /// public transport (or on foot, when that is better) on the route graph, waiting
        /// at the weekday morning's headways; -1 without lines or a way. The economy's
        /// commute times (TrafficTravelTimes.TransitSeconds) come from here; cached per
        /// pair of 200 m squares (<see cref="TransitCommuteTable"/>).
        /// </summary>
        public int CommuteTransitSeconds(MapPoint from, MapPoint to)
        {
            // The lines, headways and streets cannot change within a tick, and the economy asks
            // for every hiring candidate in one: refresh them once a tick, then only look up (issue #551).
            BusService buses = TransportSystem.Of(World)?.Buses;
            if (!m_HasCommuteClock)
            {
                m_CommuteClock = GetEntityQuery(typeof(SimClock));
                m_HasCommuteClock = true;
            }

            ulong tick = m_CommuteClock.IsEmptyIgnoreFilter ? ulong.MaxValue : m_CommuteClock.GetSingleton<SimClock>().Tick;
            Core.Traffic.TrafficNetwork streets = World.GetExistingSystemManaged<TrafficSystem>()?.Sim?.Network;
            if (tick != ulong.MaxValue && tick == m_CommuteRefreshTick && buses == m_CommuteBuses && streets == m_CommuteStreets)
            {
                return m_CommuteRoutes == null ? -1 : m_CommuteTable.Lookup(from.X, from.Z, to.X, to.Z);
            }

            m_CommuteRefreshTick = tick;
            m_CommuteBuses = buses;
            m_CommuteStreets = streets;
            m_CommuteRoutes = null;
            RouteNetwork routes = RoutesFor(GraphWithMovers(buses, PeopleMoversOf()));
            if (routes == null)
            {
                return -1;
            }

            // Each bus, tram and train line's headway at the morning peak, by its timetable and fleet, as they are now.
            m_CommuteHeadways.Clear();
            if (buses != null)
            {
                foreach (BusService.Line bus in buses.Lines)
                {
                    int wanted = bus.Def?.Timetable?.HeadwayAt(ServiceDay.Weekday, CommuteMinute) ?? 0;
                    m_CommuteHeadways[bus.Number] = bus.Plan.HeadwayWith(bus.Runs.Count, wanted);
                }
            }

            ModeChoiceParams p = TransitRules.Current.ModeChoice;
            if (m_CommuteCosts == null || p != m_CommuteCostsOf)
            {
                m_CommuteCostsOf = p;
                m_CommuteCosts = CommuteRouteCosts.From(p, CommuteHeadway);
            }

            m_CommuteTable.Refresh(routes, m_CommuteCosts);
            m_CommuteRoutes = routes;
            return m_CommuteTable.Lookup(from.X, from.Z, to.X, to.Z);
        }

        EntityQuery m_CommuteClock;
        bool m_HasCommuteClock;
        ulong m_CommuteRefreshTick = ulong.MaxValue;
        BusService m_CommuteBuses;
        Core.Traffic.TrafficNetwork m_CommuteStreets;
        RouteNetwork m_CommuteRoutes;

        /// <summary>A bus, tram or train line's headway at <see cref="CommuteMinute"/> on a weekday; 0 for the people movers (they wait as now).</summary>
        int CommuteHeadway(RouteLine line) =>
            line.Id < PeopleMovers.LineIdBase && m_CommuteHeadways.TryGetValue(line.Id, out int headway) ? headway : 0;

        /// <summary>
        /// The multi-modal route graph (issue #181; docs/design/ROUTING.md) over
        /// the streets as walked (rebuilt when the traffic network changes, from
        /// the saved network, so a loaded game routes the same) and
        /// <paramref name="lines"/> (their headways copied in each tick); null
        /// without lines. Public transport journeys are searched on it, so the
        /// walks to, between and from stops follow the streets.
        /// </summary>
        RouteNetwork RoutesFor(TransitGraph lines)
        {
            if (lines == null || lines.Lines.Count == 0)
            {
                return null;
            }

            TrafficSystem traffic = World.GetExistingSystemManaged<TrafficSystem>();
            Core.Traffic.TrafficNetwork streets = traffic != null && !traffic.DemoActive ? traffic.Sim?.Network : null;
            if (streets != m_RouteStreets || m_RouteWalk == null && streets != null)
            {
                m_RouteStreets = streets;
                m_RouteWalk = AccessGraphBuilder.Build(streets, AccessMode.Walk);
            }

            m_Routes.Update(m_RouteWalk, null, null, lines);
            return m_Routes;
        }

        /// <summary>The buses' network with the movers' lines added; rebuilt only when one of them is.</summary>
        TransitGraph GraphWithMovers(BusService buses, List<IPeopleMover> movers)
        {
            TransitGraph own = buses?.Graph;
            bool any = false;
            foreach (IPeopleMover m in movers)
            {
                any |= m.Graph != null && m.Graph.Lines.Count > 0;
            }

            if (!any)
            {
                return own;
            }

            bool same = m_Merged != null && own == m_MergedBuses && m_MergedMovers.Count == movers.Count;
            for (int i = 0; same && i < movers.Count; i++)
            {
                same = movers[i].Graph == m_MergedMovers[i];
            }

            if (!same)
            {
                m_MergedBuses = own;
                m_MergedMovers.Clear();
                foreach (IPeopleMover m in movers)
                {
                    m_MergedMovers.Add(m.Graph);
                }

                m_Merged = PeopleMovers.Merge(own, m_MergedMovers);
            }

            return m_Merged;
        }

        static (int age, bool student) AgeOf(BufferLookup<Person> members, Entity household, ulong personId, int day)
        {
            if (members.TryGetBuffer(household, out DynamicBuffer<Person> people))
            {
                foreach (Person p in people)
                {
                    if (p.Id == personId)
                    {
                        return (Demography.AgeOn(p.BirthDay, day), p.Activity == Activity.Student || p.Activity == Activity.Pupil);
                    }
                }
            }

            return (30, false);
        }

        static TripOutcome Outcome(in TripRequest t, TravelMode mode, int seconds, bool arrived) => new TripOutcome
        {
            TripId = t.TripId,
            Household = t.Household,
            HouseholdId = t.HouseholdId,
            PersonId = t.PersonId,
            Purpose = t.Purpose,
            Mode = mode,
            TravelSeconds = seconds,
            Arrived = (byte)(arrived ? 1 : 0),
            Weight = t.Weight,
        };
    }
}
