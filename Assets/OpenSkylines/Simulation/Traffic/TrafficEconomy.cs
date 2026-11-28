using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transport;
using Unity.Mathematics;
using Consignment = OpenSkylines.Core.Transit.Consignment;
using FreightRoute = OpenSkylines.Core.Transit.FreightRoute;
using FreightUnloaded = OpenSkylines.Core.Transit.FreightUnloaded;
using RailFreightBook = OpenSkylines.Core.Transit.RailFreightBook;
using CargoPort = OpenSkylines.Core.Transit.CargoPort;
using SeaFreight = OpenSkylines.Core.Transit.SeaFreight;
using SeaFreightFleet = OpenSkylines.Core.Transit.SeaFreightFleet;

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

        /// <summary>
        /// Vehicles that stood in the traffic lane to load or unload at the kerb (no loading bay
        /// near, or it was taken: issue #182), and their seconds standing there, all together.
        /// </summary>
        public int KerbStands;
        public double KerbStandSeconds;

        /// <summary>Lorries that waited for a district's delivery window to open (issue #182), and their seconds waiting, all together.</summary>
        public int WindowWaits;
        public double WindowWaitSeconds;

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
    /// loading zone is taken). A vehicle unloading at the kerb with no loading bay
    /// (none near, or all taken) stands in the traffic lane while it does, and the
    /// traffic behind queues or changes lanes round it (issue #182,
    /// <see cref="TrafficSim.StandAtEnd"/>). Lorries keep to the delivery windows of
    /// the districts they load and unload in: they set off to arrive when the window
    /// opens, and wait off the street when they get there with it shut. The goods
    /// are delivered when the last vehicle is unloaded. Rail shipments go by freight train (issue #207, <see cref="Rail"/>):
    /// an import waits at the railway's end at the map edge for the next train
    /// of its freight service, comes off at the yard and goes on by lorry to
    /// the buyer; an export goes by lorry to the yard and out on the next
    /// train. Shipments the networks can't carry (no network yet, no route, a
    /// railway with no freight service, or sea, air and pipelines) arrive
    /// after an estimate. Times run on the movement clock, like the vehicles.
    /// </summary>
    public sealed class TrafficFreightCarrier : IFreightCarrier
    {
        /// <summary>Furthest a firm may be from the road it ships from, in metres.</summary>
        public const float MaxAccessMetres = 2000f;

        /// <summary>Docks at an external link (a border crossing, a port gate): many, with forklifts.</summary>
        public const int LinkDocks = 8;

        /// <summary>Furthest a kerbside delivery walks its goods from a loading zone, in metres.</summary>
        public const float LoadingZoneMetres = 80f;

        /// <summary>A 3.5 t panel van: drives as a car (<see cref="VehicleClasses.Car"/>), drawn as a van (role "van").</summary>
        public static readonly AgentProfile Van = new() { Length = 6f, MaxSpeed = 25f, Accel = 1.2f, Decel = 2.5f, MinGap = 2f, Headway = 1.3f, Class = VehicleClasses.Car, Role = "van" };

        /// <summary>The model lorries carrying liquids and gases are drawn as; the ordinary lorries while the catalog has none.</summary>
        public const string TankLorryAsset = "core.europe-vehicles/tank-lorry";

        /// <summary>A 40 t articulated lorry (<see cref="VehicleClasses.Lorry"/>, issue #166).</summary>
        public static readonly AgentProfile Articulated = new() { Length = 16.5f, MaxSpeed = 22.2f, Accel = 0.6f, Decel = 2f, MinGap = 3f, Headway = 1.8f, Class = VehicleClasses.Lorry };

        public static AgentProfile ProfileOf(DeliveryVehicle v) => v switch
        {
            DeliveryVehicle.Van => Van,
            DeliveryVehicle.RigidLorry => AgentProfile.Truck,
            _ => Articulated,
        };

        /// <summary>Profiles of vehicles carrying dangerous goods or in tanks, by vehicle, code and tank (built once each, so every run shares them).</summary>
        static readonly Dictionary<(DeliveryVehicle, Core.Underground.AdrTunnelCode, bool), AgentProfile> s_Dangerous =
            new Dictionary<(DeliveryVehicle, Core.Underground.AdrTunnelCode, bool), AgentProfile>();

        /// <summary>
        /// The profile of a vehicle carrying a load with tunnel restriction code <paramref name="adr"/>
        /// (issue #235): <see cref="ProfileOf(DeliveryVehicle)"/> with the code's class bit
        /// (<see cref="DangerousGoodsClasses.Of"/>), so its routes keep out of tunnels that forbid it.
        /// A rigid lorry with dangerous goods is drawn as a tank lorry (<see cref="TankLorryAsset"/>).
        /// </summary>
        public static AgentProfile ProfileOf(DeliveryVehicle v, Core.Underground.AdrTunnelCode adr) => ProfileOf(v, adr, CargoClass.General);

        /// <summary>
        /// Whether a vehicle is drawn as a tank lorry: a rigid lorry (the 10 m tank-lorry model's size; vans and articulated lorries keep their own models)
        /// with liquids, gases or dangerous goods (every load with a tunnel code is a liquid or a gas, goods.lua).
        /// </summary>
        public static bool InTank(DeliveryVehicle v, Core.Underground.AdrTunnelCode adr, CargoClass cargo) =>
            v == DeliveryVehicle.RigidLorry && (cargo == CargoClass.Liquid || cargo == CargoClass.Gas || adr != Core.Underground.AdrTunnelCode.None);

        /// <summary>
        /// The profile of a vehicle carrying <paramref name="cargo"/> with tunnel restriction code
        /// <paramref name="adr"/>: <see cref="ProfileOf(DeliveryVehicle, Core.Underground.AdrTunnelCode)"/>'s
        /// class, drawn as a tank lorry (<see cref="TankLorryAsset"/>, by its exact key) when it goes
        /// <see cref="InTank"/>. It drives as the plain vehicle does.
        /// </summary>
        public static AgentProfile ProfileOf(DeliveryVehicle v, Core.Underground.AdrTunnelCode adr, CargoClass cargo)
        {
            AgentProfile plain = ProfileOf(v);
            VehicleClasses bit = DangerousGoodsClasses.Of(adr);
            bool tank = InTank(v, adr, cargo);
            if (bit == VehicleClasses.None && !tank)
            {
                return plain;
            }

            lock (s_Dangerous)
            {
                if (!s_Dangerous.TryGetValue((v, adr, tank), out AgentProfile p))
                {
                    p = plain.Clone();
                    if (bit != VehicleClasses.None)
                    {
                        p.Class = (plain.Class == VehicleClasses.None ? VehicleClasses.Lorry : plain.Class) | bit;
                    }

                    if (tank)
                    {
                        p.AssetKey = TankLorryAsset;
                    }

                    s_Dangerous[(v, adr, tank)] = p;
                }

                return p;
            }
        }

        /// <summary>A good's tunnel restriction code by road (<see cref="GoodDef.Adr"/>; none when unknown).</summary>
        static Core.Underground.AdrTunnelCode AdrOf(int good)
        {
            IReadOnlyList<GoodDef> goods = EconomySession.Current?.Catalog?.Goods;
            return goods != null && good >= 0 && good < goods.Count ? goods[good].Adr : Core.Underground.AdrTunnelCode.None;
        }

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

        // The vehicle whose unloading was just booked as it reached its destination, and when it is
        // done: its trip ends in the same call when it does not stand in the lane, so never saved.
        int m_HandledAgent = -1;
        ulong m_HandledDone;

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

        /// <summary>
        /// The delivery window where a vehicle loads or unloads (issue #182): the district's
        /// (<see cref="Core.Districts.District.LorryWindow"/>). Null: none anywhere.
        /// </summary>
        public Func<MapPoint, DeliveryWindow> WindowAt { get; set; }

        /// <summary>
        /// The calendar as of a movement-clock tick, for delivery windows: that tick, the calendar
        /// time then and how far the calendar moves each tick. Null: no windows are kept.
        /// </summary>
        public Func<(ulong tick, long calendarMs, int msPerTick)> Calendar { get; set; }

        /// <summary>
        /// Movement-clock ticks a vehicle of this kind at <paramref name="at"/> on <paramref name="tick"/>
        /// waits for the delivery window there to open: 0 for vans, with no window, or when it is open.
        /// </summary>
        public ulong WindowWaitTicks(DeliveryVehicle vehicle, MapPoint at, ulong tick)
        {
            if (WindowAt == null || Calendar == null || !DeliveryWindow.Applies(vehicle))
            {
                return 0;
            }

            DeliveryWindow window = WindowAt(at);
            if (!window.Limited)
            {
                return 0;
            }

            (ulong clockTick, long calendarMs, int msPerTick) = Calendar();
            if (msPerTick <= 0)
            {
                return 0;
            }

            long then = calendarMs + ((long)tick - (long)clockTick) * msPerTick;
            long waitMs = window.WaitMs(vehicle, then);
            return waitMs <= 0 ? 0 : (ulong)((waitMs + msPerTick - 1) / msPerTick);
        }

        /// <summary>When a lorry may start loading or unloading at <paramref name="at"/>, arriving at <paramref name="arrive"/>: then, or when the window opens (counted).</summary>
        ulong InWindow(DeliveryVehicle vehicle, MapPoint at, ulong arrive)
        {
            ulong wait = WindowWaitTicks(vehicle, at, arrive);
            if (wait > 0)
            {
                Stats.WindowWaits++;
                Stats.WindowWaitSeconds += wait / (double)SimConstants.TicksPerSecond;
            }

            return arrive + wait;
        }

        /// <summary>
        /// When a loaded vehicle sets off: once ready, or later so as to reach a district with a
        /// delivery window when it opens (by the door-to-door estimate); <paramref name="wait"/> is
        /// that wait, counted by <see cref="CountDepartWait"/> once the vehicle does set off (#541).
        /// </summary>
        ulong DepartFor(DeliveryVehicle vehicle, MapPoint from, MapPoint to, ulong ready, out ulong wait)
        {
            ulong drive = (ulong)math.ceil(EstimateSeconds(from, to, TransportMode.Road) * SimConstants.TicksPerSecond);
            wait = WindowWaitTicks(vehicle, to, ready + drive);
            return ready + wait;
        }

        void CountDepartWait(ulong wait)
        {
            if (wait > 0)
            {
                Stats.WindowWaits++;
                Stats.WindowWaitSeconds += wait / (double)SimConstants.TicksPerSecond;
            }
        }

        public void Dispatch(in Shipment shipment)
        {
            Bind();
            ulong now = m_Tick();
            CargoClass cargo = CargoOf(shipment.Good);
            if (shipment.Mode == TransportMode.Rail && Rail.TryRoute(shipment.FromFirm < 0 ? shipment.From : shipment.To, out FreightRoute route))
            {
                DispatchByRail(shipment, route, cargo, now);
                return;
            }

            // Liquids and gases by sea go by tanker to a jetty that handles them (issue #428): voyage and pumping, no container ship.
            // The tank farm holds the cargo between the ship and the land: the firm's end goes by tank lorry to or from the jetty's gate.
            if (shipment.Mode == TransportMode.Sea && (cargo == CargoClass.Liquid || cargo == CargoClass.Gas)
                && OpenSkylines.Simulation.Transport.TankerSession.TryShip(cargo, shipment.MassKg, out double _, out MapPoint jettyGate))
            {
                Shipment landLeg = shipment;
                landLeg.Mode = TransportMode.Road;
                if (shipment.FromFirm < 0) landLeg.From = jettyGate;
                else landLeg.To = jettyGate;
                // An oil pipeline joining the tank farm to the firm carries it instead, as far as its pipes have room today;
                // the rest goes by tank lorry, and the shipment is delivered when both parts are in.
                EconomyWorld economy = EconomySession.Current;
                IPipelines pipes = economy?.Services?.Pipelines;
                IReadOnlyList<GoodDef> goods = economy?.Catalog?.Goods;
                GoodDef good = goods != null && shipment.Good >= 0 && shipment.Good < goods.Count ? goods[shipment.Good] : null;
                long day = OpenSkylines.Core.Calendar.GameCalendar.DayNumber(economy?.NowMs ?? 0);
                long piped = TankFarmPipelines.PipedKg(pipes, good, jettyGate, shipment.FromFirm < 0 ? shipment.To : shipment.From, shipment.MassKg, day, out int network);
                if (piped > 0)
                {
                    pipes.Carry(network, piped, day);
                    OpenSkylines.Simulation.Transport.TankerSession.Trade.Piped(piped);
                }

                if (piped >= shipment.MassKg)
                {
                    landLeg.Mode = TransportMode.Pipeline;
                    Dispatch(landLeg);
                    return;
                }

                landLeg.MassKg = shipment.MassKg - piped;
                Dispatch(landLeg);
                if (piped > 0)
                {
                    // The piped part: one more part of the shipment, arriving at pipeline speed.
                    Stats.Estimated++;
                    m_Remaining[shipment.Id] = (m_Remaining.TryGetValue(shipment.Id, out int parts) ? parts : 0) + 1;
                    m_Arrivals.Add((now + (ulong)math.ceil(EstimateSeconds(landLeg.From, landLeg.To, TransportMode.Pipeline) * SimConstants.TicksPerSecond), m_Sequence++, shipment.Id));
                }

                return;
            }

            // Sea shipments by cargo ship (issue #216): the same, between the sea link and its port.
            if (shipment.Mode == TransportMode.Sea && TrySeaRoute(shipment.FromFirm < 0 ? shipment.From : shipment.To, now, out FreightRoute byShip))
            {
                DispatchByRail(shipment, byShip, cargo, now);
                return;
            }

            // Oil pipelines (issue #255): nothing drives; the oil flows through at pipeline speed, in one part.
            if (shipment.Mode == TransportMode.Pipeline)
            {
                Stats.Estimated++;
                m_Remaining[shipment.Id] = 1;
                m_Arrivals.Add((now + (ulong)math.ceil(EstimateSeconds(shipment.From, shipment.To, shipment.Mode) * SimConstants.TicksPerSecond), m_Sequence++, shipment.Id));
                return;
            }

            List<DeliveryLoad> loads = LoadsFor(shipment.MassKg, shipment.From, shipment.To);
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
                        ulong loaded = Handle(SiteOf(shipment.FromFirm, shipment.LinkId, shipment.From), shipment.From, load, cargo, InWindow(load.Vehicle, shipment.From, now), out _,
                            out Booked booked);
                        int agent = m_Bound.AddTrip(TravelMode.Car, fromLane, fromAlong, toLane, toAlong, DepartFor(load.Vehicle, shipment.From, shipment.To, loaded, out ulong windowWait),
                            ProfileOf(load.Vehicle, AdrOf(shipment.Good), cargo));
                        if (agent < 0)
                        {
                            Unbook(booked); // it does not set off: its bay is free for the next one (#541)
                            break;
                        }

                        CountDepartWait(windowWait);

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

        // ---------------------------------------------------------------- freight trains (#207)

        /// <summary>
        /// The goods waiting for and aboard freight trains, the freight services
        /// they go by (from the lines, BusService.Freight.cs) and what the trains
        /// have done. Saved with the transit runs (TransitRunsSaveSection, version 4).
        /// </summary>
        public RailFreightBook Rail { get; } = new RailFreightBook();

        readonly List<FreightUnloaded> m_RailOff = new();
        readonly List<long> m_RailSplits = new();

        /// <summary>
        /// A rail shipment by its freight service: an import is handed in at the
        /// railway's end at the map edge for the next train in, to the yard; an
        /// export goes by lorry from the seller to the yard, each load handed in
        /// there for the next train out as its lorry is unloaded.
        /// </summary>
        void DispatchByRail(in Shipment shipment, FreightRoute route, CargoClass cargo, ulong now)
        {
            BookFor(route.Line).Stats.Shipments++;
            var goods = new Consignment
            {
                Shipment = shipment.Id,
                MassKg = math.max(1L, shipment.MassKg),
                Cargo = cargo,
                ToFirm = shipment.ToFirm,
                LinkId = shipment.LinkId,
                To = shipment.To,
                Yard = route.Yard,
                Line = route.Line,
                ReadyTick = now,
            };

            if (shipment.FromFirm < 0)
            {
                m_Remaining[shipment.Id] = 1;
                goods.BoardKey = route.EdgeKey;
                goods.AlightKey = route.YardKey;
                BookFor(goods.Line).Consign(goods);
                return;
            }

            goods.ToFirm = -1;
            goods.BoardKey = route.YardKey;
            goods.AlightKey = route.EdgeKey;
            m_Remaining[shipment.Id] = Drive(shipment.Id, shipment.From, shipment.FromFirm, shipment.LinkId, route.Yard, -1, shipment.LinkId, cargo, goods.MassKg, now, goods,
                AdrOf(shipment.Good));
        }

        /// <summary>
        /// Goods by van and lorry from <paramref name="from"/> (a firm's, or the link's
        /// yard when <paramref name="fromFirm"/> is -1) to <paramref name="to"/>: loaded
        /// there from <paramref name="start"/>, driven, unloaded at the end; by an
        /// estimate when there is no road. With <paramref name="thenByRail"/>, each
        /// vehicle's load is handed to the freight trains when unloaded at the yard,
        /// instead of being delivered. Returns the vehicles sent.
        /// </summary>
        int Drive(long id, MapPoint from, int fromFirm, int fromLink, MapPoint to, int toFirm, int toLink, CargoClass cargo, long massKg, ulong start, Consignment? thenByRail,
            Core.Underground.AdrTunnelCode adr)
        {
            List<DeliveryLoad> loads = LoadsFor(massKg, from, to);
            foreach (DeliveryLoad load in loads)
            {
                Stats.Vehicles[(int)load.Vehicle]++;
            }

            int sent = 0;
            if (m_Bound != null && m_Locator != null
                && m_Locator.TryNearest(new float2(from.X, from.Z), TravelMode.Car, MaxAccessMetres, out int fromLane, out float fromAlong, out _)
                && m_Locator.TryNearest(new float2(to.X, to.Z), TravelMode.Car, MaxAccessMetres, out int toLane, out float toAlong, out _))
            {
                foreach (DeliveryLoad load in loads)
                {
                    ulong loaded = Handle(SiteOf(fromFirm, fromLink, from), from, load, cargo, InWindow(load.Vehicle, from, start), out _, out Booked booked);
                    int agent = m_Bound.AddTrip(TravelMode.Car, fromLane, fromAlong, toLane, toAlong, DepartFor(load.Vehicle, from, to, loaded, out ulong windowWait),
                        ProfileOf(load.Vehicle, adr, cargo));
                    if (agent < 0)
                    {
                        Unbook(booked); // it does not set off: its bay is free for the next one (#541)
                        break;
                    }

                    CountDepartWait(windowWait);

                    m_InTransit[agent] = new Vehicle { Shipment = id, Load = load, Cargo = cargo, ToFirm = toFirm, LinkId = toLink, To = to };
                    if (thenByRail.HasValue)
                    {
                        BookFor(thenByRail.Value.Line).AddLorry(agent, Part(thenByRail.Value, load.MassKg));
                    }

                    sent++;
                }
            }

            for (int i = sent; i < loads.Count; i++)
            {
                Stats.Estimated++;
                float seconds = EstimateSeconds(from, to, TransportMode.Road)
                    + Deliveries.HandlingSeconds(loads[i], cargo, BayKindOf(fromFirm, fromLink)) + Deliveries.HandlingSeconds(loads[i], cargo, BayKindOf(toFirm, toLink));
                ulong at = start + (ulong)math.ceil(seconds * SimConstants.TicksPerSecond);
                Finish(id, thenByRail.HasValue ? Part(thenByRail.Value, loads[i].MassKg) : (Consignment?)null, at);
            }

            return loads.Count;
        }

        /// <summary>
        /// The vehicles a shipment goes in (<see cref="Deliveries.Split"/>): vans only where a
        /// heavy-traffic ban keeps lorries off the road at either end (issue #167,
        /// <see cref="Deliveries.SplitInVans"/>), since no lorry route reaches it.
        /// </summary>
        List<DeliveryLoad> LoadsFor(long massKg, MapPoint from, MapPoint to) =>
            LorriesKeptOff(from) || LorriesKeptOff(to) ? Deliveries.SplitInVans(massKg) : Deliveries.Split(massKg);

        /// <summary>
        /// Whether lorries may not reach a place by road: the road it is reached from is closed to
        /// them on every lane its nearest lane runs beside (a ban on the road or its district),
        /// not just one (a motorway's overtaking lane, issue #166).
        /// </summary>
        bool LorriesKeptOff(MapPoint at)
        {
            TrafficNetwork network = m_Locator?.Network;
            if (m_Bound == null || network == null || (network.ClosedClasses & VehicleClasses.Lorry) == 0
                || !m_Locator.TryNearest(new float2(at.X, at.Z), TravelMode.Car, MaxAccessMetres, out int lane, out _, out _))
            {
                return false;
            }

            Lane l = network.Lanes[lane];
            return (l.ClosedTo & VehicleClasses.Lorry) != 0
                && (l.LeftLane < 0 || (network.Lanes[l.LeftLane].ClosedTo & VehicleClasses.Lorry) != 0)
                && (l.RightLane < 0 || (network.Lanes[l.RightLane].ClosedTo & VehicleClasses.Lorry) != 0);
        }

        static Consignment Part(Consignment goods, long massKg)
        {
            goods.MassKg = massKg;
            return goods;
        }

        /// <summary>A vehicle's goods are unloaded at <paramref name="tick"/>: delivered, or handed to the freight trains at the yard.</summary>
        void Finish(long shipment, Consignment? thenByRail, ulong tick)
        {
            if (thenByRail.HasValue)
            {
                Consignment goods = thenByRail.Value;
                goods.ReadyTick = tick;
                BookFor(goods.Line).Consign(goods);
                return;
            }

            m_Arrivals.Add((tick, m_Sequence++, shipment));
        }

        Consignment? LorryGoods(int agent) =>
            Rail.TakeLorry(agent, out Consignment goods) || Sea.Book.TakeLorry(agent, out goods) ? goods : (Consignment?)null;

        /// <summary>The book a freight service's goods are in: the cargo ships' for a sea service (#216), else the freight trains'.</summary>
        RailFreightBook BookFor(int line) => SeaFreight.IsSeaLine(line) ? Sea.Book : Rail;

        /// <summary>
        /// What came off the freight trains: exports at the map edge are delivered
        /// (they left the map), imports at the yard go on by lorry to the buyer,
        /// and goods whose service went are delivered now. A load split between
        /// two trains arrives in one more part.
        /// </summary>
        void TakeFromTrains(ulong now)
        {
            TakeOff(Rail, now);
            TakeOff(Sea.Book, now);
        }

        /// <summary>What came off one book's trains or ships (see <see cref="TakeFromTrains"/>).</summary>
        void TakeOff(RailFreightBook book, ulong now)
        {
            m_RailOff.Clear();
            m_RailSplits.Clear();
            book.TakeUnloaded(m_RailOff, m_RailSplits);
            foreach (long id in m_RailSplits)
            {
                m_Remaining[id] = (m_Remaining.TryGetValue(id, out int left) ? left : 1) + 1;
            }

            foreach (FreightUnloaded off in m_RailOff)
            {
                Consignment goods = off.Goods;
                if (off.Released || !goods.IsImport)
                {
                    m_Arrivals.Add((off.Released ? now : off.Tick, m_Sequence++, goods.Shipment));
                    continue;
                }

                int left = m_Remaining.TryGetValue(goods.Shipment, out int l) ? l : 1;
                // Handed on from a train: only the kind of cargo is known (issue #235).
                int vehicles = Drive(goods.Shipment, goods.Yard, -1, goods.LinkId, goods.To, goods.ToFirm, goods.LinkId, goods.Cargo, goods.MassKg, math.max(now, off.Tick), null,
                    Core.Underground.TunnelDangerousGoods.ForCargo(goods.Cargo));
                m_Remaining[goods.Shipment] = left + vehicles - 1;
            }
        }

        /// <summary>Writes the freight trains' goods (TransitRunsSaveSection, after the lines in motion).</summary>
        internal void WriteRail(System.IO.BinaryWriter w) => Rail.Write(w);

        /// <summary>Reads what <see cref="WriteRail"/> wrote; lorries to a yard the traffic no longer has already delivered their goods.</summary>
        internal void ReadRail(System.IO.BinaryReader r)
        {
            Rail.Read(r);
            Rail.KeepLorries(agent => m_InTransit.ContainsKey(agent));
        }

        // ---------------------------------------------------------------- cargo ships (#216)

        /// <summary>
        /// The cargo ships of the sea services, the goods waiting for and aboard
        /// them, and what they have done (docs/TRANSIT.md, "Cargo ships"). The
        /// services follow the economy's sea links (#223: one at each port that
        /// reaches the open sea) and the ports (<see cref="CargoPorts"/>); saved
        /// in their own section (freight.sea, SeaFreightSaveSection).
        /// </summary>
        public SeaFreightFleet Sea { get; } = new SeaFreightFleet();

        /// <summary>
        /// The cargo ports with what they say of themselves (#213: berths, cranes, depth alongside, the lorry
        /// gate). Null: a port at each sea link that carries freight, worked as ports are (<see cref="CargoPort.FromLinks"/>).
        /// </summary>
        public Func<IReadOnlyList<CargoPort>> CargoPorts { get; set; }

        /// <summary>
        /// Metres ships sail inside the map between a sea link and its port (#223: from where the lane leaves the
        /// map; #214: along the shipping lanes); 0 or null for the estimate (<see cref="SeaFreight.Services"/>).
        /// </summary>
        public Func<ExternalLinkView, CargoPort, long> SeaMetres { get; set; }

        readonly List<ExternalLinkView> m_SeaLinks = new();

        /// <summary>Brings the sea services up to the economy's sea links and the ports, and the ships up to <paramref name="now"/>.</summary>
        public void UpdateSea(ulong now)
        {
            m_SeaLinks.Clear();
            EconomyWorld economy = EconomySession.Current;
            if (economy != null)
            {
                foreach (ExternalLink l in economy.Links)
                {
                    if (l.View.Mode == TransportMode.Sea) m_SeaLinks.Add(l.View);
                }
            }

            IReadOnlyList<CargoPort> ports = CargoPorts?.Invoke() ?? CargoPort.FromLinks(m_SeaLinks);
            Sea.SetServices(SeaFreight.Services(ports, m_SeaLinks, SeaMetres), now);
            Sea.Advance(now);
        }

        bool TrySeaRoute(MapPoint link, ulong now, out FreightRoute route)
        {
            UpdateSea(now);
            return Sea.Book.TryRoute(link, out route);
        }

        /// <summary>Writes the cargo ships and their goods (SeaFreightSaveSection).</summary>
        internal void WriteSea(System.IO.BinaryWriter w) => Sea.Write(w);

        /// <summary>Reads what <see cref="WriteSea"/> wrote; lorries to a port the traffic no longer has already delivered their goods.</summary>
        internal void ReadSea(System.IO.BinaryReader r)
        {
            Sea.Read(r);
            Sea.Book.KeepLorries(agent => m_InTransit.ContainsKey(agent));
        }

        public void CollectDelivered(long calendarMs, List<long> deliveredIds)
        {
            Bind();
            ulong now = m_Tick();
            UpdateSea(now);
            TakeFromTrains(now);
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

        /// <summary>
        /// Books a bay at a site for a vehicle arriving at <paramref name="arrive"/>; returns when it is
        /// loaded or unloaded. <paramref name="inLane"/>: it does so standing in the traffic lane, at
        /// the kerb with no loading bay near or double-parked by a full one (issue #182).
        /// </summary>
        ulong Handle(long site, MapPoint at, DeliveryLoad load, CargoClass cargo, ulong arrive, out bool inLane) =>
            Handle(site, at, load, cargo, arrive, out inLane, out _);

        /// <summary>A bay booked by <see cref="Handle(long, MapPoint, DeliveryLoad, CargoClass, ulong, out bool, out Booked)"/>, with what it counted, to give back.</summary>
        readonly struct Booked
        {
            public readonly BaySchedule Bays;
            public readonly BayBooking Booking;
            public readonly ulong Waited;
            public readonly bool DoubleParked;

            public Booked(BaySchedule bays, BayBooking booking, ulong waited, bool doubleParked)
            {
                Bays = bays;
                Booking = booking;
                Waited = waited;
                DoubleParked = doubleParked;
            }
        }

        /// <summary>A loading booked for a vehicle that could not set off after all (no route for it: bans, access-only roads, tunnels): the bay given back and the loading not counted (#541).</summary>
        void Unbook(in Booked booked)
        {
            if (booked.Bays == null)
            {
                return;
            }

            booked.Bays.Cancel(booked.Booking);
            Stats.Handled[(int)booked.Bays.Kind]--;
            Stats.BayWaitSeconds -= booked.Waited / (double)SimConstants.TicksPerSecond;
            if (booked.DoubleParked)
            {
                Stats.DoubleParked--;
            }
        }

        ulong Handle(long site, MapPoint at, DeliveryLoad load, CargoClass cargo, ulong arrive, out bool inLane, out Booked booked)
        {
            BaySchedule bays = YardGatesAt(site, at) ?? BaysAt(site);
            bool atZone = false;
            if (bays.Kind == BayKind.Kerbside)
            {
                BaySchedule zone = LoadingZoneAt(at);
                atZone = zone != null;
                bays = zone ?? bays;
            }

            ulong ticks = (ulong)math.ceil(Deliveries.HandlingSeconds(load, cargo, bays.Kind) * SimConstants.TicksPerSecond);
            ulong done = bays.Book(arrive, ticks, out ulong waited, out bool doubleParked, out BayBooking booking);
            booked = new Booked(bays, booking, waited, doubleParked);
            Stats.Handled[(int)bays.Kind]++;
            Stats.BayWaitSeconds += waited / (double)SimConstants.TicksPerSecond;
            if (doubleParked)
            {
                Stats.DoubleParked++;
            }

            inLane = Deliveries.StandsInLane(bays.Kind, atZone, doubleParked);
            return done;
        }

        /// <summary>A firm's site is its id; an external link's is below zero; anything else a place on the map.</summary>
        static long SiteOf(int firm, int link, MapPoint at) =>
            firm >= 0 ? firm : link >= 0 ? -1 - link : long.MinValue + ((long)at.X << 24) + at.Z;

        /// <summary>
        /// A lorry at a freight yard's gate (#208): the link's goods handled there
        /// at the yard's own gates, as many at once as it has (<see cref="FreightRoute.LorryGates"/>),
        /// booked as a site of their own (the gate's place). Null anywhere else.
        /// </summary>
        BaySchedule YardGatesAt(long site, MapPoint at)
        {
            if (site >= 0 || site <= long.MinValue / 2)
            {
                return null;
            }

            int gates = math.max(Rail.LorryGatesAt(at), Sea.Book.LorryGatesAt(at));
            if (gates <= 0)
            {
                return null;
            }

            long key = SiteOf(-1, -1, at);
            if (!m_Bays.TryGetValue(key, out BaySchedule bays) || bays.Kind != BayKind.Dock || bays.Bays != gates)
            {
                m_Bays[key] = bays = new BaySchedule(BayKind.Dock, gates);
            }

            return bays;
        }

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

        /// <summary>
        /// Follows the traffic now (#540): called by the traffic right after a road edit replaced it
        /// (<see cref="TrafficSim.Rebuild"/>), so the vans and lorries on their way keep their kerb
        /// stands, bays and delivery windows on the new traffic from its first step, instead of
        /// only from the next hourly dispatch. As every other binding: the vehicles keep their ids.
        /// </summary>
        public void FollowTraffic() => Bind();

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
                    Detach(m_Bound);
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

                    Finish(m_InTransit[agent].Shipment, LorryGoods(agent), now);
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
                Attach(sim);
            }
        }

        // A vehicle taken off in a gridlock still delivers: goods never vanish. Arrivals are unloaded at the buyer's bays:
        // booked as they got there (StandAt), or now, once a delivery window that was shut opens.
        void OnTripEnded(TrafficAgent agent)
        {
            bool handled = m_HandledAgent == agent.Id;
            m_HandledAgent = -1;
            if (m_InTransit.TryGetValue(agent.Id, out Vehicle v))
            {
                m_InTransit.Remove(agent.Id);
                ulong now = m_Bound.Tick;
                ulong done = agent.StandingUntil != 0 ? math.max(agent.StandingUntil, now) // stood in the lane while it unloaded
                    : handled ? m_HandledDone
                    : agent.Arrived ? Handle(SiteOf(v.ToFirm, v.LinkId, v.To), v.To, v.Load, v.Cargo, InWindow(v.Load.Vehicle, v.To, now), out _)
                    : now;
                Finish(v.Shipment, LorryGoods(agent.Id), done);
            }
        }

        /// <summary>
        /// A van or lorry of a shipment reaching its destination (<see cref="TrafficSim.StandAtEnd"/>):
        /// its unloading is booked now, and with no loading bay to use it stands in its lane till it
        /// is done (issue #182). A lorry finding the delivery window shut waits off the street
        /// instead, and is booked when its trip ends.
        /// </summary>
        ulong StandAt(TrafficAgent agent)
        {
            m_HandledAgent = -1;
            if (m_Bound == null || !m_InTransit.TryGetValue(agent.Id, out Vehicle v))
            {
                return 0;
            }

            ulong now = m_Bound.Tick;
            if (WindowWaitTicks(v.Load.Vehicle, v.To, now) > 0)
            {
                return 0;
            }

            ulong done = Handle(SiteOf(v.ToFirm, v.LinkId, v.To), v.To, v.Load, v.Cargo, now, out bool inLane);
            m_HandledAgent = agent.Id;
            m_HandledDone = done;
            if (!inLane || done <= now)
            {
                return 0;
            }

            Stats.KerbStands++;
            Stats.KerbStandSeconds += (done - now) / (double)SimConstants.TicksPerSecond;
            return done;
        }

        void Attach(TrafficSim sim)
        {
            sim.TripEnded += OnTripEnded;
            sim.StandAtEnd = StandAt;
        }

        void Detach(TrafficSim sim)
        {
            sim.TripEnded -= OnTripEnded;
            if (sim.StandAtEnd == (Func<TrafficAgent, ulong>)StandAt)
            {
                sim.StandAtEnd = null;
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

            // Since traffic.agents version 10 (issue #182): standing at the kerb and waiting for delivery windows.
            w.Write(Stats.KerbStands);
            w.Write(Stats.KerbStandSeconds);
            w.Write(Stats.WindowWaits);
            w.Write(Stats.WindowWaitSeconds);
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
        internal void ReadState(System.IO.BinaryReader r, TrafficSim sim, int version = TrafficSim.StateVersion)
        {
            if (m_Bound != null)
            {
                Detach(m_Bound);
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

            // Version 10 (issue #182): nobody stood at the kerb or waited for a window in older saves.
            Stats.KerbStands = version >= 10 ? r.ReadInt32() : 0;
            Stats.KerbStandSeconds = version >= 10 ? r.ReadDouble() : 0;
            Stats.WindowWaits = version >= 10 ? r.ReadInt32() : 0;
            Stats.WindowWaitSeconds = version >= 10 ? r.ReadDouble() : 0;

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
                Attach(sim);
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
    /// times. The cache empties when any of those changes or grows too big; the
    /// commutes route at the traffic's daily copy of the expected congestion (issue #550), so the five-minute folds
    /// that move it no longer empty it: it lasts a day of the movement clock.
    /// Drives between roads not joined at all are answered without a search.
    /// </summary>
    public sealed class TrafficTravelTimes : ITravelTimes, ICommutesTo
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
            TrafficSim sim = Bind();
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

            TrafficNetwork network = Refresh(sim);
            float drive;
            if (fromLane == toLane)
            {
                // On the same lane the exact places decide between a few metres and a drive round the block.
                drive = Drive(fromLane, fromAlong, toLane, toAlong);
            }
            else if (!MayConnect(network, fromLane, toLane))
            {
                // Roads not joined to each other at all: no search (one would settle the whole of the start's roads, issue #441).
                drive = -1f;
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

        /// <summary>The sim now, with the locator and pathfinder bound to it (a loaded or rebuilt traffic is a new sim).</summary>
        TrafficSim Bind()
        {
            TrafficSim sim = m_Sim();
            if (sim != m_Bound)
            {
                m_Bound = sim;
                m_Locator = sim == null ? null : new LaneLocator(sim.Network);
                m_Commute = sim == null ? null : new Pathfinder(sim.Network) { Congestion = sim.CommuteCongestion };
                m_Cache.Clear();
            }

            return sim;
        }

        /// <summary>The day's expected congestion (issue #550) for the pathfinder; empties the cache when it or the network's state changed.</summary>
        TrafficNetwork Refresh(TrafficSim sim)
        {
            TrafficNetwork network = sim.Network;
            TakeSnapshot(sim.DailyCommuteCongestion);
            m_Commute.Congestion = m_Snapshot;
            var stamp = (m_SnapshotVersion, network.WaterRevision, network.SnowRevision, network.ControlRevision);
            if (stamp != m_Stamp || m_Cache.Count >= MaxCached)
            {
                m_Stamp = stamp;
                m_Cache.Clear();
            }

            return network;
        }

        /// <summary>Searches backwards from a place for many commutes at once (<see cref="CommuteSecondsTo"/>; for tests and profiling).</summary>
        public int ReachSearches { get; private set; }

        /// <summary>
        /// Many commutes to one place (issue #550, <see cref="ICommutesTo"/>): the
        /// drives from every home in one search backwards from the place's lane
        /// (<see cref="Pathfinder.ReachTo"/>, cut off at <paramref name="maxSeconds"/>),
        /// between the same 25 m stretches' middles as <see cref="DriveSeconds"/>, with
        /// the same walks at both ends; public transport as <see cref="CommuteSeconds"/>,
        /// one home at a time (cached by 200 m squares). The drives are the plain
        /// search's, so they may differ a little from <see cref="DriveSeconds"/>'s on a
        /// large network (whose long drives cross the route hierarchy's cells); they are
        /// not cached, so nothing depends on which question came first.
        /// </summary>
        public void CommuteSecondsTo(MapPoint to, IReadOnlyList<MapPoint> froms, int maxSeconds, int[] seconds)
        {
            TrafficSim sim = Bind();
            if (sim == null)
            {
                for (int i = 0; i < froms.Count; i++) seconds[i] = CommuteSeconds(froms[i], to);
                return;
            }

            LaneReach reach = null;
            int toLane = -1;
            float toAlong = 0f, toAway = 0f;
            bool located = m_Locator.TryNearest(new float2(to.X, to.Z), TravelMode.Car, AccessMetres, out toLane, out toAlong, out toAway);
            TrafficNetwork network = Refresh(sim);
            if (located)
            {
                ReachSearches++;
                reach = m_Commute.ReachTo(TravelMode.Car, AgentProfile.Car.MaxSpeed, toLane, Middle(network, toLane, (int)(toAlong / StretchMetres)), maxSeconds);
            }

            for (int i = 0; i < froms.Count; i++)
            {
                int drive = -1;
                if (reach != null && m_Locator.TryNearest(new float2(froms[i].X, froms[i].Z), TravelMode.Car, AccessMetres, out int fromLane, out float fromAlong, out float fromAway))
                {
                    if (fromLane == toLane)
                    {
                        drive = DriveSeconds(froms[i], to); // the exact places decide, as one by one
                    }
                    else if (MayConnect(network, fromLane, toLane))
                    {
                        float s = reach.SecondsFrom(fromLane, Middle(network, fromLane, (int)(fromAlong / StretchMetres)));
                        drive = float.IsPositiveInfinity(s) ? -1 : (int)math.ceil(s + (fromAway + toAway) / WalkSpeed);
                    }
                }

                seconds[i] = Best(drive, TransitSeconds?.Invoke(froms[i], to) ?? -1);
            }
        }

        float Drive(int fromLane, float fromAlong, int toLane, float toAlong)
        {
            Searches++;
            Route route = m_Commute.Find(TravelMode.Car, AgentProfile.Car.MaxSpeed, fromLane, fromAlong, toLane, toAlong);
            return route?.Seconds ?? -1f;
        }

        static float Middle(TrafficNetwork network, int lane, int stretch) =>
            math.min(network.Lanes[lane].Length, (stretch + 0.5f) * StretchMetres);

        // ---- The day's expected congestion (issue #550) ----

        /// <summary>
        /// The congestion commutes are routed at: the traffic's daily copy of the
        /// expected congestion (<see cref="TrafficSim.DailyCommuteCongestion"/>, taken
        /// once a day of the movement clock and saved), so the cached drives last a
        /// day; before the first copy, the expected congestion itself. The expected
        /// congestion moves at every fold, every five minutes; rounding it to steps
        /// was tried first and still changed some lane's step at about 200 of a
        /// day's 288 folds in a large city (CoreBenchmarks.ExpectedCongestionInStepsOverDaysOfTraffic).
        /// </summary>
        LaneCongestion m_Snapshot;
        uint m_SnapshotOf;
        uint m_SnapshotVersion;

        /// <summary>Times the congestion commutes route at changed (for tests and profiling).</summary>
        public uint SnapshotVersion => m_SnapshotVersion;

        void TakeSnapshot(LaneCongestion daily)
        {
            if (daily == m_Snapshot && daily.Revision == m_SnapshotOf)
            {
                return;
            }

            m_Snapshot = daily;
            m_SnapshotOf = daily.Revision;
            m_SnapshotVersion++;
        }

        // ---- Roads joined to each other (issue #441) ----

        /// <summary>
        /// Each lane's group of lanes joined by turns, lane changes or a road in
        /// common: a drive between two groups has no route, so it is not
        /// searched. Generous on purpose (a road's lanes are one group whatever
        /// its markings, closed or flooded lanes still join), so two lanes in one
        /// group may still have no route; then the search finds that out.
        /// Worked out again when the network gains lanes or turns or a junction
        /// control changes.
        /// </summary>
        int[] m_Group;
        TrafficNetwork m_GroupNetwork;
        (int lanes, int turns, uint control) m_GroupOf;

        /// <summary>Drives answered without a search because their ends are not joined (for tests and profiling).</summary>
        public int Unjoined { get; private set; }

        bool MayConnect(TrafficNetwork network, int fromLane, int toLane)
        {
            var of = (network.Lanes.Count, network.Turns.Count, network.ControlRevision);
            if (m_Group == null || network != m_GroupNetwork || of != m_GroupOf)
            {
                m_GroupNetwork = network;
                m_GroupOf = of;
                m_Group = Groups(network);
            }

            if ((uint)fromLane >= (uint)m_Group.Length || (uint)toLane >= (uint)m_Group.Length || m_Group[fromLane] == m_Group[toLane])
            {
                return true;
            }

            Unjoined++;
            return false;
        }

        static int[] Groups(TrafficNetwork network)
        {
            int n = network.Lanes.Count;
            var parent = new int[n];
            for (int i = 0; i < n; i++)
            {
                parent[i] = i;
            }

            int Find(int x)
            {
                while (parent[x] != x)
                {
                    parent[x] = parent[parent[x]];
                    x = parent[x];
                }

                return x;
            }

            void Join(int a, int b)
            {
                if ((uint)a >= (uint)n || (uint)b >= (uint)n)
                {
                    return;
                }

                a = Find(a);
                b = Find(b);
                if (a != b)
                {
                    parent[math.max(a, b)] = math.min(a, b);
                }
            }

            var firstOfRoad = new Dictionary<long, int>();
            for (int i = 0; i < n; i++)
            {
                var lane = network.Lanes[i];
                Join(i, lane.LeftLane);
                Join(i, lane.RightLane);
                Join(i, lane.PocketOf);
                if (lane.RoadId >= 0)
                {
                    if (firstOfRoad.TryGetValue(lane.RoadId, out int first)) Join(i, first);
                    else firstOfRoad[lane.RoadId] = i;
                }
            }

            foreach (var turn in network.Turns)
            {
                Join(turn.FromLane, turn.ToLane);
            }

            var group = new int[n];
            for (int i = 0; i < n; i++)
            {
                group[i] = Find(i);
            }

            return group;
        }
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
    /// <see cref="RailIdBase"/>, so road links keep theirs. Ports' sea lanes
    /// and airports' air routes follow (#223, SeaAirConnections.cs).
    /// </summary>
    public sealed partial class RoadExternalConnections : IExternalConnections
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
                version = lines.TryGetSingleton(out OpenSkylines.Simulation.Transport.TransportNetworks transport) ? version * 31 + (int)transport.Version : version;

                // The ports and airports (#223).
                return Sites == null ? version : version * 31 + SitesVersion + 1;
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
            AddSeaAirLinks(min, max, into);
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
