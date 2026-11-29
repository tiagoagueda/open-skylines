using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Core.Transit
{
    /// <summary>What a fleet vehicle is doing.</summary>
    public enum FleetVehicleState : byte
    {
        /// <summary>Owned, on no line: waiting at a depot to be given a line or sold.</summary>
        Idle,
        /// <summary>Running a line.</summary>
        InService,
        /// <summary>A line's spare, standing in when one of its vehicles breaks down.</summary>
        Spare,
        /// <summary>Broken down, being repaired until <see cref="FleetVehicle.WorkshopUntilDay"/>.</summary>
        Workshop,
        /// <summary>A battery bus taken off the road with too little charge, charging at its depot until <see cref="BusBatteries.ReturnPermille"/> (#189).</summary>
        Charging,
    }

    /// <summary>
    /// One vehicle an operator owns: what it is, when it was bought, how far it
    /// has run, its condition, and the line it serves. Every vehicle has its own
    /// type (so a line may run a mixed fleet, #190) and its own record (with
    /// a battery bus's charge, #189). Integers only, so the fleet ages
    /// the same on every machine.
    /// </summary>
    public sealed class FleetVehicle
    {
        /// <summary>Fleet number, from 1, never reused.</summary>
        public int Id;

        /// <summary>Its <see cref="TransitVehicleType"/> id.</summary>
        public string TypeId;

        /// <summary>The <see cref="TransitOperator"/> that owns it.</summary>
        public string OperatorId;

        /// <summary>Calendar day it was bought (or handed over, for games saved before fleets).</summary>
        public long BoughtDay;

        /// <summary>What it cost new, cents.</summary>
        public long PriceCents;

        /// <summary>Odometer, metres (the real distance: one simulated bus-km stands for the calendar time it covers).</summary>
        public long Metres;

        /// <summary>Metres run since the last daily step, which wears it and may break it.</summary>
        public long MetresToday;

        /// <summary>Condition, 10 000 new; wear takes it down, faster when maintenance is not paid.</summary>
        public int ConditionBp = VehicleEconomics.FullBp;

        /// <summary>The line it serves (in service or as a spare), 0 for none.</summary>
        public int Line;

        public FleetVehicleState State;

        /// <summary>While in the workshop: the day it comes out.</summary>
        public long WorkshopUntilDay;

        /// <summary>Times it has broken down.</summary>
        public int Breakdowns;

        /// <summary>
        /// Battery buses (#189): energy in its traction battery, Wh
        /// (<see cref="BusBatteries"/>); -1 until known, which counts as full
        /// (a game saved before batteries); 0 for vehicles without one.
        /// </summary>
        public long ChargeWh = -1;

        public long AgeDays(long day) => Math.Max(0, day - BoughtDay);
    }

    /// <summary>What a line asks of the fleet: vehicles of its operator in service, plus spares, of one type or a mix of types (#190).</summary>
    public struct FleetDemand
    {
        public int Line;

        /// <summary>The line's own type: it runs whatever <see cref="Mix"/> leaves of <see cref="InService"/>.</summary>
        public string TypeId;
        public string OperatorId;

        /// <summary>Vehicles the player wants running, of all its types.</summary>
        public int InService;

        /// <summary>Other types the line runs and how many of each (null or empty: all of <see cref="TypeId"/>); see <see cref="FleetMix.Split"/>.</summary>
        public FleetShare[] Mix;

        public FleetDemand(int line, string typeId, string operatorId, int inService, FleetShare[] mix = null)
        {
            Line = line;
            TypeId = typeId;
            OperatorId = operatorId;
            InService = inService;
            Mix = mix;
        }

        /// <summary>How many of each type it runs (<see cref="FleetMix.Split"/>).</summary>
        public List<FleetShare> Shares() => FleetMix.Split(TypeId, InService, Mix);
    }

    /// <summary>One vehicle type's part of a line's fleet: how many of it the line runs.</summary>
    public struct FleetShare
    {
        public string TypeId;
        public int Count;

        public FleetShare(string typeId, int count)
        {
            TypeId = typeId;
            Count = count;
        }

        public override string ToString() => TypeId + " x" + Count;
    }

    /// <summary>
    /// A line running several vehicle types at once (issue #190: standard and
    /// articulated buses, old and new trains): how its vehicles split among the
    /// types, and the order its runs take them in. Deterministic, plain C#.
    /// </summary>
    public static class FleetMix
    {
        /// <summary>Most types one line runs.</summary>
        public const int MaxTypes = 4;

        /// <summary>
        /// Splits a line's <paramref name="total"/> vehicles: each type of
        /// <paramref name="mix"/>, in order, takes its count while the total
        /// lasts, and the line's own type <paramref name="primary"/> the rest.
        /// The primary type first, then the others in their order; a type
        /// named twice (or the primary in the mix) counts once with the counts
        /// added; types with none are left out. Empty for a total of 0.
        /// </summary>
        public static List<FleetShare> Split(string primary, int total, IReadOnlyList<FleetShare> mix)
        {
            var shares = new List<FleetShare>();
            int left = Math.Max(0, total);
            var others = new List<FleetShare>();
            int primaryExtra = 0;
            if (mix != null)
            {
                foreach (FleetShare s in mix)
                {
                    int n = Math.Min(Math.Max(0, s.Count), left);
                    if (n <= 0 || string.IsNullOrEmpty(s.TypeId)) continue;
                    left -= n;
                    if (s.TypeId == primary)
                    {
                        primaryExtra += n;
                        continue;
                    }

                    int at = others.FindIndex(o => o.TypeId == s.TypeId);
                    if (at >= 0) others[at] = new FleetShare(s.TypeId, others[at].Count + n);
                    else others.Add(new FleetShare(s.TypeId, n));
                }
            }

            if (left + primaryExtra > 0) shares.Add(new FleetShare(primary, left + primaryExtra));
            shares.AddRange(others);
            return shares;
        }

        /// <summary>
        /// The runs' order across types: each group (one type's vehicles, in
        /// their own order) spread evenly through the whole, so a line of three
        /// standard and two articulated buses runs S A S A S rather than
        /// S S S A A. The i-th of a group of n sits at (2i+1)/2n of the way;
        /// ties go to the earlier group. One group comes back as it is.
        /// </summary>
        public static List<int> Interleave(IReadOnlyList<List<int>> groups)
        {
            var slots = new List<(int group, int index)>();
            for (int g = 0; g < groups.Count; g++)
            {
                for (int i = 0; groups[g] != null && i < groups[g].Count; i++) slots.Add((g, i));
            }

            slots.Sort((a, b) =>
            {
                long na = groups[a.group].Count, nb = groups[b.group].Count;
                int c = ((2L * a.index + 1) * nb).CompareTo((2L * b.index + 1) * na);
                if (c != 0) return c;
                c = a.group.CompareTo(b.group);
                return c != 0 ? c : a.index.CompareTo(b.index);
            });
            var order = new List<int>(slots.Count);
            foreach ((int group, int index) in slots) order.Add(groups[group][index]);
            return order;
        }
    }

    public enum FleetEventKind : byte
    {
        Bought,
        Sold,
        BrokeDown,
        Repaired,
        /// <summary>A battery bus taken off its line to charge at the depot (#189).</summary>
        HeldToCharge,
        /// <summary>A held battery bus charged enough to go back to its line.</summary>
        Charged,
    }

    /// <summary>Something that happened to a vehicle, with what it cost or brought in (cents).</summary>
    public struct FleetEvent
    {
        public FleetEventKind Kind;
        public int Vehicle;
        public string OperatorId;
        public int Line;
        public long Cents;
    }

    /// <summary>
    /// What a fleet vehicle is worth and costs, from its type's spec: the price,
    /// life and maintenance the type was made from, with the ageing figures
    /// (life in km, residual value, maintenance growth, reliability, wear) from
    /// its model's asset when it is loaded, else typical ones for its kind
    /// (<see cref="VehicleSpec.Defaults"/>). Maths in <see cref="VehicleEconomics"/>.
    /// </summary>
    public static class FleetEconomics
    {
        /// <summary>A repair after a breakdown costs this share of the price (0.5 %: €1 400 for a city bus).</summary>
        public const int RepairBp = 50;

        /// <summary>Days in the workshop: one, plus one for each quarter of its condition gone.</summary>
        public static int RepairDays(int conditionBp) => 1 + (VehicleEconomics.FullBp - Math.Max(0, Math.Min(VehicleEconomics.FullBp, conditionBp))) / 2_500;

        static readonly Dictionary<TransitVehicleType, (AssetCatalog catalog, VehicleSpec spec)> s_Specs = new Dictionary<TransitVehicleType, (AssetCatalog, VehicleSpec)>();

        /// <summary>The spec the fleet ages a vehicle type by; never null.</summary>
        public static VehicleSpec SpecOf(TransitVehicleType type)
        {
            if (type == null)
            {
                return VehicleSpec.Defaults("bus", VehicleMode.Road, 60, 0, 12);
            }

            AssetCatalog catalog = AssetCatalog.Current;
            lock (s_Specs)
            {
                if (s_Specs.TryGetValue(type, out (AssetCatalog catalog, VehicleSpec spec) cached) && cached.catalog == catalog)
                {
                    return cached.spec;
                }
            }

            VehicleSpec s = (type.Spec ?? new VehicleSpec()).Clone();
            VehicleSpec asset = catalog?.Find(type.AssetId)?.Definition?.Spec;
            VehicleSpec typical = VehicleSpec.Defaults(RoleOf(type.Mode), ModeOf(type.Mode), type.Capacity, 0, type.LengthMetres);
            VehicleSpec fill = asset != null && asset.MdbfKm > 0 ? asset : typical;
            s.PriceEuros = type.PurchaseCents / 100.0;
            if (s.LifeYears <= 0) s.LifeYears = fill.LifeYears > 0 ? fill.LifeYears : typical.LifeYears;
            if (s.LifeKm <= 0) s.LifeKm = fill.LifeKm > 0 ? fill.LifeKm : typical.LifeKm;
            if (s.MdbfKm <= 0) s.MdbfKm = fill.MdbfKm > 0 ? fill.MdbfKm : typical.MdbfKm;
            if (s.ResidualPercent <= 0) s.ResidualPercent = fill.ResidualPercent;
            if (s.MaintenanceGrowthPercentPerYear <= 0) s.MaintenanceGrowthPercentPerYear = fill.MaintenanceGrowthPercentPerYear;
            if (s.WearPercentPerYear <= 0) s.WearPercentPerYear = fill.WearPercentPerYear > 0 ? fill.WearPercentPerYear : typical.WearPercentPerYear;
            if (s.WearPercentPer100kKm <= 0) s.WearPercentPer100kKm = fill.WearPercentPer100kKm > 0 ? fill.WearPercentPer100kKm : typical.WearPercentPer100kKm;
            if (asset != null && asset.MdbfKm > 0 && s.Depreciation == DepreciationCurve.StraightLine)
            {
                s.Depreciation = asset.Depreciation;
                s.DepreciationPercentPerYear = asset.DepreciationPercentPerYear;
            }

            lock (s_Specs)
            {
                s_Specs[type] = (catalog, s);
            }

            return s;
        }

        static string RoleOf(TransitMode mode) => mode switch
        {
            TransitMode.Bus => "bus",
            TransitMode.Trolleybus => "trolleybus",
            TransitMode.Coach => "coach",
            TransitMode.Tram or TransitMode.LightRail => "tram",
            TransitMode.Metro => "metro",
            TransitMode.CommuterRail or TransitMode.HeavyRail or TransitMode.HighSpeedRail => "train",
            TransitMode.Ferry => "ship",
            _ => TrainRoutes.KindOf(mode) != null ? "train" : "bus", // rack, maglev and vacuum-tube trains (#420, #427)
        };

        static VehicleMode ModeOf(TransitMode mode) => TransitModes.GuidewayOf(mode) switch
        {
            Guideway.Rail => VehicleMode.Rail,
            Guideway.Water => VehicleMode.Water,
            _ => VehicleMode.Road,
        };

        static VehicleSpec SpecOf(FleetVehicle v) => SpecOf(TransitVehicleCatalog.Type(v.TypeId));

        /// <summary>What it would fetch sold on <paramref name="day"/>, cents: its price down its depreciation curve, never below the residual value.</summary>
        public static long ValueCents(FleetVehicle v, long day)
        {
            VehicleSpec s = SpecOf(v).Clone();
            s.PriceEuros = v.PriceCents / 100.0;
            return VehicleEconomics.ValueCents(s, v.AgeDays(day));
        }

        /// <summary>Its fixed costs for a year at its age, cents: yearly maintenance (growing with age) and insurance.</summary>
        public static long YearlyFixedCents(FleetVehicle v, long day) =>
            VehicleEconomics.MaintenanceCents(SpecOf(v), v.AgeDays(day), VehicleEconomics.DaysPerYear, 0) + TransitVehicleCatalog.InsuranceCentsPerYear;

        /// <summary>A repair's cost, cents.</summary>
        public static long RepairCents(FleetVehicle v) => v.PriceCents * RepairBp / VehicleEconomics.FullBp;

        /// <summary>Whether it has passed its service life, by age or by distance.</summary>
        public static bool IsPastLife(FleetVehicle v, long day) => VehicleEconomics.IsPastLife(SpecOf(v), v.AgeDays(day), v.Metres);
    }

    /// <summary>
    /// Every transit vehicle of every operator in the game: bought one by one,
    /// given to lines (in service and as spares), ageing, wearing and breaking
    /// down as they run, repaired at the depot, and sold. Lines ask for
    /// vehicles through <see cref="Reconcile"/>; the simulation reports the
    /// distance each runs (<see cref="AddMetres"/>) and steps the fleet once a
    /// calendar day (<see cref="Step"/>); battery buses drain as they run and
    /// charge at depots and termini (<see cref="StepBatteries"/>,
    /// <see cref="ChargeAt"/>, issue #189). Plain C#, deterministic: vehicles in
    /// fleet-number order, lines in number order, failures drawn from the
    /// world seed, the vehicle and the day. See docs/TRANSIT.md "Fleet".
    /// </summary>
    public sealed partial class TransitFleet
    {
        readonly List<FleetVehicle> m_Vehicles = new List<FleetVehicle>();

        /// <summary>Vehicles in fleet-number order.</summary>
        public IReadOnlyList<FleetVehicle> Vehicles => m_Vehicles;

        /// <summary>The next fleet number.</summary>
        public int NextId { get; private set; } = 1;

        /// <summary>Calendar day of the last <see cref="Step"/>; <see cref="long.MinValue"/> before the first.</summary>
        public long LastDay { get; private set; } = long.MinValue;

        /// <summary>Calendar ms the batteries were last stepped to (<see cref="StepBatteries"/>); <see cref="long.MinValue"/> before the first.</summary>
        public long LastChargeMs { get; private set; } = long.MinValue;

        /// <summary>Batteries are stepped at most once a calendar minute.</summary>
        public const long ChargeStepMs = 60_000;

        /// <summary>The save format <see cref="Write"/> writes: 1 the fleet of #188, 2 with batteries (#189), 3 with the auto-replace rules (#719).</summary>
        public const int Format = 3;

        /// <summary>Lines that wanted a vehicle the last <see cref="Reconcile"/> could not get (not offered, or not affordable).</summary>
        public readonly List<int> Short = new List<int>();

        public FleetVehicle Find(int id)
        {
            int i = IndexOf(id);
            return i >= 0 ? m_Vehicles[i] : null;
        }

        int IndexOf(int id)
        {
            int lo = 0, hi = m_Vehicles.Count - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                int c = m_Vehicles[mid].Id.CompareTo(id);
                if (c == 0) return mid;
                if (c < 0) lo = mid + 1;
                else hi = mid - 1;
            }

            return -1;
        }

        public void Clear()
        {
            m_Vehicles.Clear();
            Short.Clear();
            m_Renewals.Clear();
            NextId = 1;
            LastDay = long.MinValue;
            LastChargeMs = long.MinValue;
        }

        /// <summary>A new vehicle, idle until a line takes it. The caller has paid for it.</summary>
        public FleetVehicle Buy(TransitVehicleType type, string operatorId, long day)
        {
            var v = new FleetVehicle
            {
                Id = NextId++,
                TypeId = type.Id,
                OperatorId = operatorId ?? TransitOperator.MunicipalId,
                BoughtDay = day,
                PriceCents = type.PurchaseCents,
                State = FleetVehicleState.Idle,
                ChargeWh = BusBatteries.HasBattery(type) ? BusBatteries.CapacityWh(type) : 0,
            };
            m_Vehicles.Add(v);
            return v;
        }

        /// <summary>Sells a vehicle (off its line, which will want another); returns what it fetched, or -1 when there is no such vehicle.</summary>
        public long Sell(int id, long day)
        {
            int i = IndexOf(id);
            if (i < 0)
            {
                return -1;
            }

            long value = FleetEconomics.ValueCents(m_Vehicles[i], day);
            m_Vehicles.RemoveAt(i);
            return value;
        }

        /// <summary>
        /// Distance a vehicle ran, metres (unknown ids are ignored); a battery
        /// bus spends what the distance costs at <paramref name="climatePermille"/>
        /// (<see cref="BusBatteries.ClimatePermille"/>), down to empty.
        /// </summary>
        public void AddMetres(int id, long metres, int climatePermille = BusBatteries.MildPermille)
        {
            FleetVehicle v = metres > 0 ? Find(id) : null;
            if (v != null)
            {
                long cap = BatteryOf(v);
                if (cap > 0)
                {
                    long wh = BusBatteries.WhFor(BusBatteries.WhPerKm(TransitVehicleCatalog.Type(v.TypeId)), climatePermille, v.Metres, metres);
                    v.ChargeWh = Math.Max(0, v.ChargeWh - wh);
                }

                v.Metres += metres;
                v.MetresToday += metres;
            }
        }

        /// <summary>A vehicle's battery, Wh (0 without one), its charge made known and kept within it.</summary>
        static long BatteryOf(FleetVehicle v)
        {
            long cap = BusBatteries.CapacityWh(v);
            if (cap <= 0)
            {
                return 0;
            }

            if (v.ChargeWh < 0 || v.ChargeWh > cap)
            {
                v.ChargeWh = cap;
            }

            return cap;
        }

        /// <summary>Taken off the road: in the workshop, or held at the depot to charge. Held vehicles stay their line's and count against its spares.</summary>
        static bool IsHeld(FleetVehicle v) => v.State == FleetVehicleState.Workshop || v.State == FleetVehicleState.Charging;

        /// <summary>
        /// A battery bus on a charger for <paramref name="seconds"/> (an
        /// opportunity charger at a terminus while it lays over): the energy it
        /// took, Wh. Nothing for unknown ids and vehicles without a battery.
        /// </summary>
        public long ChargeAt(int id, long watts, long seconds)
        {
            FleetVehicle v = watts > 0 && seconds > 0 ? Find(id) : null;
            long cap = v != null ? BatteryOf(v) : 0;
            if (cap <= 0)
            {
                return 0;
            }

            long wh = BusBatteries.ChargeWh(v.ChargeWh, cap, watts, seconds);
            v.ChargeWh += wh;
            return wh;
        }

        /// <summary>
        /// The batteries' time since the last step (at most once a calendar
        /// minute): every battery bus charges at the watts
        /// <paramref name="chargerWatts"/> gives it (its depot's plug, see
        /// <see cref="BusBatteries.DepotWatts"/>; 0 on the road); a bus in
        /// service below <see cref="BusBatteries.ReservePermille"/> is taken off
        /// its line to charge (<see cref="FleetVehicleState.Charging"/>, a spare
        /// takes its runs), and a held one back at
        /// <see cref="BusBatteries.ReturnPermille"/> goes back to its line as a
        /// spare. Vehicles in fleet-number order. Adds what happened to
        /// <paramref name="events"/> and the energy each took to
        /// <paramref name="charged"/>; returns whether any vehicle was held or
        /// came back, so lines need their vehicles again.
        /// </summary>
        public bool StepBatteries(long calendarMs, Func<FleetVehicle, long> chargerWatts, List<FleetEvent> events, List<(int vehicle, long wh)> charged = null)
        {
            if (LastChargeMs == long.MinValue || calendarMs < LastChargeMs)
            {
                LastChargeMs = calendarMs;
                return false;
            }

            if (calendarMs - LastChargeMs < ChargeStepMs)
            {
                return false;
            }

            long seconds = (calendarMs - LastChargeMs) / 1000;
            LastChargeMs += seconds * 1000;
            bool changed = false;
            foreach (FleetVehicle v in m_Vehicles)
            {
                long cap = BatteryOf(v);
                if (cap <= 0)
                {
                    continue;
                }

                long watts = chargerWatts?.Invoke(v) ?? 0;
                if (watts > 0)
                {
                    long wh = BusBatteries.ChargeWh(v.ChargeWh, cap, watts, seconds);
                    v.ChargeWh += wh;
                    if (wh > 0) charged?.Add((v.Id, wh));
                }

                int permille = (int)(v.ChargeWh * 1000 / cap);
                if (v.State == FleetVehicleState.InService && permille < BusBatteries.ReservePermille)
                {
                    v.State = FleetVehicleState.Charging;
                    events?.Add(new FleetEvent { Kind = FleetEventKind.HeldToCharge, Vehicle = v.Id, OperatorId = v.OperatorId, Line = v.Line });
                    changed = true;
                }
                else if (v.State == FleetVehicleState.Charging && permille >= BusBatteries.ReturnPermille)
                {
                    v.State = v.Line != 0 ? FleetVehicleState.Spare : FleetVehicleState.Idle;
                    events?.Add(new FleetEvent { Kind = FleetEventKind.Charged, Vehicle = v.Id, OperatorId = v.OperatorId, Line = v.Line });
                    changed = true;
                }
            }

            return changed;
        }

        /// <summary>
        /// Gives each line the vehicles it asks for, in line-number order, type
        /// by type of its mix (<see cref="FleetDemand.Shares"/>, issue #190):
        /// its own vehicles of the type first (those of a type it no longer
        /// runs or another operator, or beyond what it needs, go idle, newest
        /// first), then idle ones of the type and its operator (lowest fleet
        /// number first), then new ones, each only if <paramref name="tryBuy"/>
        /// pays for it (null: free). A line keeps, of each type, the count it
        /// runs plus <see cref="ServicePlan.Spares"/> of it; vehicles in the
        /// workshop count against the spares. Returns, per line, the vehicles
        /// in service (as many as it can run, up to what it asked): one type in
        /// fleet-number order, several spread through the runs
        /// (<see cref="FleetMix.Interleave"/>). A line whose own type is
        /// unknown gets null and runs without fleet records; another unknown
        /// type of its mix gets no vehicles.
        /// </summary>
        public Dictionary<int, List<int>> Reconcile(IEnumerable<FleetDemand> demands, long day, Func<TransitVehicleType, string, bool> tryBuy)
        {
            var list = new List<FleetDemand>(demands);
            list.Sort((a, b) => a.Line.CompareTo(b.Line));
            var byLine = new Dictionary<int, (string op, List<FleetShare> shares)>();
            foreach (FleetDemand d in list)
            {
                var known = new List<FleetShare>();
                foreach (FleetShare s in d.Shares())
                {
                    if (TransitVehicleCatalog.Type(s.TypeId) != null) known.Add(s);
                }

                byLine[d.Line] = (d.OperatorId ?? TransitOperator.MunicipalId, known);
            }

            Short.Clear();

            // Off lines that closed or no longer run their type or operator.
            foreach (FleetVehicle v in m_Vehicles)
            {
                if (v.Line == 0) continue;
                if (!byLine.TryGetValue(v.Line, out (string op, List<FleetShare> shares) d) || d.op != v.OperatorId || !d.shares.Exists(s => s.TypeId == v.TypeId))
                {
                    Release(v);
                }
            }

            var result = new Dictionary<int, List<int>>();
            foreach (FleetDemand d in list)
            {
                if (TransitVehicleCatalog.Type(d.TypeId) == null)
                {
                    result[d.Line] = null;
                    continue;
                }

                (string op, List<FleetShare> shares) = byLine[d.Line];
                var groups = new List<List<int>>();
                foreach (FleetShare share in shares)
                {
                    groups.Add(Give(d.Line, TransitVehicleCatalog.Type(share.TypeId), op, share.Count, day, tryBuy));
                }

                result[d.Line] = groups.Count == 1 ? groups[0] : FleetMix.Interleave(groups);
            }

            return result;
        }

        /// <summary>One type's part of a line: its vehicles of the type kept, taken idle or bought; returns those in service, in fleet-number order.</summary>
        List<int> Give(int line, TransitVehicleType type, string op, int count, long day, Func<TransitVehicleType, string, bool> tryBuy)
        {
            int inService = Math.Max(0, count);
            int wanted = inService + ServicePlan.Spares(inService);
            var own = new List<FleetVehicle>();
            foreach (FleetVehicle v in m_Vehicles)
            {
                if (v.Line == line && v.TypeId == type.Id) own.Add(v);
            }

            // Too many: the newest go idle, the broken ones last (they stay the line's until repaired, as do buses charging).
            for (int i = own.Count - 1; i >= 0 && own.Count > wanted; i--)
            {
                if (!IsHeld(own[i]))
                {
                    Release(own[i]);
                    own.RemoveAt(i);
                }
            }

            // Too few: idle ones of its type and operator, then new ones.
            foreach (FleetVehicle v in m_Vehicles)
            {
                if (own.Count >= wanted) break;
                if (v.Line == 0 && v.State == FleetVehicleState.Idle && v.TypeId == type.Id && v.OperatorId == op)
                {
                    v.Line = line;
                    own.Add(v);
                }
            }

            while (own.Count < wanted)
            {
                if (tryBuy != null && !tryBuy(type, op))
                {
                    if (!Short.Contains(line)) Short.Add(line);
                    break;
                }

                FleetVehicle v = Buy(type, op, day);
                v.Line = line;
                own.Add(v);
            }

            own.Sort((a, b) => a.Id.CompareTo(b.Id));
            var running = new List<int>();
            foreach (FleetVehicle v in own)
            {
                if (IsHeld(v)) continue;
                if (running.Count < inService)
                {
                    v.State = FleetVehicleState.InService;
                    running.Add(v.Id);
                }
                else
                {
                    v.State = FleetVehicleState.Spare;
                }
            }

            return running;
        }

        /// <summary>Off its line. One in the workshop or held to charge stays so (#542), and goes idle when repaired or charged.</summary>
        static void Release(FleetVehicle v)
        {
            v.Line = 0;
            if (!IsHeld(v)) v.State = FleetVehicleState.Idle;
        }

        /// <summary>
        /// The fleet's day (or the days since the last step): vehicles out of the
        /// workshop go back to their line as spares; every vehicle wears with
        /// age and the distance it ran (<paramref name="maintained"/> false: three
        /// times as fast); and each vehicle that ran may break down, by the odds
        /// its reliability and condition give for that distance, drawn from
        /// <paramref name="seed"/>, its fleet number and the day. A broken vehicle
        /// goes to the workshop for <see cref="FleetEconomics.RepairDays"/>.
        /// Adds what happened (with repair costs) to <paramref name="events"/>;
        /// returns whether any vehicle changed state, so lines may need others.
        /// </summary>
        public bool Step(long day, uint seed, bool maintained, List<FleetEvent> events)
        {
            if (LastDay == long.MinValue || day <= LastDay)
            {
                if (LastDay == long.MinValue) LastDay = day;
                return false;
            }

            long days = day - LastDay;
            LastDay = day;
            bool changed = false;
            foreach (FleetVehicle v in m_Vehicles)
            {
                if (v.State == FleetVehicleState.Workshop && day >= v.WorkshopUntilDay)
                {
                    v.State = v.Line != 0 ? FleetVehicleState.Spare : FleetVehicleState.Idle;
                    events?.Add(new FleetEvent { Kind = FleetEventKind.Repaired, Vehicle = v.Id, OperatorId = v.OperatorId, Line = v.Line });
                    changed = true;
                }

                VehicleSpec spec = FleetEconomics.SpecOf(TransitVehicleCatalog.Type(v.TypeId));
                long metres = v.MetresToday;
                v.MetresToday = 0;
                v.ConditionBp = VehicleEconomics.ConditionAfter(v.ConditionBp, VehicleEconomics.WearBp(spec, days, metres, maintained));
                if (metres <= 0 || v.State == FleetVehicleState.Workshop)
                {
                    continue;
                }

                long ppm = VehicleEconomics.FailureChancePpm(spec, v.ConditionBp, metres);
                var rng = new EconomyRandom(seed, 0xF1EE7000u ^ (uint)v.Id, day);
                if ((long)(rng.Next() % 1_000_000UL) < ppm)
                {
                    v.State = FleetVehicleState.Workshop;
                    v.WorkshopUntilDay = day + FleetEconomics.RepairDays(v.ConditionBp);
                    v.Breakdowns++;
                    events?.Add(new FleetEvent { Kind = FleetEventKind.BrokeDown, Vehicle = v.Id, OperatorId = v.OperatorId, Line = v.Line, Cents = FleetEconomics.RepairCents(v) });
                    changed = true;
                }
            }

            return changed;
        }

        // ---------------------------------------------------------------- saved games

        public void Write(BinaryWriter w)
        {
            w.Write(NextId);
            w.Write(LastDay);
            w.Write(m_Vehicles.Count);
            foreach (FleetVehicle v in m_Vehicles)
            {
                w.Write(v.Id);
                w.Write(v.TypeId ?? string.Empty);
                w.Write(v.OperatorId ?? string.Empty);
                w.Write(v.BoughtDay);
                w.Write(v.PriceCents);
                w.Write(v.Metres);
                w.Write(v.MetresToday);
                w.Write(v.ConditionBp);
                w.Write(v.Line);
                w.Write((byte)v.State);
                w.Write(v.WorkshopUntilDay);
                w.Write(v.Breakdowns);
                w.Write(v.ChargeWh);
            }

            w.Write(LastChargeMs);
            w.Write(m_Renewals.Count);
            foreach (KeyValuePair<string, string> rule in m_Renewals)
            {
                w.Write(rule.Key);
                w.Write(rule.Value);
            }
        }

        /// <summary>A saved fleet in <paramref name="format"/> (<see cref="Format"/>; 1, before batteries, loads every battery full).</summary>
        public void Read(BinaryReader r, int format = Format)
        {
            Clear();
            NextId = r.ReadInt32();
            LastDay = r.ReadInt64();
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                m_Vehicles.Add(new FleetVehicle
                {
                    Id = r.ReadInt32(),
                    TypeId = r.ReadString(),
                    OperatorId = r.ReadString(),
                    BoughtDay = r.ReadInt64(),
                    PriceCents = r.ReadInt64(),
                    Metres = r.ReadInt64(),
                    MetresToday = r.ReadInt64(),
                    ConditionBp = r.ReadInt32(),
                    Line = r.ReadInt32(),
                    State = (FleetVehicleState)r.ReadByte(),
                    WorkshopUntilDay = r.ReadInt64(),
                    Breakdowns = r.ReadInt32(),
                    ChargeWh = format >= 2 ? r.ReadInt64() : -1,
                });
            }

            LastChargeMs = format >= 2 ? r.ReadInt64() : long.MinValue;
            int rules = format >= 3 ? r.ReadInt32() : 0;
            for (int i = 0; i < rules; i++)
            {
                SetRenewal(r.ReadString(), r.ReadString());
            }
            m_Vehicles.Sort((a, b) => a.Id.CompareTo(b.Id));
        }
    }
}
