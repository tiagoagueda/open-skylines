using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Disasters;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>What stopped a vehicle in its lane (issue #580).</summary>
    public enum RoadIncidentKind : byte
    {
        /// <summary>It skidded or hit something: a crash.</summary>
        Crash = 0,

        /// <summary>It drove into flood water too deep for it and stalled.</summary>
        FloodStall = 1,
    }

    /// <summary>How bad a crash was (issue #580): by the speed, after the power model.</summary>
    public enum RoadIncidentSeverity : byte
    {
        /// <summary>Bent metal, nobody hurt: the car is pushed aside and drives on.</summary>
        DamageOnly = 0,

        /// <summary>Someone slightly hurt.</summary>
        Injury = 1,

        /// <summary>Someone badly hurt.</summary>
        Serious = 2,

        /// <summary>Someone killed.</summary>
        Fatal = 3,
    }

    /// <summary>
    /// One vehicle stopped in its lane by an incident (issue #580): a crash, or
    /// a stall in flood water. It stands where it stopped, an obstacle the
    /// traffic behind queues at or changes lanes round, until <see cref="ClearTick"/>.
    /// </summary>
    public sealed class RoadIncident
    {
        public int Id;

        /// <summary>The traffic agent that stopped.</summary>
        public int Agent;

        public RoadIncidentKind Kind;
        public RoadIncidentSeverity Severity;

        /// <summary>Movement-clock ticks it began, and it is cleared at (<see cref="ulong.MaxValue"/> while flood water still stands over it).</summary>
        public ulong StartTick, ClearTick;

        /// <summary>Where it stopped, world X/Z.</summary>
        public float X, Z;

        /// <summary>Flood water over its lane now, and the deepest its occupants were drawn for, millimetres (stalls).</summary>
        public int WaterMm, DrawnMm;

        /// <summary>Whether its people have been drawn (a crash's casualties are taken once).</summary>
        public bool Reported;

        /// <summary>Whether the vehicle goes on when cleared (a crash with nobody hurt) rather than being towed away.</summary>
        public bool DrivesOn => Kind == RoadIncidentKind.Crash && Severity == RoadIncidentSeverity.DamageOnly;
    }

    /// <summary>
    /// Road incidents (issue #580, docs/design/DISASTERS.md "Road incidents"):
    /// how often a moving vehicle crashes on a lane, more on snow, ice or ash
    /// and in bad weather, and much more at speed; how bad a crash is; how
    /// long it blocks the lane; who of the occupants of a vehicle stalled in
    /// flood water drowns or is hurt. Rounded figures, not a fit: a few
    /// lane-blocking incidents per million vehicle-kilometres in towns, the
    /// speed's share after Nilsson's power model (crashes with the square of
    /// the speed, injuries and deaths with higher powers).
    ///
    /// Deterministic: each lane's draw is keyed by (world seed,
    /// <see cref="Stream"/>, the tick, the lane), never by entity order.
    /// </summary>
    public static class RoadIncidentRules
    {
        /// <summary>Random stream of the incidents. Never reuse it.</summary>
        public const uint Stream = 0xC4A5_0580u;

        /// <summary>Lane-blocking incidents per vehicle-kilometre on a dry road at <see cref="ReferenceSpeedMs"/>.</summary>
        public const double BasePerKm = 2e-6;

        /// <summary>The speed the base rate is for, m/s (50 km/h).</summary>
        public const float ReferenceSpeedMs = 13.9f;

        /// <summary>Slower than this nothing is drawn (a vehicle crawling in a queue), m/s.</summary>
        public const float MinSpeedMs = 2f;

        /// <summary>How many times likelier at the most slippery (packed snow, ice, deep ash), and in the worst weather.</summary>
        public const double SurfaceFactorPerLoss = 10.0, WeatherFactorPerLoss = 3.0;

        /// <summary>
        /// How many times likelier a crash is on a lane whose snow, ice or ash
        /// takes <paramref name="lossPermille"/> of the speed (TrafficNetwork's
        /// snow loss, which counts the ash too), in weather that leaves
        /// <paramref name="weatherSpeedFactor"/> of it (rain, fog).
        /// </summary>
        public static double SurfaceFactor(int lossPermille, float weatherSpeedFactor)
        {
            double loss = Math.Max(0, Math.Min(1000, lossPermille)) / 1000.0;
            double weather = float.IsNaN(weatherSpeedFactor) ? 0 : 1.0 - Math.Max(0f, Math.Min(1f, weatherSpeedFactor));
            return (1.0 + SurfaceFactorPerLoss * loss) * (1.0 + WeatherFactorPerLoss * weather);
        }

        /// <summary>The speed's share: the square of the speed against the reference, from <see cref="MinSpeedMs"/>, at most 6.</summary>
        public static double SpeedFactor(float speedMs)
        {
            if (!(speedMs >= MinSpeedMs)) return 0;
            double r = speedMs / ReferenceSpeedMs;
            return Math.Min(6.0, r * r);
        }

        /// <summary>Incidents per kilometre for a vehicle at <paramref name="speedMs"/> on this surface, in this weather.</summary>
        public static double RatePerKm(float speedMs, int lossPermille, float weatherSpeedFactor) =>
            BasePerKm * SpeedFactor(speedMs) * SurfaceFactor(lossPermille, weatherSpeedFactor);

        /// <summary>The expected incidents of a vehicle driving <paramref name="seconds"/> at <paramref name="speedMs"/> (its share of a lane's draw).</summary>
        public static double Expected(float speedMs, int lossPermille, float weatherSpeedFactor, double seconds) =>
            !(seconds > 0) ? 0 : RatePerKm(speedMs, lossPermille, weatherSpeedFactor) * speedMs * seconds / 1000.0;

        /// <summary>The chance of at least one incident when <paramref name="expected"/> are expected.</summary>
        public static double ChanceOf(double expected) => !(expected > 0) ? 0 : 1.0 - Math.Exp(-expected);

        /// <summary>
        /// One lane's draw at a tick: whether it has an incident when
        /// <paramref name="expected"/> are expected over it, and two more
        /// uniform numbers (which vehicle, how bad).
        /// </summary>
        public static bool Strikes(uint seed, ulong tick, int lane, double expected, out double pick, out double severity)
        {
            pick = severity = 0;
            if (!(expected > 0) || lane < 0) return false;
            DisasterRandom random = DisasterRandom.For(seed, Stream, (long)tick, (ulong)lane);
            if (!(random.NextDouble() < ChanceOf(expected))) return false;
            pick = random.NextDouble();
            severity = random.NextDouble();
            return true;
        }

        /// <summary>
        /// Which of a lane's vehicles has the incident, by each one's expected
        /// share (<paramref name="shares"/>, in the lane's order front first)
        /// and a uniform <paramref name="u"/>; -1 when none has any.
        /// </summary>
        public static int Pick(IReadOnlyList<double> shares, double u)
        {
            if (shares == null) return -1;
            double total = 0;
            for (int i = 0; i < shares.Count; i++) total += Math.Max(0, shares[i]);
            if (!(total > 0)) return -1;
            double at = u * total, run = 0;
            int last = -1;
            for (int i = 0; i < shares.Count; i++)
            {
                if (!(shares[i] > 0)) continue;
                last = i;
                run += shares[i];
                if (at < run) return i;
            }

            return last;
        }

        /// <summary>
        /// How bad a crash at <paramref name="speedMs"/> is, by a uniform
        /// <paramref name="u"/>: a quarter hurt someone at 50 km/h (with the
        /// square of the speed, 5 % to 60 %), a tenth of those badly (with the
        /// cube, 2 % to 50 %), a tenth of the bad ones kill (with the square, 1 % to 50 %).
        /// </summary>
        public static RoadIncidentSeverity SeverityOf(float speedMs, double u)
        {
            double r = Math.Max(0, speedMs) / ReferenceSpeedMs;
            double injury = Clamp(0.25 * r * r, 0.05, 0.6);
            double serious = injury * Clamp(0.1 * r * r * r, 0.02, 0.5);
            double fatal = serious * Clamp(0.1 * r * r, 0.01, 0.5);
            return u < fatal ? RoadIncidentSeverity.Fatal
                : u < serious ? RoadIncidentSeverity.Serious
                : u < injury ? RoadIncidentSeverity.Injury
                : RoadIncidentSeverity.DamageOnly;
        }

        /// <summary>How long a crash blocks its lane, minutes: the cars pushed aside, the hurt taken away, the dead's scene examined.</summary>
        public static int ClearMinutes(RoadIncidentSeverity severity) => severity switch
        {
            RoadIncidentSeverity.DamageOnly => 15,
            RoadIncidentSeverity.Injury => 35,
            RoadIncidentSeverity.Serious => 60,
            _ => 120,
        };

        /// <summary>A vehicle stalled in flood water is towed away this long after the water falls below what it could drive through, minutes.</summary>
        public const int TowMinutes = 30;

        /// <summary>Movement-clock ticks in so many minutes.</summary>
        public static ulong Ticks(int minutes) => (ulong)Math.Max(0, minutes) * 60UL * SimConstants.TicksPerSecond;

        /// <summary>The people a crash kills and hurts, and whether the first of the hurt is critical.</summary>
        public static void Victims(RoadIncidentSeverity severity, out int killed, out int hurt, out bool critical)
        {
            killed = severity == RoadIncidentSeverity.Fatal ? 1 : 0;
            hurt = severity switch
            {
                RoadIncidentSeverity.Injury => 1,
                RoadIncidentSeverity.Serious => 2,
                RoadIncidentSeverity.Fatal => 1,
                _ => 0,
            };
            critical = severity >= RoadIncidentSeverity.Serious;
        }

        /// <summary>People in a vehicle on the road: a car's driver and, one time in three, a passenger; a bus's riders, rounded.</summary>
        public static int Occupants(bool bus, double u) => bus ? 10 : u < 1.0 / 3.0 ? 2 : 1;

        static double Clamp(double v, double lo, double hi) => v < lo ? lo : v > hi ? hi : v;
    }

    /// <summary>
    /// The vehicles stopped in their lanes by incidents now (issue #580), by
    /// agent, with the totals; saved by the traffic's incidents section.
    /// </summary>
    public sealed class RoadIncidentLog
    {
        /// <summary>1: the incidents and totals; 2: and the squares' last crash notices; 3: and the places of past incidents.</summary>
        public const byte Format = 3;

        /// <summary>Where the incidents of late happened (issue #683, the accident blackspots map mode).</summary>
        public AccidentHistory History { get; } = new AccidentHistory();

        /// <summary>Most incidents a save may hold.</summary>
        public const int MaxIncidents = 100_000;

        readonly SortedDictionary<int, RoadIncident> m_ByAgent = new SortedDictionary<int, RoadIncident>();

        public int NextId { get; private set; } = 1;

        /// <summary>Totals since the game began: crashes, stalls in flood water, and the vehicles towed away.</summary>
        public int Crashes, FloodStalls, TowedAway;

        public int Count => m_ByAgent.Count;

        /// <summary>Incidents in agent order.</summary>
        public IEnumerable<RoadIncident> All => m_ByAgent.Values;

        public bool Has(int agent) => m_ByAgent.ContainsKey(agent);

        public RoadIncident Of(int agent) => m_ByAgent.TryGetValue(agent, out RoadIncident i) ? i : null;

        /// <summary>A new incident of an agent not already stopped; null if it is.</summary>
        public RoadIncident Begin(int agent, RoadIncidentKind kind, RoadIncidentSeverity severity, ulong tick, ulong clearTick, float x, float z, int waterMm = 0)
        {
            if (m_ByAgent.ContainsKey(agent)) return null;
            var i = new RoadIncident
            {
                Id = NextId++, Agent = agent, Kind = kind, Severity = severity, StartTick = tick, ClearTick = clearTick, X = x, Z = z, WaterMm = waterMm,
            };
            m_ByAgent[agent] = i;
            if (kind == RoadIncidentKind.Crash) Crashes++;
            else FloodStalls++;
            History.Add(new AccidentRecord(x, z, kind, severity, tick));
            return i;
        }

        public bool End(int agent) => m_ByAgent.Remove(agent);

        /// <summary>The agents of incidents, in order (to walk while ending some).</summary>
        public List<int> Agents() => new List<int>(m_ByAgent.Keys);

        public void Clear() => m_ByAgent.Clear();

        /// <summary>Crash notices go out at most once an hour in each square this wide, metres.</summary>
        public const float NoticeCellM = 1000f;

        /// <summary>A square's notice is forgotten this long after it, hours.</summary>
        public const long NoticeKeptHours = 24;

        readonly SortedDictionary<long, long> m_NoticeHour = new SortedDictionary<long, long>();

        /// <summary>The square of <see cref="NoticeCellM"/> a point is in.</summary>
        public static long NoticeKey(float x, float z) =>
            ((long)(int)Math.Floor(x / NoticeCellM) << 32) ^ (uint)(int)Math.Floor(z / NoticeCellM);

        /// <summary>
        /// Whether a crash at (x, z) in calendar hour <paramref name="hour"/>
        /// gets a notice: not if its square had one this same hour. Records it
        /// when it does.
        /// </summary>
        public bool NoticeDue(float x, float z, long hour)
        {
            long key = NoticeKey(x, z);
            if (m_NoticeHour.TryGetValue(key, out long last) && last == hour) return false;
            m_NoticeHour[key] = hour;
            if (m_NoticeHour.Count > 64)
            {
                var old = new List<long>();
                foreach (KeyValuePair<long, long> p in m_NoticeHour)
                {
                    if (hour - p.Value >= NoticeKeptHours) old.Add(p.Key);
                }

                foreach (long k in old) m_NoticeHour.Remove(k);
            }

            return true;
        }

        public void Write(BinaryWriter w)
        {
            w.Write(Format);
            w.Write(NextId);
            w.Write(Crashes);
            w.Write(FloodStalls);
            w.Write(TowedAway);
            w.Write(m_ByAgent.Count);
            foreach (RoadIncident i in m_ByAgent.Values)
            {
                w.Write(i.Id);
                w.Write(i.Agent);
                w.Write((byte)i.Kind);
                w.Write((byte)i.Severity);
                w.Write(i.StartTick);
                w.Write(i.ClearTick);
                w.Write(i.X);
                w.Write(i.Z);
                w.Write(i.WaterMm);
                w.Write(i.DrawnMm);
                w.Write(i.Reported);
            }

            // Format 2: the squares' last crash notices.
            w.Write(m_NoticeHour.Count);
            foreach (KeyValuePair<long, long> p in m_NoticeHour)
            {
                w.Write(p.Key);
                w.Write(p.Value);
            }

            // Format 3: where the incidents of late happened.
            History.Write(w);
        }

        public static RoadIncidentLog Read(BinaryReader r)
        {
            byte format = r.ReadByte();
            if (format < 1 || format > Format) throw new InvalidDataException("Road incidents format " + format + " is not one this game reads.");
            var log = new RoadIncidentLog { NextId = r.ReadInt32(), Crashes = r.ReadInt32(), FloodStalls = r.ReadInt32(), TowedAway = r.ReadInt32() };
            int n = r.ReadInt32();
            if (n < 0 || n > MaxIncidents) throw new InvalidDataException("The road incidents are damaged.");
            for (int k = 0; k < n; k++)
            {
                var i = new RoadIncident
                {
                    Id = r.ReadInt32(),
                    Agent = r.ReadInt32(),
                    Kind = (RoadIncidentKind)r.ReadByte(),
                    Severity = (RoadIncidentSeverity)r.ReadByte(),
                    StartTick = r.ReadUInt64(),
                    ClearTick = r.ReadUInt64(),
                    X = r.ReadSingle(),
                    Z = r.ReadSingle(),
                    WaterMm = r.ReadInt32(),
                    DrawnMm = r.ReadInt32(),
                    Reported = r.ReadBoolean(),
                };
                if (i.Kind > RoadIncidentKind.FloodStall || i.Severity > RoadIncidentSeverity.Fatal) throw new InvalidDataException("A road incident is damaged.");
                log.m_ByAgent[i.Agent] = i;
            }

            if (format >= 2)
            {
                int notices = r.ReadInt32();
                if (notices < 0 || notices > MaxIncidents) throw new InvalidDataException("The road incidents' notices are damaged.");
                for (int k = 0; k < notices; k++)
                {
                    long key = r.ReadInt64();
                    log.m_NoticeHour[key] = r.ReadInt64();
                }
            }

            if (format >= 3) log.History.Read(r);
            if (log.NextId < 1) log.NextId = 1;
            return log;
        }
    }
}
