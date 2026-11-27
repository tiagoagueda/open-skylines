using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Transit
{
    /// <summary>A shared vehicle's kind. Part of the save format: append only.</summary>
    public enum ShareVehicleKind : byte
    {
        /// <summary>A shared bicycle, taken from and returned to a dock.</summary>
        Bike,

        /// <summary>A shared e-scooter: dockless, left in the operator's parking zone around a station.</summary>
        Scooter,
    }

    /// <summary>
    /// Bike and scooter sharing in a country's rules (issue #175), from the
    /// ruleset's <c>transit.bike_share</c> table: who runs it, what a ride
    /// costs, how the operator stocks the stations and rebalances them.
    /// Defaults are Lisbon's of 2024 (GIRA bikes run by the municipality's
    /// company, e-scooters by private firms at about €0.50 plus €0.15 a minute).
    /// </summary>
    public sealed class BikeShareRules
    {
        /// <summary>
        /// Who runs the scheme: <see cref="OperatorKind.Municipal"/> keeps the fares and
        /// pays the costs; any other kind is private (the operator keeps both; the
        /// municipality neither earns nor pays).
        /// </summary>
        public OperatorKind Operator = OperatorKind.Municipal;

        /// <summary>Fare of a ride: to unlock, and per started minute, cents.</summary>
        public long BikeUnlockCents = 0;
        public long BikePerMinuteCents = 10;
        public long ScooterUnlockCents = 50;
        public long ScooterPerMinuteCents = 15;

        /// <summary>Riding speeds, m/s (a city bike about 16 km/h, an e-scooter 20 km/h).</summary>
        public float BikeSpeed = 4.5f;
        public float ScooterSpeed = 5.5f;

        /// <summary>Longest ride people take on a scooter, metres (they are for short hops).</summary>
        public float ScooterMaxMetres = 5_000f;

        /// <summary>Furthest people walk to a station for a vehicle, and from one to their door, metres.</summary>
        public float MaxWalkMetres = 400f;

        /// <summary>Share of a dock station's docks with a bike in them when it opens and after rebalancing (0 to 1).</summary>
        public float TargetFill = 0.6f;

        /// <summary>Scooters the operator keeps in each station's parking zone; 0: no scooters.</summary>
        public int ScootersPerStation = 4;

        /// <summary>Minutes between the operator's rebalancing rounds.</summary>
        public int RebalanceMinutes = 60;

        /// <summary>Vehicles one van moves in a round; one van per <see cref="StationsPerVan"/> stations (at least one).</summary>
        public int VanCapacity = 20;
        public int StationsPerVan = 10;

        /// <summary>The operator's costs: per vehicle moved by van, and per vehicle a day (maintenance, charging, insurance), cents.</summary>
        public long RebalanceCentsPerVehicle = 150;
        public long VehicleCentsPerDay = 150;

        /// <summary>Whether the municipality gets the fares and pays the costs.</summary>
        public bool Municipal => Operator == OperatorKind.Municipal;

        public float Speed(ShareVehicleKind kind) => kind == ShareVehicleKind.Scooter ? ScooterSpeed : BikeSpeed;

        /// <summary>The fare of a ride of <paramref name="rideSeconds"/>: unlock plus each started minute, cents.</summary>
        public long FareCents(ShareVehicleKind kind, float rideSeconds)
        {
            long minutes = (long)Math.Ceiling(Math.Max(0f, rideSeconds) / 60f);
            return kind == ShareVehicleKind.Scooter
                ? ScooterUnlockCents + ScooterPerMinuteCents * minutes
                : BikeUnlockCents + BikePerMinuteCents * minutes;
        }

        /// <summary>Bikes a dock station of <paramref name="docks"/> docks holds when stocked.</summary>
        public int TargetBikes(int docks) => Math.Max(0, Math.Min(docks, (int)Math.Round(docks * (double)Math.Max(0f, Math.Min(1f, TargetFill)))));

        public BikeShareRules Clone() => (BikeShareRules)MemberwiseClone();
    }

    /// <summary>A bike-share station as the city has it: a dock (a placed <c>bike-share-dock</c>) or a dockless zone.</summary>
    public struct BikeShareSite
    {
        /// <summary>A stable key (the placed asset's id), the same on every run.</summary>
        public long Id;
        public float X;
        public float Z;

        /// <summary>Docks for bikes; 0 with <see cref="Dockless"/>.</summary>
        public int Docks;

        /// <summary>A zone where bikes are left on the pavement: no limit on how many.</summary>
        public bool Dockless;
    }

    /// <summary>A station and what is at it now. Read only outside the fleet.</summary>
    public sealed class BikeShareStation
    {
        public long Id { get; internal set; }
        public float X { get; internal set; }
        public float Z { get; internal set; }
        public int Docks { get; internal set; }
        public bool Dockless { get; internal set; }

        /// <summary>Vehicles there now.</summary>
        public int Bikes { get; internal set; }
        public int Scooters { get; internal set; }

        /// <summary>Bikes on their way here, whose docks are kept for them.</summary>
        public int Incoming { get; internal set; }

        /// <summary>Docks free for one more bike (always one for a dockless zone).</summary>
        public int FreeDocks => Dockless ? int.MaxValue : Math.Max(0, Docks - Bikes - Incoming);

        public int Count(ShareVehicleKind kind) => kind == ShareVehicleKind.Scooter ? Scooters : Bikes;
    }

    /// <summary>A shared vehicle (or several, for a sampled trip that stands for several) on its way between stations.</summary>
    public struct BikeShareRide
    {
        public long Id;
        public ShareVehicleKind Kind;
        public int Count;
        public long From;
        public long To;
        public ulong EndTick;
    }

    /// <summary>What a shared ride from one place to another would be.</summary>
    public struct BikeShareQuote
    {
        public bool Ok;
        public ShareVehicleKind Kind;
        public long FromStation;
        public long ToStation;

        /// <summary>Walking to the first station and from the second, metres.</summary>
        public float WalkMetres;

        /// <summary>Riding between them, metres and seconds (unlocking and docking included).</summary>
        public float RideMetres;
        public float RideSeconds;

        /// <summary>The fare of one ride, cents.</summary>
        public long FareCents;
    }

    /// <summary>What the scheme has done since the game started (saved).</summary>
    public sealed class BikeShareStats
    {
        public long BikeRides;
        public long ScooterRides;

        /// <summary>Vehicles the vans moved.</summary>
        public long Rebalanced;
        public long FareCents;
        public long CostCents;

        public long Rides => BikeRides + ScooterRides;
    }

    /// <summary>
    /// The city's shared bikes and e-scooters (issue #175; docs/TRANSIT.md "Bike and
    /// scooter sharing"). Each station holds bikes in its docks (a dockless zone any
    /// number) and scooters in its parking zone. A trip takes a vehicle at the nearest
    /// station with one in walking reach of its origin (<see cref="TryPickUp"/>) and
    /// leaves it at the nearest with room near its destination (<see cref="TryDropOff"/>),
    /// whose dock is kept for it while it rides; so vehicles move with use and
    /// stations run empty or full. Every <see cref="BikeShareRules.RebalanceMinutes"/>
    /// the operator's vans move vehicles from the fullest stations to the emptiest,
    /// back towards the target stock. Pure and deterministic (sorted stations and
    /// rides, the movement clock), and saved (<see cref="Write"/>).
    /// </summary>
    public sealed class BikeShareFleet
    {
        /// <summary>Format of <see cref="Write"/>.</summary>
        public const int SaveVersion = 1;

        /// <summary>The way ridden is this much longer than the straight line.</summary>
        public const float DetourFactor = 1.2f;

        /// <summary>Seconds to unlock a vehicle and to dock or park it, added to every ride.</summary>
        public const float HandlingSeconds = 60f;

        readonly SortedDictionary<long, BikeShareStation> m_Stations = new SortedDictionary<long, BikeShareStation>();
        readonly SortedDictionary<long, BikeShareRide> m_Rides = new SortedDictionary<long, BikeShareRide>();
        long m_NextRide = 1;
        ulong m_NextRebalance;
        ulong m_LastCostTick;
        bool m_CostClockSet;
        long m_PendingIncome;
        long m_PendingCost;

        public BikeShareRules Rules { get; set; } = new BikeShareRules();
        public BikeShareStats Stats { get; private set; } = new BikeShareStats();

        public IEnumerable<BikeShareStation> Stations => m_Stations.Values;
        public IEnumerable<BikeShareRide> Rides => m_Rides.Values;
        public int StationCount => m_Stations.Count;
        public int RidingNow => m_Rides.Count;

        public BikeShareStation Station(long id) => m_Stations.TryGetValue(id, out BikeShareStation s) ? s : null;

        /// <summary>Every vehicle of a kind, at stations and on the way.</summary>
        public int Total(ShareVehicleKind kind)
        {
            int n = 0;
            foreach (BikeShareStation s in m_Stations.Values) n += s.Count(kind);
            foreach (BikeShareRide r in m_Rides.Values) if (r.Kind == kind) n += r.Count;
            return n;
        }

        /// <summary>
        /// The stations as the city has them now. A new station is stocked by the operator
        /// (<see cref="BikeShareRules.TargetFill"/> of its docks, its scooters); a station that
        /// moved or changed keeps its vehicles (bikes over its docks go to the next one); the
        /// vehicles of a station gone go to the nearest one left with room, or are taken away.
        /// </summary>
        public void SetStations(IEnumerable<BikeShareSite> sites)
        {
            var wanted = new SortedDictionary<long, BikeShareSite>();
            foreach (BikeShareSite s in sites) wanted[s.Id] = s;

            var orphans = new List<BikeShareStation>();
            foreach (BikeShareStation s in m_Stations.Values)
            {
                if (!wanted.ContainsKey(s.Id)) orphans.Add(s);
            }

            foreach (BikeShareStation s in orphans) m_Stations.Remove(s.Id);

            foreach (BikeShareSite site in wanted.Values)
            {
                if (!m_Stations.TryGetValue(site.Id, out BikeShareStation s))
                {
                    s = new BikeShareStation { Id = site.Id };
                    m_Stations[site.Id] = s;
                    s.Bikes = site.Dockless ? Rules.TargetBikes(10) : Rules.TargetBikes(Math.Max(0, site.Docks));
                    s.Scooters = Math.Max(0, Rules.ScootersPerStation);
                }

                s.X = site.X;
                s.Z = site.Z;
                s.Docks = site.Dockless ? 0 : Math.Max(0, site.Docks);
                s.Dockless = site.Dockless;
                if (!s.Dockless && s.Bikes + s.Incoming > s.Docks)
                {
                    int over = Math.Min(s.Bikes, s.Bikes + s.Incoming - s.Docks);
                    s.Bikes -= over;
                    orphans.Add(new BikeShareStation { Id = s.Id, X = s.X, Z = s.Z, Bikes = over });
                }
            }

            foreach (BikeShareStation gone in orphans)
            {
                for (int i = 0; i < gone.Bikes; i++)
                {
                    BikeShareStation to = NearestWithRoom(gone.X, gone.Z, float.PositiveInfinity, gone.Id);
                    if (to == null) break;
                    to.Bikes++;
                }

                if (gone.Scooters > 0)
                {
                    BikeShareStation to = Nearest(gone.X, gone.Z, float.PositiveInfinity, -1);
                    if (to != null) to.Scooters += gone.Scooters;
                }
            }
        }

        /// <summary>
        /// The station a vehicle of <paramref name="kind"/> is taken from for a trip starting
        /// at (x, z): the nearest one in walking reach with one there (ties by id).
        /// A hook for the multi-modal route graph (issue #181), as well as for <see cref="Quote"/>.
        /// </summary>
        public bool TryPickUp(float x, float z, ShareVehicleKind kind, out BikeShareStation station, out float walkMetres)
        {
            station = null;
            walkMetres = 0f;
            float best = Rules.MaxWalkMetres * Rules.MaxWalkMetres;
            foreach (BikeShareStation s in m_Stations.Values)
            {
                if (s.Count(kind) <= 0) continue;
                float d = Sq(s.X - x, s.Z - z);
                if (d <= best && (station == null || d < best))
                {
                    best = d;
                    station = s;
                }
            }

            if (station == null) return false;
            walkMetres = (float)Math.Sqrt(best);
            return true;
        }

        /// <summary>
        /// The station a vehicle of <paramref name="kind"/> is left at for a trip ending at
        /// (x, z): the nearest one in walking reach with a dock free for a bike (any, for a
        /// scooter), other than <paramref name="notStation"/>. A hook for issue #181 too.
        /// </summary>
        public bool TryDropOff(float x, float z, ShareVehicleKind kind, long notStation, out BikeShareStation station, out float walkMetres)
        {
            station = kind == ShareVehicleKind.Scooter
                ? Nearest(x, z, Rules.MaxWalkMetres, notStation)
                : NearestWithRoom(x, z, Rules.MaxWalkMetres, notStation);
            walkMetres = station == null ? 0f : (float)Math.Sqrt(Sq(station.X - x, station.Z - z));
            return station != null;
        }

        /// <summary>A shared ride of <paramref name="kind"/> from one place to another, or not Ok when no vehicle is in reach, no station near the end, or the ride is not worth it.</summary>
        public BikeShareQuote Quote(float fromX, float fromZ, float toX, float toZ, ShareVehicleKind kind)
        {
            var q = new BikeShareQuote { Kind = kind };
            if (kind == ShareVehicleKind.Scooter && Rules.ScootersPerStation <= 0 && Total(ShareVehicleKind.Scooter) == 0) return q;
            if (!TryPickUp(fromX, fromZ, kind, out BikeShareStation from, out float access)) return q;
            if (!TryDropOff(toX, toZ, kind, from.Id, out BikeShareStation to, out float egress)) return q;
            float metres = (float)Math.Sqrt(Sq(to.X - from.X, to.Z - from.Z)) * DetourFactor;
            if (kind == ShareVehicleKind.Scooter && metres > Rules.ScooterMaxMetres) return q;
            q.Ok = true;
            q.FromStation = from.Id;
            q.ToStation = to.Id;
            q.WalkMetres = access + egress;
            q.RideMetres = metres;
            q.RideSeconds = metres / Math.Max(0.5f, Rules.Speed(kind)) + HandlingSeconds;
            q.FareCents = Rules.FareCents(kind, q.RideSeconds);
            return q;
        }

        /// <summary>
        /// The better of a bike and a scooter ride, by time (walking counting double, at
        /// <paramref name="walkSpeed"/>) plus the fare at <paramref name="centsPerHour"/>; not Ok when neither is.
        /// </summary>
        public BikeShareQuote QuoteBest(float fromX, float fromZ, float toX, float toZ, long centsPerHour, float walkSpeed = 1.3f)
        {
            BikeShareQuote bike = Quote(fromX, fromZ, toX, toZ, ShareVehicleKind.Bike);
            BikeShareQuote scooter = Quote(fromX, fromZ, toX, toZ, ShareVehicleKind.Scooter);
            if (!bike.Ok) return scooter;
            if (!scooter.Ok) return bike;
            return Cost(scooter, centsPerHour, walkSpeed) < Cost(bike, centsPerHour, walkSpeed) ? scooter : bike;
        }

        static double Cost(in BikeShareQuote q, long centsPerHour, float walkSpeed) =>
            2.0 * q.WalkMetres / Math.Max(0.1f, walkSpeed) + q.RideSeconds + q.FareCents * 3600.0 / Math.Max(1L, centsPerHour);

        /// <summary>
        /// Takes up to <paramref name="count"/> vehicles for a quoted ride leaving at <paramref name="tick"/>
        /// (several when a sampled trip stands for several); returns how many were taken
        /// (0 when the quote no longer holds). The fare is charged for each.
        /// </summary>
        public int Take(in BikeShareQuote q, int count, ulong tick)
        {
            if (!q.Ok || count <= 0) return 0;
            BikeShareStation from = Station(q.FromStation), to = Station(q.ToStation);
            if (from == null || to == null) return 0;
            int n = Math.Min(count, from.Count(q.Kind));
            if (q.Kind == ShareVehicleKind.Bike) n = Math.Min(n, to.FreeDocks);
            if (n <= 0) return 0;
            if (q.Kind == ShareVehicleKind.Scooter)
            {
                from.Scooters -= n;
                Stats.ScooterRides += n;
            }
            else
            {
                from.Bikes -= n;
                to.Incoming += n;
                Stats.BikeRides += n;
            }

            long fares = q.FareCents * n;
            Stats.FareCents += fares;
            if (Rules.Municipal) m_PendingIncome += fares;
            ulong ticks = (ulong)Math.Max(1.0, Math.Ceiling(q.RideSeconds * SimConstants.TicksPerSecond));
            long id = m_NextRide++;
            m_Rides[id] = new BikeShareRide { Id = id, Kind = q.Kind, Count = n, From = from.Id, To = to.Id, EndTick = tick + ticks };
            return n;
        }

        /// <summary>
        /// Moves the scheme on to <paramref name="tick"/>: rides that ended leave their vehicles
        /// (at the nearest station with room if theirs went), the operator's costs accrue,
        /// and a rebalancing round runs when one is due.
        /// </summary>
        public void Update(ulong tick)
        {
            List<long> ended = null;
            foreach (BikeShareRide r in m_Rides.Values)
            {
                if (r.EndTick <= tick) (ended ??= new List<long>()).Add(r.Id);
            }

            if (ended != null)
            {
                ended.Sort((a, b) => m_Rides[a].EndTick != m_Rides[b].EndTick ? m_Rides[a].EndTick.CompareTo(m_Rides[b].EndTick) : a.CompareTo(b));
                foreach (long id in ended)
                {
                    BikeShareRide r = m_Rides[id];
                    m_Rides.Remove(id);
                    Arrive(r);
                }
            }

            AccrueCosts(tick);
            ulong interval = (ulong)Math.Max(1, Rules.RebalanceMinutes) * 60UL * SimConstants.TicksPerSecond;
            if (m_NextRebalance == 0) m_NextRebalance = tick + interval;
            if (tick >= m_NextRebalance)
            {
                Rebalance();
                m_NextRebalance = tick + interval;
            }
        }

        void Arrive(in BikeShareRide r)
        {
            BikeShareStation to = Station(r.To);
            if (r.Kind == ShareVehicleKind.Scooter)
            {
                to ??= Nearest(Station(r.From)?.X ?? 0f, Station(r.From)?.Z ?? 0f, float.PositiveInfinity, -1);
                if (to != null) to.Scooters += r.Count;
                return;
            }

            if (to != null)
            {
                to.Incoming = Math.Max(0, to.Incoming - r.Count);
                int dock = Math.Min(r.Count, to.Dockless ? r.Count : Math.Max(0, to.Docks - to.Bikes - to.Incoming));
                to.Bikes += dock;
                for (int i = dock; i < r.Count; i++)
                {
                    BikeShareStation other = NearestWithRoom(to.X, to.Z, float.PositiveInfinity, to.Id);
                    if (other == null) break;
                    other.Bikes++;
                }

                return;
            }

            // Its station went while it rode: the nearest with room to where it came from, else the operator takes it away.
            BikeShareStation from = Station(r.From);
            float x = from?.X ?? 0f, z = from?.Z ?? 0f;
            for (int i = 0; i < r.Count; i++)
            {
                BikeShareStation other = NearestWithRoom(x, z, float.PositiveInfinity, -1);
                if (other == null) break;
                other.Bikes++;
            }
        }

        /// <summary>The vehicles' daily cost, for the ticks since the last update.</summary>
        void AccrueCosts(ulong tick)
        {
            if (!m_CostClockSet || tick < m_LastCostTick)
            {
                m_CostClockSet = true;
                m_LastCostTick = tick;
                return;
            }

            const ulong Hour = 3600UL * SimConstants.TicksPerSecond;
            ulong hours = (tick - m_LastCostTick) / Hour;
            if (hours == 0) return;
            m_LastCostTick += hours * Hour;
            long vehicles = Total(ShareVehicleKind.Bike) + Total(ShareVehicleKind.Scooter);
            long cost = vehicles * Rules.VehicleCentsPerDay * (long)hours / 24;
            Charge(cost);
        }

        void Charge(long cents)
        {
            if (cents <= 0) return;
            Stats.CostCents += cents;
            if (Rules.Municipal) m_PendingCost += cents;
        }

        /// <summary>
        /// One rebalancing round: for each kind, the vans move vehicles one at a time from the
        /// station furthest over its target to the one furthest under (ties by id), as long
        /// as both remain and the vans have room.
        /// </summary>
        public void Rebalance()
        {
            if (m_Stations.Count < 2) return;
            int vans = Math.Max(1, (m_Stations.Count + Math.Max(1, Rules.StationsPerVan) - 1) / Math.Max(1, Rules.StationsPerVan));
            int room = vans * Math.Max(0, Rules.VanCapacity);
            int moved = 0;
            foreach (ShareVehicleKind kind in new[] { ShareVehicleKind.Bike, ShareVehicleKind.Scooter })
            {
                while (moved < room)
                {
                    BikeShareStation over = null, under = null;
                    int most = 0, least = 0;
                    foreach (BikeShareStation s in m_Stations.Values)
                    {
                        int surplus = s.Count(kind) - Target(s, kind);
                        if (surplus > most) { most = surplus; over = s; }
                        if (surplus < least && (kind == ShareVehicleKind.Scooter || s.FreeDocks > 0)) { least = surplus; under = s; }
                    }

                    if (over == null || under == null) break;
                    if (kind == ShareVehicleKind.Scooter) { over.Scooters--; under.Scooters++; }
                    else { over.Bikes--; under.Bikes++; }
                    moved++;
                }
            }

            Stats.Rebalanced += moved;
            Charge(moved * Rules.RebalanceCentsPerVehicle);
        }

        int Target(BikeShareStation s, ShareVehicleKind kind) =>
            kind == ShareVehicleKind.Scooter ? Math.Max(0, Rules.ScootersPerStation) : Rules.TargetBikes(s.Dockless ? 10 : s.Docks);

        /// <summary>The fares the municipality got and the costs it paid since the last call (both 0 for a private operator).</summary>
        public void TakeMoney(out long incomeCents, out long costCents)
        {
            incomeCents = m_PendingIncome;
            costCents = m_PendingCost;
            m_PendingIncome = 0;
            m_PendingCost = 0;
        }

        BikeShareStation Nearest(float x, float z, float maxMetres, long not)
        {
            BikeShareStation best = null;
            float bestD = float.IsPositiveInfinity(maxMetres) ? float.PositiveInfinity : maxMetres * maxMetres;
            foreach (BikeShareStation s in m_Stations.Values)
            {
                if (s.Id == not) continue;
                float d = Sq(s.X - x, s.Z - z);
                if (d <= bestD && (best == null || d < bestD))
                {
                    bestD = d;
                    best = s;
                }
            }

            return best;
        }

        BikeShareStation NearestWithRoom(float x, float z, float maxMetres, long not)
        {
            BikeShareStation best = null;
            float bestD = float.IsPositiveInfinity(maxMetres) ? float.PositiveInfinity : maxMetres * maxMetres;
            foreach (BikeShareStation s in m_Stations.Values)
            {
                if (s.Id == not || s.FreeDocks <= 0) continue;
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
            m_Stations.Clear();
            m_Rides.Clear();
            m_NextRide = 1;
            m_NextRebalance = 0;
            m_LastCostTick = 0;
            m_CostClockSet = false;
            m_PendingIncome = 0;
            m_PendingCost = 0;
            Stats = new BikeShareStats();
        }

        /// <summary>Writes the stations with their vehicles, the rides under way, the clocks and the totals. Not the rules.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(m_NextRide);
            w.Write(m_NextRebalance);
            w.Write(m_LastCostTick);
            w.Write(m_CostClockSet);
            w.Write(m_PendingIncome);
            w.Write(m_PendingCost);
            w.Write(Stats.BikeRides);
            w.Write(Stats.ScooterRides);
            w.Write(Stats.Rebalanced);
            w.Write(Stats.FareCents);
            w.Write(Stats.CostCents);
            w.Write(m_Stations.Count);
            foreach (BikeShareStation s in m_Stations.Values)
            {
                w.Write(s.Id);
                w.Write(s.X);
                w.Write(s.Z);
                w.Write(s.Docks);
                w.Write(s.Dockless);
                w.Write(s.Bikes);
                w.Write(s.Scooters);
                w.Write(s.Incoming);
            }

            w.Write(m_Rides.Count);
            foreach (BikeShareRide r in m_Rides.Values)
            {
                w.Write(r.Id);
                w.Write((byte)r.Kind);
                w.Write(r.Count);
                w.Write(r.From);
                w.Write(r.To);
                w.Write(r.EndTick);
            }
        }

        public void Read(BinaryReader r, int version = SaveVersion)
        {
            if (version < 1 || version > SaveVersion) throw new InvalidDataException($"Bike share format {version} is not supported.");
            Clear();
            m_NextRide = r.ReadInt64();
            m_NextRebalance = r.ReadUInt64();
            m_LastCostTick = r.ReadUInt64();
            m_CostClockSet = r.ReadBoolean();
            m_PendingIncome = r.ReadInt64();
            m_PendingCost = r.ReadInt64();
            Stats.BikeRides = r.ReadInt64();
            Stats.ScooterRides = r.ReadInt64();
            Stats.Rebalanced = r.ReadInt64();
            Stats.FareCents = r.ReadInt64();
            Stats.CostCents = r.ReadInt64();
            int stations = r.ReadInt32();
            for (int i = 0; i < stations; i++)
            {
                var s = new BikeShareStation
                {
                    Id = r.ReadInt64(),
                    X = r.ReadSingle(),
                    Z = r.ReadSingle(),
                    Docks = r.ReadInt32(),
                    Dockless = r.ReadBoolean(),
                    Bikes = r.ReadInt32(),
                    Scooters = r.ReadInt32(),
                    Incoming = r.ReadInt32(),
                };
                m_Stations[s.Id] = s;
            }

            int rides = r.ReadInt32();
            for (int i = 0; i < rides; i++)
            {
                var ride = new BikeShareRide
                {
                    Id = r.ReadInt64(),
                    Kind = (ShareVehicleKind)r.ReadByte(),
                    Count = r.ReadInt32(),
                    From = r.ReadInt64(),
                    To = r.ReadInt64(),
                    EndTick = r.ReadUInt64(),
                };
                m_Rides[ride.Id] = ride;
            }
        }

        /// <summary>
        /// Whether a person has a bicycle of their own: a fixed draw from their id against
        /// the share of people who do (<see cref="ModeChoiceParams.OwnBikeShare"/>), so the
        /// same person always does or never does. Those without one may still cycle on a shared bike.
        /// </summary>
        public static bool OwnsBike(ulong personId, float share)
        {
            if (share >= 1f) return true;
            if (share <= 0f) return false;
            ulong z = personId + 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z ^= z >> 31;
            return (z >> 11) * (1.0 / (1UL << 53)) < share;
        }
    }
}
