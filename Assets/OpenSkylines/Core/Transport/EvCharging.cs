using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Transport
{
    /// <summary>What an electric car is doing.</summary>
    public enum EvState : byte
    {
        /// <summary>At home or wherever it was last left, free for the next trip.</summary>
        Idle,
        Driving,
        /// <summary>Parked in an ordinary bay for its stay.</summary>
        Parked,
        /// <summary>In a charging bay, plugged in.</summary>
        Charging,
        /// <summary>Ran out of charge on the road; waiting for the recovery truck.</summary>
        Stranded,
    }

    /// <summary>How much a driver needs a charger before or on this trip.</summary>
    public enum EvNeed : byte
    {
        /// <summary>Plenty left after the trip.</summary>
        None,
        /// <summary>Under half after the trip: plugs in at the destination when a charger is free nearby.</summary>
        TopUp,
        /// <summary>Under the reserve after the trip: walks further to plug in at the destination.</summary>
        Urgent,
        /// <summary>The trip is longer than the range: stops at a charger on the way.</summary>
        OutOfRange,
    }

    /// <summary>
    /// One electric car and its battery. Energy is kept in whole watt-hours so
    /// every machine charges and drains it the same.
    /// </summary>
    public sealed class EvCar
    {
        public int Id { get; internal set; }

        /// <summary>Usable battery, Wh.</summary>
        public long CapacityWh { get; set; }

        /// <summary>Energy used per km in town, Wh.</summary>
        public int WhPerKm { get; set; }

        /// <summary>Energy in the battery now, Wh.</summary>
        public long ChargeWh { get; set; }

        /// <summary>A wallbox at home (a house with a drive or garage) / a charger at work.</summary>
        public bool HomeCharger { get; set; }
        public bool WorkCharger { get; set; }

        public EvState State { get; set; }

        /// <summary>Tick it was last left idle: home charging runs from then until the next trip.</summary>
        public ulong IdleSince { get; set; }

        public int Trips { get; set; }
        public long MetresDriven { get; set; }

        /// <summary>State of charge, in thousandths.</summary>
        public int Permille => CapacityWh <= 0 ? 0 : (int)(ChargeWh * 1000 / CapacityWh);

        /// <summary>Metres it can still drive.</summary>
        public long RangeMetres => WhPerKm <= 0 ? 0 : ChargeWh * 1000 / WhPerKm;
    }

    /// <summary>
    /// Battery arithmetic: driving drains it by distance, charging fills it at
    /// the charger's power for the car, slower near full on DC (the battery
    /// tapers: full power to 80 %, half to 90 %, a quarter above).
    /// </summary>
    public static class EvBattery
    {
        /// <summary>A typical European electric family car (the base pack's estate): 75 kWh, 180 Wh/km, about 420 km.</summary>
        public const long DefaultCapacityWh = 75_600;
        public const int DefaultWhPerKm = 180;

        /// <summary>Below this after the trip, the driver plugs in at the destination if a charger is free.</summary>
        public const int TopUpPermille = 500;

        /// <summary>Below this after the trip, the driver goes out of the way to plug in.</summary>
        public const int ReservePermille = 200;

        /// <summary>Where drivers stop on a fast charger (above it the taper makes waiting not worth it) and where home chargers stop (kinder to the battery).</summary>
        public const int FastChargeTargetPermille = 800;
        public const int HomeTargetPermille = 900;

        /// <summary>Roads are longer than the straight line: what a trip of this crow-fly length really drives.</summary>
        public const double DetourFactor = 1.3;

        /// <summary>Energy to drive <paramref name="metres"/>, Wh (rounded up).</summary>
        public static long WhFor(int whPerKm, double metres) => metres <= 0 ? 0 : (long)Math.Ceiling(metres * whPerKm / 1000.0 - 1e-9);

        /// <summary>Drains the battery for a drive; returns the metres actually driven before it ran flat.</summary>
        public static double Drive(EvCar car, double metres)
        {
            if (metres <= 0)
            {
                return 0;
            }

            long need = WhFor(car.WhPerKm, metres);
            double driven = metres;
            if (need > car.ChargeWh)
            {
                driven = car.WhPerKm <= 0 ? metres : car.ChargeWh * 1000.0 / car.WhPerKm;
                need = car.ChargeWh;
            }

            car.ChargeWh -= need;
            car.MetresDriven += (long)driven;
            return driven;
        }

        /// <summary>How much the driver needs a charger for a trip of <paramref name="metres"/> (road metres).</summary>
        public static EvNeed Need(EvCar car, double metres)
        {
            long after = car.ChargeWh - WhFor(car.WhPerKm, metres);
            if (after < 0)
            {
                return EvNeed.OutOfRange;
            }

            long permille = car.CapacityWh <= 0 ? 0 : after * 1000 / car.CapacityWh;
            return permille < ReservePermille ? EvNeed.Urgent : permille < TopUpPermille ? EvNeed.TopUp : EvNeed.None;
        }

        // Charging bands: up to this many thousandths, the power is the car's draw times num / 4.
        static readonly (int upTo, int quarters)[] DcBands = { (800, 4), (900, 2), (1000, 1) };
        static readonly (int upTo, int quarters)[] AcBands = { (1000, 4) };

        static (int upTo, int quarters)[] Bands(ChargerKind kind) => kind == ChargerKind.DcFast || kind == ChargerKind.DcHigh ? DcBands : AcBands;

        /// <summary>Watts the car draws from the charger at full rate.</summary>
        public static long DrawWatts(ChargerKind kind) => (long)Math.Round(Chargers.CarDrawKw(kind) * 1000.0);

        /// <summary>
        /// Energy a battery at <paramref name="chargeWh"/> of <paramref name="capacityWh"/>
        /// takes in <paramref name="seconds"/> on a charger, stopping at <paramref name="targetPermille"/>, Wh.
        /// </summary>
        public static long Charge(long chargeWh, long capacityWh, ChargerKind kind, long seconds, int targetPermille = 1000) =>
            Charge(chargeWh, capacityWh, DrawWatts(kind), Bands(kind) == DcBands, seconds, targetPermille);

        /// <summary>
        /// The same for any battery on a charger of <paramref name="fullWatts"/>
        /// (a bus at its depot or under a pantograph, #189), tapering like DC
        /// charging when <paramref name="dc"/>, Wh.
        /// </summary>
        public static long Charge(long chargeWh, long capacityWh, long fullWatts, bool dc, long seconds, int targetPermille = 1000)
        {
            if (seconds <= 0 || capacityWh <= 0 || fullWatts <= 0)
            {
                return 0;
            }

            long target = capacityWh * Math.Clamp(targetPermille, 0, 1000) / 1000;
            long full = fullWatts;
            long added = 0;
            long now = chargeWh;
            foreach ((int upTo, int quarters) in dc ? DcBands : AcBands)
            {
                long bandEnd = Math.Min(target, capacityWh * upTo / 1000);
                if (now >= bandEnd)
                {
                    continue;
                }

                long watts = Math.Max(1, full * quarters / 4);
                long room = bandEnd - now;
                long fillSeconds = (room * 3600 + watts - 1) / watts;
                if (seconds >= fillSeconds)
                {
                    added += room;
                    now += room;
                    seconds -= fillSeconds;
                    continue;
                }

                added += watts * seconds / 3600;
                break;
            }

            return added;
        }

        /// <summary>Watts a battery at <paramref name="chargeWh"/> draws now from a charger of <paramref name="fullWatts"/> (the taper's band), 0 when full.</summary>
        public static long WattsAt(long chargeWh, long capacityWh, long fullWatts, bool dc)
        {
            if (capacityWh <= 0 || fullWatts <= 0 || chargeWh >= capacityWh)
            {
                return 0;
            }

            foreach ((int upTo, int quarters) in dc ? DcBands : AcBands)
            {
                if (chargeWh < capacityWh * upTo / 1000)
                {
                    return Math.Max(1, fullWatts * quarters / 4);
                }
            }

            return 0;
        }

        /// <summary>Seconds a battery at <paramref name="chargeWh"/> needs on a charger to reach <paramref name="targetPermille"/>.</summary>
        public static long SecondsTo(long chargeWh, long capacityWh, ChargerKind kind, int targetPermille)
        {
            long target = capacityWh * Math.Clamp(targetPermille, 0, 1000) / 1000;
            long full = DrawWatts(kind);
            long seconds = 0;
            long now = chargeWh;
            foreach ((int upTo, int quarters) in Bands(kind))
            {
                long bandEnd = Math.Min(target, capacityWh * upTo / 1000);
                if (now >= bandEnd)
                {
                    continue;
                }

                long watts = Math.Max(1, full * quarters / 4);
                seconds += ((bandEnd - now) * 3600 + watts - 1) / watts;
                now = bandEnd;
            }

            return seconds;
        }

        /// <summary>
        /// How long a car stays plugged in, seconds. A stop on the way stays
        /// until the battery reaches 80 % on DC or 90 % on AC; a car parked at
        /// its destination stays for the driver's errand. Either way no longer
        /// than the bay allows (<see cref="Chargers.MaxStayMinutes"/>).
        /// </summary>
        public static long DwellSeconds(EvCar car, ChargerKind kind, long errandSeconds, bool enRoute)
        {
            long max = Chargers.MaxStayMinutes(kind) * 60L;
            if (!enRoute)
            {
                return Math.Min(max, Math.Max(0, errandSeconds));
            }

            int target = kind == ChargerKind.DcFast || kind == ChargerKind.DcHigh ? FastChargeTargetPermille : HomeTargetPermille;

            // Plugging in, paying and unplugging take a few minutes whatever the charger.
            return Math.Min(max, 5 * 60 + SecondsTo(car.ChargeWh, car.CapacityWh, kind, target));
        }

        /// <summary>Price of a charge, cents: the per-kWh tariff of the charger's kind, rounded to the cent.</summary>
        public static long FeeCents(long wh, ChargerKind kind, TransportRules rules)
        {
            long perKwh = kind == ChargerKind.DcFast || kind == ChargerKind.DcHigh ? rules.DcChargingFeePerKwhCents : rules.AcChargingFeePerKwhCents;
            return (wh * perKwh + 500) / 1000;
        }
    }

    /// <summary>What electric cars have done since the game started (saved with the traffic).</summary>
    public sealed class EvStats
    {
        /// <summary>Trips made by electric cars.</summary>
        public int Trips;

        /// <summary>Cars that plugged in at a kerb charger: at the destination, or as a stop on the way.</summary>
        public int DestinationCharges;
        public int ChargingStops;

        /// <summary>Drivers who wanted a charger and found none free in reach: unmet demand for chargers.</summary>
        public int NoFreeCharger;

        /// <summary>Cars that ran flat on the road and had to be recovered.</summary>
        public int Stranded;

        /// <summary>Energy charged, Wh: at the kerb (municipal, paid), at home, at work and outside the city.</summary>
        public long PublicWh;
        public long HomeWh;
        public long WorkWh;
        public long ElsewhereWh;

        /// <summary>Charging fees paid to the municipality, cents.</summary>
        public long FeesCents;
    }

    /// <summary>
    /// The electric cars in town, kept between trips so each battery carries
    /// its charge from one trip to the next. Cars charge at home overnight
    /// (or whenever they stand idle) if they have a wallbox, at work during a
    /// long stay if their workplace has chargers, and otherwise at the kerb.
    /// Drawn from seeded hashes, so a game replays the same.
    /// </summary>
    public sealed class EvFleet
    {
        /// <summary>An idle car waits this long before its home wallbox counts (it was not just parked for a minute).</summary>
        public const long HomeMinIdleSeconds = 30 * 60;

        /// <summary>Stays at least this long count as a working day, for work charging.</summary>
        public const long WorkStaySeconds = 3 * 3600;

        /// <summary>Without any charger in the city, cars without a wallbox charge outside it when they stand idle this long.</summary>
        public const long ElsewhereIdleSeconds = 8 * 3600;

        readonly List<EvCar> m_Cars = new List<EvCar>();
        readonly uint m_Seed;
        (long capacityWh, int whPerKm)[] m_Models = { (EvBattery.DefaultCapacityWh, EvBattery.DefaultWhPerKm) };

        public EvFleet(uint seed = 1)
        {
            m_Seed = seed;
        }

        public IReadOnlyList<EvCar> Cars => m_Cars;
        public EvStats Stats { get; } = new EvStats();

        /// <summary>The battery cars new ones are drawn from (see <see cref="SetModels"/>), saved with the game.</summary>
        public IReadOnlyList<(long capacityWh, int whPerKm)> Models => m_Models;

        /// <summary>
        /// The battery cars new ones are drawn from: usable capacity and
        /// consumption (from the vehicle assets' <c>primary_per_km</c> and
        /// <c>primary_range_km</c>). Empty keeps the default estate.
        /// </summary>
        public void SetModels(IReadOnlyList<(long capacityWh, int whPerKm)> models)
        {
            var list = new List<(long, int)>();
            if (models != null)
            {
                foreach ((long cap, int perKm) in models)
                {
                    if (cap > 0 && perKm > 0)
                    {
                        list.Add((cap, perKm));
                    }
                }
            }

            m_Models = list.Count > 0 ? list.ToArray() : new[] { (EvBattery.DefaultCapacityWh, EvBattery.DefaultWhPerKm) };
        }

        public EvCar this[int id] => id >= 0 && id < m_Cars.Count ? m_Cars[id] : null;

        public int CountIn(EvState state)
        {
            int n = 0;
            foreach (EvCar c in m_Cars)
            {
                if (c.State == state) n++;
            }

            return n;
        }

        /// <summary>
        /// A car for a trip at <paramref name="tick"/>: one of the idle cars
        /// (picked by <paramref name="draw"/>), topped up for the time it stood
        /// idle, or a new one when all are out.
        /// </summary>
        public EvCar Take(ulong tick, uint draw, TransportRules rules, bool cityHasChargers)
        {
            int idle = CountIn(EvState.Idle);
            EvCar car = null;
            if (idle > 0)
            {
                int pick = (int)(draw % (uint)idle);
                foreach (EvCar c in m_Cars)
                {
                    if (c.State == EvState.Idle && pick-- == 0)
                    {
                        car = c;
                        break;
                    }
                }

                ChargeWhileIdle(car, tick, cityHasChargers);
            }
            else
            {
                car = Add(rules);
            }

            car.State = EvState.Driving;
            car.Trips++;
            Stats.Trips++;
            return car;
        }

        /// <summary>A new car: a model, a wallbox at home and a charger at work by the ruleset's shares, a charge between 35 % and 95 %.</summary>
        public EvCar Add(TransportRules rules)
        {
            int id = m_Cars.Count;
            ulong h = Hash(m_Seed, (ulong)id);
            (long cap, int perKm) = m_Models[(int)(h % (ulong)m_Models.Length)];
            var car = new EvCar
            {
                Id = id,
                CapacityWh = cap,
                WhPerKm = perKm,
                HomeCharger = (int)((h >> 8) % 100) < rules.HomeChargerPercent,
                WorkCharger = (int)((h >> 16) % 100) < rules.WorkChargerPercent,
                State = EvState.Idle,
            };
            car.ChargeWh = cap * (350 + (int)((h >> 24) % 601)) / 1000;
            m_Cars.Add(car);
            return car;
        }

        /// <summary>Home charging for the time a car stood idle (7.4 kW wallbox to 90 %), or outside the city when it has no chargers at all.</summary>
        public void ChargeWhileIdle(EvCar car, ulong tick, bool cityHasChargers)
        {
            long seconds = tick > car.IdleSince ? (long)((tick - car.IdleSince) / (ulong)SimConstants.TicksPerSecond) : 0;
            if (car.HomeCharger)
            {
                if (seconds >= HomeMinIdleSeconds)
                {
                    long wh = EvBattery.Charge(car.ChargeWh, car.CapacityWh, ChargerKind.AcSlow, seconds, EvBattery.HomeTargetPermille);
                    car.ChargeWh += wh;
                    Stats.HomeWh += wh;
                }
            }
            else if (!cityHasChargers && seconds >= ElsewhereIdleSeconds && car.Permille < EvBattery.FastChargeTargetPermille)
            {
                long wh = car.CapacityWh * EvBattery.FastChargeTargetPermille / 1000 - car.ChargeWh;
                car.ChargeWh += wh;
                Stats.ElsewhereWh += wh;
            }
        }

        /// <summary>A long stay in an ordinary bay: the workplace's own 7.4 kW charger, if it has one.</summary>
        public void ChargeAtWork(EvCar car, long staySeconds)
        {
            if (!car.WorkCharger || staySeconds < WorkStaySeconds)
            {
                return;
            }

            long wh = EvBattery.Charge(car.ChargeWh, car.CapacityWh, ChargerKind.AcSlow, staySeconds, EvBattery.HomeTargetPermille);
            car.ChargeWh += wh;
            Stats.WorkWh += wh;
        }

        /// <summary>The car is back home (or left where it is), free for its next trip.</summary>
        public void Release(EvCar car, ulong tick)
        {
            car.State = EvState.Idle;
            car.IdleSince = tick;
        }

        /// <summary>Recovered after running flat: towed to a charger and given enough for 30 % before it is back.</summary>
        public void Recover(EvCar car, ulong tick)
        {
            long wh = Math.Max(0, car.CapacityWh * 300 / 1000 - car.ChargeWh);
            car.ChargeWh += wh;
            Stats.ElsewhereWh += wh;
            Release(car, tick);
        }

        public void Clear()
        {
            m_Cars.Clear();
        }

        /// <summary>SplitMix64 of the seed and a number: the same everywhere.</summary>
        public static ulong Hash(uint seed, ulong n)
        {
            ulong z = n + 0x9E3779B97F4A7C15UL * (seed + 1UL);
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    /// <summary>
    /// What the kerb chargers draw from the grid and whether they have power,
    /// shared between the parking simulation (which plugs cars in) and the
    /// utility solve (which feeds them). Keyed by the parking lane's road lane key.
    /// </summary>
    public static class ChargingGrid
    {
        static readonly SortedDictionary<long, long> s_Watts = new SortedDictionary<long, long>();
        static readonly HashSet<long> s_Unpowered = new HashSet<long>();

        /// <summary>Set by the utility solve: false until power has been worked out, when every charger counts as powered.</summary>
        public static bool Solved { get; private set; }

        /// <summary>Whether the chargers of a parking lane have power.</summary>
        public static bool IsPowered(long laneKey) => !Solved || !s_Unpowered.Contains(laneKey);

        /// <summary>From the utility solve: which parking lanes' chargers are without power.</summary>
        public static void SetPower(IEnumerable<long> unpowered)
        {
            s_Unpowered.Clear();
            foreach (long key in unpowered)
            {
                s_Unpowered.Add(key);
            }

            Solved = true;
        }

        /// <summary>Whether cars are being simulated at all: then the solve uses the measured draw instead of an average.</summary>
        public static bool Live { get; set; }

        /// <summary>Watts cars plugged in on a parking lane draw now.</summary>
        public static long WattsOn(long laneKey) => s_Watts.TryGetValue(laneKey, out long w) ? w : 0;

        public static long TotalWatts
        {
            get
            {
                long n = 0;
                foreach (long w in s_Watts.Values) n += w;
                return n;
            }
        }

        public static void Plug(long laneKey, long watts)
        {
            s_Watts.TryGetValue(laneKey, out long w);
            s_Watts[laneKey] = w + watts;
        }

        public static void Unplug(long laneKey, long watts)
        {
            if (!s_Watts.TryGetValue(laneKey, out long w))
            {
                return;
            }

            w -= watts;
            if (w > 0)
            {
                s_Watts[laneKey] = w;
            }
            else
            {
                s_Watts.Remove(laneKey);
            }
        }

        /// <summary>Unplugs every car (a loaded game plugs its own back in); power stays as the last solve left it.</summary>
        public static void ClearLoad() => s_Watts.Clear();

        /// <summary>A new game: no load, power not worked out yet.</summary>
        public static void Clear()
        {
            s_Watts.Clear();
            s_Unpowered.Clear();
            Solved = false;
            Live = false;
        }
    }
}
