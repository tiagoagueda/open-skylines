using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// Cargo ships (issue #216; docs/TRANSIT.md, "Cargo ships"). The economy's
    /// sea shipments go by container feeder ship between the map's sea link and
    /// a cargo port in town, as rail shipments go by freight train: each sea
    /// link gets a sea freight service (<see cref="SeaService"/>) to the nearest
    /// cargo port deep enough for the ship (<see cref="DraughtMetres"/>), run by
    /// a few ships (<see cref="ShipsFor"/>) of the container-feeder model
    /// (core.europe-vehicles). Ships sail in from the far port beyond the map,
    /// queue at anchor for a free berth, are worked there by the port's cranes
    /// in a time set by the containers moved (<see cref="BerthSeconds"/>), and
    /// sail out again. The goods themselves are kept in the same book as the
    /// freight trains' (<see cref="RailFreightBook"/>, one for the ships):
    /// handed in at the sea link (imports) or at the port's gate (exports, by
    /// lorry from the seller), loaded first come first served up to
    /// <see cref="ShipKg"/>, split when a ship is full, released when their
    /// service goes. Whole-number bookkeeping in fixed orders, so runs replay the same.
    /// </summary>
    public static class SeaFreight
    {
        /// <summary>The ship's model.</summary>
        public const string AssetId = TransitVehicleCatalog.VehiclesPack + "/container-feeder";

        /// <summary>What a ship carries (the model's cargo_t), and the containers that makes: 1 000 TEU of 12 t on average.</summary>
        public const long ShipKg = 12_000_000;
        public const long KgPerTeu = 12_000;

        /// <summary>The ship's length (the model's depth_m), metres.</summary>
        public const float LengthMetres = 140f;

        /// <summary>
        /// A loaded feeder's draught, and the water it needs under its keel, metres:
        /// a port shallower than the two together cannot take it (<see cref="CargoPort.Takes"/>).
        /// Boats on the shipping lanes (#214) check the same draught, and their height, on their way.
        /// </summary>
        public const float DraughtMetres = 8.5f;
        public const float UnderKeelMetres = 1f;

        /// <summary>Service speed, metres an hour (14 knots, below the model's 33 km/h top speed).</summary>
        public const int SpeedMetresPerHour = 26_000;

        /// <summary>The far port beyond the map, km: ships sail out to it and back, and lie there <see cref="FarPortHours"/>.</summary>
        public const int OutsideKm = 300;
        public const int FarPortHours = 12;

        /// <summary>The voyage inside the map when the sea link is at the port itself (it says nothing of where the lane leaves the map), metres.</summary>
        public const int InMapMetres = 5_000;

        /// <summary>A sea link this near a port is at it, metres.</summary>
        public const int AtPortMetres = 100;

        /// <summary>A straight line over water is this much shorter than the way ships go, thousandths.</summary>
        public const int DetourMilli = 1300;

        /// <summary>Minutes to come alongside (pilot, tugs, mooring) and, again, to leave.</summary>
        public const int MooringMinutes = 30;

        /// <summary>Where a port does not say: seconds a crane takes per container (40 moves an hour), cranes at each berth, lorry gates.</summary>
        public const int SecondsPerMove = 90;
        public const int CranesPerBerth = 2;
        public const int LorryGates = 6;

        /// <summary>Ships a service runs for each of its port's cargo berths, and at most.</summary>
        public const int ShipsPerBerth = 2;
        public const int MaxShips = 8;

        /// <summary>Sea services' line numbers start here, above the freight trains' (<see cref="RailFreight.LineNumberBase"/>).</summary>
        public const int LineNumberBase = 1 << 25;

        /// <summary>Whether a line number is a sea service's.</summary>
        public static bool IsSeaLine(int number) => number >= LineNumberBase;

        /// <summary>The service's line number for a sea link: stable over saves and edits elsewhere.</summary>
        public static int LineNumberFor(int linkId) => LineNumberBase + (int)((uint)linkId % (1u << 23));

        /// <summary>The book's key for a service's sea link (the stop the ships take goods on and off at, off the port).</summary>
        public static long LinkKeyFor(int line) => -(1L << 41) - line;

        /// <summary>Containers a load fills.</summary>
        public static int MovesFor(long kg) => kg <= 0 ? 0 : (int)Math.Min(int.MaxValue, (kg + KgPerTeu - 1) / KgPerTeu);

        /// <summary>Seconds the cranes at a berth take to lift <paramref name="kg"/> off or on; nothing to handle takes none.</summary>
        public static int HandlingSeconds(long kg, int cranes, int secondsPerMove)
        {
            int moves = MovesFor(kg);
            if (moves == 0) return 0;
            int c = Math.Max(1, cranes);
            long rounds = (moves + c - 1) / c;
            return (int)Math.Min(int.MaxValue, rounds * Math.Max(1, secondsPerMove));
        }

        /// <summary>Seconds a ship lies at the berth of <paramref name="port"/>: coming alongside, unloading, loading, leaving.</summary>
        public static int BerthSeconds(long offKg, long onKg, CargoPort port) =>
            2 * MooringMinutes * 60 + HandlingSeconds(offKg, port.CranesPerBerth, port.SecondsPerMove) + HandlingSeconds(onKg, port.CranesPerBerth, port.SecondsPerMove);

        /// <summary>Seconds to sail <paramref name="metres"/> at service speed (at least a minute).</summary>
        public static int VoyageSeconds(long metres) =>
            (int)Math.Max(60, Math.Min(int.MaxValue, (Math.Max(0, metres) * 3600 + SpeedMetresPerHour - 1) / SpeedMetresPerHour));

        /// <summary>Seconds from leaving the map to coming back: out to the far port, lying there, and in again.</summary>
        public static int AwaySeconds => VoyageSeconds(2L * OutsideKm * 1000) + FarPortHours * 3600;

        /// <summary>Metres ships sail between two places over water: the straight line with <see cref="DetourMilli"/>, at least <see cref="AtPortMetres"/>.</summary>
        public static long LaneMetres(MapPoint from, MapPoint to) => Math.Max(AtPortMetres, from.DistanceTo(to) * DetourMilli / 1000);

        /// <summary>Ships a service to a port with <paramref name="berths"/> cargo berths runs.</summary>
        public static int ShipsFor(int berths) => Math.Max(1, Math.Min(MaxShips, Math.Max(1, berths) * ShipsPerBerth));

        /// <summary>
        /// The sea services for these sea links and cargo ports: each sea link
        /// (by id; those that carry no freight, below 0 capacity, are passed over)
        /// to the nearest port that takes the ship (by whole metres, then key).
        /// The voyage inside the map is <paramref name="inMapMetres"/> for the
        /// link and its port when that gives more than 0 (where the sea lane
        /// leaves the map, #223, or the shipping lanes' length, #214), else the
        /// straight line from the link to the quay with <see cref="DetourMilli"/>,
        /// or <see cref="InMapMetres"/> when the link is at the port. Links of
        /// other modes are ignored.
        /// </summary>
        public static List<SeaService> Services(IReadOnlyList<CargoPort> ports, IReadOnlyList<ExternalLinkView> links, Func<ExternalLinkView, CargoPort, long> inMapMetres = null)
        {
            var services = new List<SeaService>();
            if (ports == null || links == null || ports.Count == 0) return services;

            var usable = new List<(long key, MapPoint at)>();
            var index = new List<int>();
            for (int i = 0; i < ports.Count; i++)
            {
                if (ports[i].Berths <= 0 || !ports[i].Takes(DraughtMetres)) continue;
                usable.Add((ports[i].Key, ports[i].Quay));
                index.Add(i);
            }

            if (usable.Count == 0) return services;

            var sorted = new List<ExternalLinkView>();
            foreach (ExternalLinkView l in links)
            {
                if (l.Mode == TransportMode.Sea && l.CapacityKgPerDay >= 0) sorted.Add(l);
            }

            sorted.Sort((a, b) => a.Id.CompareTo(b.Id));
            foreach (ExternalLinkView l in sorted)
            {
                List<int> order = RailFreight.NearestFirst(usable, l.Position);
                CargoPort port = ports[index[order[0]]];
                long straight = l.Position.DistanceTo(port.Quay);
                long given = inMapMetres?.Invoke(l, port) ?? 0;
                long metres = given > 0 ? given : straight <= AtPortMetres ? InMapMetres : LaneMetres(l.Position, port.Quay);
                services.Add(new SeaService
                {
                    Line = LineNumberFor(l.Id),
                    LinkId = l.Id,
                    Link = l.Position,
                    Port = port,
                    Ships = ShipsFor(port.Berths),
                    VoyageSeconds = VoyageSeconds(metres),
                });
            }

            services.Sort((a, b) => a.Line.CompareTo(b.Line));
            return services;
        }
    }

    /// <summary>
    /// A cargo port as the ships know it (issue #216): its quay, where ships
    /// berth; its gate, where lorries load and unload; its cargo berths and
    /// how each is worked; and the depth alongside. Ports (#213) report theirs;
    /// <see cref="Of(PortSite)"/> makes one from what the sea links know.
    /// </summary>
    public struct CargoPort
    {
        /// <summary>Its key in the freight book (from its quay, <see cref="KeyOf"/>), never below 0.</summary>
        public long Key;

        public MapPoint Quay;
        public MapPoint Gate;

        /// <summary>Ships worked at once.</summary>
        public int Berths;

        /// <summary>Ship-to-shore cranes at each berth, and the seconds each takes per container.</summary>
        public int CranesPerBerth;
        public int SecondsPerMove;

        /// <summary>Water depth alongside at low tide, metres; 0 when not surveyed (taken as deep enough).</summary>
        public float DepthMetres;

        /// <summary>Lorries loaded or unloaded at once at its gate.</summary>
        public int LorryGates;

        /// <summary>Whether a ship of <paramref name="draughtMetres"/> can come alongside.</summary>
        public bool Takes(float draughtMetres) => DepthMetres <= 0f || DepthMetres >= draughtMetres + SeaFreight.UnderKeelMetres;

        /// <summary>The key of a port with its quay there.</summary>
        public static long KeyOf(MapPoint quay) => ((long)(quay.X + (1 << 30)) << 31) | (uint)(quay.Z + (1 << 30));

        /// <summary>A port with its quay and gate at <paramref name="at"/> and <paramref name="berths"/> cargo berths, worked as ports are where they do not say.</summary>
        public static CargoPort At(MapPoint at, int berths) => new CargoPort
        {
            Key = KeyOf(at),
            Quay = at,
            Gate = at,
            Berths = berths,
            CranesPerBerth = SeaFreight.CranesPerBerth,
            SecondsPerMove = SeaFreight.SecondsPerMove,
            LorryGates = SeaFreight.LorryGates,
        };

        /// <summary>A port as the external connections report it (#223).</summary>
        public static CargoPort Of(PortSite site) => At(site.Position, site.CargoBerths);

        /// <summary>
        /// The ports behind the sea links when no port says more (#223: a sea
        /// link stands at its port's quay, its freight a day by cargo berths,
        /// <see cref="SeaLinkCapacity.KgPerCargoBerthPerDay"/>): one at each sea
        /// link that carries freight, by link id.
        /// </summary>
        public static List<CargoPort> FromLinks(IReadOnlyList<ExternalLinkView> links)
        {
            var ports = new List<CargoPort>();
            if (links == null) return ports;
            var sorted = new List<ExternalLinkView>();
            foreach (ExternalLinkView l in links)
            {
                if (l.Mode == TransportMode.Sea && l.CapacityKgPerDay >= 0) sorted.Add(l);
            }

            sorted.Sort((a, b) => a.Id.CompareTo(b.Id));
            foreach (ExternalLinkView l in sorted)
            {
                int berths = l.CapacityKgPerDay == 0 ? 1 : (int)Math.Max(1, Math.Min(64, l.CapacityKgPerDay / SeaLinkCapacity.KgPerCargoBerthPerDay));
                ports.Add(At(l.Position, berths));
            }

            return ports;
        }
    }

    /// <summary>A sea freight service: the ships between one sea link and its cargo port.</summary>
    public struct SeaService
    {
        public int Line;

        /// <summary>The economy's sea link, and where it is.</summary>
        public int LinkId;
        public MapPoint Link;

        public CargoPort Port;

        /// <summary>Its ships (ship indices are below this).</summary>
        public int Ships;

        /// <summary>Seconds from the sea link to the port's berths, and back.</summary>
        public int VoyageSeconds;

        /// <summary>The service as the freight book knows it: the port is its yard, the sea link its end.</summary>
        public FreightRoute Route => new FreightRoute
        {
            Line = Line,
            YardKey = Port.Key,
            Yard = Port.Gate,
            EdgeKey = SeaFreight.LinkKeyFor(Line),
            Edge = Link,
            Trains = Ships,
            LorryGates = Math.Max(1, Port.LorryGates),
        };

        public bool SameAs(in SeaService o) =>
            Line == o.Line && LinkId == o.LinkId && Link.Equals(o.Link) && Port.Key == o.Port.Key && Port.Gate.Equals(o.Port.Gate)
            && Port.Berths == o.Port.Berths && Port.CranesPerBerth == o.Port.CranesPerBerth && Port.SecondsPerMove == o.Port.SecondsPerMove
            && Port.DepthMetres == o.Port.DepthMetres && Port.LorryGates == o.Port.LorryGates && Ships == o.Ships && VoyageSeconds == o.VoyageSeconds;
    }

    /// <summary>Where a cargo ship is in its round. Part of the save format.</summary>
    public enum ShipPhase : byte
    {
        /// <summary>Beyond the map: out to the far port, lying there, and back.</summary>
        Away,
        /// <summary>From the sea link to the port.</summary>
        Inbound,
        /// <summary>At anchor off the port, waiting for a free berth.</summary>
        AtAnchor,
        /// <summary>Alongside a berth, being worked.</summary>
        Berthed,
        /// <summary>From the port to the sea link.</summary>
        Outbound,
    }

    /// <summary>A cargo ship of a sea service: what it is doing since <see cref="SinceTick"/> until <see cref="UntilTick"/> (movement-clock ticks).</summary>
    public struct CargoShip
    {
        public int Line;
        public int Index;
        public ShipPhase Phase;
        public ulong SinceTick;

        /// <summary>When its phase ends; <see cref="ulong.MaxValue"/> at anchor, till a berth frees.</summary>
        public ulong UntilTick;

        /// <summary>How far through its voyage, 0 to 1 (inbound and outbound; for the boats on the water, #214).</summary>
        public float Progress(ulong now) => UntilTick == ulong.MaxValue || UntilTick <= SinceTick ? 0f
            : now <= SinceTick ? 0f : now >= UntilTick ? 1f : (float)((now - SinceTick) / (double)(UntilTick - SinceTick));
    }

    /// <summary>What cargo ships have done since the game started (saved).</summary>
    public sealed class SeaFreightStats
    {
        /// <summary>Calls at a port's berths, and kilograms lifted off and on there.</summary>
        public int PortCalls;
        public long KgOff;
        public long KgOn;

        /// <summary>Ships that had to wait at anchor for a berth, and their seconds waiting, all together.</summary>
        public int AnchorWaits;
        public long AnchorSeconds;

        /// <summary>Voyages out of the map.</summary>
        public int Voyages;
    }

    /// <summary>
    /// The cargo ships of the sea services and the goods they carry (issue
    /// #216): <see cref="SetServices"/> says which services run,
    /// <see cref="Advance"/> moves the ships on to a tick, event by event in
    /// tick order (then line, then ship), so the same calls give the same
    /// rounds. At the sea link a ship coming in takes the imports waiting there
    /// and one going out leaves the exports (they are off the map); at the port
    /// it waits at anchor while every berth is taken (first come first served),
    /// then unloads, loads what is waiting and ready, and stands for the
    /// cranes' time (<see cref="SeaFreight.BerthSeconds"/>), taking goods
    /// handed in meanwhile as far as it has room when it leaves. Pure and
    /// deterministic; saved by the carrier (freight.sea).
    /// </summary>
    public sealed class SeaFreightFleet
    {
        /// <summary>Layout of <see cref="Write"/>.</summary>
        public const byte SaveVersion = 1;

        readonly List<SeaService> m_Services = new List<SeaService>();
        readonly List<CargoShip> m_Ships = new List<CargoShip>();

        /// <summary>The goods waiting for, aboard and off the ships (<see cref="RailFreightBook"/>: services are its routes, ships its trains).</summary>
        public RailFreightBook Book { get; } = new RailFreightBook();

        public SeaFreightStats Stats { get; } = new SeaFreightStats();

        /// <summary>
        /// Called as a ship comes alongside, with its service and the
        /// kilograms it lifts off and on there, or null: the port's harbour
        /// dues are booked then (issue #570, <c>PortBudget.CargoCallDues</c>).
        /// Not saved: whoever sets it does so before each advance.
        /// </summary>
        public Action<SeaService, long, long> Called;

        public IReadOnlyList<SeaService> Services => m_Services;

        /// <summary>Every ship, by line then index.</summary>
        public IReadOnlyList<CargoShip> Ships => m_Ships;

        /// <summary>The service of a line.</summary>
        public bool TryService(int line, out SeaService service)
        {
            foreach (SeaService s in m_Services)
            {
                if (s.Line == line)
                {
                    service = s;
                    return true;
                }
            }

            service = default;
            return false;
        }

        /// <summary>
        /// The services now, from <paramref name="now"/>. A service unchanged
        /// keeps its ships where they are; a new or changed one starts its ships
        /// beyond the map, spread over the round so they come in one after
        /// another. Goods the services no longer carry are released. Returns
        /// whether anything changed.
        /// </summary>
        public bool SetServices(IEnumerable<SeaService> services, ulong now)
        {
            var next = new List<SeaService>();
            if (services != null) next.AddRange(services);
            next.Sort((a, b) => a.Line.CompareTo(b.Line));
            if (Same(next)) return false;

            var keep = new HashSet<int>();
            foreach (SeaService s in next)
            {
                if (TryService(s.Line, out SeaService old) && old.SameAs(s)) keep.Add(s.Line);
            }

            m_Ships.RemoveAll(ship => !keep.Contains(ship.Line));
            m_Services.Clear();
            m_Services.AddRange(next);
            ulong away = Ticks(SeaFreight.AwaySeconds);
            foreach (SeaService s in m_Services)
            {
                if (keep.Contains(s.Line)) continue;
                for (int k = 0; k < s.Ships; k++)
                {
                    m_Ships.Add(new CargoShip
                    {
                        Line = s.Line, Index = k, Phase = ShipPhase.Away, SinceTick = now,
                        UntilTick = now + 1 + away * (ulong)(2 * k + 1) / (ulong)(2 * s.Ships),
                    });
                }
            }

            SortShips();
            PublishRoutes();
            foreach (SeaService s in m_Services) FillBerths(s.Port.Key, now);
            return true;
        }

        bool Same(List<SeaService> next)
        {
            if (next.Count != m_Services.Count) return false;
            for (int i = 0; i < next.Count; i++)
            {
                if (!next[i].SameAs(m_Services[i])) return false;
            }

            return true;
        }

        void PublishRoutes()
        {
            var routes = new List<FreightRoute>(m_Services.Count);
            foreach (SeaService s in m_Services) routes.Add(s.Route);
            Book.SetRoutes(routes);
        }

        void SortShips() => m_Ships.Sort((a, b) => a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Index.CompareTo(b.Index));

        static ulong Ticks(long seconds) => (ulong)Math.Max(0, seconds) * SimConstants.TicksPerSecond;

        /// <summary>Ships alongside the berths of the port with <paramref name="portKey"/>.</summary>
        public int Berthed(long portKey) => Count(portKey, ShipPhase.Berthed);

        /// <summary>Ships at anchor off the port with <paramref name="portKey"/>.</summary>
        public int AtAnchor(long portKey) => Count(portKey, ShipPhase.AtAnchor);

        int Count(long portKey, ShipPhase phase)
        {
            int n = 0;
            foreach (CargoShip ship in m_Ships)
            {
                if (ship.Phase == phase && TryService(ship.Line, out SeaService s) && s.Port.Key == portKey) n++;
            }

            return n;
        }

        /// <summary>Moves every ship on through the events up to <paramref name="now"/>, earliest first.</summary>
        public void Advance(ulong now)
        {
            while (true)
            {
                int next = -1;
                for (int i = 0; i < m_Ships.Count; i++)
                {
                    CargoShip c = m_Ships[i];
                    if (c.UntilTick > now) continue;
                    if (next < 0 || c.UntilTick < m_Ships[next].UntilTick) next = i;
                }

                if (next < 0) return;
                Step(next);
            }
        }

        void Step(int i)
        {
            CargoShip ship = m_Ships[i];
            if (!TryService(ship.Line, out SeaService s))
            {
                m_Ships.RemoveAt(i);
                return;
            }

            ulong t = ship.UntilTick;
            long linkKey = SeaFreight.LinkKeyFor(s.Line);
            switch (ship.Phase)
            {
                case ShipPhase.Away:
                    // In at the sea link with the imports handed in there (loaded at the far port).
                    Book.Load(s.Line, ship.Index, linkKey, t, SeaFreight.ShipKg);
                    Set(i, ShipPhase.Inbound, t, t + Ticks(s.VoyageSeconds));
                    break;

                case ShipPhase.Inbound:
                    if (Berthed(s.Port.Key) < s.Port.Berths) StartBerth(i, s, t);
                    else
                    {
                        Stats.AnchorWaits++;
                        Set(i, ShipPhase.AtAnchor, t, ulong.MaxValue);
                    }

                    break;

                case ShipPhase.Berthed:
                    // Goods handed in while it was worked go too, as far as it has room.
                    Book.Load(s.Line, ship.Index, s.Port.Key, t, SeaFreight.ShipKg);
                    Set(i, ShipPhase.Outbound, t, t + Ticks(s.VoyageSeconds));
                    FillBerths(s.Port.Key, t);
                    break;

                case ShipPhase.Outbound:
                    // The exports leave the map.
                    Book.Unload(s.Line, ship.Index, linkKey, t);
                    Stats.Voyages++;
                    Set(i, ShipPhase.Away, t, t + Ticks(SeaFreight.AwaySeconds));
                    break;

                default:
                    // At anchor with no berth yet: nothing is due.
                    Set(i, ShipPhase.AtAnchor, ship.SinceTick, ulong.MaxValue);
                    break;
            }
        }

        void Set(int i, ShipPhase phase, ulong since, ulong until)
        {
            CargoShip ship = m_Ships[i];
            ship.Phase = phase;
            ship.SinceTick = since;
            ship.UntilTick = until;
            m_Ships[i] = ship;
        }

        /// <summary>Comes alongside at <paramref name="t"/>: unloads the goods for the port, loads those waiting and ready, and stands for the time it takes.</summary>
        void StartBerth(int i, SeaService s, ulong t)
        {
            CargoShip ship = m_Ships[i];
            long off = Book.KgToUnload(s.Line, ship.Index, s.Port.Key);
            ulong unloaded = t + Ticks(SeaFreight.MooringMinutes * 60 + SeaFreight.HandlingSeconds(off, s.Port.CranesPerBerth, s.Port.SecondsPerMove));
            Book.Unload(s.Line, ship.Index, s.Port.Key, unloaded);
            long on = Book.Load(s.Line, ship.Index, s.Port.Key, t, SeaFreight.ShipKg);
            Stats.PortCalls++;
            Stats.KgOff += off;
            Stats.KgOn += on;
            Called?.Invoke(s, off, on);
            Set(i, ShipPhase.Berthed, t, t + Ticks(SeaFreight.BerthSeconds(off, on, s.Port)));
        }

        /// <summary>Ships at anchor off a port take the berths free at <paramref name="t"/>, the longest waiting first (then line, then ship).</summary>
        void FillBerths(long portKey, ulong t)
        {
            while (true)
            {
                int berths = 0;
                foreach (SeaService s in m_Services)
                {
                    if (s.Port.Key == portKey) berths = Math.Max(berths, s.Port.Berths);
                }

                if (Berthed(portKey) >= berths) return;
                int next = -1;
                for (int i = 0; i < m_Ships.Count; i++)
                {
                    CargoShip c = m_Ships[i];
                    if (c.Phase != ShipPhase.AtAnchor || !TryService(c.Line, out SeaService s) || s.Port.Key != portKey) continue;
                    if (next < 0 || c.SinceTick < m_Ships[next].SinceTick) next = i;
                }

                if (next < 0) return;
                CargoShip waiting = m_Ships[next];
                Stats.AnchorSeconds += (long)((t - Math.Min(t, waiting.SinceTick)) / SimConstants.TicksPerSecond);
                TryService(waiting.Line, out SeaService service);
                StartBerth(next, service, t);
            }
        }

        /// <summary>Everything gone (a new game).</summary>
        public void Clear()
        {
            m_Services.Clear();
            m_Ships.Clear();
            Book.Clear();
            Stats.PortCalls = Stats.AnchorWaits = Stats.Voyages = 0;
            Stats.KgOff = Stats.KgOn = Stats.AnchorSeconds = 0;
        }

        // ------------------------------------------------------------ saved games

        /// <summary>Writes the services, the ships, the totals and the goods (<see cref="RailFreightBook.Write"/>), in a fixed order.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(SaveVersion);
            w.Write(Stats.PortCalls);
            w.Write(Stats.KgOff);
            w.Write(Stats.KgOn);
            w.Write(Stats.AnchorWaits);
            w.Write(Stats.AnchorSeconds);
            w.Write(Stats.Voyages);

            w.Write(m_Services.Count);
            foreach (SeaService s in m_Services)
            {
                w.Write(s.Line);
                w.Write(s.LinkId);
                w.Write(s.Link.X);
                w.Write(s.Link.Z);
                w.Write(s.Port.Key);
                w.Write(s.Port.Quay.X);
                w.Write(s.Port.Quay.Z);
                w.Write(s.Port.Gate.X);
                w.Write(s.Port.Gate.Z);
                w.Write(s.Port.Berths);
                w.Write(s.Port.CranesPerBerth);
                w.Write(s.Port.SecondsPerMove);
                w.Write(s.Port.DepthMetres);
                w.Write(s.Port.LorryGates);
                w.Write(s.Ships);
                w.Write(s.VoyageSeconds);
            }

            w.Write(m_Ships.Count);
            foreach (CargoShip c in m_Ships)
            {
                w.Write(c.Line);
                w.Write(c.Index);
                w.Write((byte)c.Phase);
                w.Write(c.SinceTick);
                w.Write(c.UntilTick);
            }

            Book.Write(w);
        }

        /// <summary>Reads what <see cref="Write"/> wrote, in place of what there was.</summary>
        public void Read(BinaryReader r)
        {
            Clear();
            byte version = r.ReadByte();
            if (version < 1 || version > SaveVersion) throw new InvalidDataException($"Sea freight layout {version} is newer than this game ({SaveVersion}).");
            Stats.PortCalls = r.ReadInt32();
            Stats.KgOff = r.ReadInt64();
            Stats.KgOn = r.ReadInt64();
            Stats.AnchorWaits = r.ReadInt32();
            Stats.AnchorSeconds = r.ReadInt64();
            Stats.Voyages = r.ReadInt32();

            int services = r.ReadInt32();
            for (int i = 0; i < services; i++)
            {
                var s = new SeaService { Line = r.ReadInt32(), LinkId = r.ReadInt32() };
                int lx = r.ReadInt32();
                s.Link = new MapPoint(lx, r.ReadInt32());
                var p = new CargoPort { Key = r.ReadInt64() };
                int qx = r.ReadInt32();
                p.Quay = new MapPoint(qx, r.ReadInt32());
                int gx = r.ReadInt32();
                p.Gate = new MapPoint(gx, r.ReadInt32());
                p.Berths = r.ReadInt32();
                p.CranesPerBerth = r.ReadInt32();
                p.SecondsPerMove = r.ReadInt32();
                p.DepthMetres = r.ReadSingle();
                p.LorryGates = r.ReadInt32();
                s.Port = p;
                s.Ships = r.ReadInt32();
                s.VoyageSeconds = r.ReadInt32();
                m_Services.Add(s);
            }

            int ships = r.ReadInt32();
            for (int i = 0; i < ships; i++)
            {
                m_Ships.Add(new CargoShip
                {
                    Line = r.ReadInt32(), Index = r.ReadInt32(), Phase = (ShipPhase)r.ReadByte(), SinceTick = r.ReadUInt64(), UntilTick = r.ReadUInt64(),
                });
            }

            SortShips();
            PublishRoutes();
            Book.Read(r);
        }
    }
}
