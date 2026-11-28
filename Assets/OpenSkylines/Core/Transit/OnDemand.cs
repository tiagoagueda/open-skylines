using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Transit
{
    /// <summary>What an on-demand mobility service is (issues #422, #423, #424). Part of the content format: append only.</summary>
    public enum MobilityKind : byte
    {
        /// <summary>"ride-hail": app-booked private hire, driven by drivers who come online when it pays (#422).</summary>
        RideHail,

        /// <summary>"robotaxi": the same booked by app, but driverless cars of an operator's fleet (#423).</summary>
        Robotaxi,

        /// <summary>"car-share": cars by the minute, driven by members themselves, from stations or left anywhere in a zone (#424).</summary>
        CarShare,
    }

    /// <summary>
    /// Whether self-driving vehicles may run (issue #423): the ruleset's default,
    /// overridden by the <c>autonomous_vehicles</c> policy city-wide or by district.
    /// Part of the save format of policies (their value): append only.
    /// </summary>
    public enum AutonomousPermit : byte
    {
        /// <summary>None on the streets.</summary>
        Banned,

        /// <summary>Allowed with a safety operator aboard, whose wage is in the fares.</summary>
        SafetyOperator,

        /// <summary>Allowed with nobody at the wheel.</summary>
        Driverless,
    }

    /// <summary>
    /// A kind of on-demand mobility service (issues #422 to #424), as content:
    /// the <c>mobility</c> catalogue of the transport types (core.transport's
    /// transport/mobility.toml; docs/TRANSIT.md "On-demand mobility"). One type
    /// is one operator's offer: a ride-hailing app, a robotaxi fleet or a car
    /// sharing scheme, its fares, its fleet and when it appears. Ride-hailing
    /// and robotaxis are booked as a car ride with a wait for the pick-up;
    /// car sharing is driven by the member from a car within a walk.
    /// </summary>
    public sealed class MobilityServiceType
    {
        public string Id;

        /// <summary>English, translated when shown.</summary>
        public string Name;

        public MobilityKind Kind;

        /// <summary>The model its cars are drawn with (full asset id), or null.</summary>
        public string VehicleAsset;

        /// <summary>First calendar year it runs (smartphone apps from about 2012, robotaxis later).</summary>
        public int AvailableYear = 2012;

        /// <summary>The fare: at the start (unlocking, for car sharing), per km, per minute, at least, and the app's booking fee, cents.</summary>
        public long FlagFallCents;
        public long PerKmCents;
        public long PerMinuteCents;
        public long MinFareCents;
        public long BookingFeeCents;

        /// <summary>Ride-hailing: the platform's share of each fare, basis points; the rest is the driver's.</summary>
        public int CommissionBp = 2_500;

        /// <summary>Ride-hailing: people who would drive for it, per 10 000 residents; how many are online follows the earnings.</summary>
        public int DriversPer10k;

        /// <summary>Robotaxis and car sharing: the vehicles the operator runs per 10 000 residents (car sharing without stations: its free-floating fleet).</summary>
        public int FleetPer10k;

        /// <summary>Ride-hailing: what a driver wants to earn an hour after the platform's share and the car's running costs, cents; below it drivers log off, above it more log on.</summary>
        public long DriverHourCents = 1_200;

        /// <summary>The car's running costs per km (energy, wear), cents: taken off a driver's earnings.</summary>
        public long CarCostPerKmCents = 15;

        /// <summary>Empty running on top of the pick-ups (cruising to where the next fare will be, back to a station), basis points of the paid distance.</summary>
        public int DeadheadBp = 2_500;

        /// <summary>Most the fares are raised when the cars are busy (surge pricing), basis points: 25 000 is two and a half times.</summary>
        public int MaxSurgeBp = 25_000;

        /// <summary>Whether its cars are electric (charging demand, no exhaust).</summary>
        public bool Electric;

        /// <summary>Car sharing: the placed asset that is one of its stations, and the bays (cars) at each; null for a free-floating scheme.</summary>
        public string StationAsset;
        public int StationBays = 4;

        /// <summary>Car sharing: furthest a member walks to a car, and from one to the door, metres.</summary>
        public float MaxWalkMetres = 500f;

        /// <summary>
        /// Injury collisions per million km its cars drive (issue #423): about one for
        /// people at the wheel in European towns, a third of that for robotaxis (Waymo's
        /// 2024 figures against human drivers in the same cities).
        /// </summary>
        public float CrashesPerMillionKm = 0.9f;

        /// <summary>Whether its cars drive themselves (robotaxis).</summary>
        public bool Autonomous => Kind == MobilityKind.Robotaxi;

        /// <summary>Whether it is booked as a ride (a driver or the car comes to the passenger), rather than driven by the member.</summary>
        public bool IsRide => Kind != MobilityKind.CarShare;

        /// <summary>
        /// A ride's or rental's fare: the start, distance and time, at least the
        /// minimum, raised by <paramref name="surgeBp"/> (10 000 for none), plus
        /// the booking fee, which is not surged.
        /// </summary>
        public long FareCents(float metres, float seconds, int surgeBp = 10_000)
        {
            long minutes = (long)Math.Ceiling(Math.Max(0f, seconds) / 60f);
            long fare = FlagFallCents + (long)Math.Round(PerKmCents * Math.Max(0f, metres) / 1000.0) + PerMinuteCents * minutes;
            fare = Math.Max(fare, MinFareCents);
            fare = fare * Math.Max(10_000, surgeBp) / 10_000;
            return fare + BookingFeeCents;
        }
    }

    /// <summary>The on-demand mobility types in play (the <c>mobility</c> catalogue of <see cref="Transport.TransportContent"/>).</summary>
    public static class MobilityCatalog
    {
        public static IReadOnlyList<MobilityServiceType> Types => Transport.TransportContent.Current.Mobility.All;

        public static MobilityServiceType Type(string id) => Transport.TransportContent.Current.Mobility.Find(id);
    }

    /// <summary>
    /// On-demand mobility in a country's rules (issues #422 to #424), from the
    /// ruleset's <c>transit.on_demand</c> table; the policies of the same names
    /// (<c>Politics.Policies.PolicyDefaults</c>) change them in play.
    /// </summary>
    public sealed class OnDemandRules
    {
        /// <summary>Whether self-driving vehicles may run when no policy says.</summary>
        public AutonomousPermit Autonomous = AutonomousPermit.SafetyOperator;

        /// <summary>Ride-hailing cars allowed per 10 000 residents when no policy says; -1 for no cap, 0 bans them.</summary>
        public int RideHailCapPer10k = -1;

        /// <summary>A levy on each ride-hailing or robotaxi trip when no policy says, cents, to the municipality.</summary>
        public long LevyCents;

        /// <summary>What a car sharing operator pays the municipality a car a year (licence and bay fees) when no policy says, cents.</summary>
        public long CarShareLicenceCentsPerYear = 20_000;

        /// <summary>Residents per km² of the area the cars serve, for the walk to a free-floating car and the pick-up distance.</summary>
        public int ResidentsPerKm2 = 4_000;

        /// <summary>A safety operator's wage with overheads, cents an hour, added to a robotaxi's fare when one must ride.</summary>
        public long SafetyOperatorCentsPerHour = 2_000;

        /// <summary>Households with shared cars in reach that keep one car fewer than they would, thousandths.</summary>
        public int CarShareForgoPermille = 200;

        /// <summary>Private self-driving cars: the first year on sale, the share of cars they take each year after, and at most, basis points.</summary>
        public int PrivateAutonomousFromYear = 2035;
        public int PrivateAutonomousBpPerYear = 300;
        public int PrivateAutonomousMaxBp = 6_000;

        /// <summary>The share of the time to find a space and park that is left with a self-driving car: it drops its owner at the door and parks itself away.</summary>
        public float AutonomousParkFactor = 0.3f;

        /// <summary>The least a ride-hailing driver earns an online hour, cents (#422); 0 for no rule (Portugal's TVDE law of 2018 sets none; New York's, about $18).</summary>
        public long MinDriverHourCents;

        /// <summary>The share of cars that drive themselves in <paramref name="year"/>, basis points.</summary>
        public int PrivateAutonomousBp(int year)
        {
            if (year < PrivateAutonomousFromYear) return 0;
            long bp = (long)(year - PrivateAutonomousFromYear + 1) * Math.Max(0, PrivateAutonomousBpPerYear);
            return (int)Math.Min(Math.Max(0, PrivateAutonomousMaxBp), Math.Min(10_000, bp));
        }

        /// <summary>
        /// What parking takes of a driver's time, as a share of the usual (mode
        /// choice's <see cref="TripOptions.CarParkFactor"/>): less as private cars
        /// drive themselves, where they are allowed to drive with nobody aboard.
        /// </summary>
        public float CarParkFactor(int year, AutonomousPermit permit)
        {
            if (permit != AutonomousPermit.Driverless) return 1f;
            float share = PrivateAutonomousBp(year) / 10_000f;
            return 1f - share * (1f - Math.Max(0f, Math.Min(1f, AutonomousParkFactor)));
        }

        public OnDemandRules Clone() => (OnDemandRules)MemberwiseClone();
    }

    /// <summary>The rules on-demand services keep to at a place: the ruleset's, with the policies in force there over them.</summary>
    public struct OnDemandPolicy
    {
        /// <summary>Ride-hailing cars allowed per 10 000 residents; -1 for no cap, 0 bans ride-hailing.</summary>
        public int RideHailCapPer10k;

        /// <summary>The levy on each ride, cents.</summary>
        public long LevyCents;

        public AutonomousPermit Autonomous;

        /// <summary>The licence a shared car pays a year, cents.</summary>
        public long CarShareLicenceCentsPerYear;

        /// <summary>The least a ride-hailing driver earns an online hour, cents; 0 for none.</summary>
        public long MinDriverHourCents;

        /// <summary>The ruleset's, before any policy.</summary>
        public static OnDemandPolicy Of(OnDemandRules rules) => new OnDemandPolicy
        {
            RideHailCapPer10k = rules.RideHailCapPer10k,
            LevyCents = rules.LevyCents,
            Autonomous = rules.Autonomous,
            CarShareLicenceCentsPerYear = rules.CarShareLicenceCentsPerYear,
            MinDriverHourCents = rules.MinDriverHourCents,
        };

        /// <summary>Whether a service of this type may run here.</summary>
        public bool Allows(MobilityServiceType type) => type.Kind switch
        {
            MobilityKind.RideHail => RideHailCapPer10k != 0,
            MobilityKind.Robotaxi => Autonomous != AutonomousPermit.Banned,
            _ => true,
        };
    }

    /// <summary>A ride-hailing or robotaxi ride as offered: who, the wait for the car, the fare, and the empty drive to the passenger.</summary>
    public struct RideQuote
    {
        public bool Ok;
        public string TypeId;
        public float WaitSeconds;
        public long FareCents;
        public float PickupMetres;
        public int SurgeBp;

        /// <summary>Whether the passenger is picked up at a pick-up zone (a taxi rank, a station's or the airport's forecourt) rather than at the kerb, and the walk to it, metres.</summary>
        public bool AtZone;
        public float ZoneWalkMetres;
    }

    /// <summary>A shared car as offered: who, the walks to it and from where it is left, and the fare.</summary>
    public struct CarShareQuote
    {
        public bool Ok;
        public string TypeId;

        /// <summary>The station the car is taken from and the one it is left at; -1 for a free-floating car (in the zone).</summary>
        public long FromStation;
        public long ToStation;

        public float WalkMetres;
        public long FareCents;
    }

    /// <summary>What one service has done since the game started (saved). Counts and distances of real trips (weights added).</summary>
    public sealed class OnDemandStats
    {
        public long Trips;

        /// <summary>Metres with a passenger (or member) aboard, and empty: to the pick-up and cruising between fares.</summary>
        public long PaidMetres;
        public long EmptyMetres;

        public long FareCents;

        /// <summary>The levy and licences paid to the municipality.</summary>
        public long LevyCents;

        /// <summary>Ride-hailing: what the drivers earned, after the platform's share.</summary>
        public long DriverCents;

        /// <summary>Energy its electric cars drew to charge, kWh.</summary>
        public long ChargedKwh;

        /// <summary>Trips that wanted one when none was free.</summary>
        public long Unserved;

        /// <summary>Injury collisions its cars had (issue #423), from the km driven at the type's rate (<see cref="MobilityServiceType.CrashesPerMillionKm"/>).</summary>
        public long Accidents;

        /// <summary>Ride pick-ups at a pick-up zone, and at the kerb (stopping in the traffic lane) (issue #422).</summary>
        public long ZonePickups;
        public long KerbPickups;

        /// <summary>Rides it would have quoted that started or ended outside its service area (issue #423), trips asked about.</summary>
        public long OutsideArea;
    }

    /// <summary>One service in play: its cars, this hour's work, the surge, the totals. Read only outside <see cref="OnDemandMobility"/>.</summary>
    public sealed class OnDemandService
    {
        public string TypeId { get; internal set; }

        /// <summary>Cars on the road now: drivers online, the robotaxi fleet, or a car sharing scheme's cars (stations and free-floating).</summary>
        public int Vehicles { get; internal set; }

        /// <summary>This calendar hour: seconds the cars were busy (to the passenger and with them), and trips.</summary>
        public long BusySeconds { get; internal set; }
        public long HourTrips { get; internal set; }

        /// <summary>This calendar hour's fares and distance driven, for the drivers' earnings.</summary>
        public long HourFareCents { get; internal set; }
        public long HourMetres { get; internal set; }

        /// <summary>Fares are this much of the usual now, basis points (10 000: no surge).</summary>
        public int SurgeBp { get; internal set; } = 10_000;

        /// <summary>Last hour's share of the time the cars were busy, basis points.</summary>
        public int UtilisationBp { get; internal set; }

        /// <summary>Ride-hailing under a minimum wage (#422): what the platform adds to each fare this hour to make up last hour's drivers' pay, cents.</summary>
        public long TopUpCentsPerTrip { get; internal set; }

        /// <summary>Free-floating cars not in use now (car sharing without stations).</summary>
        public int FloatingFree { get; internal set; }

        /// <summary>Millionths of a collision driven towards the next (the remainder kept so accidents come at their rate, the same on every machine).</summary>
        public long AccidentCarry { get; internal set; }

        public OnDemandStats Stats { get; internal set; } = new OnDemandStats();
    }

    /// <summary>A car sharing station: its bays and the cars in them now.</summary>
    public sealed class CarShareStation
    {
        public long Id { get; internal set; }
        public string TypeId { get; internal set; }
        public float X { get; internal set; }
        public float Z { get; internal set; }
        public int Bays { get; internal set; }
        public int Cars { get; internal set; }

        /// <summary>Cars on their way here, whose bays are kept for them.</summary>
        public int Incoming { get; internal set; }

        public int FreeBays => Math.Max(0, Bays - Cars - Incoming);
    }

    /// <summary>A booked ride (from the car's start, empty, to the passenger and on) or a rental, to drive on the traffic.</summary>
    public struct OnDemandDrive
    {
        /// <summary>Where the car sets off empty (the pick-up's start; the trip's start for a shared car), picks up, and drops off.</summary>
        public float StartX, StartZ, FromX, FromZ, ToX, ToZ;

        /// <summary>A shared car driven by its member (no empty leg).</summary>
        public bool Shared;
    }

    /// <summary>A placed car sharing station as the city has it (a placed asset that is some type's <see cref="MobilityServiceType.StationAsset"/>).</summary>
    public struct CarShareSite
    {
        public long Id;
        public string TypeId;
        public float X;
        public float Z;
        public int Bays;
    }

    /// <summary>
    /// The city's on-demand mobility (issues #422 to #424; docs/TRANSIT.md
    /// "On-demand mobility"): ride-hailing apps, robotaxi fleets and car
    /// sharing schemes of the <c>mobility</c> catalogue, as they run in town.
    ///
    /// <para>Ride-hailing and robotaxis are counted, not driven car by car:
    /// each service has cars on the road (drivers online, or the robotaxi
    /// fleet), the seconds they were busy this calendar hour and the trips.
    /// A quote (<see cref="QuoteRide"/>) is the wait for the nearest free car
    /// (a minute to book, then the drive over: half the spacing of the free cars
    /// over the area the town covers) and the fare, surged when the cars are
    /// busy. Every calendar hour the surge follows how busy they were, and
    /// drivers log on or off as the hour paid them against what they want to
    /// earn (<see cref="MobilityServiceType.DriverHourCents"/>), within the pool
    /// of people who drive for it and the municipality's cap. Each trip drives
    /// empty to its passenger and cruises between fares
    /// (<see cref="OnDemandStats.EmptyMetres"/>), and pays the levy.</para>
    ///
    /// <para>Car sharing moves real cars: station-based schemes have their cars
    /// in the bays of their placed stations, free-floating ones a fleet left
    /// anywhere in their zone (the districts under the free-floating policy).
    /// A rental takes a car from the nearest station with one in a walk (or the
    /// free-floating fleet when the trip starts and ends in the zone) and leaves
    /// it at a station near the door, or in the zone, when the drive ends.
    /// Every day the operators pay the licence for their cars.</para>
    ///
    /// Pure and deterministic (sorted services and stations, the calendar
    /// clock) and saved (<see cref="Write"/>).
    /// </summary>
    public sealed class OnDemandMobility
    {
        /// <summary>Format of <see cref="Write"/>.</summary>
        /// <summary>2: collisions, pick-up zones and the drives waiting for the traffic (#422, #423). 4: the robotaxis' service areas (#423).</summary>
        public const int SaveVersion = 5; // 5: rides refused outside a service area, a count by type (#423)

        /// <summary>Seconds to book a ride on the app and for the car to set off.</summary>
        public const float BookSeconds = 60f;

        /// <summary>How fast a car drives to a pick-up in town, m/s (30 km/h), and how much longer than the straight line the way is.</summary>
        public const float PickupSpeed = 8.3f;
        public const float DetourFactor = 1.3f;

        /// <summary>Utilisation above which fares surge, basis points, and how steeply: each point above it raises them two and a half points.</summary>
        public const int SurgeFromBp = 6_000;
        public const int SurgeSlopeTenths = 25;

        /// <summary>Furthest a car is sent to a pick-up, metres; beyond it there is no ride.</summary>
        public const float MaxPickupMetres = 6_000f;

        /// <summary>Energy an electric car uses, kWh per km.</summary>
        public const float KwhPerKm = 0.18f;

        const long HourMs = 3_600_000L;
        const long DayMs = 24 * HourMs;

        readonly SortedDictionary<string, OnDemandService> m_Services = new SortedDictionary<string, OnDemandService>(StringComparer.Ordinal);
        readonly SortedDictionary<long, CarShareStation> m_Stations = new SortedDictionary<long, CarShareStation>();
        readonly SortedDictionary<long, Rental> m_Rentals = new SortedDictionary<long, Rental>();
        long m_NextRental = 1;
        long m_HourStartMs = long.MinValue;
        long m_LastLicenceDay = long.MinValue;
        long m_PendingIncome;

        struct Rental
        {
            public string TypeId;
            public int Count;
            public long ToStation;
            public long EndMs;
        }

        public IEnumerable<OnDemandService> Services => m_Services.Values;
        public IEnumerable<CarShareStation> Stations => m_Stations.Values;
        public int Renting => m_Rentals.Count;

        public OnDemandService Service(string typeId) => typeId != null && m_Services.TryGetValue(typeId, out OnDemandService s) ? s : null;
        public CarShareStation Station(long id) => m_Stations.TryGetValue(id, out CarShareStation s) ? s : null;

        /// <summary>Public kerb charge points in town (#424), set by the simulation from the parking supply; -1 (the default) for no limit on electric free-floating fleets.</summary>
        public int PublicChargePoints { get; set; } = -1;

        /// <summary>Shared electric cars one public charge point keeps going.</summary>
        public const int CarsPerChargePoint = 8;

        /// <summary>Residents in town now (for the fleets and the area they serve); set by <see cref="Update"/>.</summary>
        public int Residents { get; private set; }

        /// <summary>
        /// The car sharing stations as the city has them. A new station is stocked
        /// full; one gone hands its cars to the nearest station of its scheme with
        /// a bay free (or they are taken away), and cars heading to it go there.
        /// </summary>
        public void SetStations(IEnumerable<CarShareSite> sites)
        {
            var wanted = new SortedDictionary<long, CarShareSite>();
            if (sites != null)
            {
                foreach (CarShareSite s in sites)
                {
                    if (s.Bays > 0 && s.TypeId != null) wanted[s.Id] = s;
                }
            }

            var gone = new List<CarShareStation>();
            foreach (CarShareStation s in m_Stations.Values)
            {
                if (!wanted.TryGetValue(s.Id, out CarShareSite w) || w.TypeId != s.TypeId) gone.Add(s);
            }

            foreach (CarShareStation s in gone) m_Stations.Remove(s.Id);
            foreach (CarShareSite site in wanted.Values)
            {
                if (!m_Stations.TryGetValue(site.Id, out CarShareStation s))
                {
                    s = new CarShareStation { Id = site.Id, TypeId = site.TypeId, Cars = site.Bays };
                    m_Stations[site.Id] = s;
                }

                s.X = site.X;
                s.Z = site.Z;
                s.Bays = site.Bays;
                if (s.Cars + s.Incoming > s.Bays)
                {
                    int over = Math.Min(s.Cars, s.Cars + s.Incoming - s.Bays);
                    s.Cars -= over;
                    gone.Add(new CarShareStation { Id = -1, TypeId = s.TypeId, X = s.X, Z = s.Z, Cars = over });
                }
            }

            foreach (CarShareStation g in gone)
            {
                for (int i = 0; i < g.Cars; i++)
                {
                    CarShareStation to = NearestStation(g.TypeId, g.X, g.Z, float.PositiveInfinity, needCar: false, needBay: true);
                    if (to == null) break;
                    to.Cars++;
                }
            }
        }

        /// <summary>
        /// Moves the services on to <paramref name="calendarMs"/>: services start
        /// when their year comes and the rules allow them (and stop when not), the
        /// fleets follow the residents, every calendar hour the surge and the
        /// drivers online follow how busy and how paid the last hour was, rentals
        /// that ended leave their cars, and every day the car sharing licences are paid.
        /// <paramref name="freeFloatingZone"/>: whether any district is a free-floating zone.
        /// </summary>
        public void Update(long calendarMs, int residents, IReadOnlyList<MobilityServiceType> types, OnDemandPolicy city, bool freeFloatingZone)
        {
            Residents = Math.Max(0, residents);
            int year = GameCalendar.YearOf(calendarMs);
            var keep = new HashSet<string>(StringComparer.Ordinal);
            if (types != null)
            {
                foreach (MobilityServiceType t in types)
                {
                    if (t == null || t.Id == null || year < t.AvailableYear || !city.Allows(t)) continue;
                    keep.Add(t.Id);
                    if (!m_Services.TryGetValue(t.Id, out OnDemandService s))
                    {
                        s = new OnDemandService { TypeId = t.Id };
                        m_Services[t.Id] = s;
                        s.Vehicles = StartingVehicles(t, city);
                    }
                }
            }

            // Services whose year has not come, or that the rules no longer allow: their cars go off the road (the totals stay).
            foreach (OnDemandService s in m_Services.Values)
            {
                if (!keep.Contains(s.TypeId))
                {
                    s.Vehicles = 0;
                    s.FloatingFree = 0;
                }
            }

            EndRentals(calendarMs);
            if (m_HourStartMs == long.MinValue || calendarMs < m_HourStartMs) m_HourStartMs = calendarMs - Mod(calendarMs, HourMs);
            while (calendarMs - m_HourStartMs >= HourMs)
            {
                m_HourStartMs += HourMs;
                foreach (OnDemandService s in m_Services.Values)
                {
                    MobilityServiceType t = FindType(types, s.TypeId);
                    if (t != null && keep.Contains(s.TypeId)) EndHour(s, t, city, freeFloatingZone);
                    s.BusySeconds = 0;
                    s.HourTrips = 0;
                    s.HourFareCents = 0;
                    s.HourMetres = 0;
                }
            }

            PayLicences(calendarMs, types, city);
        }

        static long Mod(long a, long m)
        {
            long r = a % m;
            return r < 0 ? r + m : r;
        }

        static MobilityServiceType FindType(IReadOnlyList<MobilityServiceType> types, string id)
        {
            if (types == null) return null;
            foreach (MobilityServiceType t in types)
            {
                if (t != null && t.Id == id) return t;
            }

            return null;
        }

        /// <summary>Ride-hailing cars the cap allows, or int.MaxValue for none.</summary>
        int Cap(OnDemandPolicy city) => city.RideHailCapPer10k < 0 ? int.MaxValue : (int)Math.Min(int.MaxValue, ((long)Residents * city.RideHailCapPer10k + 5_000) / 10_000);

        static int Per10k(int residents, int per10k) => (int)Math.Min(int.MaxValue, ((long)Math.Max(0, residents) * Math.Max(0, per10k) + 5_000) / 10_000);

        int StartingVehicles(MobilityServiceType t, OnDemandPolicy city) => t.Kind switch
        {
            MobilityKind.RideHail => Math.Min(Cap(city), Per10k(Residents, t.DriversPer10k) / 4),
            MobilityKind.Robotaxi => Math.Min(Cap(city), Per10k(Residents, t.FleetPer10k)),
            _ => 0,
        };

        /// <summary>The end of a calendar hour for one service: utilisation, surge, the drivers online, a free-floating fleet's size.</summary>
        void EndHour(OnDemandService s, MobilityServiceType t, OnDemandPolicy city, bool zone)
        {
            switch (t.Kind)
            {
                case MobilityKind.CarShare:
                    if (t.StationAsset == null)
                    {
                        // A free-floating fleet: its cars in the zone, grown or cut with the town (those in use come back as they are).
                        int fleet = zone ? Per10k(Residents, t.FleetPer10k) : 0;
                        // Electric free-floating cars charge at the public kerb chargers (#424): as many as they can serve, a quarter with none (the operator swaps batteries).
                        if (t.Electric && PublicChargePoints >= 0) fleet = Math.Min(fleet, Math.Max(fleet / 4, PublicChargePoints * CarsPerChargePoint));
                        int inUse = InUse(t.Id);
                        s.FloatingFree = Math.Max(0, fleet - inUse);
                        s.Vehicles = fleet;
                    }
                    else
                    {
                        int cars = 0;
                        foreach (CarShareStation st in m_Stations.Values) if (st.TypeId == t.Id) cars += st.Cars + st.Incoming;
                        s.Vehicles = cars;
                    }

                    return;
            }

            long capacity = (long)s.Vehicles * 3_600;
            s.UtilisationBp = capacity <= 0 ? (s.HourTrips > 0 ? 10_000 : 0) : (int)Math.Min(10_000, s.BusySeconds * 10_000 / capacity);
            int surge = 10_000 + Math.Max(0, s.UtilisationBp - SurgeFromBp) * SurgeSlopeTenths / 10;
            s.SurgeBp = Math.Max(10_000, Math.Min(Math.Max(10_000, t.MaxSurgeBp), surge));

            int cap = Cap(city);
            if (t.Kind == MobilityKind.Robotaxi)
            {
                s.Vehicles = Math.Min(cap, Per10k(Residents, t.FleetPer10k));
                return;
            }

            // Drivers log on when the hour paid more than they want, off when less: the online count moves by the square root of the ratio, halfway.
            int pool = Per10k(Residents, t.DriversPer10k);
            int online = s.Vehicles;
            int target;
            if (online <= 0)
            {
                target = s.HourTrips > 0 ? Math.Max(1, pool / 10) : pool / 10;
            }
            else
            {
                long earned = s.HourFareCents * (10_000 - Math.Max(0, Math.Min(10_000, t.CommissionBp))) / 10_000 - t.CarCostPerKmCents * s.HourMetres / 1_000;
                // A minimum wage for drivers (#422): the platform tops each online hour up to it, and passes the cost on in the next hour's fares.
                long floor = Math.Max(0, city.MinDriverHourCents) * online;
                long topUp = Math.Max(0, floor - Math.Max(0, earned));
                s.TopUpCentsPerTrip = s.HourTrips > 0 ? topUp / s.HourTrips : 0;
                double perDriver = Math.Max(Math.Max(0.0, earned) / online, Math.Max(0, city.MinDriverHourCents));
                double ratio = Math.Max(0.5, Math.Min(1.5, Math.Sqrt(perDriver / Math.Max(1L, t.DriverHourCents))));
                target = (int)Math.Round(online * ratio);
            }

            target = Math.Max(0, Math.Min(Math.Min(pool, cap), target));
            s.Vehicles = online + (target - online) / 2 + (target > online && (target - online) % 2 != 0 ? 1 : 0);
            s.Vehicles = Math.Max(0, Math.Min(Math.Min(pool, cap), s.Vehicles));
        }

        int InUse(string typeId)
        {
            int n = 0;
            foreach (Rental r in m_Rentals.Values) if (r.TypeId == typeId && r.ToStation < 0) n += r.Count;
            return n;
        }

        /// <summary>The area the town covers, m², from its residents at <paramref name="residentsPerKm2"/> (at least a km²).</summary>
        public static double ServedAreaM2(int residents, int residentsPerKm2) =>
            Math.Max(1.0, Math.Max(0, residents) / (double)Math.Max(1, residentsPerKm2)) * 1_000_000.0;

        /// <summary>
        /// The straight-line metres to the nearest of <paramref name="free"/> cars spread
        /// evenly over <paramref name="areaM2"/>: half their spacing (the mean
        /// distance to the nearest point of a random spread, 0.5 / √density).
        /// </summary>
        public static float NearestOfMetres(double areaM2, int free) => free <= 0 ? float.PositiveInfinity : (float)(0.5 * Math.Sqrt(areaM2 / free));

        /// <summary>
        /// The best ride offered for a trip of <paramref name="metres"/> (straight
        /// line) taking <paramref name="driveSeconds"/> on the road, under the
        /// rules at its start: each allowed ride service with a free car quotes its
        /// wait and fare (a robotaxi with a safety operator adds the operator's
        /// time to the fare), and the one costing least in money and time at
        /// <paramref name="centsPerHour"/> wins (ties by id). Not Ok when none.
        /// </summary>
        public RideQuote QuoteRide(float metres, float driveSeconds, OnDemandPolicy at, OnDemandRules rules, IReadOnlyList<MobilityServiceType> types, long centsPerHour) =>
            QuoteRide(metres, driveSeconds, at, rules, types, centsPerHour, float.NaN, float.NaN);

        /// <summary>
        /// As above, for a trip starting at (<paramref name="fromX"/>, <paramref name="fromZ"/>):
        /// within <see cref="PickupZoneMetres"/> of a pick-up zone (<see cref="SetPickupZones"/>)
        /// the passenger walks to it and the car waits there, off the traffic lane (issue #422).
        /// </summary>
        public RideQuote QuoteRide(float metres, float driveSeconds, OnDemandPolicy at, OnDemandRules rules, IReadOnlyList<MobilityServiceType> types, long centsPerHour,
            float fromX, float fromZ, float toX = float.NaN, float toZ = float.NaN)
        {
            RideQuote q = QuoteBestRide(metres, driveSeconds, at, rules, types, centsPerHour, fromX, fromZ, toX, toZ);
            if (q.Ok && !float.IsNaN(fromX) && NearestZone(fromX, fromZ, out float walk))
            {
                q.AtZone = true;
                q.ZoneWalkMetres = walk;
                q.WaitSeconds = Math.Max(q.WaitSeconds, BookSeconds + walk / 1.3f);
            }

            return q;
        }

        readonly SortedDictionary<string, ServiceArea> m_Areas = new SortedDictionary<string, ServiceArea>(StringComparer.Ordinal);

        /// <summary>The service area of a type (issue #423), or null when it runs in the whole municipality.</summary>
        public ServiceArea Area(string typeId) => typeId != null && m_Areas.TryGetValue(typeId, out ServiceArea a) ? a : null;

        /// <summary>The types with a service area of their own, by id.</summary>
        public IEnumerable<string> AreaTypes => m_Areas.Keys;

        /// <summary>Whether a service may pick up or drop off at (x, z): anywhere without an area, and anywhere when the point is not known (NaN).</summary>
        public bool InServiceArea(string typeId, float x, float z)
        {
            if (float.IsNaN(x) || float.IsNaN(z)) return true;
            ServiceArea a = Area(typeId);
            return a == null || a.Contains(x, z);
        }

        /// <summary>Most corners of a drawn service area, and the brush's radius, metres (a command keeps to them).</summary>
        public const int MaxAreaCorners = 256;
        public const float MinBrushMetres = 25f;
        public const float MaxBrushMetres = 2_000f;

        /// <summary>
        /// Changes a robotaxi type's service area (issue #423, <c>SetServiceAreaCommand</c>):
        /// the whole municipality again, a polygon added, a brush's circle painted or
        /// erased. A type that had none starts from an empty area. The cells changed;
        /// <paramref name="reason"/> says why not (marked for translation) when refused.
        /// </summary>
        public int EditArea(string typeId, ServiceAreaEdit edit, IReadOnlyList<(float x, float z)> points, float radius, IReadOnlyList<MobilityServiceType> types, out string reason)
        {
            MobilityServiceType t = FindType(types, typeId);
            reason = t == null ? Translations.Mark("There is no such on-demand service.")
                : t.Kind != MobilityKind.Robotaxi ? Translations.Mark("Only robotaxi services have a service area.") : null;
            if (reason != null) return 0;
            if (edit == ServiceAreaEdit.WholeMunicipality)
            {
                int had = Area(typeId)?.Count ?? 0;
                m_Areas.Remove(typeId);
                return had;
            }

            if (edit == ServiceAreaEdit.AddPolygon && (points == null || points.Count < 3 || points.Count > MaxAreaCorners))
            {
                reason = Translations.Mark("A service area needs at least three corners.");
                return 0;
            }

            if (edit != ServiceAreaEdit.AddPolygon && (points == null || points.Count < 1 || !(radius >= MinBrushMetres && radius <= MaxBrushMetres)))
            {
                reason = Translations.Mark("The brush needs a point and a radius.");
                return 0;
            }

            ServiceArea area = Area(typeId);
            if (area == null)
            {
                area = new ServiceArea();
                m_Areas[typeId] = area;
            }

            return edit switch
            {
                ServiceAreaEdit.AddPolygon => area.Polygon(points),
                ServiceAreaEdit.Paint => area.Brush(points[0].x, points[0].z, radius, true),
                _ => area.Brush(points[0].x, points[0].z, radius, false),
            };
        }

        /// <summary>Furthest a passenger walks to a pick-up zone rather than wait at the kerb, metres.</summary>
        public const float PickupZoneMetres = 150f;

        readonly List<(float x, float z)> m_Zones = new List<(float, float)>();

        /// <summary>The pick-up zones as the city has them now (taxi ranks, stations' and the airport's forecourts); not saved, set again after loading.</summary>
        public void SetPickupZones(IEnumerable<(float x, float z)> zones)
        {
            m_Zones.Clear();
            if (zones != null) m_Zones.AddRange(zones);
        }

        public int PickupZoneCount => m_Zones.Count;

        bool NearestZone(float x, float z, out float metres)
        {
            float best = PickupZoneMetres * PickupZoneMetres;
            bool found = false;
            foreach ((float zx, float zz) in m_Zones)
            {
                float d = Sq(zx - x, zz - z);
                if (d <= best)
                {
                    best = d;
                    found = true;
                }
            }

            metres = found ? (float)Math.Sqrt(best) : 0f;
            return found;
        }

        RideQuote QuoteBestRide(float metres, float driveSeconds, OnDemandPolicy at, OnDemandRules rules, IReadOnlyList<MobilityServiceType> types, long centsPerHour,
            float fromX, float fromZ, float toX, float toZ)
        {
            var best = default(RideQuote);
            double bestCost = double.PositiveInfinity;
            double area = ServedAreaM2(Residents, rules.ResidentsPerKm2);
            foreach (OnDemandService s in m_Services.Values)
            {
                MobilityServiceType t = FindType(types, s.TypeId);
                if (t == null || !t.IsRide || !at.Allows(t) || s.Vehicles <= 0) continue;
                // A service area (#423): a ride starting or ending outside it is refused (where the trip's ends are known).
                if (!InServiceArea(s.TypeId, fromX, fromZ) || !InServiceArea(s.TypeId, toX, toZ))
                {
                    s.Stats.OutsideArea++;
                    continue;
                }
                // Cars free now: those not busy, by this hour's busy seconds so far.
                long busyNow = Math.Min((long)s.Vehicles * 3_600, s.BusySeconds);
                int free = s.Vehicles - (int)(busyNow / 3_600);
                if (free <= 0) continue;
                float pickup = NearestOfMetres(area, free) * DetourFactor;
                if (pickup > MaxPickupMetres) continue;
                float wait = BookSeconds + pickup / PickupSpeed;
                long fare = t.FareCents(metres * DetourFactor, driveSeconds, s.SurgeBp) + at.LevyCents + s.TopUpCentsPerTrip;
                if (t.Autonomous && at.Autonomous == AutonomousPermit.SafetyOperator)
                {
                    fare += (long)Math.Round(rules.SafetyOperatorCentsPerHour * (driveSeconds + wait) / 3_600.0);
                }

                double cost = fare + (wait + driveSeconds) * centsPerHour / 3_600.0;
                if (cost < bestCost)
                {
                    bestCost = cost;
                    best = new RideQuote { Ok = true, TypeId = t.Id, WaitSeconds = wait, FareCents = fare, PickupMetres = pickup, SurgeBp = s.SurgeBp };
                }
            }

            return best;
        }

        /// <summary>
        /// A ride booked (<paramref name="weight"/> real trips): the car's busy
        /// time, the paid and empty distance, the fare, the driver's share, the
        /// levy to the municipality, the charge an electric car needs.
        /// </summary>
        public void BookRide(in RideQuote q, float metres, float driveSeconds, int weight, OnDemandPolicy at, IReadOnlyList<MobilityServiceType> types)
        {
            OnDemandService s = Service(q.TypeId);
            MobilityServiceType t = FindType(types, q.TypeId);
            if (!q.Ok || s == null || t == null || weight <= 0) return;
            long paid = (long)Math.Round(metres * DetourFactor);
            long empty = (long)Math.Round(q.PickupMetres) + paid * Math.Max(0, t.DeadheadBp) / 10_000;
            long levy = Math.Max(0, at.LevyCents) * weight;
            long fares = q.FareCents * weight;
            s.BusySeconds += (long)Math.Ceiling((q.WaitSeconds - BookSeconds + driveSeconds) * weight);
            s.HourTrips += weight;
            s.HourFareCents += fares - levy;
            s.HourMetres += (paid + empty) * weight;
            OnDemandStats st = s.Stats;
            st.Trips += weight;
            st.PaidMetres += paid * weight;
            st.EmptyMetres += empty * weight;
            st.FareCents += fares;
            st.LevyCents += levy;
            if (t.Kind == MobilityKind.RideHail) st.DriverCents += (fares - levy) * (10_000 - Math.Max(0, Math.Min(10_000, t.CommissionBp))) / 10_000;
            if (t.Electric) st.ChargedKwh += (long)Math.Round((paid + empty) * weight * KwhPerKm / 1000.0);
            if (q.AtZone) st.ZonePickups += weight;
            else st.KerbPickups += weight;
            Crash(s, t, (paid + empty) * weight);
            m_PendingIncome += levy;
        }

        /// <summary>
        /// The collisions <paramref name="metres"/> of driving bring (issue #423): the type's
        /// rate per million km, the fraction carried over to the next drive, so they come
        /// at their rate and the same on every machine. The new ones are counted for
        /// <see cref="TakeAccidents"/>.
        /// </summary>
        void Crash(OnDemandService s, MobilityServiceType t, long metres)
        {
            if (metres <= 0 || t.CrashesPerMillionKm <= 0f) return;
            // Millionths of a collision: km times the rate per million km.
            s.AccidentCarry += (long)Math.Round(metres / 1000.0 * t.CrashesPerMillionKm);
            long n = s.AccidentCarry / 1_000_000;
            if (n <= 0) return;
            s.AccidentCarry -= n * 1_000_000;
            s.Stats.Accidents += n;
            m_NewAccidents += n;
        }

        long m_NewAccidents;

        readonly List<OnDemandDrive> m_Drives = new List<OnDemandDrive>();

        /// <summary>Most drives waiting to go on the traffic; more are counted but not driven (a sampled trip stands for many).</summary>
        public const int MaxQueuedDrives = 4_096;

        /// <summary>A booked ride or rental to put on the traffic as a car (issues #422, #424): the simulation drives one car per booked trip.</summary>
        public void QueueDrive(in OnDemandDrive d)
        {
            if (m_Drives.Count < MaxQueuedDrives) m_Drives.Add(d);
        }

        /// <summary>The drives queued since the last call, in the order they were booked.</summary>
        public List<OnDemandDrive> TakeDrives()
        {
            var list = new List<OnDemandDrive>(m_Drives);
            m_Drives.Clear();
            return list;
        }

        /// <summary>The collisions since the last call (for the notifications and the safety statistics).</summary>
        public long TakeAccidents()
        {
            long n = m_NewAccidents;
            m_NewAccidents = 0;
            return n;
        }

        /// <summary>Average watts one shared electric car draws charging in its bay (about 60 km a day at 0.18 kWh a km).</summary>
        public const long ChargeWattsPerCar = 450;

        /// <summary>
        /// The charging load of the electric car sharing schemes' stations on the power
        /// network (issue #424): each station's cars (in the bays and on their way back),
        /// at <see cref="ChargeWattsPerCar"/>, in station order.
        /// </summary>
        public List<(long station, float x, float z, long watts)> StationCharging(IReadOnlyList<MobilityServiceType> types)
        {
            var loads = new List<(long, float, float, long)>();
            foreach (CarShareStation st in m_Stations.Values)
            {
                MobilityServiceType t = FindType(types, st.TypeId);
                if (t == null || !t.Electric || Service(st.TypeId) == null) continue;
                long watts = (long)Math.Max(1, st.Bays) * ChargeWattsPerCar;
                loads.Add((st.Id, st.X, st.Z, watts));
            }

            return loads;
        }

        /// <summary>A trip that wanted a ride or a car and found none counts here (for the statistics).</summary>
        public void Unserved(string typeId, int weight)
        {
            OnDemandService s = Service(typeId);
            if (s != null) s.Stats.Unserved += Math.Max(0, weight);
        }

        /// <summary>
        /// The best shared car for a trip from (fromX, fromZ) to (toX, toZ): from
        /// the nearest station of a scheme with a car in its walk, to the nearest
        /// station of the same scheme with a bay free near the door; or a
        /// free-floating car when the trip starts and ends in the zone
        /// (<paramref name="fromInZone"/>, <paramref name="toInZone"/>), the walk to
        /// it half the spacing of its free cars over the zone's share of the town.
        /// The fare for the drive of <paramref name="driveSeconds"/>; the cheapest
        /// in money and walking (counted double) wins, ties by id. Not Ok when none.
        /// </summary>
        public CarShareQuote QuoteCarShare(float fromX, float fromZ, float toX, float toZ, float driveSeconds, bool fromInZone, bool toInZone,
            OnDemandRules rules, IReadOnlyList<MobilityServiceType> types, long centsPerHour, float walkSpeed = 1.3f)
        {
            var best = default(CarShareQuote);
            double bestCost = double.PositiveInfinity;
            float metres = (float)Math.Sqrt(Sq(toX - fromX, toZ - fromZ)) * DetourFactor;
            double area = ServedAreaM2(Residents, rules.ResidentsPerKm2);
            foreach (OnDemandService s in m_Services.Values)
            {
                MobilityServiceType t = FindType(types, s.TypeId);
                if (t == null || t.Kind != MobilityKind.CarShare) continue;
                var q = new CarShareQuote { TypeId = t.Id, FromStation = -1, ToStation = -1 };
                if (t.StationAsset != null)
                {
                    CarShareStation from = NearestStation(t.Id, fromX, fromZ, t.MaxWalkMetres, needCar: true, needBay: false);
                    if (from == null) continue;
                    CarShareStation to = NearestStation(t.Id, toX, toZ, t.MaxWalkMetres, needCar: false, needBay: true, not: from.Id) ?? (FreeBayAfterTake(from) ? from : null);
                    if (to == null) continue;
                    // Returned to where it was taken from (a round trip) only when it stands near the door too.
                    if (to.Id == from.Id && Sq(from.X - toX, from.Z - toZ) > t.MaxWalkMetres * t.MaxWalkMetres) continue;
                    q.FromStation = from.Id;
                    q.ToStation = to.Id;
                    q.WalkMetres = (float)(Math.Sqrt(Sq(from.X - fromX, from.Z - fromZ)) + Math.Sqrt(Sq(to.X - toX, to.Z - toZ)));
                }
                else
                {
                    if (!fromInZone || !toInZone || s.FloatingFree <= 0) continue;
                    float walk = NearestOfMetres(area, s.FloatingFree) * DetourFactor;
                    if (walk > t.MaxWalkMetres) continue;
                    q.WalkMetres = walk;
                }

                q.Ok = true;
                q.FareCents = t.FareCents(metres, driveSeconds);
                double cost = q.FareCents + 2.0 * q.WalkMetres / Math.Max(0.1f, walkSpeed) * centsPerHour / 3_600.0;
                if (cost < bestCost)
                {
                    bestCost = cost;
                    best = q;
                }
            }

            return best;
        }

        static bool FreeBayAfterTake(CarShareStation s) => s.Bays - (s.Cars - 1) - s.Incoming > 0;

        /// <summary>
        /// Takes up to <paramref name="weight"/> shared cars for a quoted rental
        /// starting at <paramref name="calendarMs"/> and driving for
        /// <paramref name="driveSeconds"/>; returns how many were taken (0 when the
        /// quote no longer holds). Fares and the charge the cars need are counted.
        /// </summary>
        public int TakeCarShare(in CarShareQuote q, float metres, float driveSeconds, int weight, long calendarMs, IReadOnlyList<MobilityServiceType> types)
        {
            OnDemandService s = Service(q.TypeId);
            MobilityServiceType t = FindType(types, q.TypeId);
            if (!q.Ok || s == null || t == null || weight <= 0) return 0;
            int n;
            if (q.FromStation >= 0)
            {
                CarShareStation from = Station(q.FromStation), to = Station(q.ToStation);
                if (from == null || to == null) return 0;
                // As many cars as the trip stands for, as far as the station has them and the far end has bays (a round trip keeps its own).
                n = Math.Min(weight, from.Cars);
                if (to.Id != from.Id) n = Math.Min(n, to.FreeBays);
                if (n <= 0) return 0;
                from.Cars -= n;
                to.Incoming += n;
            }
            else
            {
                n = Math.Min(weight, s.FloatingFree);
                if (n <= 0) return 0;
                s.FloatingFree -= n;
            }

            long paid = (long)Math.Round(metres * DetourFactor);
            long fare = q.FareCents * n;
            OnDemandStats st = s.Stats;
            st.Trips += n;
            st.PaidMetres += paid * n;
            st.FareCents += fare;
            if (t.Electric) st.ChargedKwh += (long)Math.Round(paid * n * KwhPerKm / 1000.0);
            Crash(s, t, paid * n);
            long id = m_NextRental++;
            m_Rentals[id] = new Rental { TypeId = t.Id, Count = n, ToStation = q.ToStation, EndMs = calendarMs + Math.Max(60_000L, (long)Math.Ceiling(driveSeconds * 1000.0)) };
            return n;
        }

        void EndRentals(long calendarMs)
        {
            List<long> ended = null;
            foreach (KeyValuePair<long, Rental> r in m_Rentals)
            {
                if (r.Value.EndMs <= calendarMs) (ended ??= new List<long>()).Add(r.Key);
            }

            if (ended == null) return;
            foreach (long id in ended)
            {
                Rental r = m_Rentals[id];
                m_Rentals.Remove(id);
                if (r.ToStation < 0)
                {
                    OnDemandService s = Service(r.TypeId);
                    if (s != null && s.Vehicles > 0) s.FloatingFree = Math.Min(s.Vehicles, s.FloatingFree + r.Count);
                    continue;
                }

                CarShareStation to = Station(r.ToStation);
                if (to != null)
                {
                    to.Incoming = Math.Max(0, to.Incoming - r.Count);
                    int park = Math.Min(r.Count, Math.Max(0, to.Bays - to.Cars - to.Incoming));
                    to.Cars += park;
                    for (int i = park; i < r.Count; i++)
                    {
                        CarShareStation other = NearestStation(r.TypeId, to.X, to.Z, float.PositiveInfinity, needCar: false, needBay: true);
                        if (other == null) break;
                        other.Cars++;
                    }

                    continue;
                }

                // Its station went while it was out: the nearest of its scheme with a bay, else the operator takes it away.
                for (int i = 0; i < r.Count; i++)
                {
                    CarShareStation other = NearestStation(r.TypeId, 0f, 0f, float.PositiveInfinity, needCar: false, needBay: true);
                    if (other == null) break;
                    other.Cars++;
                }
            }
        }

        /// <summary>The licences of the shared cars, for each calendar day begun since the last update.</summary>
        void PayLicences(long calendarMs, IReadOnlyList<MobilityServiceType> types, OnDemandPolicy city)
        {
            long day = Floor(calendarMs, DayMs);
            if (m_LastLicenceDay == long.MinValue || day < m_LastLicenceDay)
            {
                m_LastLicenceDay = day;
                return;
            }

            long days = day - m_LastLicenceDay;
            if (days <= 0) return;
            m_LastLicenceDay = day;
            foreach (OnDemandService s in m_Services.Values)
            {
                MobilityServiceType t = FindType(types, s.TypeId);
                if (t == null || t.Kind != MobilityKind.CarShare || s.Vehicles <= 0) continue;
                long cents = Math.Max(0, city.CarShareLicenceCentsPerYear) * s.Vehicles * days / 365;
                s.Stats.LevyCents += cents;
                m_PendingIncome += cents;
            }
        }

        static long Floor(long a, long m) => (a - Mod(a, m)) / m;

        /// <summary>What the municipality got (levies and licences) since the last call.</summary>
        public long TakeIncome()
        {
            long income = m_PendingIncome;
            m_PendingIncome = 0;
            return income;
        }

        /// <summary>Whether there are shared cars in reach of a home: a station of a scheme within its walk, or the home in a free-floating zone with a scheme running.</summary>
        public bool CarShareNear(float x, float z, bool inZone, IReadOnlyList<MobilityServiceType> types)
        {
            foreach (OnDemandService s in m_Services.Values)
            {
                MobilityServiceType t = FindType(types, s.TypeId);
                if (t == null || t.Kind != MobilityKind.CarShare) continue;
                if (t.StationAsset == null)
                {
                    if (inZone && s.Vehicles > 0) return true;
                }
                else if (NearestStation(t.Id, x, z, t.MaxWalkMetres, needCar: false, needBay: false) != null)
                {
                    return true;
                }
            }

            return false;
        }

        CarShareStation NearestStation(string typeId, float x, float z, float maxMetres, bool needCar, bool needBay, long not = long.MinValue)
        {
            CarShareStation best = null;
            float bestD = float.IsPositiveInfinity(maxMetres) ? float.PositiveInfinity : maxMetres * maxMetres;
            foreach (CarShareStation s in m_Stations.Values)
            {
                if (s.TypeId != typeId || s.Id == not || (needCar && s.Cars <= 0) || (needBay && s.FreeBays <= 0)) continue;
                float d = Sq(s.X - x, s.Z - z);
                if (d <= bestD && (best == null || d < bestD))
                {
                    bestD = d;
                    best = s;
                }
            }

            return best;
        }

        static float Sq(float dx, float dz) => dx * dx + dz * dz;

        /// <summary>Everything gone: a new game.</summary>
        public void Clear()
        {
            m_Services.Clear();
            m_Stations.Clear();
            m_Rentals.Clear();
            m_NextRental = 1;
            m_HourStartMs = long.MinValue;
            m_LastLicenceDay = long.MinValue;
            m_PendingIncome = 0;
            Residents = 0;
            m_Drives.Clear();
            m_NewAccidents = 0;
            m_Areas.Clear();
        }

        // ---------------------------------------------------------------- saved games

        /// <summary>Writes the services (cars, this hour, surge, totals), the stations with their cars, the rentals under way and the clocks. Not the types or rules.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(m_NextRental);
            w.Write(m_HourStartMs);
            w.Write(m_LastLicenceDay);
            w.Write(m_PendingIncome);
            w.Write(Residents);
            w.Write(m_Services.Count);
            foreach (OnDemandService s in m_Services.Values)
            {
                w.Write(s.TypeId);
                w.Write(s.Vehicles);
                w.Write(s.BusySeconds);
                w.Write(s.HourTrips);
                w.Write(s.HourFareCents);
                w.Write(s.HourMetres);
                w.Write(s.SurgeBp);
                w.Write(s.UtilisationBp);
                w.Write(s.FloatingFree);
                OnDemandStats st = s.Stats;
                w.Write(st.Trips);
                w.Write(st.PaidMetres);
                w.Write(st.EmptyMetres);
                w.Write(st.FareCents);
                w.Write(st.LevyCents);
                w.Write(st.DriverCents);
                w.Write(st.ChargedKwh);
                w.Write(st.Unserved);
                w.Write(st.Accidents);
                w.Write(st.ZonePickups);
                w.Write(st.KerbPickups);
                w.Write(s.AccidentCarry);
                w.Write(s.TopUpCentsPerTrip);
            }

            w.Write(m_Stations.Count);
            foreach (CarShareStation s in m_Stations.Values)
            {
                w.Write(s.Id);
                w.Write(s.TypeId);
                w.Write(s.X);
                w.Write(s.Z);
                w.Write(s.Bays);
                w.Write(s.Cars);
                w.Write(s.Incoming);
            }

            w.Write(m_Rentals.Count);
            foreach (KeyValuePair<long, Rental> r in m_Rentals)
            {
                w.Write(r.Key);
                w.Write(r.Value.TypeId);
                w.Write(r.Value.Count);
                w.Write(r.Value.ToStation);
                w.Write(r.Value.EndMs);
            }

            w.Write(m_NewAccidents);
            w.Write(m_Drives.Count);
            foreach (OnDemandDrive d in m_Drives)
            {
                w.Write(d.StartX);
                w.Write(d.StartZ);
                w.Write(d.FromX);
                w.Write(d.FromZ);
                w.Write(d.ToX);
                w.Write(d.ToZ);
                w.Write(d.Shared);
            }

            // 4: the service areas (#423), by type.
            w.Write(m_Areas.Count);
            foreach (KeyValuePair<string, ServiceArea> a in m_Areas)
            {
                w.Write(a.Key);
                a.Value.Write(w);
            }

            // 5: rides refused outside a service area, by service.
            w.Write(m_Services.Count);
            foreach (OnDemandService s in m_Services.Values)
            {
                w.Write(s.TypeId);
                w.Write(s.Stats.OutsideArea);
            }
        }

        /// <summary>The most services, stations and rentals a save may hold (a broken or hostile file is refused, not believed).</summary>
        public const int MaxSaved = 1 << 20;

        /// <summary>Reads what <see cref="Write"/> wrote, replacing everything.</summary>
        public void Read(BinaryReader r, int version = SaveVersion)
        {
            if (version < 1 || version > SaveVersion) throw new InvalidDataException($"On-demand mobility format {version} is not supported.");
            Clear();
            m_NextRental = r.ReadInt64();
            m_HourStartMs = r.ReadInt64();
            m_LastLicenceDay = r.ReadInt64();
            m_PendingIncome = r.ReadInt64();
            Residents = r.ReadInt32();
            int services = Count(r);
            for (int i = 0; i < services; i++)
            {
                var s = new OnDemandService
                {
                    TypeId = r.ReadString(),
                    Vehicles = r.ReadInt32(),
                    BusySeconds = r.ReadInt64(),
                    HourTrips = r.ReadInt64(),
                    HourFareCents = r.ReadInt64(),
                    HourMetres = r.ReadInt64(),
                    SurgeBp = r.ReadInt32(),
                    UtilisationBp = r.ReadInt32(),
                    FloatingFree = r.ReadInt32(),
                    Stats = new OnDemandStats
                    {
                        Trips = r.ReadInt64(),
                        PaidMetres = r.ReadInt64(),
                        EmptyMetres = r.ReadInt64(),
                        FareCents = r.ReadInt64(),
                        LevyCents = r.ReadInt64(),
                        DriverCents = r.ReadInt64(),
                        ChargedKwh = r.ReadInt64(),
                        Unserved = r.ReadInt64(),
                    },
                };
                if (version >= 2)
                {
                    s.Stats.Accidents = r.ReadInt64();
                    s.Stats.ZonePickups = r.ReadInt64();
                    s.Stats.KerbPickups = r.ReadInt64();
                    s.AccidentCarry = r.ReadInt64();
                }

                if (version >= 3) s.TopUpCentsPerTrip = r.ReadInt64();

                m_Services[s.TypeId] = s;
            }

            int stations = Count(r);
            for (int i = 0; i < stations; i++)
            {
                var s = new CarShareStation
                {
                    Id = r.ReadInt64(),
                    TypeId = r.ReadString(),
                    X = r.ReadSingle(),
                    Z = r.ReadSingle(),
                    Bays = r.ReadInt32(),
                    Cars = r.ReadInt32(),
                    Incoming = r.ReadInt32(),
                };
                m_Stations[s.Id] = s;
            }

            int rentals = Count(r);
            for (int i = 0; i < rentals; i++)
            {
                long id = r.ReadInt64();
                m_Rentals[id] = new Rental { TypeId = r.ReadString(), Count = r.ReadInt32(), ToStation = r.ReadInt64(), EndMs = r.ReadInt64() };
            }

            if (version < 2) return;
            m_NewAccidents = r.ReadInt64();
            int drives = r.ReadInt32();
            if (drives < 0 || drives > MaxQueuedDrives) throw new InvalidDataException($"On-demand mobility: {drives} drives is not a count a save holds.");
            for (int i = 0; i < drives; i++)
            {
                m_Drives.Add(new OnDemandDrive
                {
                    StartX = r.ReadSingle(), StartZ = r.ReadSingle(), FromX = r.ReadSingle(), FromZ = r.ReadSingle(),
                    ToX = r.ReadSingle(), ToZ = r.ReadSingle(), Shared = r.ReadBoolean(),
                });
            }

            if (version < 4) return;
            int areas = Count(r);
            for (int i = 0; i < areas; i++)
            {
                string type = r.ReadString();
                m_Areas[type] = ServiceArea.Read(r);
            }

            if (version < 5) return;
            int refused = Count(r);
            for (int i = 0; i < refused; i++)
            {
                string type = r.ReadString();
                long outside = r.ReadInt64();
                if (m_Services.TryGetValue(type, out OnDemandService s)) s.Stats.OutsideArea = outside;
            }
        }

        static int Count(BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > MaxSaved) throw new InvalidDataException($"On-demand mobility: {n} entries is not a count a save holds.");
            return n;
        }
    }

    /// <summary>
    /// Whether self-driving vehicles may run city-wide now (issue #423): the ruleset's
    /// <see cref="OnDemandRules.Autonomous"/> under the <c>autonomous_vehicles</c>
    /// policy, set by the simulation each tick from the saved policies. Line vehicles
    /// that drive themselves are offered only when it is not <see cref="AutonomousPermit.Banned"/>.
    /// </summary>
    public static class AutonomousPolicy
    {
        public static AutonomousPermit CityPermit = AutonomousPermit.SafetyOperator;
    }

    /// <summary>
    /// Car sharing and car ownership (issue #424): households with shared cars
    /// in reach keep one car fewer than they would, some of them
    /// (<see cref="OnDemandRules.CarShareForgoPermille"/>), by a fixed draw from
    /// the household's seed, so the same household always does or never does.
    /// <see cref="Covered"/> is set by the simulation to the shared cars in play.
    /// </summary>
    public static class CarShareOwnership
    {
        /// <summary>Whether there are shared cars near a home at (x, z); null: none anywhere (no scheme, or no game).</summary>
        public static Func<float, float, bool> Covered;

        /// <summary>Thousandths of households near shared cars that keep a car fewer (the rules in play).</summary>
        public static int ForgoPermille = 200;

        /// <summary>The cars a household wants with shared cars near its home or without: one fewer for those whose draw falls under <paramref name="forgoPermille"/>.</summary>
        public static int Target(int target, bool covered, uint householdSeed, int forgoPermille)
        {
            if (!covered || target <= 0 || forgoPermille <= 0) return target;
            uint h = householdSeed ^ 0x43534852u;
            h ^= h >> 16;
            h *= 0x7FEB352Du;
            h ^= h >> 15;
            h *= 0x846CA68Bu;
            h ^= h >> 16;
            return h % 1000 < (uint)Math.Min(1000, forgoPermille) ? target - 1 : target;
        }

        /// <summary>The cars a household at (x, z) wants under the shared cars in play (<see cref="Covered"/>).</summary>
        public static int TargetAt(int target, float x, float z, uint householdSeed)
        {
            Func<float, float, bool> covered = Covered;
            return covered == null ? target : Target(target, covered(x, z), householdSeed, ForgoPermille);
        }
    }
}
