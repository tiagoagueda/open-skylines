using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Core.Transport
{
    /// <summary>What the tanker trade has done since the game started (saved).</summary>
    public sealed class TankerTradeStats
    {
        public long Shipments;
        public long Calls;
        public long LiquidKg;
        public long GasKg;

        /// <summary>Tonnes spilled into the water at the jetties, and fires at the berth (the disasters' hook).</summary>
        public double SpilledTonnes;
        public long Spills;
        public long Fires;

        /// <summary>Land legs that went by oil pipeline between the tank farm and the firm, not by tank lorry, and the kilograms (save version 2).</summary>
        public long PipedShipments;
        public long PipedKg;
    }

    /// <summary>One tanker's port call (issue #428): at which jetty line and where, which class, and when its shipload was booked (calendar ms), for drawing it at sea.</summary>
    public readonly struct TankerPortCall
    {
        public readonly int JettyId;
        public readonly float X, Z;
        public readonly string TypeId;
        public readonly long AtMs;

        public TankerPortCall(int jettyId, float x, float z, string typeId, long atMs)
        {
            JettyId = jettyId;
            X = x;
            Z = z;
            TypeId = typeId ?? string.Empty;
            AtMs = atMs;
        }
    }

    /// <summary>
    /// The economy's liquid and gas sea trade by tanker (issue #428; docs/TRANSIT.md
    /// "Tankers and their terminals"). A sea shipment of liquid or gas goes to the
    /// city's jetty that handles it (not to the container port): it is booked on the
    /// largest tanker class the jetty takes, and arrives after the voyage from the
    /// far port and its share of the pumping at the berth. Shipments fill tankers:
    /// each time a class's loads at a jetty add up to a full ship, that is a port
    /// call, and each call may spill (into the water at the jetty,
    /// <see cref="TankerSpills"/>) or burn, drawn from its key
    /// (<see cref="TankerTerminals.Spills"/>), so a replay spills the same.
    /// Whole-number bookkeeping by sorted keys; saved (<see cref="Write"/>).
    /// </summary>
    public sealed class TankerTrade
    {
        /// <summary>2: the land legs by pipeline (<see cref="TankerTradeStats.PipedKg"/>); 3: the last port calls (<see cref="Calls"/>).</summary>
        public const int SaveVersion = 3;

        /// <summary>Most jetty and class pairs a save may hold.</summary>
        public const int MaxSaved = 4_096;

        /// <summary>The most recent port calls kept (for the ships drawn at sea); older ones are forgotten.</summary>
        public const int MaxCalls = 64;

        readonly List<TankerPortCall> m_Calls = new List<TankerPortCall>();

        /// <summary>The most recent port calls, oldest first (at most <see cref="MaxCalls"/>).</summary>
        public IReadOnlyList<TankerPortCall> Calls => m_Calls;

        /// <summary>Seconds a tanker sails from the far port beyond the map to the jetty (300 km at 14 knots).</summary>
        public static double VoyageSeconds => 300_000.0 / (26_000.0 / 3600.0);

        readonly SortedDictionary<string, (long kg, long calls)> m_Filling = new SortedDictionary<string, (long, long)>(StringComparer.Ordinal);

        public TankerTradeStats Stats { get; private set; } = new TankerTradeStats();

        /// <summary>
        /// Books a shipment of <paramref name="kg"/> of <paramref name="cargo"/> on <paramref name="type"/>
        /// at the jetty line <paramref name="jettyId"/> (at <paramref name="x"/>, <paramref name="z"/>,
        /// pumping <paramref name="jettyTonnesPerHour"/>); returns the seconds until it is delivered.
        /// A call it completes is kept as made at <paramref name="nowMs"/> (calendar ms).
        /// </summary>
        public double Book(int jettyId, float x, float z, PortCargo cargo, long kg, TankerType type, double jettyTonnesPerHour, long nowMs = 0)
        {
            kg = Math.Max(0, kg);
            Stats.Shipments++;
            if (cargo == PortCargo.Gas) Stats.GasKg += kg;
            else Stats.LiquidKg += kg;
            string key = jettyId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" + type.Id;
            (long filled, long calls) = m_Filling.TryGetValue(key, out var f) ? f : (0L, 0L);
            filled += kg;
            long full = (long)Math.Max(1.0, type.CargoTonnes * 1000.0);
            while (filled >= full)
            {
                filled -= full;
                calls++;
                Stats.Calls++;
                m_Calls.Add(new TankerPortCall(jettyId, x, z, type.Id, nowMs));
                if (m_Calls.Count > MaxCalls) m_Calls.RemoveAt(0);
                ulong callKey = unchecked(((ulong)(uint)jettyId << 32) ^ (ulong)calls ^ ((ulong)StableHash(type.Id) << 16));
                if (TankerTerminals.Spills(type, callKey))
                {
                    Stats.Spills++;
                    Stats.SpilledTonnes += type.SpillTonnes;
                    TankerSpills.Add(x, z, type.SpillTonnes);
                }

                if (TankerTerminals.Fire(type, callKey))
                {
                    Stats.Fires++;
                    TankerSpills.AddFire(x, z);
                }
            }

            m_Filling[key] = (filled, calls);
            double tonnes = Math.Min(kg / 1000.0, type.CargoTonnes);
            return VoyageSeconds + TankerTerminals.BerthHours(type, tonnes, jettyTonnesPerHour) * 3600.0;
        }

        /// <summary>Counts a land leg of <paramref name="kg"/> that went by pipeline instead of tank lorry (<see cref="TankFarmPipelines"/>).</summary>
        public void Piped(long kg)
        {
            Stats.PipedShipments++;
            Stats.PipedKg += Math.Max(0, kg);
        }

        static uint StableHash(string s)
        {
            uint h = 2166136261;
            foreach (char c in s ?? string.Empty) h = (h ^ c) * 16777619;
            return h;
        }

        public void Clear()
        {
            m_Filling.Clear();
            m_Calls.Clear();
            Stats = new TankerTradeStats();
        }

        public void Write(BinaryWriter w)
        {
            w.Write(Stats.Shipments);
            w.Write(Stats.Calls);
            w.Write(Stats.LiquidKg);
            w.Write(Stats.GasKg);
            w.Write(Stats.SpilledTonnes);
            w.Write(Stats.Spills);
            w.Write(Stats.Fires);
            w.Write(m_Filling.Count);
            foreach (KeyValuePair<string, (long kg, long calls)> f in m_Filling)
            {
                w.Write(f.Key);
                w.Write(f.Value.kg);
                w.Write(f.Value.calls);
            }

            w.Write(Stats.PipedShipments);
            w.Write(Stats.PipedKg);
            w.Write(m_Calls.Count);
            foreach (TankerPortCall c in m_Calls)
            {
                w.Write(c.JettyId);
                w.Write(c.X);
                w.Write(c.Z);
                w.Write(c.TypeId);
                w.Write(c.AtMs);
            }
        }

        public void Read(BinaryReader r, int version = SaveVersion)
        {
            if (version < 1 || version > SaveVersion) throw new InvalidDataException($"Tanker trade format {version} is not supported.");
            Clear();
            Stats = new TankerTradeStats
            {
                Shipments = r.ReadInt64(), Calls = r.ReadInt64(), LiquidKg = r.ReadInt64(), GasKg = r.ReadInt64(),
                SpilledTonnes = r.ReadDouble(), Spills = r.ReadInt64(), Fires = r.ReadInt64(),
            };
            int n = r.ReadInt32();
            if (n < 0 || n > MaxSaved) throw new InvalidDataException($"Tanker trade: {n} entries is not a count a save holds.");
            for (int i = 0; i < n; i++)
            {
                string key = r.ReadString();
                m_Filling[key] = (r.ReadInt64(), r.ReadInt64());
            }

            // Version 1 had no pipelines to the tank farms: none went that way.
            if (version >= 2)
            {
                Stats.PipedShipments = r.ReadInt64();
                Stats.PipedKg = r.ReadInt64();
            }

            // Version 3: the last port calls (before, none are drawn until the next).
            if (version >= 3)
            {
                int calls = r.ReadInt32();
                if (calls < 0 || calls > MaxCalls) throw new InvalidDataException($"Tanker trade: {calls} port calls is not a count a save holds.");
                for (int i = 0; i < calls; i++)
                {
                    m_Calls.Add(new TankerPortCall(r.ReadInt32(), r.ReadSingle(), r.ReadSingle(), r.ReadString(), r.ReadInt64()));
                }
            }
        }

        /// <summary>Hours a tanker takes from the open sea to the jetty, or back out, on the map (the last <see cref="ApproachMetres"/> at 12 knots).</summary>
        public static double ApproachHours => ApproachMetres / (22_000.0);

        /// <summary>How far out to sea a tanker is first seen coming in to a jetty, metres.</summary>
        public const double ApproachMetres = 6_000;

        /// <summary>
        /// Where a port call's tanker is at <paramref name="nowMs"/> (issue #428, for drawing it):
        /// coming in over <see cref="ApproachHours"/> before its booking, alongside while it
        /// pumps (<paramref name="berthHours"/>), then going out again. <paramref name="along"/> is
        /// metres from the jetty out to sea (0 alongside); false while it is not on the map.
        /// </summary>
        public static bool ShipAt(in TankerPortCall call, double berthHours, long nowMs, out double along, out bool leaving)
        {
            along = 0;
            leaving = false;
            double approachMs = ApproachHours * 3_600_000.0;
            double t = nowMs - call.AtMs;
            double berthMs = Math.Max(0, berthHours) * 3_600_000.0;
            if (t < -approachMs || t > berthMs + approachMs) return false;
            if (t < 0) along = -t / approachMs * ApproachMetres;
            else if (t > berthMs)
            {
                leaving = true;
                along = (t - berthMs) / approachMs * ApproachMetres;
            }

            return true;
        }
    }

    /// <summary>
    /// Oil spilled at the jetties (issue #428), waiting to go into the water: the utility
    /// system adds them to the water pollution's sources at its next step
    /// (<see cref="AppendTo"/>), spread over that step. A tonne of oil counts as
    /// <see cref="SewageMlPerTonne"/> of raw sewage (what it fouls of the water).
    /// </summary>
    public static class TankerSpills
    {
        public const double SewageMlPerTonne = 100_000_000_000.0; // 100 000 m³ of raw sewage a tonne

        /// <summary>Most spills waiting at once (more are folded into the last).</summary>
        public const int MaxPending = 256;

        static readonly List<(float x, float z, double tonnes)> s_Pending = new List<(float, float, double)>();

        public static int Pending => s_Pending.Count;

        public static void Add(float x, float z, double tonnes)
        {
            if (!(tonnes > 0)) return;
            if (s_Pending.Count >= MaxPending)
            {
                (float px, float pz, double pt) = s_Pending[s_Pending.Count - 1];
                s_Pending[s_Pending.Count - 1] = (px, pz, pt + tonnes);
                return;
            }

            s_Pending.Add((x, z, tonnes));
        }

        /// <summary>Adds the pending spills to <paramref name="into"/> as sources over <paramref name="seconds"/>, and forgets them.</summary>
        public static void AppendTo(List<WaterSpill> into, long seconds)
        {
            if (into == null || s_Pending.Count == 0) return;
            long s = Math.Max(1, seconds);
            foreach ((float x, float z, double tonnes) in s_Pending)
            {
                into.Add(new WaterSpill(x, z, (long)Math.Min(long.MaxValue / 4, tonnes * SewageMlPerTonne / s)));
            }

            s_Pending.Clear();
        }

        static readonly List<(float x, float z)> s_Fires = new List<(float, float)>();

        /// <summary>A fire at a jetty (issue #428), for the simulation to set alight what stands nearest (the disasters' fire machinery).</summary>
        public static void AddFire(float x, float z)
        {
            if (s_Fires.Count < MaxPending) s_Fires.Add((x, z));
        }

        /// <summary>The fires since the last call, in the order they broke out.</summary>
        public static List<(float x, float z)> TakeFires()
        {
            var list = new List<(float, float)>(s_Fires);
            s_Fires.Clear();
            return list;
        }

        public static void Clear()
        {
            s_Pending.Clear();
            s_Fires.Clear();
        }
    }

    /// <summary>
    /// A class of tanker or gas carrier (issue #428), as content: the
    /// <c>tankers</c> catalogue of the transport types (core.transport's
    /// transport/tankers.toml; docs/TRANSIT.md "Tankers and their
    /// terminals"). What it carries, how much, the water it needs, how fast it
    /// pumps, and how likely a call is to spill.
    /// </summary>
    public sealed class TankerType
    {
        public string Id;

        /// <summary>English, translated when shown.</summary>
        public string Name;

        /// <summary><see cref="PortCargo.Liquid"/> (crude, products, chemicals) or <see cref="PortCargo.Gas"/> (LNG, LPG).</summary>
        public PortCargo Cargo = PortCargo.Liquid;

        /// <summary>The model (full asset id).</summary>
        public string AssetId;

        /// <summary>What it carries full, tonnes.</summary>
        public double CargoTonnes;

        /// <summary>Its draught loaded and its length over all, metres.</summary>
        public double DraughtM;
        public double LengthM;

        /// <summary>Tonnes an hour its own pumps discharge (a jetty's arms may be slower: <see cref="PortSpec.TonnesPerHour"/>).</summary>
        public double PumpTonnesPerHour = 2_000;

        /// <summary>Whether it sails the rivers and canals (a tank barge), not the sea.</summary>
        public bool Inland;

        /// <summary>
        /// Spills of some size per million port calls, and the tonnes one spills on
        /// average (ITOPF: a few per million calls since the 2000s, most under 7 t).
        /// LNG evaporates rather than spills: its risk is a fire (<see cref="FiresPerMillionCalls"/>).
        /// </summary>
        public double SpillsPerMillionCalls = 3.0;
        public double SpillTonnes = 5.0;

        /// <summary>Fires or explosions at the berth per million calls (the disaster hook).</summary>
        public double FiresPerMillionCalls = 0.2;

        /// <summary>Year the class first sails (the game does not send it before).</summary>
        public int AvailableYear = 1950;
    }

    /// <summary>
    /// How tankers work a jetty (issue #428; docs/TRANSIT.md "Tankers and their
    /// terminals"): which classes a jetty takes (its water and berth length),
    /// how long a call lies there (mooring, pumping at the slower of the ship's
    /// pumps and the jetty's arms), how many calls a year's trade needs, and
    /// the expected spills and fires of those calls, for the water pollution
    /// and the disasters. Pure and deterministic.
    /// </summary>
    public static class TankerTerminals
    {
        /// <summary>Hours to come alongside, connect the arms, and again to disconnect and leave.</summary>
        public const double MooringHours = 3.0;

        /// <summary>The tanker classes in play (the <c>tankers</c> catalogue).</summary>
        public static IReadOnlyList<TankerType> Types => TransportContent.Current.Tankers.All;

        public static TankerType Type(string id) => TransportContent.Current.Tankers.Find(id);

        /// <summary>Whether a berth takes a tanker of this class: its cargo, its length and its draught with the keel clearance.</summary>
        public static bool Takes(in PortBerth berth, PortCargo handles, TankerType t) =>
            t != null && (handles & t.Cargo) != 0 && berth.Usable && berth.LengthMetres + 1e-3 >= t.LengthM && berth.MaxDraughtMetres + 1e-3 >= t.DraughtM;

        /// <summary>
        /// The biggest class (by tonnes, then id) a line's berths take for a cargo,
        /// sea-going or inland as asked; null when none.
        /// </summary>
        public static TankerType Largest(PortLine line, PortCargo cargo, IEnumerable<TankerType> types, bool inland = false)
        {
            if (line == null || types == null) return null;
            TankerType best = null;
            foreach (TankerType t in types)
            {
                if (t.Cargo != cargo || t.Inland != inland) continue;
                bool fits = false;
                foreach (PortBerth b in line.Berths)
                {
                    if (Takes(b, line.Handles, t))
                    {
                        fits = true;
                        break;
                    }
                }

                if (!fits) continue;
                if (best == null || t.CargoTonnes > best.CargoTonnes || (t.CargoTonnes == best.CargoTonnes && string.CompareOrdinal(t.Id, best.Id) < 0)) best = t;
            }

            return best;
        }

        /// <summary>
        /// The jetty line an LNG regasification terminal at (<paramref name="x"/>, <paramref name="z"/>)
        /// takes its cargoes from (issue #428): the nearest within <paramref name="reachMetres"/> that
        /// handles gas and takes an LNG carrier of <paramref name="types"/> (sea-going); the lowest id when
        /// two are as near. Null when none.
        /// </summary>
        public static PortLine LngJettyNear(IEnumerable<PortLine> lines, IEnumerable<TankerType> types, float x, float z, float reachMetres)
        {
            if (lines == null) return null;
            PortLine best = null;
            double bestD = (double)reachMetres * reachMetres;
            foreach (PortLine l in lines)
            {
                if ((l.Handles & PortCargo.Gas) == 0 || Largest(l, PortCargo.Gas, types) == null) continue;
                double dx = l.X - x, dz = l.Z - z, d = dx * dx + dz * dz;
                if (d > bestD || (d == bestD && best != null && l.Id > best.Id)) continue;
                if (d == bestD && best != null && l.Id == best.Id) continue;
                best = l;
                bestD = d;
            }

            return best;
        }

        /// <summary>Hours a call of <paramref name="tonnes"/> lies at the berth: mooring, pumping at the slower of the ship and the jetty (none: the ship's), leaving.</summary>
        public static double BerthHours(TankerType t, double tonnes, double jettyTonnesPerHour)
        {
            if (t == null) return 0;
            double rate = jettyTonnesPerHour > 0 ? Math.Min(jettyTonnesPerHour, t.PumpTonnesPerHour) : t.PumpTonnesPerHour;
            return 2 * MooringHours + Math.Max(0, tonnes) / Math.Max(1.0, rate);
        }

        /// <summary>Calls a year a trade of <paramref name="tonnesPerYear"/> needs in this class (full loads, the last part-full).</summary>
        public static long CallsPerYear(TankerType t, double tonnesPerYear) =>
            t == null || tonnesPerYear <= 0 ? 0 : (long)Math.Ceiling(tonnesPerYear / Math.Max(1.0, t.CargoTonnes));

        /// <summary>The share of a year a line's berths are taken by those calls, basis points (above 10 000: the jetty cannot keep up).</summary>
        public static int OccupancyBp(TankerType t, double tonnesPerYear, PortLine line)
        {
            if (t == null || line == null) return 0;
            int berths = 0;
            foreach (PortBerth b in line.Berths) if (Takes(b, line.Handles, t)) berths++;
            if (berths == 0) return int.MaxValue;
            long calls = CallsPerYear(t, tonnesPerYear);
            double hours = calls * BerthHours(t, Math.Min(t.CargoTonnes, tonnesPerYear), line.PerHour[(int)PortUnit.Tonnes] / Math.Max(1, berths));
            return (int)Math.Min(int.MaxValue, Math.Round(hours / (8_760.0 * berths) * 10_000));
        }

        /// <summary>Tonnes expected to spill a year from <paramref name="calls"/> calls of this class: into the water at the jetty (<c>SurfaceWaterPollution</c>).</summary>
        public static double ExpectedSpillTonnesPerYear(TankerType t, long calls) =>
            t == null || calls <= 0 || t.Cargo == PortCargo.Gas ? 0 : calls * t.SpillsPerMillionCalls / 1_000_000.0 * t.SpillTonnes;

        /// <summary>
        /// Whether one call spills, from a fixed draw of the call's key: the same call
        /// always does or never does, so a replay spills the same (the hook for the
        /// water pollution and the disasters' fire at the berth).
        /// </summary>
        public static bool Spills(TankerType t, ulong callKey) => t != null && t.Cargo != PortCargo.Gas && Draw(callKey, 0x5350494Cu) < t.SpillsPerMillionCalls / 1_000_000.0;

        /// <summary>Whether one call ends in a fire at the berth, as <see cref="Spills"/>.</summary>
        public static bool Fire(TankerType t, ulong callKey) => t != null && Draw(callKey, 0x46495245u) < t.FiresPerMillionCalls / 1_000_000.0;

        static double Draw(ulong key, uint salt)
        {
            ulong z = key + salt + 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z ^= z >> 31;
            return (z >> 11) * (1.0 / (1UL << 53));
        }
    }

    /// <summary>
    /// Oil pipelines to the tank farms (issue #428; docs/TRANSIT.md "Tankers and
    /// their terminals"): a sea shipment's land leg goes through the city's oil
    /// pipelines (issue #255, <see cref="Economy.OilPipelines"/>) instead of by tank
    /// lorry when the jetty's gate (its tank farm, or behind the jetty without one)
    /// and the firm are both on the same network of the good's product, and that
    /// network still has room for the whole shipment today: its capacity is its
    /// narrowest kind of pipe, shared with the trade inside the city and its links.
    /// Pure.
    /// </summary>
    public static class TankFarmPipelines
    {
        /// <summary>
        /// The network a land leg of <paramref name="kg"/> of <paramref name="good"/> between the
        /// gate and the firm goes through on day <paramref name="day"/>, or -1 (by tank lorry):
        /// no pipelines, a good no pipeline carries, the two not on one network, or not room today for all of it.
        /// </summary>
        public static int LandLegNetwork(Economy.IPipelines pipes, Economy.GoodDef good, Economy.MapPoint gate, Economy.MapPoint firm, long kg, long day)
        {
            if (pipes == null || good == null || string.IsNullOrEmpty(good.Pipeline) || kg <= 0) return -1;
            int network = pipes.NetworkFor(gate, good);
            if (network < 0 || pipes.NetworkFor(firm, good) != network) return -1;
            return pipes.RoomKg(network, day) >= kg ? network : -1;
        }

        /// <summary>Fuel oil for the power plants, as the oil products lines carry it.</summary>
        public static readonly Economy.GoodDef FuelOil = new Economy.GoodDef { Id = "fuel_oil", Cargo = Economy.CargoClass.Liquid, Pipeline = "products" };

        /// <summary>
        /// The oil products network that feeds an oil-fired power plant at <paramref name="plant"/>
        /// from a tank farm (issue #428): one with an end or joint within reach of the plant and
        /// another within reach of one of the <paramref name="gates"/> (the tank farms of the jetties
        /// that handle liquids), whose pipes can carry the plant's <paramref name="kgPerDay"/> at full
        /// burn; -1 when there is none and the fuel comes by road.
        /// </summary>
        public static int PlantNetwork(Economy.OilPipelines pipes, IEnumerable<Economy.MapPoint> gates, Economy.MapPoint plant, long kgPerDay)
        {
            if (pipes == null || gates == null) return -1;
            int n = pipes.NetworkFor(plant, FuelOil);
            if (n < 0) return -1;
            bool fed = false;
            foreach (Economy.MapPoint g in gates)
            {
                if (pipes.NetworkFor(g, FuelOil) == n)
                {
                    fed = true;
                    break;
                }
            }

            if (!fed) return -1;
            foreach (Economy.PipelineNetwork net in pipes.Networks)
            {
                if (net.Id == n) return net.CapacityKgPerDay >= kgPerDay ? n : -1;
            }

            return -1;
        }

        /// <summary>Least that is worth sending through the pipe as a part of a shipment, kilograms (a tonne): less than this, it all goes by lorry.</summary>
        public const long MinPipedKg = 1_000;

        /// <summary>
        /// How much of a land leg of <paramref name="kg"/> goes through the pipeline on day
        /// <paramref name="day"/>, kilograms, and on which <paramref name="network"/>: all of it when the
        /// network has the room, else what room is left (the rest by tank lorry), none (-1) when the
        /// two are not on one network or the room left is under <see cref="MinPipedKg"/>.
        /// </summary>
        public static long PipedKg(Economy.IPipelines pipes, Economy.GoodDef good, Economy.MapPoint gate, Economy.MapPoint firm, long kg, long day, out int network)
        {
            network = -1;
            if (pipes == null || good == null || string.IsNullOrEmpty(good.Pipeline) || kg <= 0) return 0;
            int n = pipes.NetworkFor(gate, good);
            if (n < 0 || pipes.NetworkFor(firm, good) != n) return 0;
            long piped = Math.Min(kg, pipes.RoomKg(n, day));
            if (piped < Math.Min(kg, MinPipedKg)) return 0;
            network = n;
            return piped;
        }
    }

    /// <summary>
    /// Homes and shops standing inside a tanker jetty's or tank farm's safety
    /// distance (issue #428, <see cref="PortSpec.ExclusionMetres"/>; docs/TRANSIT.md
    /// "Tankers and their terminals"). Placing the terminal is not refused (no
    /// hazard in the game refuses a placement for what stands around it: an
    /// airport's noise, industry's air, a waste facility's smell all fall on the
    /// homes already there); instead, as with those, the households living
    /// inside lose quality of life (<see cref="QualityPenalty"/>), the land loses
    /// value (<see cref="LandValuePermille"/>, below what developers build or
    /// redevelop on), and the homes and shops wear faster and are never renovated
    /// (<see cref="Zoning.BuildingAgeing.SafetyZoneDecay"/>), so they empty and are
    /// abandoned over the years. New homes and shops are not built there at all.
    /// Pure.
    /// </summary>
    public static class TankerSafety
    {
        /// <summary>Quality of life points a household loses to living inside a safety distance (as loud traffic noise).</summary>
        public const int QualityPenalty = 15;

        /// <summary>A plot inside a safety distance is worth this share of what it would be, thousandths.</summary>
        public const int LandValuePermille = 650;

        /// <summary>Whether a point lies inside a facility's safety distance (from its edge: its larger half side plus the distance, from its middle).</summary>
        public static bool Inside(PortFacility f, float x, float z)
        {
            double r = f?.Spec?.ExclusionMetres ?? 0;
            if (r <= 0) return false;
            double reach = r + Math.Max(f.WidthMetres, f.DepthMetres) * 0.5;
            double dx = x - f.X, dz = z - f.Z;
            return dx * dx + dz * dz <= reach * reach;
        }

        /// <summary>Whether a point lies inside any of the facilities' safety distances.</summary>
        public static bool InsideAny(IEnumerable<PortFacility> facilities, float x, float z)
        {
            if (facilities == null) return false;
            foreach (PortFacility f in facilities)
            {
                if (Inside(f, x, z)) return true;
            }

            return false;
        }

        /// <summary>Whether a building minds a safety distance: it has homes or shops (crowds); industry and offices do not.</summary>
        public static bool Sensitive(int homes, float shopsArea) => homes > 0 || shopsArea > 0f;

        /// <summary>Quality of life a household at a point loses: <see cref="QualityPenalty"/> inside any safety distance, else none.</summary>
        public static int QualityPenaltyAt(IEnumerable<PortFacility> facilities, float x, float z) => InsideAny(facilities, x, z) ? QualityPenalty : 0;

        /// <summary>What a plot at a point is worth against the same plot elsewhere, thousandths.</summary>
        public static int LandValuePermilleAt(IEnumerable<PortFacility> facilities, float x, float z) => InsideAny(facilities, x, z) ? LandValuePermille : 1000;
    }
}
