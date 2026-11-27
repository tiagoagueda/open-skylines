using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transport;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>What deliveries have done since the game started (saved with the traffic).</summary>
    public sealed class FreightStats
    {
        /// <summary>Vehicles sent, by <see cref="DeliveryVehicle"/>.</summary>
        public readonly int[] Vehicles = new int[3];

        /// <summary>Loadings and unloadings at each kind of bay, by <see cref="BayKind"/>.</summary>
        public readonly int[] Handled = new int[3];

        /// <summary>Vehicles that found the kerbside loading zone taken and stood in the street.</summary>
        public int DoubleParked;

        /// <summary>Kerbside loadings and unloadings at a painted loading zone (kerb bays reserved for loading), and those with none near.</summary>
        public int AtLoadingZones;
        public int NoLoadingZone;

        /// <summary>Seconds vehicles queued for a free bay, all together.</summary>
        public double BayWaitSeconds;

        /// <summary>Shipments delivered, and those that went by an estimate (no road, or another mode).</summary>
        public int Delivered;
        public int Estimated;
    }

    /// <summary>
    /// Freight for the economy: road shipments become vans and lorries driving
    /// on the traffic network (see docs/TRANSIT.md, "Freight"). A shipment is
    /// split into vehicles by weight (<see cref="Deliveries.Split"/>); each is
    /// loaded at the seller's bays, drives, and is unloaded at the buyer's,
    /// queuing when the bays are busy (a firm's bays come from what it does and
    /// its floor area; small shops unload at the kerb and double-park when the
    /// loading zone is taken). The goods are delivered when the last vehicle is
    /// unloaded. Shipments the network can't carry (no network yet, no route,
    /// or rail, sea, air and pipelines) arrive after an estimate. Times run on
    /// the movement clock, like the vehicles.
    /// </summary>
    public sealed class TrafficFreightCarrier : IFreightCarrier
    {
        /// <summary>Furthest a firm may be from the road it ships from, in metres.</summary>
        public const float MaxAccessMetres = 2000f;

        /// <summary>Docks at an external link (a border crossing, a port gate): many, with forklifts.</summary>
        public const int LinkDocks = 8;

        /// <summary>Furthest a kerbside delivery walks its goods from a loading zone, in metres.</summary>
        public const float LoadingZoneMetres = 80f;

        public static readonly AgentProfile Van = new() { Length = 6f, MaxSpeed = 25f, Accel = 1.2f, Decel = 2.5f, MinGap = 2f, Headway = 1.3f };
        public static readonly AgentProfile Articulated = new() { Length = 16.5f, MaxSpeed = 22.2f, Accel = 0.6f, Decel = 2f, MinGap = 3f, Headway = 1.8f };

        public static AgentProfile ProfileOf(DeliveryVehicle v) => v switch
        {
            DeliveryVehicle.Van => Van,
            DeliveryVehicle.RigidLorry => AgentProfile.Truck,
            _ => Articulated,
        };

        sealed class Vehicle
        {
            public long Shipment;
            public DeliveryLoad Load;
            public CargoClass Cargo;
            public int ToFirm;
            public int LinkId;
            public MapPoint To;
        }

        readonly Func<TrafficSim> m_Sim;
        readonly Func<ulong> m_Tick;
        readonly Dictionary<int, Vehicle> m_InTransit = new();
        readonly Dictionary<long, int> m_Remaining = new();
        readonly List<(ulong tick, long sequence, long id)> m_Arrivals = new();
        readonly Dictionary<long, BaySchedule> m_Bays = new();
        readonly Dictionary<long, BaySchedule> m_Zones = new();
        ParkingSupply m_ZonesOf;
        TrafficSim m_Bound;
        LaneLocator m_Locator;
        long m_Sequence;

        /// <summary>Loaded games: the zone bookings were those of the kerbs as saved, so the first kerbs seen take them over.</summary>
        bool m_AdoptZones;

        /// <summary>
        /// Loaded games: the carrier had not yet followed the last road edit when the game was
        /// saved; its vehicles stay on the road only if the traffic it next sees is <see cref="m_FollowTo"/>.
        /// </summary>
        bool m_Stale;
        TrafficSim m_FollowTo;

        public TrafficFreightCarrier(Func<TrafficSim> sim, Func<ulong> tick)
        {
            m_Sim = sim;
            m_Tick = tick;
        }

        /// <summary>Vans and lorries of shipments on the road (or loading to leave) right now.</summary>
        public int TrucksOnTheRoad => m_InTransit.Count;

        /// <summary>What a van or lorry on the road carries, for the vehicle inspect panel (read only).</summary>
        public readonly struct OnBoard
        {
            public readonly long Shipment;
            public readonly DeliveryLoad Load;
            public readonly CargoClass Cargo;

            /// <summary>The buying firm, or -1; the external link it leaves the map by, or -1; where it unloads.</summary>
            public readonly int ToFirm;
            public readonly int LinkId;
            public readonly MapPoint To;

            public OnBoard(long shipment, DeliveryLoad load, CargoClass cargo, int toFirm, int linkId, MapPoint to)
            {
                Shipment = shipment;
                Load = load;
                Cargo = cargo;
                ToFirm = toFirm;
                LinkId = linkId;
                To = to;
            }
        }

        /// <summary>What the delivery vehicle driven by a traffic agent carries; false when the agent is not one.</summary>
        public bool TryOnBoard(int agent, out OnBoard load)
        {
            if (m_InTransit.TryGetValue(agent, out Vehicle v))
            {
                load = new OnBoard(v.Shipment, v.Load, v.Cargo, v.ToFirm, v.LinkId, v.To);
                return true;
            }

            load = default;
            return false;
        }

        public FreightStats Stats { get; } = new FreightStats();

        /// <summary>
        /// The kerb parking, whose loading bays (<see cref="BayUse.Loading"/>) serve
        /// kerbside deliveries: a van or lorry uses the nearest loading zone within
        /// <see cref="LoadingZoneMetres"/>, as many at once as it has bays, and
        /// double-parks when they are all taken. With no zone near, it stops at the
        /// shop's own frontage. Null (no parking yet) means every shop has its frontage.
        /// </summary>
        public Func<ParkingSupply> Parking { get; set; }

        public void Dispatch(in Shipment shipment)
        {
            Bind();
            ulong now = m_Tick();
            CargoClass cargo = CargoOf(shipment.Good);
            List<DeliveryLoad> loads = Deliveries.Split(shipment.MassKg);
            m_Remaining[shipment.Id] = loads.Count;
            foreach (DeliveryLoad load in loads)
            {
                Stats.Vehicles[(int)load.Vehicle]++;
            }

            if (shipment.Mode == TransportMode.Road && m_Bound != null && m_Locator != null)
            {
                float2 from = new(shipment.From.X, shipment.From.Z);
                float2 to = new(shipment.To.X, shipment.To.Z);
                if (m_Locator.TryNearest(from, TravelMode.Car, MaxAccessMetres, out int fromLane, out float fromAlong, out _)
                    && m_Locator.TryNearest(to, TravelMode.Car, MaxAccessMetres, out int toLane, out float toAlong, out _))
                {
                    var agents = new List<int>();
                    foreach (DeliveryLoad load in loads)
                    {
                        ulong loaded = Handle(SiteOf(shipment.FromFirm, shipment.LinkId, shipment.From), shipment.From, load, cargo, now);
                        int agent = m_Bound.AddTrip(TravelMode.Car, fromLane, fromAlong, toLane, toAlong, loaded, ProfileOf(load.Vehicle));
                        if (agent < 0)
                        {
                            break;
                        }

                        agents.Add(agent);
                        m_InTransit[agent] = new Vehicle { Shipment = shipment.Id, Load = load, Cargo = cargo, ToFirm = shipment.ToFirm, LinkId = shipment.LinkId, To = shipment.To };
                    }

                    if (agents.Count == loads.Count)
                    {
                        return;
                    }

                    // No route after all: the vehicles already added still drive; the rest go by estimate.
                    for (int i = agents.Count; i < loads.Count; i++)
                    {
                        Estimate(shipment, loads[i], cargo, now);
                    }

                    return;
                }
            }

            foreach (DeliveryLoad load in loads)
            {
                Estimate(shipment, load, cargo, now);
            }
        }

        void Estimate(in Shipment shipment, DeliveryLoad load, CargoClass cargo, ulong now)
        {
            Stats.Estimated++;
            float seconds = EstimateSeconds(shipment.From, shipment.To, shipment.Mode);
            if (shipment.Mode == TransportMode.Road)
            {
                // Loading and unloading still take their time, at the firms' own bays.
                seconds += Deliveries.HandlingSeconds(load, cargo, BayKindOf(shipment.FromFirm, shipment.LinkId)) + Deliveries.HandlingSeconds(load, cargo, BayKindOf(shipment.ToFirm, shipment.LinkId));
            }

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
                long id = m_Arrivals[count].id;
                if (!m_Remaining.TryGetValue(id, out int left) || left <= 1)
                {
                    m_Remaining.Remove(id);
                    deliveredIds.Add(id);
                    Stats.Delivered++;
                }
                else
                {
                    m_Remaining[id] = left - 1;
                }

                count++;
            }

            m_Arrivals.RemoveRange(0, count);
        }

        /// <summary>Books a bay at a site for a vehicle arriving at <paramref name="arrive"/>; returns when it is loaded or unloaded.</summary>
        ulong Handle(long site, MapPoint at, DeliveryLoad load, CargoClass cargo, ulong arrive)
        {
            BaySchedule bays = BaysAt(site);
            if (bays.Kind == BayKind.Kerbside)
            {
                bays = LoadingZoneAt(at) ?? bays;
            }

            ulong ticks = (ulong)math.ceil(Deliveries.HandlingSeconds(load, cargo, bays.Kind) * SimConstants.TicksPerSecond);
            ulong done = bays.Book(arrive, ticks, out ulong waited, out bool doubleParked);
            Stats.Handled[(int)bays.Kind]++;
            Stats.BayWaitSeconds += waited / (double)SimConstants.TicksPerSecond;
            if (doubleParked)
            {
                Stats.DoubleParked++;
            }

            return done;
        }

        /// <summary>A firm's site is its id; an external link's is below zero; anything else a place on the map.</summary>
        static long SiteOf(int firm, int link, MapPoint at) =>
            firm >= 0 ? firm : link >= 0 ? -1 - link : long.MinValue + ((long)at.X << 24) + at.Z;

        BaySchedule BaysAt(long site)
        {
            if (m_Bays.TryGetValue(site, out BaySchedule bays))
            {
                return bays;
            }

            (BayKind kind, int count) = site >= 0 ? BaysOfFirm((int)site) : site > long.MinValue / 2 ? (BayKind.Dock, LinkDocks) : (BayKind.Kerbside, 1);
            m_Bays[site] = bays = new BaySchedule(kind, count);
            return bays;
        }

        /// <summary>The bays of the nearest loading zone to a kerbside site, or null when there is none near (or no parking).</summary>
        BaySchedule LoadingZoneAt(MapPoint at)
        {
            ParkingSupply supply = Parking?.Invoke();
            if (supply == null)
            {
                return null;
            }

            if (supply != m_ZonesOf)
            {
                // The kerbs were rebuilt: zones may have moved, so their bookings start afresh (unless just loaded).
                if (!m_AdoptZones)
                {
                    m_Zones.Clear();
                }

                m_AdoptZones = false;
                m_ZonesOf = supply;
            }

            ParkingPlace zone = supply.Nearest(at.X, at.Z, LoadingZoneMetres, p => p.Use == BayUse.Loading && p.Reachable && p.Capacity > 0);
            if (zone == null)
            {
                Stats.NoLoadingZone++;
                return null;
            }

            Stats.AtLoadingZones++;
            if (!m_Zones.TryGetValue(zone.Key, out BaySchedule bays))
            {
                m_Zones[zone.Key] = bays = new BaySchedule(BayKind.Kerbside, zone.Capacity);
            }

            return bays;
        }

        static BayKind BayKindOf(int firm, int link) => firm >= 0 ? BaysOfFirm(firm).kind : link >= 0 ? BayKind.Dock : BayKind.Kerbside;

        static (BayKind kind, int count) BaysOfFirm(int id)
        {
            EconomyWorld economy = EconomySession.Current;
            if (economy == null || id < 0 || id >= economy.Firms.Count)
            {
                return (BayKind.Yard, 1);
            }

            Firm f = economy.Firms[id];
            return Deliveries.BaysFor(f.Industry.Kind, f.FloorAreaM2);
        }

        static CargoClass CargoOf(int good)
        {
            EconomyWorld economy = EconomySession.Current;
            IReadOnlyList<GoodDef> goods = economy?.Catalog?.Goods;
            return goods != null && good >= 0 && good < goods.Count ? goods[good].Cargo : CargoClass.General;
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
            if (sim == m_Bound && !m_Stale)
            {
                return;
            }

            // The network was replaced. After a road edit the vehicles keep their ids in the new
            // traffic and stay on the road; goods on vehicles that no longer exist arrive now.
            ulong now = m_Tick();
            if (m_Bound != null || m_Stale)
            {
                if (m_Bound != null)
                {
                    m_Bound.TripEnded -= OnTripEnded;
                }

                bool followed = sim != null && (m_Stale ? sim == m_FollowTo : sim.Predecessor == m_Bound);
                m_Stale = false;
                m_FollowTo = null;
                var agents = new List<int>(m_InTransit.Keys);
                agents.Sort();
                foreach (int agent in agents)
                {
                    if (followed && agent < sim.Agents.Count && !sim.Agents[agent].Finished)
                    {
                        continue;
                    }

                    m_Arrivals.Add((now, m_Sequence++, m_InTransit[agent].Shipment));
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

        // A vehicle taken off in a gridlock still delivers: goods never vanish. Arrivals are unloaded at the buyer's bays.
        void OnTripEnded(TrafficAgent agent)
        {
            if (m_InTransit.TryGetValue(agent.Id, out Vehicle v))
            {
                m_InTransit.Remove(agent.Id);
                ulong done = agent.Arrived ? Handle(SiteOf(v.ToFirm, v.LinkId, v.To), v.To, v.Load, v.Cargo, m_Bound.Tick) : m_Bound.Tick;
                m_Arrivals.Add((done, m_Sequence++, v.Shipment));
            }
        }

        // ---------------------------------------------------------------- saved games

        /// <summary>
        /// Writes the vehicles on the road and the goods still to arrive, the bays' bookings and
        /// the totals, in a fixed order. <paramref name="current"/> is the traffic being saved.
        /// </summary>
        internal void WriteState(System.IO.BinaryWriter w, TrafficSim current)
        {
            // 0 not following any traffic, 1 following the saved one, 2 one road edit behind it, 3 further behind.
            byte binding = m_Stale
                ? (byte)(current != null && m_FollowTo == current ? 2 : 3)
                : m_Bound == null ? (byte)0 : m_Bound == current ? (byte)1 : (byte)(current != null && current.Predecessor == m_Bound ? 2 : 3);
            w.Write(binding);
            for (int i = 0; i < Stats.Vehicles.Length; i++) w.Write(Stats.Vehicles[i]);
            for (int i = 0; i < Stats.Handled.Length; i++) w.Write(Stats.Handled[i]);
            w.Write(Stats.DoubleParked);
            w.Write(Stats.AtLoadingZones);
            w.Write(Stats.NoLoadingZone);
            w.Write(Stats.BayWaitSeconds);
            w.Write(Stats.Delivered);
            w.Write(Stats.Estimated);
            w.Write(m_Sequence);

            var agents = new List<int>(m_InTransit.Keys);
            agents.Sort();
            w.Write(agents.Count);
            foreach (int agent in agents)
            {
                Vehicle v = m_InTransit[agent];
                w.Write(agent);
                w.Write(v.Shipment);
                w.Write((int)v.Load.Vehicle);
                w.Write(v.Load.MassKg);
                w.Write((int)v.Cargo);
                w.Write(v.ToFirm);
                w.Write(v.LinkId);
                w.Write(v.To.X);
                w.Write(v.To.Z);
            }

            var shipments = new List<long>(m_Remaining.Keys);
            shipments.Sort();
            w.Write(shipments.Count);
            foreach (long id in shipments)
            {
                w.Write(id);
                w.Write(m_Remaining[id]);
            }

            w.Write(m_Arrivals.Count);
            foreach ((ulong tick, long sequence, long id) a in m_Arrivals)
            {
                w.Write(a.tick);
                w.Write(a.sequence);
                w.Write(a.id);
            }

            WriteBays(w, m_Bays);
            bool zones = m_AdoptZones || (m_ZonesOf != null && m_ZonesOf == Parking?.Invoke());
            w.Write(zones);
            if (zones)
            {
                WriteBays(w, m_Zones);
            }
        }

        static void WriteBays(System.IO.BinaryWriter w, Dictionary<long, BaySchedule> bays)
        {
            var keys = new List<long>(bays.Keys);
            keys.Sort();
            w.Write(keys.Count);
            foreach (long key in keys)
            {
                BaySchedule s = bays[key];
                w.Write(key);
                w.Write((int)s.Kind);
                w.Write(s.Bays);
                for (int i = 0; i < s.Bays; i++) w.Write(s.FreeAt(i));
            }
        }

        static void ReadBays(System.IO.BinaryReader r, Dictionary<long, BaySchedule> into)
        {
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                long key = r.ReadInt64();
                var kind = (BayKind)r.ReadInt32();
                int n = r.ReadInt32();
                var s = new BaySchedule(kind, n);
                for (int b = 0; b < n; b++) s.SetFreeAt(b, r.ReadUInt64());
                into[key] = s;
            }
        }

        /// <summary>
        /// Reads what <see cref="WriteState"/> wrote, onto the loaded traffic <paramref name="sim"/>
        /// (null when none was saved or could be put back). Vehicles the traffic no longer has
        /// deliver their goods now, as after a road edit.
        /// </summary>
        internal void ReadState(System.IO.BinaryReader r, TrafficSim sim)
        {
            if (m_Bound != null)
            {
                m_Bound.TripEnded -= OnTripEnded;
            }

            m_Bound = null;
            m_Locator = null;
            m_InTransit.Clear();
            m_Remaining.Clear();
            m_Arrivals.Clear();
            m_Bays.Clear();
            m_Zones.Clear();
            m_ZonesOf = null;

            byte binding = r.ReadByte();
            for (int i = 0; i < Stats.Vehicles.Length; i++) Stats.Vehicles[i] = r.ReadInt32();
            for (int i = 0; i < Stats.Handled.Length; i++) Stats.Handled[i] = r.ReadInt32();
            Stats.DoubleParked = r.ReadInt32();
            Stats.AtLoadingZones = r.ReadInt32();
            Stats.NoLoadingZone = r.ReadInt32();
            Stats.BayWaitSeconds = r.ReadDouble();
            Stats.Delivered = r.ReadInt32();
            Stats.Estimated = r.ReadInt32();
            m_Sequence = r.ReadInt64();

            int vehicles = r.ReadInt32();
            for (int i = 0; i < vehicles; i++)
            {
                int agent = r.ReadInt32();
                var v = new Vehicle
                {
                    Shipment = r.ReadInt64(),
                    Load = new DeliveryLoad { Vehicle = (DeliveryVehicle)r.ReadInt32(), MassKg = r.ReadInt64() },
                    Cargo = (CargoClass)r.ReadInt32(),
                    ToFirm = r.ReadInt32(),
                    LinkId = r.ReadInt32(),
                };
                int x = r.ReadInt32();
                v.To = new MapPoint(x, r.ReadInt32());
                m_InTransit[agent] = v;
            }

            int shipments = r.ReadInt32();
            for (int i = 0; i < shipments; i++)
            {
                long id = r.ReadInt64();
                m_Remaining[id] = r.ReadInt32();
            }

            int arrivals = r.ReadInt32();
            for (int i = 0; i < arrivals; i++)
            {
                m_Arrivals.Add((r.ReadUInt64(), r.ReadInt64(), r.ReadInt64()));
            }

            ReadBays(r, m_Bays);
            m_AdoptZones = r.ReadBoolean();
            if (m_AdoptZones)
            {
                ReadBays(r, m_Zones);
            }

            if (binding == 1 && sim != null)
            {
                // Following the loaded traffic from its first step, as the saved carrier was.
                ulong now = m_Tick();
                var agents = new List<int>(m_InTransit.Keys);
                agents.Sort();
                foreach (int agent in agents)
                {
                    if (agent >= sim.Agents.Count || sim.Agents[agent].Finished)
                    {
                        m_Arrivals.Add((now, m_Sequence++, m_InTransit[agent].Shipment));
                        m_InTransit.Remove(agent);
                    }
                }

                m_Bound = sim;
                m_Locator = new LaneLocator(sim.Network);
                sim.TripEnded += OnTripEnded;
                m_Stale = false;
                m_FollowTo = null;
            }
            else if (binding != 0)
            {
                m_Stale = true;
                m_FollowTo = binding == 2 ? sim : null;
            }
            else
            {
                m_Stale = false;
                m_FollowTo = null;
            }
        }
    }

    /// <summary>
    /// Commute times for the economy and mode choice (issue #179), door to door:
    /// <see cref="DriveSeconds"/> walks to the nearest driving lane, drives the
    /// quickest route at the congestion commuters expect
    /// (<see cref="TrafficSim.CommuteCongestion"/>) and walks from the lane to the
    /// door; <see cref="CommuteSeconds"/> is the better of that and public transport
    /// with its waits and changes (<see cref="TransitSeconds"/>, from the route
    /// graph). Without a network, the drive is an estimate from the straight line.
    ///
    /// Drives are cached per pair of (lane, 25 m stretch of it) and routed from the
    /// stretches' middles, so a cached time depends only on where the ends are and
    /// on the saved state (the expected congestion, the water, snow and junction
    /// controls), never on which query came first: a loaded game gets the same
    /// times. The cache empties when any of those changes or grows too big.
    /// </summary>
    public sealed class TrafficTravelTimes : ITravelTimes
    {
        const float WalkSpeed = 1.4f;
        const float AccessMetres = 1000f;

        /// <summary>Metres of lane a cached drive stands for (it starts and ends in their middle).</summary>
        public const float StretchMetres = 25f;

        /// <summary>Cached drives kept at most; past it the cache starts again.</summary>
        public const int MaxCached = 200_000;

        readonly Func<TrafficSim> m_Sim;
        readonly Dictionary<(int, int, int, int), float> m_Cache = new();
        TrafficSim m_Bound;
        LaneLocator m_Locator;
        Pathfinder m_Commute;
        (uint congestion, uint water, uint snow, uint control) m_Stamp;

        public TrafficTravelTimes(Func<TrafficSim> sim)
        {
            m_Sim = sim;
        }

        /// <summary>
        /// Door-to-door seconds by public transport (walks, waits at the morning
        /// peak's headways, rides and changes), or -1 when there is none; set by
        /// the public transport demand (TransitDemandSystem.CommuteTransitSeconds).
        /// </summary>
        public Func<MapPoint, MapPoint, int> TransitSeconds { get; set; }

        /// <summary>Drives routed so far (for tests and profiling).</summary>
        public int Searches { get; private set; }

        /// <summary>The better of driving and public transport, door to door; -1 when neither goes.</summary>
        public int CommuteSeconds(MapPoint from, MapPoint to) => Best(DriveSeconds(from, to), TransitSeconds?.Invoke(from, to) ?? -1);

        /// <summary>The quicker of two door-to-door times, either of which may be -1 (no way).</summary>
        public static int Best(int a, int b) => a < 0 ? b : b < 0 ? a : Math.Min(a, b);

        /// <summary>
        /// Door-to-door seconds by car at the congestion commuters expect: the walk
        /// to the nearest driving lane, the drive, the walk to the door; -1 when
        /// either end is more than 1 km from a road or there is no route.
        /// </summary>
        public int DriveSeconds(MapPoint from, MapPoint to)
        {
            TrafficSim sim = m_Sim();
            if (sim != m_Bound)
            {
                m_Bound = sim;
                m_Locator = sim == null ? null : new LaneLocator(sim.Network);
                m_Commute = sim == null ? null : new Pathfinder(sim.Network) { Congestion = sim.CommuteCongestion };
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

            // The expected congestion's object is the sim's (a loaded or rebuilt traffic is a new sim).
            m_Commute.Congestion = sim.CommuteCongestion;
            TrafficNetwork network = sim.Network;
            var stamp = (sim.CommuteCongestion.Revision, network.WaterRevision, network.SnowRevision, network.ControlRevision);
            if (stamp != m_Stamp || m_Cache.Count >= MaxCached)
            {
                m_Stamp = stamp;
                m_Cache.Clear();
            }

            float drive;
            if (fromLane == toLane)
            {
                // On the same lane the exact places decide between a few metres and a drive round the block.
                drive = Drive(fromLane, fromAlong, toLane, toAlong);
            }
            else
            {
                int fromStretch = (int)(fromAlong / StretchMetres), toStretch = (int)(toAlong / StretchMetres);
                var key = (fromLane, fromStretch, toLane, toStretch);
                if (!m_Cache.TryGetValue(key, out drive))
                {
                    drive = Drive(fromLane, Middle(network, fromLane, fromStretch), toLane, Middle(network, toLane, toStretch));
                    m_Cache[key] = drive;
                }
            }

            return drive < 0f ? -1 : (int)math.ceil(drive + (fromAway + toAway) / WalkSpeed);
        }

        float Drive(int fromLane, float fromAlong, int toLane, float toAlong)
        {
            Searches++;
            Route route = m_Commute.Find(TravelMode.Car, AgentProfile.Car.MaxSpeed, fromLane, fromAlong, toLane, toAlong);
            return route?.Seconds ?? -1f;
        }

        static float Middle(TrafficNetwork network, int lane, int stretch) =>
            math.min(network.Lanes[lane].Length, (stretch + 0.5f) * StretchMetres);
    }

    /// <summary>A road leaving the map as the economy sees it, with the road it is (for the map).</summary>
    public struct RoadLinkInfo
    {
        /// <summary>The economy's link id (<see cref="ExternalLinkView.Id"/>).</summary>
        public int Id;
        public MapPoint Position;
        public OpenSkylines.Core.Roads.Lanes.RoadClass Class;

        /// <summary>Driving lanes coming into the map and leaving it.</summary>
        public int LanesIn;
        public int LanesOut;

        public long CapacityKgPerDay;
        public int CommutersPerDay;
    }

    /// <summary>A railway leaving the map as the economy sees it (#211), with the railway it is (for the map).</summary>
    public struct RailLinkInfo
    {
        /// <summary>The economy's link id (<see cref="ExternalLinkView.Id"/>): <see cref="RoadExternalConnections.RailIdBase"/> and up.</summary>
        public int Id;
        public MapPoint Position;
        public OpenSkylines.Core.Rail.RailKind Kind;
        public int Tracks;

        /// <summary>Passenger lines that leave the map by it (<see cref="OpenSkylines.Core.Transit.OutsideLinks"/>).</summary>
        public int Lines;

        /// <summary>Below 0: it carries no freight (high-speed track).</summary>
        public long CapacityKgPerDay;
        public int CommutersPerDay;
    }

    /// <summary>
    /// Where roads leave the map, for the economy's external trade: every road
    /// node within <see cref="EdgeMetres"/> of the map edge with a road that has
    /// driving lanes is a link to the outside world (region 0). What it carries
    /// comes from that road's class and lanes (<see cref="RoadLinkCapacity"/>):
    /// freight a day both ways over all its driving lanes, in-commuters over the
    /// lanes coming in. Where several roads meet at the node, the one that
    /// carries most counts. Tram-only track is no link. Railway track is a
    /// rail link (#211, <see cref="RailLinkCapacity"/>): commuter, main-line
    /// and high-speed railways, freight by their tracks, in-commuters by the
    /// passenger lines that leave the map there; their ids start at
    /// <see cref="RailIdBase"/>, so road links keep theirs.
    /// </summary>
    public sealed class RoadExternalConnections : IExternalConnections
    {
        public const float EdgeMetres = 40f;

        /// <summary>The first rail link's id; road links are numbered from 0.</summary>
        public const int RailIdBase = 1 << 20;

        readonly Unity.Entities.World m_World;
        readonly List<RoadLinkInfo> m_Links = new();
        readonly List<RailLinkInfo> m_RailLinks = new();

        /// <summary>The links as the economy last read them, in id order (for the map).</summary>
        public IReadOnlyList<RoadLinkInfo> Links => m_Links;

        /// <summary>The railways leaving the map as the economy last read them, in id order (#211).</summary>
        public IReadOnlyList<RailLinkInfo> RailLinks => m_RailLinks;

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
                int version = query.TryGetSingleton(out OpenSkylines.Core.Roads.RoadNetwork network) ? (int)network.Version * 31 + map : map;

                // The lines (rail links carry the in-commuters of the trains that leave the map by them, #211).
                using var lines = m_World.EntityManager.CreateEntityQuery(typeof(OpenSkylines.Simulation.Transport.TransportNetworks));
                return lines.TryGetSingleton(out OpenSkylines.Simulation.Transport.TransportNetworks transport) ? version * 31 + (int)transport.Version : version;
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

            Unity.Entities.EntityManager em = m_World.EntityManager;
            using var query = em.CreateEntityQuery(typeof(OpenSkylines.Core.Roads.RoadNode));
            using var entities = query.ToEntityArray(Unity.Collections.Allocator.Temp);
            using var nodes = query.ToComponentDataArray<OpenSkylines.Core.Roads.RoadNode>(Unity.Collections.Allocator.Temp);
            var found = new List<RoadLinkInfo>();
            var rails = new List<RailLinkInfo>();
            for (int i = 0; i < nodes.Length; i++)
            {
                float2 p = nodes[i].Position.xz;
                float edge = math.cmin(new float4(p - min, max - p));
                if (edge > EdgeMetres)
                {
                    continue;
                }

                var at = new MapPoint((int)math.round(p.x), (int)math.round(p.y));
                if (TryRoadAt(em, entities[i], out RoadLinkInfo link))
                {
                    link.Position = at;
                    found.Add(link);
                }

                if (TryRailAt(em, entities[i], out RailLinkInfo rail))
                {
                    rail.Position = at;
                    rails.Add(rail);
                }
            }

            // Entity order isn't stable across edits; position order is (then the road, for two nodes on one point).
            found.Sort((a, b) =>
                a.Position.X != b.Position.X ? a.Position.X.CompareTo(b.Position.X)
                : a.Position.Z != b.Position.Z ? a.Position.Z.CompareTo(b.Position.Z)
                : a.Class != b.Class ? a.Class.CompareTo(b.Class)
                : a.LanesIn != b.LanesIn ? a.LanesIn.CompareTo(b.LanesIn)
                : a.LanesOut.CompareTo(b.LanesOut));
            m_Links.Clear();
            for (int i = 0; i < found.Count; i++)
            {
                RoadLinkInfo link = found[i];
                var view = new ExternalLinkView { Id = i, Mode = TransportMode.Road, Position = link.Position, RegionId = 0 };
                RoadLinkCapacity.Apply(ref view, link.Class, link.LanesIn, link.LanesOut);
                link.Id = i;
                link.CapacityKgPerDay = view.CapacityKgPerDay;
                link.CommutersPerDay = view.CommutersPerDay;
                m_Links.Add(link);
                into.Add(view);
            }

            AddRailLinks(em, rails, into);
        }

        /// <summary>
        /// The railways leaving the map, in position order, as rail links: freight by
        /// their kind and tracks, in-commuters by the passenger lines that leave the map
        /// there (each line counts at the railway end it snaps to, <see cref="OpenSkylines.Simulation.Transport.TransportEditor.OutsidePoint"/>).
        /// </summary>
        void AddRailLinks(Unity.Entities.EntityManager em, List<RailLinkInfo> rails, List<ExternalLinkView> into)
        {
            rails.Sort((a, b) =>
                a.Position.X != b.Position.X ? a.Position.X.CompareTo(b.Position.X)
                : a.Position.Z != b.Position.Z ? a.Position.Z.CompareTo(b.Position.Z)
                : a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind)
                : a.Tracks.CompareTo(b.Tracks));
            m_RailLinks.Clear();
            if (rails.Count == 0)
            {
                return;
            }

            // The passenger lines out of the map by railway, at the end each leaves by.
            var lineEnds = new List<(float2 at, OpenSkylines.Core.Transit.Timetable timetable, int places)>();
            foreach ((Unity.Entities.Entity e, OpenSkylines.Simulation.Transport.BusLine line) in OpenSkylines.Simulation.Transport.TransportEditor.Lines(em))
            {
                if (!line.LeavesMap || !OpenSkylines.Core.Transit.OutsideLinks.ByRail(line.Mode))
                {
                    continue;
                }

                float2? at = OpenSkylines.Simulation.Transport.TransportEditor.OutsidePoint(em, line);
                OpenSkylines.Core.Transit.TransitVehicleType type = OpenSkylines.Core.Transit.TransitVehicleCatalog.Type(line.VehicleTypeId);
                if (at.HasValue && type != null)
                {
                    lineEnds.Add((at.Value, OpenSkylines.Simulation.Transport.TransportEditor.TimetableOf(em, e, line), type.Capacity));
                }
            }

            for (int i = 0; i < rails.Count; i++)
            {
                RailLinkInfo rail = rails[i];
                var lines = new List<(OpenSkylines.Core.Transit.Timetable timetable, int places)>();
                foreach ((float2 at, OpenSkylines.Core.Transit.Timetable timetable, int places) in lineEnds)
                {
                    if (math.abs(at.x - rail.Position.X) <= 1f && math.abs(at.y - rail.Position.Z) <= 1f)
                    {
                        lines.Add((timetable, places));
                    }
                }

                var view = new ExternalLinkView { Id = RailIdBase + i, Mode = TransportMode.Rail, Position = rail.Position, RegionId = 0 };
                RailLinkCapacity.Apply(ref view, rail.Kind, rail.Tracks, lines);
                rail.Id = view.Id;
                rail.Lines = lines.Count;
                rail.CapacityKgPerDay = view.CapacityKgPerDay;
                rail.CommutersPerDay = view.CommutersPerDay;
                m_RailLinks.Add(rail);

                // A railway that carries neither freight nor passengers to or from outside is no link for the economy.
                if (view.CapacityKgPerDay > 0 || view.CommutersPerDay >= 0)
                {
                    into.Add(view);
                }
            }
        }

        /// <summary>
        /// The railway at a node that carries most freight (then has most tracks): its kind
        /// and tracks. False when no commuter, main-line or high-speed railway meets the node.
        /// </summary>
        static bool TryRailAt(Unity.Entities.EntityManager em, Unity.Entities.Entity node, out RailLinkInfo link)
        {
            link = default;
            if (!em.HasBuffer<OpenSkylines.Core.Roads.NodeSegment>(node))
            {
                return false;
            }

            using var segments = em.GetBuffer<OpenSkylines.Core.Roads.NodeSegment>(node, isReadOnly: true).ToNativeArray(Unity.Collections.Allocator.Temp);
            bool any = false;
            long bestKg = -1;
            foreach (OpenSkylines.Core.Roads.NodeSegment s in segments)
            {
                if (!em.HasComponent<OpenSkylines.Core.Roads.RoadSegment>(s.Segment))
                {
                    continue;
                }

                OpenSkylines.Core.Roads.Lanes.CrossSection section = OpenSkylines.Core.Roads.SegmentCrossSection.Read(em, s.Segment);
                if (section.Network != OpenSkylines.Core.Roads.Lanes.TrackNetwork.Rail)
                {
                    continue;
                }

                // A railway of no known preset counts as a main line.
                OpenSkylines.Core.Rail.RailKind kind = OpenSkylines.Core.Roads.Lanes.RailSections.RailOf(section)?.Kind ?? OpenSkylines.Core.Rail.RailKind.Heavy;
                if (!RailLinkCapacity.IsLink(kind))
                {
                    continue;
                }

                int tracks = 0;
                foreach (OpenSkylines.Core.Roads.Lanes.LaneSpec lane in section.Lanes)
                {
                    if (lane.Type == OpenSkylines.Core.Roads.Lanes.LaneType.Rail) tracks++;
                }

                long kg = RailLinkCapacity.FreightKgPerDay(kind, tracks);
                if (!any || kg > bestKg || (kg == bestKg && tracks > link.Tracks))
                {
                    any = true;
                    bestKg = kg;
                    link = new RailLinkInfo { Kind = kind, Tracks = tracks };
                }
            }

            return any;
        }

        /// <summary>
        /// The road at a node that carries most freight (then most commuters): its class and
        /// its driving lanes coming in from the node and going out to it. False when no road
        /// with driving lanes meets the node (only railway or tram track, or footways).
        /// </summary>
        static bool TryRoadAt(Unity.Entities.EntityManager em, Unity.Entities.Entity node, out RoadLinkInfo link)
        {
            link = default;
            if (!em.HasBuffer<OpenSkylines.Core.Roads.NodeSegment>(node))
            {
                return false;
            }

            using var segments = em.GetBuffer<OpenSkylines.Core.Roads.NodeSegment>(node, isReadOnly: true).ToNativeArray(Unity.Collections.Allocator.Temp);
            bool any = false;
            long bestKg = 0;
            int bestCommuters = int.MinValue;
            foreach (OpenSkylines.Core.Roads.NodeSegment s in segments)
            {
                if (!em.HasComponent<OpenSkylines.Core.Roads.RoadSegment>(s.Segment))
                {
                    continue;
                }

                OpenSkylines.Core.Roads.RoadSegment segment = em.GetComponentData<OpenSkylines.Core.Roads.RoadSegment>(s.Segment);
                OpenSkylines.Core.Roads.Lanes.CrossSection section = OpenSkylines.Core.Roads.SegmentCrossSection.Read(em, s.Segment);
                if (section.Network != OpenSkylines.Core.Roads.Lanes.TrackNetwork.Road)
                {
                    continue;
                }

                int forward = section.Count(OpenSkylines.Core.Roads.Lanes.LaneType.Driving, OpenSkylines.Core.Roads.Lanes.LaneDirection.Forward);
                int backward = section.Count(OpenSkylines.Core.Roads.Lanes.LaneType.Driving, OpenSkylines.Core.Roads.Lanes.LaneDirection.Backward);

                // Forward lanes run from the segment's Start to its End: away from the edge when it starts here.
                bool startsHere = segment.Start == node;
                int lanesIn = startsHere ? forward : backward;
                int lanesOut = startsHere ? backward : forward;
                long kg = RoadLinkCapacity.FreightKgPerDay(section.Class, lanesIn + lanesOut);
                if (kg <= 0)
                {
                    continue;
                }

                int commuters = RoadLinkCapacity.CommutersPerDay(section.Class, lanesIn);
                if (!any || kg > bestKg || (kg == bestKg && commuters > bestCommuters))
                {
                    any = true;
                    bestKg = kg;
                    bestCommuters = commuters;
                    link = new RoadLinkInfo { Class = section.Class, LanesIn = lanesIn, LanesOut = lanesOut };
                }
            }

            return any;
        }
    }
}
