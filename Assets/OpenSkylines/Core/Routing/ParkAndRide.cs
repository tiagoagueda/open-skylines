using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Core.Routing
{
    /// <summary>What a traveller leaves at a park-and-ride site.</summary>
    public enum ParkAndRideKind : byte
    {
        /// <summary>A car, in a car park near a stop (park-and-ride).</summary>
        Car,

        /// <summary>A bike, in the racks at a station (bike-and-ride).</summary>
        Bike,
    }

    /// <summary>
    /// A place where trips leave their car or bike and go on by public
    /// transport (issue #180): a car park near a stop, or a station's bike
    /// racks. <see cref="Used"/> counts the vehicles left by park-and-ride
    /// trips (what <see cref="ParkAndRideSites"/> holds for them, saved);
    /// <see cref="Occupied"/> the rest (cars parked by other drivers, set from
    /// the car park each tick). A full site is not offered.
    /// </summary>
    public sealed class ParkAndRideSite
    {
        public ParkAndRideKind Kind;

        /// <summary>A car park's <c>ParkingPlace.Key</c> (its persistent id); a bike rack's stop key.</summary>
        public long Key;

        /// <summary>Map metres.</summary>
        public float X;
        public float Z;

        public int Capacity;

        /// <summary>Vehicles of other users (drivers parked in the car park for its own sake).</summary>
        public int Occupied;

        /// <summary>Vehicles left here by park-and-ride or bike-and-ride trips, still away.</summary>
        public int Used;

        /// <summary>What leaving a vehicle here costs an hour, cents (a car park's fee; racks are free).</summary>
        public long FeePerHourCents;

        /// <summary>Whether the fee goes to the municipality's budget.</summary>
        public bool Municipal;

        public int Free => Math.Max(0, Capacity - Occupied - Used);
    }

    /// <summary>A vehicle a person left at a site, to fetch on the way home.</summary>
    public struct ParkAndRideHolding
    {
        public ParkAndRideKind Kind;
        public long SiteKey;

        /// <summary>Where it was left (kept even if the site goes, so it can still be fetched).</summary>
        public float X;
        public float Z;

        /// <summary>Real trips the one stands for (<c>TripRequest.Weight</c>).</summary>
        public int Weight;

        /// <summary>Calendar day it was left.</summary>
        public long Day;
    }

    /// <summary>Park-and-ride and bike-and-ride since the game started (saved).</summary>
    public sealed class ParkAndRideStats
    {
        /// <summary>Real trips that drove or cycled to a site and rode on.</summary>
        public long CarTrips;
        public long BikeTrips;

        /// <summary>Real trips that fetched their vehicle on the way home, by public transport back to the site.</summary>
        public long Returns;

        /// <summary>Vehicles fetched without a ride back (no service, or left more than <see cref="ParkAndRideSites.KeepDays"/> days).</summary>
        public long Fetched;

        /// <summary>Fees paid at car parks, cents.</summary>
        public long FeesCents;
    }

    /// <summary>
    /// Every park-and-ride car park and bike rack of the city and the
    /// vehicles left at them (issue #180; docs/design/ROUTING.md,
    /// "Park-and-ride and bike-and-ride"). The sites are rebuilt from the
    /// world (car parks near stops, racks at stations) whenever it changes,
    /// with <see cref="Set"/>; the vehicles left (the holdings, by person) are
    /// the saved state, and each site's <see cref="ParkAndRideSite.Used"/>
    /// follows from them. Deterministic: sites are kept in kind and key
    /// order, holdings by person id.
    /// </summary>
    public sealed class ParkAndRideSites
    {
        /// <summary>Layout of <see cref="Write"/>.</summary>
        public const int SaveVersion = 1;

        /// <summary>A vehicle left longer than this many days is fetched (its owner moved away, or went home another way).</summary>
        public const int KeepDays = 2;

        readonly List<ParkAndRideSite> m_Sites = new List<ParkAndRideSite>();
        readonly Dictionary<(ParkAndRideKind, long), ParkAndRideSite> m_ByKey = new Dictionary<(ParkAndRideKind, long), ParkAndRideSite>();
        readonly SortedDictionary<ulong, ParkAndRideHolding> m_Held = new SortedDictionary<ulong, ParkAndRideHolding>();
        ulong m_Layout;

        public IReadOnlyList<ParkAndRideSite> Sites => m_Sites;
        public int SiteCount => m_Sites.Count;

        /// <summary>Vehicles left now, by person.</summary>
        public IReadOnlyDictionary<ulong, ParkAndRideHolding> Held => m_Held;

        /// <summary>Changes whenever a site is added, moved, resized or taken away (planners map sites to graph nodes again).</summary>
        public int Revision { get; private set; }

        public ParkAndRideStats Stats { get; private set; } = new ParkAndRideStats();

        public ParkAndRideSite Find(ParkAndRideKind kind, long key) => m_ByKey.TryGetValue((kind, key), out ParkAndRideSite s) ? s : null;

        /// <summary>Replaces the sites (in any order: they are sorted); the vehicles left at them stay.</summary>
        public void Set(IEnumerable<ParkAndRideSite> sites)
        {
            m_Sites.Clear();
            m_ByKey.Clear();
            if (sites != null)
            {
                foreach (ParkAndRideSite s in sites)
                {
                    if (s != null && !m_ByKey.ContainsKey((s.Kind, s.Key)))
                    {
                        m_ByKey[(s.Kind, s.Key)] = s;
                        m_Sites.Add(s);
                    }
                }
            }

            m_Sites.Sort((a, b) => a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind) : a.Key.CompareTo(b.Key));
            RecountUsed();
            ulong layout = LayoutFingerprint();
            if (layout != m_Layout)
            {
                m_Layout = layout;
                Revision++;
            }
        }

        /// <summary>Whether this person has a vehicle left at a site.</summary>
        public bool Holds(ulong person, out ParkAndRideHolding holding) => m_Held.TryGetValue(person, out holding);

        /// <summary>A person leaves their vehicle at <paramref name="site"/>. False (nothing changes) when the site is full or they already left one.</summary>
        public bool Take(ulong person, ParkAndRideSite site, int weight, long day)
        {
            if (site == null || site.Free <= 0 || m_Held.ContainsKey(person))
            {
                return false;
            }

            weight = Math.Max(1, weight);
            m_Held[person] = new ParkAndRideHolding { Kind = site.Kind, SiteKey = site.Key, X = site.X, Z = site.Z, Weight = weight, Day = day };
            site.Used += weight;
            if (site.Kind == ParkAndRideKind.Car) Stats.CarTrips += weight;
            else Stats.BikeTrips += weight;
            return true;
        }

        /// <summary>A person fetches the vehicle they left. False when they left none.</summary>
        public bool Release(ulong person, out ParkAndRideHolding holding)
        {
            if (!m_Held.TryGetValue(person, out holding))
            {
                return false;
            }

            m_Held.Remove(person);
            ParkAndRideSite site = Find(holding.Kind, holding.SiteKey);
            if (site != null)
            {
                site.Used = Math.Max(0, site.Used - holding.Weight);
            }

            return true;
        }

        /// <summary>Fetches every vehicle left <see cref="KeepDays"/> days or more before <paramref name="day"/>; returns how many.</summary>
        public int Expire(long day)
        {
            List<ulong> old = null;
            foreach (KeyValuePair<ulong, ParkAndRideHolding> kv in m_Held)
            {
                if (day - kv.Value.Day >= KeepDays)
                {
                    (old ??= new List<ulong>()).Add(kv.Key);
                }
            }

            if (old == null)
            {
                return 0;
            }

            foreach (ulong person in old)
            {
                Release(person, out ParkAndRideHolding h);
                Stats.Fetched += h.Weight;
            }

            return old.Count;
        }

        /// <summary>Forgets every vehicle left and the totals (a new game, or a save without them).</summary>
        public void ClearHoldings()
        {
            m_Held.Clear();
            Stats = new ParkAndRideStats();
            RecountUsed();
        }

        void RecountUsed()
        {
            foreach (ParkAndRideSite s in m_Sites)
            {
                s.Used = 0;
            }

            foreach (ParkAndRideHolding h in m_Held.Values)
            {
                ParkAndRideSite s = Find(h.Kind, h.SiteKey);
                if (s != null)
                {
                    s.Used += h.Weight;
                }
            }
        }

        ulong LayoutFingerprint()
        {
            ulong h = 14695981039346656037UL;
            void mix(ulong v)
            {
                h ^= v;
                h *= 1099511628211UL;
            }

            mix((ulong)m_Sites.Count);
            foreach (ParkAndRideSite s in m_Sites)
            {
                mix((ulong)s.Kind);
                mix((ulong)s.Key);
                mix((ulong)(uint)BitConverter.SingleToInt32Bits(s.X));
                mix((ulong)(uint)BitConverter.SingleToInt32Bits(s.Z));
            }

            return h;
        }

        /// <summary>The vehicles left and the totals (the sites are rebuilt from the world).</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(m_Held.Count);
            foreach (KeyValuePair<ulong, ParkAndRideHolding> kv in m_Held)
            {
                w.Write(kv.Key);
                w.Write((byte)kv.Value.Kind);
                w.Write(kv.Value.SiteKey);
                w.Write(kv.Value.X);
                w.Write(kv.Value.Z);
                w.Write(kv.Value.Weight);
                w.Write(kv.Value.Day);
            }

            w.Write(Stats.CarTrips);
            w.Write(Stats.BikeTrips);
            w.Write(Stats.Returns);
            w.Write(Stats.Fetched);
            w.Write(Stats.FeesCents);
        }

        public void Read(BinaryReader r, int version)
        {
            m_Held.Clear();
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                ulong person = r.ReadUInt64();
                var h = new ParkAndRideHolding
                {
                    Kind = (ParkAndRideKind)r.ReadByte(),
                    SiteKey = r.ReadInt64(),
                    X = r.ReadSingle(),
                    Z = r.ReadSingle(),
                    Weight = r.ReadInt32(),
                    Day = r.ReadInt64(),
                };
                m_Held[person] = h;
            }

            Stats = new ParkAndRideStats
            {
                CarTrips = r.ReadInt64(),
                BikeTrips = r.ReadInt64(),
                Returns = r.ReadInt64(),
                Fetched = r.ReadInt64(),
                FeesCents = r.ReadInt64(),
            };
            RecountUsed();
        }

        /// <summary>
        /// Bike rack spaces a station of this mode has (bike-and-ride): many at
        /// railway and metro stations, some at tram and ferry stops, none at bus
        /// stops (people lock a bike to a post there, if at all).
        /// </summary>
        public static int BikeRackSpaces(TransitMode mode) => mode switch
        {
            TransitMode.CommuterRail or TransitMode.HeavyRail or TransitMode.HighSpeedRail => 80,
            TransitMode.Metro => 40,
            TransitMode.Tram or TransitMode.LightRail or TransitMode.Ferry => 20,
            _ => 0,
        };
    }

    /// <summary>A combined trip a <see cref="ParkAndRidePlanner"/> found.</summary>
    public struct ParkAndRideOption
    {
        public bool Ok;
        public ParkAndRideKind Kind;

        /// <summary>The site the vehicle is left at (or fetched from).</summary>
        public ParkAndRideSite Site;

        /// <summary>The whole trip (out), or the ride back to the site (home).</summary>
        public RouteResult Route;

        /// <summary>Going home: the drive or cycle from the site to the door.</summary>
        public RouteResult Vehicle;

        /// <summary>The public transport part (riders, fares); null going home when the site is within walking reach.</summary>
        public Journey Journey;

        /// <summary>Door-to-door seconds and generalised seconds (with the fee and fuel at the value of time; fares not included).</summary>
        public float Seconds;
        public float GeneralisedSeconds;

        /// <summary>The site's fee for the stay, cents.</summary>
        public long FeeCents;
    }

    /// <summary>
    /// The costs of a combined trip: those of <see cref="Inner"/> (congestion,
    /// tolls, comfort: whatever the caller routes with), except that the car
    /// may only be parked (or the bike locked) at a park-and-ride site with a
    /// free space, never at the far door, at the site's fee for the stay.
    /// </summary>
    public sealed class ParkAndRideCosts : RouteCosts
    {
        RouteCosts m_Inner = new RouteCosts();
        ParkAndRideKind m_Kind;
        Dictionary<int, ParkAndRideSite> m_Sites;

        /// <summary>Seconds to drive into a park-and-ride car park and leave the car (signed bays, no searching).</summary>
        public const float SiteParkSeconds = 120f;

        /// <summary>Hours the vehicle stays, for the fee.</summary>
        public float StayHours;

        public RouteCosts Inner => m_Inner;

        /// <summary>Routes with <paramref name="inner"/>'s costs, leaving the vehicle only at the sites of <paramref name="sites"/> (graph node to site).</summary>
        public void Use(RouteCosts inner, ParkAndRideKind kind, Dictionary<int, ParkAndRideSite> sites, float stayHours)
        {
            m_Inner = inner ?? new RouteCosts();
            m_Kind = kind;
            m_Sites = sites;
            StayHours = stayHours;
            ValueOfTimeCentsPerHour = m_Inner.ValueOfTimeCentsPerHour;
            WalkWeight = m_Inner.WalkWeight;
            WaitWeight = m_Inner.WaitWeight;
            RideWeight = m_Inner.RideWeight;
            BikeWeight = m_Inner.BikeWeight;
            DriveWeight = m_Inner.DriveWeight;
            TransferPenaltySeconds = m_Inner.TransferPenaltySeconds;
            HubTransferPenaltySeconds = m_Inner.HubTransferPenaltySeconds;
            CarCentsPerKm = m_Inner.CarCentsPerKm;
            UnparkSeconds = m_Inner.UnparkSeconds;
            ParkSeconds = m_Inner.ParkSeconds;
            UnlockBikeSeconds = m_Inner.UnlockBikeSeconds;
            LockBikeSeconds = m_Inner.LockBikeSeconds;
        }

        bool Leaves(in RouteEdge e) => m_Kind == ParkAndRideKind.Car ? e.Kind == RouteEdgeKind.Park : e.Kind == RouteEdgeKind.LockBike;

        /// <summary>The site a leaving edge leaves the vehicle at, if it has room; null otherwise (and for the doors).</summary>
        ParkAndRideSite SiteOf(in RouteEdge e) =>
            e.From != e.To && m_Sites != null && m_Sites.TryGetValue(e.From, out ParkAndRideSite s) && s.Free > 0 ? s : null;

        public override float Seconds(in RouteEdge e, RouteGraph graph)
        {
            if (!Leaves(e))
            {
                return m_Inner.Seconds(e, graph);
            }

            if (SiteOf(e) == null)
            {
                return float.PositiveInfinity;
            }

            return e.Seconds + (m_Kind == ParkAndRideKind.Car ? SiteParkSeconds : m_Inner.LockBikeSeconds);
        }

        public override float Cents(in RouteEdge e, RouteGraph graph)
        {
            if (!Leaves(e))
            {
                return m_Inner.Cents(e, graph);
            }

            ParkAndRideSite s = SiteOf(e);
            return s == null ? 0f : FeeFor(s, StayHours);
        }

        public override float ComfortSeconds(in RouteEdge e, RouteGraph graph) => m_Inner.ComfortSeconds(e, graph);

        public override float Weight(RouteEdgeKind kind) => m_Inner.Weight(kind);

        /// <summary>A site's fee for a stay, cents (whole cents, rounded down as car parks charge).</summary>
        public static long FeeFor(ParkAndRideSite site, float hours) =>
            site == null || site.FeePerHourCents <= 0 || hours <= 0f ? 0L : (long)Math.Floor(site.FeePerHourCents * (double)hours);
    }

    /// <summary>
    /// Finds park-and-ride and bike-and-ride trips (issue #180) on a
    /// <see cref="RouteNetwork"/> whose graph has the car or bike layer and
    /// the lines: set off in the vehicle from the door, leave it at a site with
    /// room (<see cref="ParkAndRideCosts"/>), walk to the stop and ride on. A
    /// trip that would not ride anything is no combined trip. Going home, the
    /// way back: public transport (or a walk) to the site, then the vehicle to
    /// the door. One planner per owner; it remembers which graph nodes are at
    /// which site until the graph or the sites change.
    /// </summary>
    public sealed class ParkAndRidePlanner
    {
        /// <summary>A car or bike node this close to a site leaves the vehicle there, metres.</summary>
        public float SiteMetres = 150f;

        /// <summary>Combined trips are not looked for on trips shorter than this, metres (straight line).</summary>
        public float MinTripMetres = 1500f;

        readonly Dictionary<int, ParkAndRideSite> m_CarNodes = new Dictionary<int, ParkAndRideSite>();
        readonly Dictionary<int, ParkAndRideSite> m_BikeNodes = new Dictionary<int, ParkAndRideSite>();
        readonly Dictionary<int, float> m_Distance = new Dictionary<int, float>();
        readonly List<Accessibility.NodeDistance> m_Near = new List<Accessibility.NodeDistance>();
        readonly ParkAndRideCosts m_Costs = new ParkAndRideCosts();
        RouteGraph m_Graph;
        ParkAndRideSites m_Sites;
        int m_Revision = -1;

        /// <summary>Car and bike nodes mapped to a site (for tests and statistics).</summary>
        public int CarNodes => m_CarNodes.Count;
        public int BikeNodes => m_BikeNodes.Count;

        void Map(RouteGraph g, ParkAndRideSites sites)
        {
            if (g == m_Graph && sites == m_Sites && sites.Revision == m_Revision)
            {
                return;
            }

            m_Graph = g;
            m_Sites = sites;
            m_Revision = sites.Revision;
            m_CarNodes.Clear();
            m_BikeNodes.Clear();
            m_Distance.Clear();
            foreach (ParkAndRideSite s in sites.Sites)
            {
                bool car = s.Kind == ParkAndRideKind.Car;
                Dictionary<int, ParkAndRideSite> into = car ? m_CarNodes : m_BikeNodes;
                g.Nearest(car ? RouteLayer.Car : RouteLayer.Bike, s.X, s.Z, SiteMetres, RouteSearch.AccessNodes, m_Near);
                foreach (Accessibility.NodeDistance n in m_Near)
                {
                    // A node near two sites belongs to the nearer (sites are in key order, so ties go to the first).
                    if (!m_Distance.TryGetValue(n.Node, out float had) || n.Metres < had)
                    {
                        m_Distance[n.Node] = n.Metres;
                        into[n.Node] = s;
                    }
                }
            }
        }

        /// <summary>
        /// The best trip from (fx, fz) to (tx, tz) setting off in the
        /// <paramref name="kind"/> of vehicle, leaving it at a site and riding
        /// on; <see cref="ParkAndRideOption.Ok"/> false when there is none.
        /// </summary>
        /// <param name="costs">The costs to route with (as for the other trips); the parking is the site's.</param>
        /// <param name="stayHours">How long the vehicle stays, for the fee.</param>
        public ParkAndRideOption Plan(RouteNetwork routes, ParkAndRideSites sites, ParkAndRideKind kind, float fx, float fz, float tx, float tz, RouteCosts costs, float stayHours)
        {
            RouteGraph g = routes?.Graph;
            if (g == null || sites == null || sites.SiteCount == 0 || g.CountIn(kind == ParkAndRideKind.Car ? RouteLayer.Car : RouteLayer.Bike) == 0)
            {
                return default;
            }

            float dx = tx - fx, dz = tz - fz;
            if (dx * dx + dz * dz < MinTripMetres * MinTripMetres)
            {
                return default;
            }

            Map(g, sites);
            Dictionary<int, ParkAndRideSite> nodes = kind == ParkAndRideKind.Car ? m_CarNodes : m_BikeNodes;
            if (nodes.Count == 0)
            {
                return default;
            }

            m_Costs.Use(costs, kind, nodes, stayHours);
            RouteModes vehicle = kind == ParkAndRideKind.Car ? RouteModes.Car : RouteModes.Bike;
            var q = new RouteQuery(fx, fz, tx, tz, RouteModes.Walk | RouteModes.Transit | vehicle) { VehicleStart = true };
            RouteResult r = routes.Find(q, m_Costs);
            if (r == null || !r.UsesTransit)
            {
                return default;
            }

            ParkAndRideSite site = null;
            RouteEdgeKind leave = kind == ParkAndRideKind.Car ? RouteEdgeKind.Park : RouteEdgeKind.LockBike;
            foreach (RouteLeg l in r.Legs)
            {
                if (l.Kind == leave && l.FromNode >= 0 && nodes.TryGetValue(l.FromNode, out site))
                {
                    break;
                }
            }

            if (site == null)
            {
                return default;
            }

            return new ParkAndRideOption
            {
                Ok = true,
                Kind = kind,
                Site = site,
                Route = r,
                Journey = r.ToJourney(),
                Seconds = r.Seconds,
                GeneralisedSeconds = r.GeneralisedSeconds,
                FeeCents = ParkAndRideCosts.FeeFor(site, stayHours),
            };
        }

        /// <summary>
        /// The way home of a person who left a vehicle: public transport (or a
        /// walk) from (fx, fz) back to where it was left, then the vehicle from
        /// there to the door at (tx, tz). Not Ok when either part has no way.
        /// </summary>
        public ParkAndRideOption PlanReturn(RouteNetwork routes, ParkAndRideSites sites, in ParkAndRideHolding held, float fx, float fz, float tx, float tz, RouteCosts costs)
        {
            if (routes?.Graph == null)
            {
                return default;
            }

            costs ??= new RouteCosts();
            RouteResult back = routes.Find(new RouteQuery(fx, fz, held.X, held.Z, RouteModes.Walk | RouteModes.Transit), costs);
            if (back == null)
            {
                return default;
            }

            RouteModes vehicle = held.Kind == ParkAndRideKind.Car ? RouteModes.Car : RouteModes.Bike;
            RouteResult home = routes.Find(new RouteQuery(held.X, held.Z, tx, tz, RouteModes.Walk | vehicle) { VehicleStart = true }, costs);
            if (home == null)
            {
                return default;
            }

            return new ParkAndRideOption
            {
                Ok = true,
                Kind = held.Kind,
                Site = sites?.Find(held.Kind, held.SiteKey),
                Route = back,
                Vehicle = home,
                Journey = back.ToJourney(),
                Seconds = back.Seconds + home.Seconds,
                GeneralisedSeconds = back.GeneralisedSeconds + home.GeneralisedSeconds,
            };
        }
    }
}
