using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Territory;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.Services;
using OpenSkylines.Simulation.Transport;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.People
{
    /// <summary>What the people from outside planned today (not saved: their trips are, in the day's schedule).</summary>
    public struct OutsideVisitorDay
    {
        public int Day;

        /// <summary>Trips planned in full (not only the sampled ones), by who makes them.</summary>
        public int CommuterTrips;
        public int VisitorTrips;
        public int FanTrips;

        /// <summary>Hotel guests arriving and leaving (issue #307), one trip a party.</summary>
        public int GuestTrips;

        /// <summary>Hotel guests' days in town (issue #308): trips planned in full, one a party a leg, and the parties in town.</summary>
        public int TouristTrips;
        public int TouristParties;

        /// <summary>Cruise ships alongside (issue #217) and their parties ashore (their trips are among <see cref="TouristTrips"/>).</summary>
        public int CruiseShips;
        public int CruiseParties;

        /// <summary>Ways in: roads off the map, stations and coach stops of lines that leave it.</summary>
        public int Roads;
        public int Stations;
        public int CoachStops;

        /// <summary>Ports with passenger berths and airports with air routes (#223): hotel guests come by them too.</summary>
        public int Ports;
        public int Airports;
    }

    /// <summary>
    /// People from outside travel in town (issue #212, docs/PEOPLE.md, "People
    /// from outside"). Each new day, after households plan theirs
    /// (<see cref="DayPlanSystem"/>) and the sports events theirs
    /// (<see cref="SportsEventSystem"/>), and before trips are handed out:
    /// <list type="number">
    /// <item>the ways in are gathered: the economy's road links off the map
    /// edge, and the stations and stops of train and coach lines that leave it
    /// (#211, #185);</item>
    /// <item>the economy's in-commuters (<see cref="EconomyWorld.InCommuterPlaces"/>)
    /// come in by their link to their job and leave after their shift; day
    /// visitors from around the city (the neighbouring municipalities'
    /// residents, <see cref="NeighbourSet"/>) go to the shops, restaurants and
    /// bars; the fans from outside of the day's sports events go to them
    /// (<see cref="OutsideVisitors"/>);</item>
    /// <item>the hotel guests in town spend their day out, from the hotel to
    /// sights, restaurants, shops and events and back (issue #308,
    /// <see cref="TourismSystem.PlanDay"/>); those at an event are among its
    /// fans from outside;</item>
    /// <item>their trips go into the day's schedule as ordinary trips of
    /// household <see cref="OutsideVisitors.HouseholdId"/>: mode choice, traffic
    /// (cars come in at the edge and leave by it, <see cref="HouseholdTraffic"/>),
    /// public transport and the stand-in carry them as residents', and they
    /// count in the day's travel statistics.</item>
    /// </list>
    /// Deterministic (inputs in order, draws keyed by seed, day and person),
    /// sampled at faster paces like every trip, and saved with the schedule.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(DayPlanSystem))]
    [UpdateAfter(typeof(SportsEventSystem))]
    [UpdateBefore(typeof(TripDispatchSystem))]
    public partial class OutsideVisitorSystem : SystemBase
    {
        /// <summary>What was planned on the last day planned in this session.</summary>
        public static OutsideVisitorDay Today { get; private set; }

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            RequireForUpdate<PeopleSingleton>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!clock.StartedNewDay) return;
            CompleteDependency();
            RunDay(EntityManager, clock, TransportSystem.Of(World)?.Buses);
        }

        /// <summary>Plans the day's trips of people from outside into the schedule: public so tests can run a day. Returns the trips added (the sampled ones).</summary>
        public static int RunDay(EntityManager em, in SimClock clock, BusService buses)
        {
            int day = (int)clock.DayNumber;
            using EntityQuery pq = em.CreateEntityQuery(typeof(PeopleSingleton));
            if (!pq.TryGetSingletonEntity<PeopleSingleton>(out Entity people)) return 0;
            if (AlreadyPlanned(em, people, day)) return 0;

            EconomyWorld economy = EconomySession.Current;
            List<Gateway> gateways = Gateways(economy, buses, out OutsideVisitorDay summary);
            summary.Day = day;
            TripExchange exchange = em.GetComponentData<TripExchange>(people);
            int sampleEvery = math.max(1, exchange.SampleEvery);
            var trips = new List<VisitorTrip>();
            List<OutsideCrowd> crowds = Crowds(em, day);
            List<VisitorVenue> venues = null;
            long capacity = 0;
            TourismPlan tour = null;
            if (economy != null)
            {
                // Hotel guests spend the day in town (issue #308); those going to one of today's events are among its fans from outside.
                venues = Venues(economy, out capacity);
                tour = TourismSystem.PlanDay(em, clock, sampleEvery, economy, venues, crowds);
                summary.TouristTrips = tour.PlannedTrips;
                summary.TouristParties = tour.Parties;
                summary.CruiseShips = tour.Cruise.Calls.Count;
                summary.CruiseParties = tour.CruiseParties;
                for (int i = 0; i < crowds.Count && i < tour.EventGuests.Length; i++)
                {
                    OutsideCrowd c = crowds[i];
                    c.People = math.max(0, c.People - tour.EventGuests[i]);
                    crowds[i] = c;
                }
            }

            if (gateways.Count > 0)
            {
                if (economy != null)
                {
                    var commuters = new List<InCommuterPlace>();
                    economy.InCommuterPlaces(commuters);
                    bool holiday = PublicHolidayCalendar.Current.IsHoliday(day);
                    summary.CommuterTrips = OutsideVisitors.PlanCommuters(day, clock.WorldSeed, sampleEvery, commuters, gateways, trips, holiday);

                    // The neighbours' day visitors come on a public holiday as on a Sunday (issue #760).
                    int visitors = OutsideVisitors.DayVisitors(RegionPopulation(), holiday ? 6 : OutsideVisitors.DayOfWeek(day), capacity);
                    summary.VisitorTrips = OutsideVisitors.PlanDayVisitors(day, clock.WorldSeed, sampleEvery, visitors, venues, gateways, trips);

                    // Hotel guests from beyond the neighbours check in and out (issue #307); booked the day before, so
                    // the same whether the economy's morning ran before this or not.
                    var moves = new List<GuestMove>();
                    economy.HotelGuestMoves(day, moves);
                    summary.GuestTrips = OutsideVisitors.PlanHotelGuests(day, clock.WorldSeed, sampleEvery, moves, gateways, trips);
                }

                summary.FanTrips = OutsideVisitors.PlanCrowds(day, clock.WorldSeed, sampleEvery, crowds, gateways, trips);
            }

            Today = summary;
            int touristTrips = tour?.Trips.Count ?? 0;
            if (trips.Count + touristTrips == 0) return 0;

            long dayStart = (long)day * GameCalendar.MsPerDay;
            var added = new List<TripRequest>(trips.Count + touristTrips);
            foreach (VisitorTrip t in trips) added.Add(ToRequest(t, dayStart));
            if (tour != null)
            {
                foreach (TouristTrip t in tour.Trips) added.Add(TourismSystem.ToRequest(t, dayStart));
            }

            Merge(em, people, added, day);
            return added.Count;
        }

        /// <summary>Whether today's trips from outside are in the schedule already (a day started again, as after loading at midnight).</summary>
        static bool AlreadyPlanned(EntityManager em, Entity people, int day)
        {
            long dayStart = (long)day * GameCalendar.MsPerDay;
            TripExchange exchange = em.GetComponentData<TripExchange>(people);
            DynamicBuffer<ScheduledTrip> schedule = em.GetBuffer<ScheduledTrip>(people, true);
            for (int i = math.max(0, exchange.Cursor); i < schedule.Length; i++)
            {
                TripRequest t = schedule[i].Trip;
                if (t.Purpose != TripPurpose.Home && t.DepartCalendarMs >= dayStart && OutsideVisitors.IsOutsideTrip(t.HouseholdId, t.PersonId)) return true;
            }

            return false;
        }

        /// <summary>The ways in, in a fixed order: road, sea and air links by id (#223), then stations and coach stops by key.</summary>
        static List<Gateway> Gateways(EconomyWorld economy, BusService buses, out OutsideVisitorDay summary)
        {
            summary = default;
            var list = new List<Gateway>();
            if (economy != null)
            {
                foreach (ExternalLink l in economy.Links)
                {
                    // A one-way road out of the map brings nobody in (CommutersPerDay below 0); nor
                    // does a port without passenger berths or an airfield no airliner lands at (#223).
                    if (l.View.CommutersPerDay < 0) continue;
                    if (l.View.Mode == TransportMode.Road)
                    {
                        list.Add(new Gateway { Kind = GatewayKind.Road, Id = l.Id, Position = l.View.Position });
                        summary.Roads++;
                    }
                    else if (l.View.Mode == TransportMode.Sea || l.View.Mode == TransportMode.Air)
                    {
                        bool sea = l.View.Mode == TransportMode.Sea;
                        list.Add(new Gateway { Kind = sea ? GatewayKind.Sea : GatewayKind.Air, Id = l.Id, Position = l.View.Position });
                        if (sea) summary.Ports++;
                        else summary.Airports++;
                    }
                }
            }

            if (buses != null)
            {
                var stops = new SortedDictionary<(int kind, long key), Gateway>();
                foreach (BusService.Line line in buses.Lines)
                {
                    if (line == null || line.OutsideIndex < 0 || line.Suspended || line.Type == null || !OutsideLinks.CanLeaveMap(line.Type.Mode)) continue;
                    GatewayKind kind = OutsideLinks.ByRail(line.Type.Mode) ? GatewayKind.Rail : GatewayKind.Coach;
                    for (int i = 0; i < line.Round.Count; i++)
                    {
                        BusService.Point p = line.Round[i];
                        if (i == line.OutsideIndex || CoachLinks.IsEdgeKey(p.Key)) continue;
                        stops[((int)kind, p.Key)] = new Gateway
                        {
                            Kind = kind,
                            Id = (int)(p.Key ^ (p.Key >> 32)),
                            Position = new MapPoint((int)math.round(p.Position.x), (int)math.round(p.Position.y)),
                        };
                    }
                }

                foreach (Gateway g in stops.Values)
                {
                    list.Add(g);
                    if (g.Kind == GatewayKind.Rail) summary.Stations++;
                    else summary.CoachStops++;
                }
            }

            return list;
        }

        /// <summary>The economy's shops, restaurants and bars open today (<see cref="TripVenues.From"/>), and what they take in a day together.</summary>
        static List<VisitorVenue> Venues(EconomyWorld economy, out long capacity)
        {
            capacity = 0;
            var list = new List<VisitorVenue>();
            TripVenues venues = TripVenues.From(economy);
            for (int k = 0; k < 3; k++)
            {
                foreach (Venue v in venues.Of((VenueKind)k))
                {
                    list.Add(new VisitorVenue { Kind = v.Kind, FirmId = v.FirmId, Position = v.Position, Hours = v.Hours, CapacityPerDay = v.CapacityPerDay });
                    capacity += v.CapacityPerDay;
                }
            }

            return list;
        }

        /// <summary>People living around the city: the neighbouring municipalities', else <see cref="OutsideVisitors.DefaultRegionPopulation"/>.</summary>
        static long RegionPopulation()
        {
            NeighbourSet neighbours = Core.Terrain.MapSession.Current == null ? null : NeighbourSession.Of(Core.Terrain.MapSession.Current);
            if (neighbours == null || neighbours.Count == 0) return OutsideVisitors.DefaultRegionPopulation;
            long sum = 0;
            foreach (NeighbourMunicipality n in neighbours.Summed) sum += math.max(0, n.Population); // a governed neighbour's people are the city's (issue #305)
            return sum;
        }

        /// <summary>The fans from outside of today's sports events (<see cref="SportsEventRecord.Visitors"/>), events in the log's order.</summary>
        static List<OutsideCrowd> Crowds(EntityManager em, int day)
        {
            var crowds = new List<OutsideCrowd>();
            SportsEventLog log = SportsEventSystem.Log(em);
            Dictionary<int, ServiceBuilding> byId = null;
            foreach (SportsEventRecord r in log.Recent)
            {
                if (r.Day != day || r.Visitors <= 0) continue;
                if (byId == null)
                {
                    byId = new Dictionary<int, ServiceBuilding>();
                    foreach (ServiceBuilding b in ServiceBuildings.All(em)) byId[b.Id] = b;
                }

                if (!byId.TryGetValue(r.VenueId, out ServiceBuilding venue)) continue;
                int duration = 120;
                ServiceType type = ServiceRegistry.Current?.Find(venue.TypeKey);
                if (type != null)
                {
                    foreach (SportsEventSpec spec in type.Events)
                    {
                        if (spec.Kind == r.Kind && spec.Name == r.Name && spec.StartMinute == r.StartMinute)
                        {
                            duration = spec.DurationMinutes;
                            break;
                        }
                    }
                }

                crowds.Add(new OutsideCrowd
                {
                    VenueId = r.VenueId,
                    Position = new MapPoint((int)math.round(venue.Position.x), (int)math.round(venue.Position.y)),
                    StartMinute = r.StartMinute,
                    DurationMinutes = duration,
                    People = r.Visitors,
                });
            }

            return crowds;
        }

        /// <summary>A planned trip as the people's trip exchange carries it: the gateway is an <see cref="PlaceKind.Outside"/> place.</summary>
        public static TripRequest ToRequest(in VisitorTrip t, long dayStartMs)
        {
            var gate = new PlaceRef(PlaceKind.Outside, t.Gateway.Id, new float3(t.Gateway.Position.X, 0f, t.Gateway.Position.Z));
            PlaceKind kind = t.Visit switch
            {
                VisitPurpose.Work => PlaceKind.Work,
                VisitPurpose.Shopping => PlaceKind.Shops,
                _ => PlaceKind.Leisure,
            };
            var place = new PlaceRef(kind, t.PlaceId, new float3(t.Place.X, 0f, t.Place.Z));
            return new TripRequest
            {
                Household = Entity.Null,
                HouseholdId = OutsideVisitors.HouseholdId,
                PersonId = t.PersonId,
                DepartCalendarMs = dayStartMs + t.DepartMinute * GameCalendar.MsPerMinute,
                From = t.Inbound ? gate : place,
                To = t.Inbound ? place : gate,
                Purpose = t.Purpose switch
                {
                    VisitPurpose.Work => TripPurpose.Work,
                    VisitPurpose.Shopping => TripPurpose.Shopping,
                    VisitPurpose.Leisure => TripPurpose.Leisure,
                    _ => TripPurpose.Home,
                },
                CarAvailable = (byte)(t.Car ? 1 : 0),
                Weight = (ushort)math.clamp(t.Weight, 1, ushort.MaxValue),
            };
        }

        /// <summary>Puts the trips into the day's schedule, in departure order, numbered again as <see cref="DayPlanSystem"/> numbers them.</summary>
        static void Merge(EntityManager em, Entity people, List<TripRequest> added, int day)
        {
            TripExchange exchange = em.GetComponentData<TripExchange>(people);
            DynamicBuffer<ScheduledTrip> schedule = em.GetBuffer<ScheduledTrip>(people);
            int cursor = math.clamp(exchange.Cursor, 0, schedule.Length);
            var list = new NativeList<TripRequest>(schedule.Length - cursor + added.Count, Allocator.Temp);
            for (int i = cursor; i < schedule.Length; i++) list.Add(schedule[i].Trip);
            long nextDayMs = ((long)day + 1) * GameCalendar.MsPerDay;
            foreach (TripRequest t in added)
            {
                list.Add(t);
                if (t.DepartCalendarMs < nextDayMs) exchange.PlannedToday += t.Weight;
            }

            list.Sort(new DayPlanner.DepartureOrder());
            schedule.Clear();
            schedule.ResizeUninitialized(list.Length);
            ulong dayBits = (ulong)(uint)day << 32;
            for (int i = 0; i < list.Length; i++)
            {
                TripRequest t = list[i];
                t.TripId = dayBits | (uint)i;
                schedule[i] = new ScheduledTrip { Trip = t };
            }

            list.Dispose();
            exchange.Cursor = 0;
            em.SetComponentData(people, exchange);
        }
    }
}
