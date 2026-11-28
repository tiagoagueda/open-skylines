using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// Freight trains (issue #207; docs/TRANSIT.md, "Freight trains"). The
    /// economy's rail shipments go by train on the track, between the railway
    /// where it leaves the map (a rail link, #211) and a freight yard in town,
    /// sharing the track, its blocks and single-track sections with the
    /// passenger trains. Each railway leaving the map that freight trains can
    /// run on gets a freight service of <see cref="TrainsPerService"/> trains,
    /// <see cref="TypeId"/>: an electric locomotive and <see cref="Wagons"/>
    /// container wagons (core.europe-vehicles), slower than passenger trains.
    /// Freight yards (#208, <see cref="FreightYard"/>) are where they load and
    /// unload; with none in reach, a main-line or commuter rail station serves. Goods wait at the yard or the
    /// map edge for the next train (<see cref="RailFreightBook"/>), are loaded
    /// and unloaded there in a time set by their weight
    /// (<see cref="HandlingSeconds"/>), and go between the yard and the firm by
    /// lorry. Whole-number bookkeeping in fixed orders, so runs replay the same.
    /// </summary>
    public static class RailFreight
    {
        /// <summary>The freight train's type id (not offered to passenger lines).</summary>
        public const string TypeId = "freight.container";

        /// <summary>Container wagons behind the locomotive, and what each carries (the container wagon's cargo_t).</summary>
        public const int Wagons = 16;
        public const long KgPerWagon = 60_000;

        /// <summary>Net load of a full train: 960 t.</summary>
        public const long TrainKg = Wagons * KgPerWagon;

        /// <summary>The models' lengths, metres (electric-locomotive, container-wagon).</summary>
        public const float LocoMetres = 19.04f;
        public const float WagonMetres = 19.71f;

        /// <summary>A loaded freight train's top speed, km/h: below the passenger trains it shares the track with.</summary>
        public const float MaxSpeedKmh = 100f;

        /// <summary>Freight trains on each railway's service.</summary>
        public const int TrainsPerService = 2;

        /// <summary>A train leaves each end at most this often, seconds, day and night.</summary>
        public const int HeadwaySeconds = 30 * 60;

        /// <summary>The far yard beyond the map, km: freight trains run out to it and back.</summary>
        public const int OutsideKm = 40;

        /// <summary>Freight services' line numbers start here; the player's lines are numbered far below.</summary>
        public const int LineNumberBase = 1 << 24;

        /// <summary>Whether a line number is a freight service's.</summary>
        public static bool IsFreightLine(int number) => number >= LineNumberBase;

        /// <summary>A freight service's line number for the railway end with this id: stable over saves and edits elsewhere.</summary>
        public static int LineNumberFor(long edgeId) => LineNumberBase + (int)((ulong)edgeId % (1UL << 23));

        /// <summary>Minutes to stop, uncouple the locomotive and do the paperwork, before any wagon is handled.</summary>
        public const int ShuntMinutes = 5;

        /// <summary>
        /// Seconds a wagon adds to the handling where the yard does not say
        /// (a rail station standing in for one): a container lifted off or on by
        /// one of several reach stackers working along the train at once. A
        /// freight yard sets its own (<see cref="FreightYard.SecondsPerWagon"/>, #208).
        /// </summary>
        public const int SecondsPerWagon = 30;

        /// <summary>Wagons a load of goods fills.</summary>
        public static int WagonsFor(long kg) => kg <= 0 ? 0 : (int)Math.Min(int.MaxValue, (kg + KgPerWagon - 1) / KgPerWagon);

        /// <summary>Seconds a train stands to load or unload <paramref name="kg"/>; nothing to handle takes none.</summary>
        public static int HandlingSeconds(long kg) => HandlingSeconds(kg, SecondsPerWagon);

        /// <summary>The same at a yard worked at <paramref name="secondsPerWagon"/> (<see cref="FreightYard.SecondsPerWagon"/>).</summary>
        public static int HandlingSeconds(long kg, int secondsPerWagon) =>
            kg <= 0 ? 0 : ShuntMinutes * 60 + Math.Max(0, secondsPerWagon) * WagonsFor(kg);

        /// <summary>
        /// The order a freight service tries yards in (#208): nearest the railway
        /// end at <paramref name="end"/> first, by whole metres, then by key, so the
        /// same yards give the same services. Returns indices into <paramref name="yards"/>.
        /// </summary>
        public static List<int> NearestFirst(IReadOnlyList<(long key, MapPoint at)> yards, MapPoint end)
        {
            var order = new List<int>(yards.Count);
            for (int i = 0; i < yards.Count; i++) order.Add(i);
            long D(int i)
            {
                long dx = (long)yards[i].at.X - end.X, dz = (long)yards[i].at.Z - end.Z;
                return dx * dx + dz * dz;
            }

            order.Sort((a, b) =>
            {
                long da = D(a), db = D(b);
                return da != db ? da.CompareTo(db) : yards[a].key != yards[b].key ? yards[a].key.CompareTo(yards[b].key) : a.CompareTo(b);
            });
            return order;
        }

        /// <summary>The service's timetable: a train every <see cref="HeadwaySeconds"/>, all day, every day.</summary>
        public static Timetable Timetable()
        {
            var t = new Timetable();
            t.SetAllDays(new[] { new ServicePeriod(0, 24 * 60, HeadwaySeconds) });
            return t;
        }

        static TransitVehicleType s_Train;

        /// <summary>
        /// The freight train: an electric locomotive (with a diesel engine for
        /// track without wires, as bi-mode freight locomotives have) hauling
        /// <see cref="Wagons"/> container wagons; it runs on main-line and
        /// commuter track of the rules' gauge. Costs are the consist's, though
        /// the freight operator pays them, not the city.
        /// </summary>
        public static TransitVehicleType Train => s_Train ??= MakeTrain();

        static TransitVehicleType MakeTrain()
        {
            var spec = new VehicleSpec
            {
                Seats = 0, Standing = 0, Doors = 0, Crew = 1, AccelerationMs2 = 0.3,
                PriceEuros = 4_500_000 + Wagons * 130_000.0, LifeYears = 35,
                MaintenanceEurosPerKm = 1.5 + Wagons * 0.06, MaintenanceEurosPerYear = 60_000 + Wagons * 3_000.0,
                Primary = EnergySource.OverheadWire, PrimaryPerKm = 15,
                Secondary = EnergySource.Diesel, Powertrain = PowertrainKind.DualMode,
                MaxGradientPercent = 2.5,
            };
            TransitVehicleType t = TransitVehicleCatalog.FromSpec(TypeId, Translations.Mark("Container freight train"), TransitMode.Freight, "electric-locomotive", spec);
            t.Cars = Wagons + 1;
            t.EndCars = 1;
            t.MiddleAssetId = TransitVehicleCatalog.VehiclesPack + "/container-wagon";
            t.LengthMetres = LocoMetres + Wagons * WagonMetres;
            t.MaxSpeedKmh = MaxSpeedKmh;
            t.GaugeMm = 0; // The rules' gauge for main lines.
            return t;
        }
    }

    /// <summary>
    /// A freight yard as the freight trains know it (issue #208; docs/TRANSIT.md,
    /// "Freight yards"): built from a placed yard's type
    /// (<see cref="Transport.TransportFacilityType.IsFreightYard"/>). Its sidings
    /// hold <see cref="TrainsHeld"/> whole trains off the running line; a train
    /// that finds them full, or a yard too short for it, stands on the line
    /// while it is worked, as at a station. Wagons are handled at its own rate,
    /// lorries at its gates on the road side.
    /// </summary>
    public struct FreightYard
    {
        /// <summary>Whole freight trains its sidings hold at once.</summary>
        public int TrainsHeld;

        /// <summary>Seconds each wagon adds to loading or unloading a train there.</summary>
        public int SecondsPerWagon;

        /// <summary>Lorries loaded or unloaded at once at its gates.</summary>
        public int LorryGates;

        /// <summary>Where lorries go in and out: the middle of its road side, rounded to the metre.</summary>
        public MapPoint Gate;

        /// <summary>
        /// Trains of <paramref name="trainMetres"/> that <paramref name="sidings"/>
        /// roads of <paramref name="sidingMetres"/> hold: the train is split
        /// over the roads, so their total length counts, less 10 m a road for
        /// the buffer stop and clearance at the points.
        /// </summary>
        public static int Hold(int sidings, float sidingMetres, float trainMetres)
        {
            if (sidings <= 0 || trainMetres <= 0f) return 0;
            double usable = sidings * Math.Max(0.0, sidingMetres - ClearanceMetres);
            return (int)Math.Floor(usable / trainMetres);
        }

        /// <summary>Metres of each siding a train cannot use: the buffer stop and the clearance at the points.</summary>
        public const float ClearanceMetres = 10f;

        /// <summary>The freight yard a placed yard of <paramref name="type"/> is, its gate at <paramref name="gate"/>, for the freight train (<see cref="RailFreight.Train"/>).</summary>
        public static FreightYard Of(Transport.TransportFacilityType type, MapPoint gate) => new FreightYard
        {
            TrainsHeld = Hold(type.Sidings, type.SidingMetres, RailFreight.Train.LengthMetres),
            SecondsPerWagon = type.SecondsPerWagon > 0 ? type.SecondsPerWagon : RailFreight.SecondsPerWagon,
            LorryGates = Math.Max(1, type.LorryGates),
            Gate = gate,
        };
    }

    /// <summary>Goods going by freight train: all or part of one shipment.</summary>
    public struct Consignment
    {
        public long Shipment;
        public long MassKg;
        public CargoClass Cargo;

        /// <summary>The buying firm in town (an import), or -1 (an export, for a buyer beyond the map).</summary>
        public int ToFirm;

        /// <summary>The economy's rail link the goods come in or leave by.</summary>
        public int LinkId;

        /// <summary>Imports: the buyer, where a lorry takes them from the yard. The yard itself.</summary>
        public MapPoint To;
        public MapPoint Yard;

        /// <summary>The freight service and the stops (round keys) the goods get on and off at.</summary>
        public int Line;
        public long BoardKey;
        public long AlightKey;

        /// <summary>Movement-clock tick from which they may be loaded (a lorry still unloading them at the yard).</summary>
        public ulong ReadyTick;

        /// <summary>Order they were handed in, first loaded first.</summary>
        public long Sequence;

        public bool IsImport => ToFirm >= 0;
    }

    /// <summary>A freight service as the book knows it: its yard and its railway end at the map edge.</summary>
    public struct FreightRoute
    {
        public int Line;
        public long YardKey;
        public MapPoint Yard;
        public long EdgeKey;
        public MapPoint Edge;

        /// <summary>Its trains (run indices are below this).</summary>
        public int Trains;

        /// <summary>Lorries loaded or unloaded at once at the yard (its gates, #208); 0 at a rail station standing in for a yard (the rail link's docks).</summary>
        public int LorryGates;
    }

    /// <summary>Goods off a train: at <see cref="Tick"/> they are unloaded; <see cref="Released"/> when their service went (they are handed on at once).</summary>
    public struct FreightUnloaded
    {
        public Consignment Goods;
        public ulong Tick;
        public bool Released;
    }

    /// <summary>What freight trains have done since the game started (saved).</summary>
    public sealed class RailFreightStats
    {
        /// <summary>Shipments sent by freight train, and goods handed to the trains.</summary>
        public int Shipments;
        public int Consigned;

        /// <summary>Calls at which a train loaded goods; kilograms unloaded off trains.</summary>
        public int Loadings;
        public long KgCarried;

        /// <summary>Goods split between two trains (one was full), and goods handed on when their service went.</summary>
        public int Splits;
        public int Released;
    }

    /// <summary>
    /// The goods waiting for freight trains and those aboard each train, by
    /// service (line number) and train (run index): handed in at a stop,
    /// loaded first come first served up to the train's
    /// <see cref="RailFreight.TrainKg"/> (the rest of a load waits for the
    /// next train), unloaded at the stop they are for. What comes off waits
    /// in <see cref="TakeUnloaded"/> for the carrier. Goods of a service that
    /// went (a road edit cut the railway, the yard closed) are released, never
    /// lost. Pure and deterministic; saved with the transit runs.
    /// </summary>
    public sealed class RailFreightBook
    {
        /// <summary>How near a freight service's railway end must be to a rail link, metres.</summary>
        public const int EdgeSnapMetres = 2;

        readonly List<FreightRoute> m_Routes = new List<FreightRoute>();
        readonly List<Consignment> m_Waiting = new List<Consignment>();
        readonly SortedDictionary<(int line, int run), List<Consignment>> m_Aboard = new SortedDictionary<(int, int), List<Consignment>>();
        readonly List<FreightUnloaded> m_Unloaded = new List<FreightUnloaded>();
        readonly List<long> m_Splits = new List<long>();
        readonly SortedDictionary<int, Consignment> m_Lorries = new SortedDictionary<int, Consignment>();
        long m_Sequence;

        public RailFreightStats Stats { get; } = new RailFreightStats();

        /// <summary>The freight services, by line number.</summary>
        public IReadOnlyList<FreightRoute> Routes => m_Routes;

        /// <summary>Goods waiting for a train, in the order they were handed in.</summary>
        public IReadOnlyList<Consignment> Waiting => m_Waiting;

        /// <summary>
        /// The freight services now (after the lines were built). Goods of a
        /// service no longer there, waiting at a stop it no longer has, or aboard
        /// a train beyond its trains, are released.
        /// </summary>
        public void SetRoutes(IEnumerable<FreightRoute> routes)
        {
            m_Routes.Clear();
            if (routes != null) m_Routes.AddRange(routes);
            m_Routes.Sort((a, b) => a.Line.CompareTo(b.Line));
            Reconcile();
        }

        /// <summary>The service whose railway end is at a rail link's position (nearest, then the lower line), or false.</summary>
        public bool TryRoute(MapPoint link, out FreightRoute route)
        {
            route = default;
            bool found = false;
            long best = 0;
            foreach (FreightRoute r in m_Routes)
            {
                long dx = (long)r.Edge.X - link.X, dz = (long)r.Edge.Z - link.Z;
                long d = dx * dx + dz * dz;
                if (d > (long)EdgeSnapMetres * EdgeSnapMetres) continue;
                if (!found || d < best)
                {
                    found = true;
                    best = d;
                    route = r;
                }
            }

            return found;
        }

        bool TryLine(int line, out FreightRoute route)
        {
            foreach (FreightRoute r in m_Routes)
            {
                if (r.Line == line)
                {
                    route = r;
                    return true;
                }
            }

            route = default;
            return false;
        }

        static bool Serves(FreightRoute r, long key) => key == r.YardKey || key == r.EdgeKey;

        /// <summary>The lorry gates of the freight yard whose gate is at <paramref name="yard"/> (the most any service there has), or 0 when no yard is there.</summary>
        public int LorryGatesAt(MapPoint yard)
        {
            int gates = 0;
            foreach (FreightRoute r in m_Routes)
            {
                if (r.Yard.X == yard.X && r.Yard.Z == yard.Z) gates = Math.Max(gates, r.LorryGates);
            }

            return gates;
        }

        /// <summary>Hands goods in at their <see cref="Consignment.BoardKey"/>, behind everything already waiting.</summary>
        public void Consign(Consignment goods)
        {
            goods.Sequence = m_Sequence++;
            m_Waiting.Add(goods);
            Stats.Consigned++;
        }

        /// <summary>A lorry (traffic agent) taking goods to the yard for a train: they are handed in when it has unloaded (<see cref="TakeLorry"/>).</summary>
        public void AddLorry(int agent, Consignment goods) => m_Lorries[agent] = goods;

        /// <summary>The goods a lorry carries to the yard, forgotten; false when it carries none for a train.</summary>
        public bool TakeLorry(int agent, out Consignment goods)
        {
            if (m_Lorries.TryGetValue(agent, out goods))
            {
                m_Lorries.Remove(agent);
                return true;
            }

            return false;
        }

        /// <summary>Lorries on their way to a yard, by agent (read only).</summary>
        public IEnumerable<int> LorryAgents => m_Lorries.Keys;

        /// <summary>Forgets lorries the traffic no longer has (a loaded game whose vehicles were not put back): their goods were delivered as the carrier lost them.</summary>
        public void KeepLorries(Func<int, bool> alive)
        {
            var gone = new List<int>();
            foreach (int agent in m_Lorries.Keys)
            {
                if (!alive(agent)) gone.Add(agent);
            }

            foreach (int agent in gone) m_Lorries.Remove(agent);
        }

        /// <summary>Kilograms aboard a train.</summary>
        public long AboardKg(int line, int run)
        {
            if (!m_Aboard.TryGetValue((line, run), out List<Consignment> list)) return 0;
            long kg = 0;
            foreach (Consignment c in list) kg += c.MassKg;
            return kg;
        }

        /// <summary>Kilograms aboard a train that get off at a stop.</summary>
        public long KgToUnload(int line, int run, long stopKey)
        {
            if (!m_Aboard.TryGetValue((line, run), out List<Consignment> list)) return 0;
            long kg = 0;
            foreach (Consignment c in list)
            {
                if (c.AlightKey == stopKey) kg += c.MassKg;
            }

            return kg;
        }

        /// <summary>Kilograms waiting for a service (at either end).</summary>
        public long WaitingKg(int line)
        {
            long kg = 0;
            foreach (Consignment c in m_Waiting)
            {
                if (c.Line == line) kg += c.MassKg;
            }

            return kg;
        }

        /// <summary>Takes off a train the goods for a stop; they are unloaded at <paramref name="doneTick"/>. Returns their kilograms.</summary>
        public long Unload(int line, int run, long stopKey, ulong doneTick)
        {
            if (!m_Aboard.TryGetValue((line, run), out List<Consignment> list)) return 0;
            long kg = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].AlightKey != stopKey) continue;
                kg += list[i].MassKg;
                m_Unloaded.Add(new FreightUnloaded { Goods = list[i], Tick = doneTick });
                list.RemoveAt(i--);
            }

            if (list.Count == 0) m_Aboard.Remove((line, run));
            Stats.KgCarried += kg;
            return kg;
        }

        /// <summary>
        /// Loads a train at a stop with the goods waiting there for its service
        /// and ready by <paramref name="now"/>, first handed in first, up to
        /// <paramref name="capacityKg"/> aboard. Goods that do not all fit are
        /// split: what fits goes, the rest keeps its place for the next train.
        /// Returns the kilograms loaded.
        /// </summary>
        public long Load(int line, int run, long stopKey, ulong now, long capacityKg)
        {
            long room = capacityKg - AboardKg(line, run);
            long kg = 0;
            List<Consignment> aboard = null;
            for (int i = 0; i < m_Waiting.Count && room > 0; i++)
            {
                Consignment c = m_Waiting[i];
                if (c.Line != line || c.BoardKey != stopKey || c.ReadyTick > now) continue;
                if (aboard == null && !m_Aboard.TryGetValue((line, run), out aboard))
                {
                    aboard = new List<Consignment>();
                    m_Aboard[(line, run)] = aboard;
                }

                if (c.MassKg <= room)
                {
                    aboard.Add(c);
                    room -= c.MassKg;
                    kg += c.MassKg;
                    m_Waiting.RemoveAt(i--);
                    continue;
                }

                // Part of it fills the train; the rest waits, first in line for the next one.
                Consignment part = c;
                part.MassKg = room;
                c.MassKg -= room;
                m_Waiting[i] = c;
                aboard.Add(part);
                kg += room;
                room = 0;
                m_Splits.Add(c.Shipment);
                Stats.Splits++;
            }

            if (kg > 0) Stats.Loadings++;
            return kg;
        }

        /// <summary>
        /// Adds what came off trains (and was released) since the last call, in
        /// that order, and the shipments split since (one entry a split: one
        /// more part of that shipment to arrive). Forgets them.
        /// </summary>
        public void TakeUnloaded(List<FreightUnloaded> into, List<long> splits)
        {
            into.AddRange(m_Unloaded);
            m_Unloaded.Clear();
            splits?.AddRange(m_Splits);
            m_Splits.Clear();
        }

        /// <summary>Releases goods the services no longer carry (see <see cref="SetRoutes"/>).</summary>
        void Reconcile()
        {
            for (int i = 0; i < m_Waiting.Count; i++)
            {
                Consignment c = m_Waiting[i];
                if (TryLine(c.Line, out FreightRoute r) && Serves(r, c.BoardKey) && Serves(r, c.AlightKey)) continue;
                Release(c);
                m_Waiting.RemoveAt(i--);
            }

            var gone = new List<(int line, int run)>();
            foreach (KeyValuePair<(int line, int run), List<Consignment>> kv in m_Aboard)
            {
                bool keep = TryLine(kv.Key.line, out FreightRoute r) && kv.Key.run < r.Trains;
                List<Consignment> list = kv.Value;
                for (int i = 0; i < list.Count; i++)
                {
                    if (keep && Serves(r, list[i].AlightKey)) continue;
                    Release(list[i]);
                    list.RemoveAt(i--);
                }

                if (list.Count == 0) gone.Add(kv.Key);
            }

            foreach ((int line, int run) k in gone) m_Aboard.Remove(k);
        }

        void Release(Consignment c)
        {
            m_Unloaded.Add(new FreightUnloaded { Goods = c, Tick = 0, Released = true });
            Stats.Released++;
        }

        /// <summary>Everything gone (a new game).</summary>
        public void Clear()
        {
            m_Routes.Clear();
            ClearState();
        }

        void ClearState()
        {
            m_Waiting.Clear();
            m_Aboard.Clear();
            m_Unloaded.Clear();
            m_Splits.Clear();
            m_Lorries.Clear();
            m_Sequence = 0;
            Stats.Shipments = Stats.Consigned = Stats.Loadings = Stats.Splits = Stats.Released = 0;
            Stats.KgCarried = 0;
        }

        // ------------------------------------------------------------ saved games

        /// <summary>Writes the goods waiting, aboard, unloaded and on lorries to the yards, and the totals, in a fixed order. The services are not saved: they come from the lines.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(m_Sequence);
            w.Write(Stats.Shipments);
            w.Write(Stats.Consigned);
            w.Write(Stats.Loadings);
            w.Write(Stats.KgCarried);
            w.Write(Stats.Splits);
            w.Write(Stats.Released);

            w.Write(m_Waiting.Count);
            foreach (Consignment c in m_Waiting) WriteGoods(w, c);

            w.Write(m_Aboard.Count);
            foreach (KeyValuePair<(int line, int run), List<Consignment>> kv in m_Aboard)
            {
                w.Write(kv.Key.line);
                w.Write(kv.Key.run);
                w.Write(kv.Value.Count);
                foreach (Consignment c in kv.Value) WriteGoods(w, c);
            }

            w.Write(m_Unloaded.Count);
            foreach (FreightUnloaded u in m_Unloaded)
            {
                WriteGoods(w, u.Goods);
                w.Write(u.Tick);
                w.Write(u.Released);
            }

            w.Write(m_Splits.Count);
            foreach (long s in m_Splits) w.Write(s);

            w.Write(m_Lorries.Count);
            foreach (KeyValuePair<int, Consignment> kv in m_Lorries)
            {
                w.Write(kv.Key);
                WriteGoods(w, kv.Value);
            }
        }

        /// <summary>Reads what <see cref="Write"/> wrote, in place of what there was; goods the services built so far no longer carry are released.</summary>
        public void Read(BinaryReader r)
        {
            ClearState();
            m_Sequence = r.ReadInt64();
            Stats.Shipments = r.ReadInt32();
            Stats.Consigned = r.ReadInt32();
            Stats.Loadings = r.ReadInt32();
            Stats.KgCarried = r.ReadInt64();
            Stats.Splits = r.ReadInt32();
            Stats.Released = r.ReadInt32();

            int waiting = r.ReadInt32();
            for (int i = 0; i < waiting; i++) m_Waiting.Add(ReadGoods(r));

            int trains = r.ReadInt32();
            for (int i = 0; i < trains; i++)
            {
                int line = r.ReadInt32();
                int run = r.ReadInt32();
                int count = global::OpenSkylines.Core.Saving.BoundedRead.Count(r, 1, what: "a train's goods");
                var list = new List<Consignment>(count);
                for (int k = 0; k < count; k++) list.Add(ReadGoods(r));
                if (count > 0) m_Aboard[(line, run)] = list;
            }

            int unloaded = r.ReadInt32();
            for (int i = 0; i < unloaded; i++)
            {
                Consignment c = ReadGoods(r);
                ulong tick = r.ReadUInt64();
                m_Unloaded.Add(new FreightUnloaded { Goods = c, Tick = tick, Released = r.ReadBoolean() });
            }

            int splits = r.ReadInt32();
            for (int i = 0; i < splits; i++) m_Splits.Add(r.ReadInt64());

            int lorries = r.ReadInt32();
            for (int i = 0; i < lorries; i++)
            {
                int agent = r.ReadInt32();
                m_Lorries[agent] = ReadGoods(r);
            }

            Reconcile();
        }

        static void WriteGoods(BinaryWriter w, in Consignment c)
        {
            w.Write(c.Shipment);
            w.Write(c.MassKg);
            w.Write((byte)c.Cargo);
            w.Write(c.ToFirm);
            w.Write(c.LinkId);
            w.Write(c.To.X);
            w.Write(c.To.Z);
            w.Write(c.Yard.X);
            w.Write(c.Yard.Z);
            w.Write(c.Line);
            w.Write(c.BoardKey);
            w.Write(c.AlightKey);
            w.Write(c.ReadyTick);
            w.Write(c.Sequence);
        }

        static Consignment ReadGoods(BinaryReader r)
        {
            var c = new Consignment
            {
                Shipment = r.ReadInt64(),
                MassKg = r.ReadInt64(),
                Cargo = (CargoClass)r.ReadByte(),
                ToFirm = r.ReadInt32(),
                LinkId = r.ReadInt32(),
            };
            int tx = r.ReadInt32();
            c.To = new MapPoint(tx, r.ReadInt32());
            int yx = r.ReadInt32();
            c.Yard = new MapPoint(yx, r.ReadInt32());
            c.Line = r.ReadInt32();
            c.BoardKey = r.ReadInt64();
            c.AlightKey = r.ReadInt64();
            c.ReadyTick = r.ReadUInt64();
            c.Sequence = r.ReadInt64();
            return c;
        }
    }
}
