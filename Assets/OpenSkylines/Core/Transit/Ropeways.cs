using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// A kind of aerial cable car (issue #196): a detachable gondola whose
    /// cabins leave the stations every few seconds, unclip from the haul rope
    /// to creep through each station with their doors open, and clip on again.
    /// Figures from urban gondolas (La Paz, Medellín, Koblenz, London, Lisbon
    /// Parque das Nações) and the makers' data sheets.
    /// </summary>
    public sealed class RopewayType
    {
        public string Id;

        /// <summary>English, translated when shown.</summary>
        public string Name;

        /// <summary>People a cabin carries.</summary>
        public int CabinSeats;

        /// <summary>Speed on the rope, metres a second.</summary>
        public float LineSpeed;

        /// <summary>Seconds between cabins leaving a station.</summary>
        public int CabinIntervalSeconds;

        /// <summary>Seconds a cabin takes through a station: slowing down, doors open, speeding up.</summary>
        public float StationSeconds;

        /// <summary>A station's footprint, metres: along the line and across it.</summary>
        public float StationLength;
        public float StationWidth;

        /// <summary>Height of the rope above a station's floor, metres.</summary>
        public float StationRopeHeight;

        /// <summary>A tower's usual and greatest height, metres.</summary>
        public float TowerHeight;
        public float MaxTowerHeight;

        /// <summary>Longest span between two supports, metres (horizontal).</summary>
        public float MaxSpanMetres;

        /// <summary>Least clearance under a cabin over the ground, metres.</summary>
        public float MinClearance;

        /// <summary>Steepest span, rise over run.</summary>
        public float MaxGradient;

        /// <summary>Sag of a loaded rope in the middle of a span, as a share of its length.</summary>
        public float SagRatio;

        /// <summary>Metres between the rope going out and the rope coming back.</summary>
        public float RopeGauge;

        /// <summary>Stations of a line stand at least this far apart, metres.</summary>
        public float MinStationSpacing;

        /// <summary>Stations a line may have, both ends included.</summary>
        public int MaxStations;

        /// <summary>Opening hours, minutes after midnight, every day.</summary>
        public int OpenMinute;
        public int CloseMinute;

        /// <summary>Building costs, cents: per metre of line (rope, cabins, drives), per tower, per station.</summary>
        public long CostPerMetreCents;
        public long TowerCents;
        public long StationCents;

        /// <summary>Running costs a year, cents: per metre of line, per station (staff, power, the yearly rope inspection).</summary>
        public long UpkeepPerMetreYearCents;
        public long StationUpkeepYearCents;

        /// <summary>Staff per station.</summary>
        public int JobsPerStation;

        /// <summary>People an hour each way.</summary>
        public int CapacityPerHour => CabinIntervalSeconds <= 0 ? 0 : CabinSeats * 3600 / CabinIntervalSeconds;

        /// <summary>Seconds between cabins at a minute of the day; 0 when closed.</summary>
        public int HeadwayAt(int minuteOfDay) =>
            minuteOfDay >= OpenMinute && minuteOfDay < CloseMinute ? CabinIntervalSeconds : 0;
    }

    /// <summary>The cable cars of the base game. Content definitions will replace this table, as for the other transport facilities.</summary>
    public static class RopewayCatalog
    {
        public const string Gondola = "cable.gondola";
        public const string Tricable = "cable.tricable";

        public static readonly IReadOnlyList<RopewayType> Types = new List<RopewayType>
        {
            new RopewayType
            {
                Id = Gondola, Name = Translations.Mark("Gondola lift, 10-seat cabins"),
                CabinSeats = 10, LineSpeed = 6f, CabinIntervalSeconds = 12, StationSeconds = 50f,
                StationLength = 36f, StationWidth = 14f, StationRopeHeight = 6f,
                TowerHeight = 20f, MaxTowerHeight = 60f, MaxSpanMetres = 600f, MinClearance = 8f,
                MaxGradient = 1f, SagRatio = 0.03f, RopeGauge = 5.5f, MinStationSpacing = 150f, MaxStations = 8,
                OpenMinute = 7 * 60, CloseMinute = 23 * 60,
                CostPerMetreCents = 900_000, TowerCents = 35_000_000, StationCents = 400_000_000,
                UpkeepPerMetreYearCents = 25_000, StationUpkeepYearCents = 40_000_000, JobsPerStation = 8,
            },
            new RopewayType
            {
                Id = Tricable, Name = Translations.Mark("Tricable gondola, 30-seat cabins"),
                CabinSeats = 30, LineSpeed = 7.5f, CabinIntervalSeconds = 30, StationSeconds = 60f,
                StationLength = 50f, StationWidth = 20f, StationRopeHeight = 8f,
                TowerHeight = 40f, MaxTowerHeight = 120f, MaxSpanMetres = 2500f, MinClearance = 10f,
                MaxGradient = 1f, SagRatio = 0.04f, RopeGauge = 7f, MinStationSpacing = 300f, MaxStations = 6,
                OpenMinute = 7 * 60, CloseMinute = 23 * 60,
                CostPerMetreCents = 2_000_000, TowerCents = 250_000_000, StationCents = 800_000_000,
                UpkeepPerMetreYearCents = 50_000, StationUpkeepYearCents = 60_000_000, JobsPerStation = 10,
            },
        };

        public static RopewayType Type(string id)
        {
            foreach (RopewayType t in Types)
            {
                if (t.Id == id)
                {
                    return t;
                }
            }

            return null;
        }
    }

    /// <summary>A point the rope rests on: a station or a tower. <see cref="Y"/> is the rope's height there.</summary>
    public struct RopewaySupport
    {
        public float X;
        public float Y;
        public float Z;
        public bool Station;

        public RopewaySupport(float x, float y, float z, bool station)
        {
            X = x;
            Y = y;
            Z = z;
            Station = station;
        }
    }

    /// <summary>
    /// Where a cable car line's towers go, from its stations and the ground:
    /// the rope runs straight from support to support (sagging a little), and a
    /// tower stands wherever it would otherwise come closer to the ground than
    /// the clearance, or span further than the rope may. Towers go as far on
    /// as they can, as short as they can. Deterministic: the same stations on
    /// the same ground give the same towers.
    /// </summary>
    public sealed class RopewayLayout
    {
        /// <summary>Metres between ground samples and between places tried for a tower.</summary>
        public const float Step = 10f;

        /// <summary>Metres a tower may be raised by at a time.</summary>
        public const float TowerStep = 5f;

        /// <summary>Longest a line may be between two stations, metres.</summary>
        public const float MaxSectionMetres = 8000f;

        /// <summary>Metres beyond the usual height a tower may have before a taller one is looked for further on.</summary>
        public const float OrdinaryTowerExtra = 15f;

        /// <summary>Metres from a station over which the rope comes down from the full clearance to the platform.</summary>
        public const float ApproachMetres = 120f;

        /// <summary>
        /// Least clearance under the rope at a distance from a station's middle:
        /// the full <see cref="RopewayType.MinClearance"/> from
        /// <see cref="ApproachMetres"/> on, less on the way in (as over a
        /// station's fenced forecourt).
        /// </summary>
        public static float RequiredClearance(RopewayType type, float fromStation)
        {
            float low = type.StationRopeHeight * 0.5f;
            return fromStation >= ApproachMetres ? type.MinClearance : low + (type.MinClearance - low) * Math.Max(0f, fromStation) / ApproachMetres;
        }

        /// <summary>Stations and towers in order along the line.</summary>
        public readonly List<RopewaySupport> Supports = new List<RopewaySupport>();

        /// <summary>Metres of rope (one way) from each station to the next.</summary>
        public readonly List<float> SectionMetres = new List<float>();

        /// <summary>Why it cannot be built (English, marked for translation), or null.</summary>
        public string Problem;

        /// <summary>The section (from station i to i + 1) the problem is in, or -1.</summary>
        public int ProblemSection = -1;

        public bool Ok => Problem == null;

        public int Stations
        {
            get
            {
                int n = 0;
                foreach (RopewaySupport s in Supports) if (s.Station) n++;
                return n;
            }
        }

        public int Towers => Supports.Count - Stations;

        /// <summary>Metres of line, one way.</summary>
        public float RopeMetres
        {
            get
            {
                float m = 0f;
                foreach (float s in SectionMetres) m += s;
                return m;
            }
        }

        /// <summary>What it costs to build, cents.</summary>
        public long BuildCents(RopewayType type) =>
            (long)Math.Round(RopeMetres) * type.CostPerMetreCents + Towers * type.TowerCents + Stations * type.StationCents;

        /// <summary>What it costs to run a year, cents.</summary>
        public long UpkeepYearCents(RopewayType type) =>
            (long)Math.Round(RopeMetres) * type.UpkeepPerMetreYearCents + Stations * type.StationUpkeepYearCents;

        /// <summary>The layout of a line as built, from its supports (stations and towers in order).</summary>
        public static RopewayLayout Of(IReadOnlyList<RopewaySupport> supports)
        {
            var layout = new RopewayLayout();
            float metres = 0f;
            for (int i = 0; i < supports.Count; i++)
            {
                layout.Supports.Add(supports[i]);
                if (i == 0)
                {
                    continue;
                }

                float dx = supports[i].X - supports[i - 1].X, dy = supports[i].Y - supports[i - 1].Y, dz = supports[i].Z - supports[i - 1].Z;
                metres += (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (supports[i].Station)
                {
                    layout.SectionMetres.Add(metres);
                    metres = 0f;
                }
            }

            return layout;
        }

        /// <summary>
        /// Lays a line out through stations (x, z) over the ground
        /// (<paramref name="ground"/>: height at x, z; pass the water surface
        /// where it is higher). Always returns a layout; check <see cref="Problem"/>.
        /// </summary>
        public static RopewayLayout Plan(RopewayType type, IReadOnlyList<(float x, float z)> stations, Func<float, float, float> ground)
        {
            var layout = new RopewayLayout();
            if (type == null)
            {
                layout.Problem = Translations.Mark("Unknown cable car type.");
                return layout;
            }

            if (stations == null || stations.Count < 2)
            {
                layout.Problem = Translations.Mark("A cable car needs at least two stations.");
                return layout;
            }

            if (stations.Count > type.MaxStations)
            {
                layout.Problem = Translations.Mark("Too many stations for this cable car.");
                return layout;
            }

            for (int i = 0; i + 1 < stations.Count; i++)
            {
                (float ax, float az) = stations[i];
                (float bx, float bz) = stations[i + 1];
                float dx = bx - ax, dz = bz - az;
                float length = (float)Math.Sqrt(dx * dx + dz * dz);
                if (length < type.MinStationSpacing)
                {
                    layout.Fail(Translations.Mark("Two stations are too close together."), i);
                    return layout;
                }

                if (length > MaxSectionMetres)
                {
                    layout.Fail(Translations.Mark("Two stations are too far apart."), i);
                    return layout;
                }

                if (i > 0 && Turn(stations[i - 1], stations[i], stations[i + 1]) > 0.5f * Math.PI)
                {
                    // A station turns the rope round a wheel; a hairpin back the way it came is not on.
                    layout.Fail(Translations.Mark("The line turns back on itself at a station."), i);
                    return layout;
                }
            }

            for (int i = 0; i + 1 < stations.Count; i++)
            {
                if (!layout.PlanSection(type, stations[i], stations[i + 1], ground, i))
                {
                    return layout;
                }
            }

            return layout;
        }

        static float Turn((float x, float z) a, (float x, float z) b, (float x, float z) c)
        {
            double h1 = Math.Atan2(b.x - a.x, b.z - a.z), h2 = Math.Atan2(c.x - b.x, c.z - b.z);
            double d = Math.Abs(h2 - h1) % (2 * Math.PI);
            return (float)(d > Math.PI ? 2 * Math.PI - d : d);
        }

        void Fail(string problem, int section)
        {
            Problem = problem;
            ProblemSection = section;
        }

        // A support in the section's own frame: s metres along it, rope height y.
        struct Point
        {
            public float S;
            public float Y;
        }

        bool PlanSection(RopewayType type, (float x, float z) a, (float x, float z) b, Func<float, float, float> ground, int section)
        {
            float dx = b.x - a.x, dz = b.z - a.z;
            float length = (float)Math.Sqrt(dx * dx + dz * dz);
            float ux = dx / length, uz = dz / length;
            float GroundAt(float s) => ground(a.x + ux * s, a.z + uz * s);

            var start = new Point { S = 0f, Y = GroundAt(0f) + type.StationRopeHeight };
            var end = new Point { S = length, Y = GroundAt(length) + type.StationRopeHeight };
            if (section == 0)
            {
                Supports.Add(new RopewaySupport(a.x, start.Y, a.z, true));
            }

            // Inside a station the rope is at the platform; on the way in it comes down to it.
            float apron = type.StationLength * 0.5f;
            bool Clear(Point p, Point q)
            {
                float span = q.S - p.S;
                if (span > type.MaxSpanMetres + 0.01f || Math.Abs(q.Y - p.Y) > span * type.MaxGradient)
                {
                    return false;
                }

                float sag = type.SagRatio * span;
                int samples = Math.Max(2, (int)Math.Ceiling(span / Step));
                for (int k = 1; k < samples; k++)
                {
                    float t = k / (float)samples;
                    float s = p.S + span * t;
                    float fromStation = Math.Min(s, length - s);
                    if (fromStation < apron)
                    {
                        continue;
                    }

                    float rope = p.Y + (q.Y - p.Y) * t - 4f * sag * t * (1f - t);
                    if (rope - GroundAt(s) < RequiredClearance(type, fromStation))
                    {
                        return false;
                    }
                }

                return true;
            }

            Point at = start;
            float metres = 0f;
            for (int guard = 0; guard < 4096; guard++)
            {
                if (Clear(at, end))
                {
                    metres += Distance(at, end);
                    Supports.Add(new RopewaySupport(b.x, end.Y, b.z, true));
                    SectionMetres.Add(metres);
                    return true;
                }

                // The furthest place on for a tower of ordinary height, as short as it can be there;
                // only where none will do, the furthest for a taller one.
                bool found = false;
                Point next = default;
                float far = Math.Min(at.S + type.MaxSpanMetres, length - apron - Step);
                for (int pass = 0; pass < 2 && !found; pass++)
                {
                    float tallest = pass == 0 ? Math.Min(type.MaxTowerHeight, type.TowerHeight + OrdinaryTowerExtra) : type.MaxTowerHeight;
                    for (float s = (float)Math.Floor(far / Step) * Step; s >= at.S + Step && !found; s -= Step)
                    {
                        float g = GroundAt(s);
                        for (float h = type.TowerHeight; h <= tallest + 0.01f; h += TowerStep)
                        {
                            var p = new Point { S = s, Y = g + h };
                            if (Clear(at, p))
                            {
                                next = p;
                                found = true;
                                break;
                            }
                        }
                    }
                }

                if (!found)
                {
                    Fail(Translations.Mark("The ground is too steep or rough for the rope here."), section);
                    return false;
                }

                metres += Distance(at, next);
                Supports.Add(new RopewaySupport(a.x + ux * next.S, next.Y, a.z + uz * next.S, false));
                at = next;
            }

            Fail(Translations.Mark("The ground is too steep or rough for the rope here."), section);
            return false;
        }

        static float Distance(Point p, Point q)
        {
            float s = q.S - p.S, y = q.Y - p.Y;
            return (float)Math.Sqrt(s * s + y * y);
        }
    }

    /// <summary>
    /// A cable car line in motion: the cabins go round and round, out on one
    /// rope and back on the other, so where each is follows from the clock
    /// alone (nothing to save). Also the line as passengers see it, for the
    /// journey planner.
    /// </summary>
    public sealed class RopewayRun
    {
        struct Piece
        {
            public RopewaySupport From;
            public RopewaySupport To;
            public float Seconds;
            public float Sag;
        }

        readonly List<Piece> m_Pieces = new List<Piece>();
        readonly RopewayType m_Type;

        /// <summary>Seconds for a cabin to go all the way round.</summary>
        public float CycleSeconds { get; }

        /// <summary>Cabins on the rope.</summary>
        public int Cabins { get; }

        public RopewayRun(RopewayType type, IReadOnlyList<RopewaySupport> supports)
        {
            m_Type = type;
            if (type == null || supports == null || supports.Count < 2)
            {
                return;
            }

            var outward = new List<RopewaySupport>(supports);
            var back = new List<RopewaySupport>(supports);
            back.Reverse();
            AddDirection(outward);
            AddDirection(back);
            float total = 0f;
            foreach (Piece p in m_Pieces) total += p.Seconds;
            CycleSeconds = total;
            Cabins = type.CabinIntervalSeconds > 0 ? Math.Max(2, (int)(total / type.CabinIntervalSeconds)) : 0;
        }

        // One way along the supports, on the right-hand rope: through each station slowly, along each span at line speed.
        void AddDirection(List<RopewaySupport> s)
        {
            float half = m_Type.RopeGauge * 0.5f, apron = m_Type.StationLength * 0.5f;
            RopewaySupport Offset(RopewaySupport p, float ux, float uz, float along) =>
                new RopewaySupport(p.X + uz * half + ux * along, p.Y, p.Z - ux * half + uz * along, p.Station);

            RopewaySupport? previous = null;
            for (int i = 0; i < s.Count; i++)
            {
                // Direction in and out of this support.
                int a = Math.Max(0, i - 1), b = Math.Min(s.Count - 1, i + 1);
                float dx = s[b].X - s[a].X, dz = s[b].Z - s[a].Z;
                float len = (float)Math.Sqrt(dx * dx + dz * dz);
                float ux = len > 0f ? dx / len : 0f, uz = len > 0f ? dz / len : 1f;
                RopewaySupport entry = s[i].Station ? Offset(s[i], ux, uz, -apron) : Offset(s[i], ux, uz, 0f);
                RopewaySupport exit = s[i].Station ? Offset(s[i], ux, uz, apron) : entry;
                if (previous.HasValue)
                {
                    float hx = entry.X - previous.Value.X, hz = entry.Z - previous.Value.Z, hy = entry.Y - previous.Value.Y;
                    float horizontal = (float)Math.Sqrt(hx * hx + hz * hz);
                    float metres = (float)Math.Sqrt(horizontal * horizontal + hy * hy);
                    m_Pieces.Add(new Piece { From = previous.Value, To = entry, Seconds = Math.Max(0.1f, metres / m_Type.LineSpeed), Sag = m_Type.SagRatio * horizontal });
                }

                if (s[i].Station)
                {
                    if (i == 0)
                    {
                        // The terminus was passed at the end of the other direction.
                        previous = exit;
                        continue;
                    }

                    // At the far end the cabin goes round the bullwheel, across to the other rope where it set off.
                    bool last = i == s.Count - 1;
                    RopewaySupport leave = last ? Offset(s[i], -ux, -uz, apron) : exit;
                    m_Pieces.Add(new Piece { From = entry, To = leave, Seconds = m_Type.StationSeconds });
                    previous = last ? (RopewaySupport?)null : exit;
                }
                else
                {
                    previous = entry;
                }
            }
        }

        /// <summary>
        /// Where cabin <paramref name="cabin"/> is after <paramref name="seconds"/>
        /// of running, and which way it
        /// faces (radians about the vertical, 0 along +Z).
        /// </summary>
        public bool CabinAt(int cabin, double seconds, out float x, out float y, out float z, out float yaw)
        {
            x = y = z = yaw = 0f;
            if (Cabins <= 0 || CycleSeconds <= 0f || m_Pieces.Count == 0)
            {
                return false;
            }

            double spacing = CycleSeconds / Cabins;
            double t = (seconds + cabin * spacing) % CycleSeconds;
            if (t < 0)
            {
                t += CycleSeconds;
            }

            foreach (Piece p in m_Pieces)
            {
                if (t > p.Seconds)
                {
                    t -= p.Seconds;
                    continue;
                }

                float f = (float)(t / p.Seconds);
                x = p.From.X + (p.To.X - p.From.X) * f;
                z = p.From.Z + (p.To.Z - p.From.Z) * f;
                y = p.From.Y + (p.To.Y - p.From.Y) * f - 4f * p.Sag * f * (1f - f);
                yaw = (float)Math.Atan2(p.To.X - p.From.X, p.To.Z - p.From.Z);
                return true;
            }

            return false;
        }

        /// <summary>
        /// The line as passengers see it: out through the stations and back
        /// (a two-way line), each section at line speed plus the time through
        /// the station at its end.
        /// </summary>
        public static TransitGraph.Line GraphLine(int lineId, RopewayType type, IReadOnlyList<long> stationKeys, IReadOnlyList<float> sectionMetres, int headwaySeconds)
        {
            var def = new TransitLine { Id = lineId, Mode = TransitMode.CableCar, Shape = LineShape.TwoWay, VehicleType = type.Id };
            def.Outbound.AddRange(stationKeys);
            var seconds = new List<float>();
            var metres = new List<float>();
            int n = sectionMetres.Count;
            for (int i = 0; i < n; i++)
            {
                metres.Add(sectionMetres[i]);
            }

            for (int i = n - 1; i >= 0; i--)
            {
                metres.Add(sectionMetres[i]);
            }

            foreach (float m in metres)
            {
                seconds.Add(m / type.LineSpeed + type.StationSeconds);
            }

            return TransitGraph.Line.Of(def, seconds, metres, headwaySeconds);
        }
    }
}
