using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Routing;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Accessibility;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Park-and-ride and bike-and-ride (issue #180; docs/design/ROUTING.md,
    /// "Park-and-ride and bike-and-ride"). The sites: every car park the
    /// player built within <see cref="ParkAndRideStopMetres"/> of a stop, and
    /// bike racks at the stations of rail, metro, tram and ferry lines
    /// (<see cref="ParkAndRideSites.BikeRackSpaces"/>). Trips that leave home
    /// with a car or a bike of their own are offered the best combined trip a
    /// <see cref="ParkAndRidePlanner"/> finds on a route graph of the streets
    /// as walked, cycled and driven and the lines in play (a full site is not
    /// offered); mode choice weighs it with the others. A trip that takes it
    /// leaves its vehicle at the site (booked in <see cref="ParkAndRide"/>,
    /// saved by <see cref="ParkAndRideSaveSection"/>), pays the car park's fee
    /// for its stay and rides on as a <see cref="Rider"/> from the stop, the
    /// drive counted as its way to the stop; on the way home it rides back to
    /// the site and drives or cycles home from there. Meanwhile the vehicle is
    /// not at hand for the person's other trips. The drive itself is not a
    /// traffic agent yet (see the design note's "Not yet").
    /// </summary>
    public sealed partial class TransitDemandSystem
    {
        /// <summary>A car park this close to a stop is a park-and-ride site, metres.</summary>
        public const float ParkAndRideStopMetres = 300f;

        readonly RouteNetwork m_PrRoutes = new RouteNetwork();
        readonly ParkAndRidePlanner m_PrPlanner = new ParkAndRidePlanner();
        readonly List<(ParkAndRideSite site, ParkingPlace place)> m_PrCarParks = new List<(ParkAndRideSite, ParkingPlace)>();
        readonly List<NodeDistance> m_PrNear = new List<NodeDistance>();
        Core.Traffic.TrafficNetwork m_PrStreets;
        TravelGraph m_PrWalk, m_PrBike, m_PrCar;
        RouteGraph m_PrGraph;
        ParkingSupply m_PrSupply;
        long m_PrDay = long.MinValue;
        bool m_PrOn, m_PrRoutesNow;
        ParkAndRideOption m_PrCarOption, m_PrBikeOption;
        long m_PrCarFare, m_PrBikeFare;

        /// <summary>The park-and-ride sites and the vehicles left at them (saved).</summary>
        public ParkAndRideSites ParkAndRide { get; } = new ParkAndRideSites();

        /// <summary>Once a tick before the trips choose: the route graph with the car and bike layers, the sites and how full they are; vehicles left too long are fetched.</summary>
        void BeginParkAndRide(TransitGraph lines, long day)
        {
            m_PrOn = m_PrRoutesNow = false;
            if (day != m_PrDay)
            {
                m_PrDay = day;
                ParkAndRide.Expire(day);
            }

            if (lines == null || lines.Lines.Count == 0)
            {
                return;
            }

            TrafficSystem traffic = World.GetExistingSystemManaged<TrafficSystem>();
            Core.Traffic.TrafficNetwork streets = traffic != null && !traffic.DemoActive ? traffic.Sim?.Network : null;
            if (streets == null)
            {
                return;
            }

            if (streets != m_PrStreets)
            {
                m_PrStreets = streets;
                m_PrWalk = AccessGraphBuilder.Build(streets, AccessMode.Walk);
                m_PrBike = AccessGraphBuilder.Build(streets, AccessMode.Bike);
                m_PrCar = AccessGraphBuilder.Build(streets, AccessMode.Car);
            }

            m_PrRoutes.Update(m_PrWalk, m_PrBike, m_PrCar, lines);
            m_PrRoutesNow = m_PrRoutes.Graph != null;
            ParkingSupply supply = TransportSystem.Of(World)?.Parking?.Supply;
            if (m_PrRoutes.Graph != m_PrGraph || supply != m_PrSupply)
            {
                m_PrGraph = m_PrRoutes.Graph;
                m_PrSupply = supply;
                RebuildParkAndRideSites();
            }

            // Cars parked in the car parks for their own sake take spaces too.
            foreach ((ParkAndRideSite site, ParkingPlace place) in m_PrCarParks)
            {
                site.Occupied = place.Parked + place.Reserved;
            }

            m_PrOn = ParkAndRide.SiteCount > 0;
        }

        void RebuildParkAndRideSites()
        {
            var sites = new List<ParkAndRideSite>();
            m_PrCarParks.Clear();
            RouteGraph g = m_PrGraph;
            if (g == null)
            {
                ParkAndRide.Set(sites);
                return;
            }

            if (m_PrSupply != null)
            {
                foreach (ParkingPlace p in m_PrSupply.Places)
                {
                    if (p.Kind != ParkingPlaceKind.CarPark || !p.Reachable || p.Use != BayUse.General || p.Capacity <= 0)
                    {
                        continue;
                    }

                    if (g.Nearest(RouteLayer.Stop, (float)p.X, (float)p.Z, ParkAndRideStopMetres, 1, m_PrNear) == 0)
                    {
                        continue;
                    }

                    var site = new ParkAndRideSite
                    {
                        Kind = ParkAndRideKind.Car,
                        Key = p.Key,
                        X = (float)p.X,
                        Z = (float)p.Z,
                        Capacity = p.Capacity,
                        FeePerHourCents = p.FeePerHourCents,
                        Municipal = p.Municipal,
                    };
                    sites.Add(site);
                    m_PrCarParks.Add((site, p));
                }
            }

            // Bike racks at the stations: as many as the busiest kind of line calling there has.
            var racks = new Dictionary<long, int>();
            foreach (RouteLine line in g.Lines)
            {
                int spaces = ParkAndRideSites.BikeRackSpaces(line.Mode);
                if (spaces <= 0)
                {
                    continue;
                }

                foreach (long stop in line.Round)
                {
                    racks[stop] = racks.TryGetValue(stop, out int had) ? math.max(had, spaces) : spaces;
                }
            }

            if (racks.Count > 0)
            {
                for (int n = 0; n < g.NodeCount; n++)
                {
                    if (g.Layer(n) == RouteLayer.Stop && racks.TryGetValue(g.StopKey(n), out int spaces))
                    {
                        sites.Add(new ParkAndRideSite { Kind = ParkAndRideKind.Bike, Key = g.StopKey(n), X = g.X(n), Z = g.Z(n), Capacity = spaces });
                    }
                }
            }

            ParkAndRide.Set(sites);
        }

        /// <summary>Hours a vehicle stays at the site, by why the trip is made (for the car park's fee).</summary>
        static float ParkAndRideStayHours(in TripRequest t) => t.Purpose switch
        {
            TripPurpose.Work => 9f,
            TripPurpose.School => 7f,
            TripPurpose.Shopping => 2f,
            TripPurpose.Leisure => 3f,
            _ => 1f,
        };

        /// <summary>
        /// Offers this trip park-and-ride and bike-and-ride when it leaves home
        /// with a car or a bike of its own. A person whose vehicle is still at a
        /// site has none at hand for this trip.
        /// </summary>
        void AddParkAndRideOptions(ref TripOptions o, in TripRequest t, float3 from, float3 to, RouteCosts costs, FareRules fares, TransitGraph graph, int age, bool student, bool commute)
        {
            m_PrCarOption = m_PrBikeOption = default;
            m_PrCarFare = m_PrBikeFare = 0;
            if (ParkAndRide.Holds(t.PersonId, out ParkAndRideHolding held))
            {
                if (held.Kind == ParkAndRideKind.Car) o.CarAvailable = false;
                else o.NoOwnBike = true;
                return;
            }

            if (!m_PrOn || t.From.Kind != PlaceKind.Home || t.Purpose == TripPurpose.Home)
            {
                return;
            }

            float stay = ParkAndRideStayHours(t);
            FareGroup group = fares.GroupOf(age, student);
            if (o.CarAvailable)
            {
                m_PrCarOption = m_PrPlanner.Plan(m_PrRoutes, ParkAndRide, ParkAndRideKind.Car, from.x, from.z, to.x, to.z, costs, stay);
                if (m_PrCarOption.Ok)
                {
                    m_PrCarFare = fares.FareFor(m_PrCarOption.Journey, group, commute, graph);
                    o.ParkAndRideAvailable = true;
                    o.ParkAndRideGeneralisedSeconds = m_PrCarOption.GeneralisedSeconds;
                    o.ParkAndRideFareCents = m_PrCarFare;
                }
            }

            if (!o.NoOwnBike && !o.NoBikeRoute)
            {
                m_PrBikeOption = m_PrPlanner.Plan(m_PrRoutes, ParkAndRide, ParkAndRideKind.Bike, from.x, from.z, to.x, to.z, costs, stay);
                if (m_PrBikeOption.Ok)
                {
                    m_PrBikeFare = fares.FareFor(m_PrBikeOption.Journey, group, commute, graph);
                    o.BikeAndRideAvailable = true;
                    o.BikeAndRideGeneralisedSeconds = m_PrBikeOption.GeneralisedSeconds;
                    o.BikeAndRideFareCents = m_PrBikeFare;
                }
            }
        }

        /// <summary>
        /// A trip that chose park-and-ride or bike-and-ride: leaves the vehicle
        /// at the site, pays its fee, rides on. Returns false for other modes.
        /// </summary>
        bool GoParkAndRide(in TripRequest t, TripMode mode, int weight, long day, BusService buses, List<IPeopleMover> movers, in SimClock clock, DynamicBuffer<TripOutcome> inbox)
        {
            if (mode != TripMode.ParkAndRide && mode != TripMode.BikeAndRide)
            {
                return false;
            }

            bool car = mode == TripMode.ParkAndRide;
            ParkAndRideOption option = car ? m_PrCarOption : m_PrBikeOption;
            long fare = car ? m_PrCarFare : m_PrBikeFare;
            if (!option.Ok || !ParkAndRide.Take(t.PersonId, option.Site, weight, day))
            {
                // Not to be had after all: the vehicle alone, the whole way.
                TripRequest alone = t;
                alone.Mode = car ? TravelMode.Car : TravelMode.Bike;
                m_Keep.Add(alone);
                return true;
            }

            long fee = option.FeeCents * weight;
            if (fee > 0)
            {
                ParkAndRide.Stats.FeesCents += fee;
                if (option.Site.Municipal)
                {
                    EconomySession.Current?.Budget?.Receive("fee:parking", fee);
                }
            }

            RideCombined(t, option.Journey, fare, option.Seconds, 0f, weight, buses, movers, clock, inbox);
            return true;
        }

        /// <summary>
        /// The way home of a person whose vehicle is at a site: public transport
        /// back to it, then the vehicle home. Returns false when they left none.
        /// </summary>
        bool ParkAndRideHome(in TripRequest t, RouteCosts costs, FareRules fares, TransitGraph graph, BufferLookup<Person> members, long day,
            BusService buses, List<IPeopleMover> movers, in SimClock clock, DynamicBuffer<TripOutcome> inbox)
        {
            if (t.Purpose != TripPurpose.Home || !ParkAndRide.Release(t.PersonId, out ParkAndRideHolding held))
            {
                return false;
            }

            int weight = math.max(1, (int)t.Weight);
            float3 from = t.From.Position, to = t.To.Position;
            bool car = held.Kind == ParkAndRideKind.Car;
            buses?.Book.Modes.Add(car ? TripMode.ParkAndRide : TripMode.BikeAndRide, weight);
            ParkAndRideOption back = m_PrRoutesNow ? m_PrPlanner.PlanReturn(m_PrRoutes, ParkAndRide, held, from.x, from.z, to.x, to.z, costs) : default;
            if (!back.Ok)
            {
                // No way back to it now (no service, or the streets changed): fetched home all the same, by estimate.
                ParkAndRide.Stats.Fetched += weight;
                float metres = math.distance(from.xz, to.xz);
                float seconds = car ? ModeChoice.EstimateCarSeconds(metres) + 600f : metres * 1.2f / 4.2f + 600f;
                inbox.Add(Outcome(t, car ? TravelMode.Car : TravelMode.Bike, (int)math.ceil(seconds), true));
                return true;
            }

            ParkAndRide.Stats.Returns += weight;
            long fare = 0;
            if (back.Journey != null)
            {
                (int age, bool student) = AgeOf(members, t.Household, t.PersonId, (int)day);
                bool commute = t.From.Kind == PlaceKind.Work || t.From.Kind == PlaceKind.School;
                fare = fares.FareFor(back.Journey, fares.GroupOf(age, student), commute, graph);
            }

            RideCombined(t, back.Journey, fare, back.Seconds, back.Vehicle.Seconds, weight, buses, movers, clock, inbox);
            return true;
        }

        /// <summary>
        /// The public transport part of a combined trip, as any other journey:
        /// a sampled <see cref="Rider"/> on the lines, the rest reported at once
        /// with the planned time. <paramref name="extraSeconds"/>: after the last
        /// stop besides the journey's egress (the drive home from the site).
        /// </summary>
        void RideCombined(in TripRequest t, Journey journey, long fare, float plannedSeconds, float extraSeconds, int weight,
            BusService buses, List<IPeopleMover> movers, in SimClock clock, DynamicBuffer<TripOutcome> inbox)
        {
            int planned = (int)math.ceil(plannedSeconds);
            if (journey == null || journey.Legs.Count == 0)
            {
                inbox.Add(Outcome(t, TravelMode.PublicTransport, planned, true));
                return;
            }

            int first = journey.Legs[0].Line;
            if (buses == null || PeopleMovers.Uses(movers, journey))
            {
                IPeopleMover owner = PeopleMovers.OwnerOf(movers, first);
                if (owner != null) owner.ChargeFare(first, fare * weight);
                else buses?.ChargeFare(first, fare * weight);
                PeopleMovers.CountRiders(movers, journey, weight);
                inbox.Add(Outcome(t, TravelMode.PublicTransport, planned, true));
                return;
            }

            buses.ChargeFare(first, fare * weight);
            int factor = TransitSampling.Factor(clock.CalendarMsPerTick, weight);
            buses.Book.TripsPerRider = TransitSampling.RealTripsPerRider(clock.CalendarMsPerTick, weight);
            if (TransitSampling.Rides(t.TripId, t.PersonId, factor))
            {
                var rider = new Rider
                {
                    TripId = t.TripId,
                    FarePaidCents = fare,
                    EgressSeconds = journey.AccessSeconds + journey.TransferWalkSeconds + journey.EgressSeconds + extraSeconds,
                };
                rider.Legs.AddRange(journey.Legs);
                if (buses.AddRider(rider, clock.Tick))
                {
                    m_Riding[rider] = t;
                    return;
                }
            }

            inbox.Add(Outcome(t, TravelMode.PublicTransport, planned, true));
        }
    }

    /// <summary>
    /// Park-and-ride in saved games (issue #180): the cars and bikes people
    /// left at the sites and the totals (<see cref="ParkAndRideSites.Write"/>);
    /// the sites themselves are rebuilt from the car parks and lines. A save
    /// without it had none left anywhere.
    /// </summary>
    [SaveSection]
    public sealed class ParkAndRideSaveSection : SaveSection
    {
        public override string Id => "transport.park-and-ride";
        public override int Version => ParkAndRideSites.SaveVersion;

        /// <summary>After the riders (530) and shared bikes (536).</summary>
        public override int Order => 537;

        public override void Write(SaveWriter w)
        {
            TransitDemandSystem demand = w.EntityManager.World.GetExistingSystemManaged<TransitDemandSystem>();
            w.Out.Write(demand != null);
            demand?.ParkAndRide.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            TransitDemandSystem demand = r.EntityManager.World.GetExistingSystemManaged<TransitDemandSystem>();
            if (!r.In.ReadBoolean())
            {
                demand?.ParkAndRide.ClearHoldings();
                return;
            }

            (demand?.ParkAndRide ?? new ParkAndRideSites()).Read(r.In, r.Version);
        }

        public override void ReadMissing(SaveReader r) =>
            r.EntityManager.World.GetExistingSystemManaged<TransitDemandSystem>()?.ParkAndRide.ClearHoldings();
    }
}
