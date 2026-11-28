using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Terrain;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>What set a tsunami off (issue #352); saved, so values never change.</summary>
    public enum TsunamiCause : byte
    {
        None = 0,

        /// <summary>An earthquake under the sea: on the map (#346), or offshore beyond it (as Lisbon's in 1755).</summary>
        Earthquake = 1,

        /// <summary>A landslide into the sea: no warning centre sees it coming.</summary>
        Landslide = 2,
    }

    /// <summary>
    /// One stretch of coast a tsunami reaches (issue #352): a
    /// <see cref="WaterBodyKind.Flood"/> body seeded in the sea there rises
    /// with each wave to <see cref="HeightM"/> above the sea (on top of the
    /// tide) over the land within <see cref="Radius"/>, so flood walls, levees
    /// and quays hold it below their crests and flood damage reads it as any flood.
    /// </summary>
    public sealed class TsunamiStation
    {
        /// <summary>The coast here, world X/Z.</summary>
        public float X, Z;

        /// <summary>The sea sample the flood body gathers from.</summary>
        public int I, J;

        /// <summary>The largest wave's run-up here, metres above the sea (the tide comes on top).</summary>
        public float HeightM;

        /// <summary>How far inland the largest wave reaches over flat ground (Hills and Mader 1997), metres.</summary>
        public float InlandM;

        /// <summary>Seconds after the tsunami starts its first wave arrives here.</summary>
        public double ArrivalS;

        /// <summary>Half the side of the flood body's extent, samples.</summary>
        public int Radius;

        /// <summary>The share of the people living here who were out of the water's way when it came (<see cref="TsunamiResponse"/>).</summary>
        public float EvacuatedShare;

        /// <summary>The flood body while the waves stand here, 0 before the first, -1 once the tsunami is over.</summary>
        public int BodyId;

        /// <summary>The largest wave has struck here: its people are counted and what it broke is damaged (the toll of this stretch is in).</summary>
        public bool Counted;
    }

    /// <summary>What happened to a tsunami at a step, for notices and the toll.</summary>
    public enum TsunamiEventKind : byte
    {
        /// <summary>The first wave reached the coast.</summary>
        FirstWave = 1,

        /// <summary>A wave reached a station (<see cref="TsunamiEvent.Station"/>): its people are counted.</summary>
        Reached = 2,

        /// <summary>The last wave has gone back; the water is gone.</summary>
        Over = 3,
    }

    public struct TsunamiEvent
    {
        public TsunamiEventKind Kind;

        /// <summary>The station's index (<see cref="TsunamiEventKind.Reached"/>), else -1.</summary>
        public int Station;
    }

    /// <summary>
    /// A tsunami (issue #352): a train of waves from a source at sea that
    /// reach the coast at stations in turn, each raised as a
    /// <see cref="WaterBodyKind.Flood"/> body in the play-time water for as
    /// long as a wave stands there. Each wave rises over a fifth of the
    /// period, the land stays flooded for a while as the water drains back,
    /// then it goes down; the second wave is the largest (as is common). Not
    /// a fluid simulation: the run-up height and the inland reach at each
    /// station come from <see cref="TsunamiPlanner"/>. Deterministic; saved
    /// with its disaster (<see cref="Write"/>).
    /// </summary>
    public sealed class Tsunami
    {
        const byte FormatVersion = 1;

        /// <summary>Each wave's height as a share of the largest, in order.</summary>
        public static readonly float[] WaveShares = { 0.7f, 1f, 0.6f, 0.4f, 0.3f };

        public TsunamiCause Cause;

        /// <summary>Calendar time of the earthquake or slide, ms.</summary>
        public long StartMs;

        /// <summary>Where the waves come from, world X/Z (often beyond the map).</summary>
        public float SourceX, SourceZ;

        /// <summary>The earthquake's moment magnitude; NaN for a slide.</summary>
        public float Magnitude = float.NaN;

        /// <summary>The mean sea level and how far the tide rises above it, metres.</summary>
        public float SeaLevel, TideRiseM;

        /// <summary>Waves in the train, and seconds between them.</summary>
        public int Waves = 3;
        public double PeriodS = 1_200;

        /// <summary>Seconds after the start the warning went out (<see cref="DisasterScheduler.Warn"/>), NaN while none has.</summary>
        public double WarningS = double.NaN;

        /// <summary>The earthquake was felt strongly on the coast: a warning of its own.</summary>
        public bool Felt;

        /// <summary>The first wave has reached the coast (its notice went out).</summary>
        public bool Arrived;

        public readonly List<TsunamiStation> Stations = new List<TsunamiStation>();

        readonly List<TsunamiEvent> m_Events = new List<TsunamiEvent>();

        /// <summary>What happened since <see cref="TakeEvents"/> was last called.</summary>
        public IReadOnlyList<TsunamiEvent> Events => m_Events;

        public List<TsunamiEvent> TakeEvents()
        {
            var list = new List<TsunamiEvent>(m_Events);
            m_Events.Clear();
            return list;
        }

        /// <summary>A wave's rise, and how long the land stays flooded at its top, seconds.</summary>
        public double RiseS => 0.2 * PeriodS;

        /// <summary>At least 11 minutes, so every 10-minute utility solve sees each wave at its top (flood damage reads it then).</summary>
        public double HoldS => Math.Max(0.25 * PeriodS, 660);

        public double FallS => 0.5 * PeriodS;

        /// <summary>The highest run-up at any station, metres.</summary>
        public float HeightM
        {
            get
            {
                float h = 0f;
                foreach (TsunamiStation s in Stations) h = Math.Max(h, s.HeightM);
                return h;
            }
        }

        /// <summary>Seconds from the start to the first wave anywhere (NaN without stations).</summary>
        public double FirstArrivalS
        {
            get
            {
                double t = double.NaN;
                foreach (TsunamiStation s in Stations)
                {
                    if (double.IsNaN(t) || s.ArrivalS < t) t = s.ArrivalS;
                }

                return t;
            }
        }

        /// <summary>Seconds from the start to when the last wave has gone back everywhere.</summary>
        public double EndS
        {
            get
            {
                double last = 0;
                foreach (TsunamiStation s in Stations) last = Math.Max(last, s.ArrivalS);
                return last + (Math.Max(1, Waves) - 1) * PeriodS + RiseS + HoldS + FallS;
            }
        }

        /// <summary>The station nearest the source: where the waves come first and the notices point.</summary>
        public TsunamiStation First
        {
            get
            {
                TsunamiStation best = null;
                foreach (TsunamiStation s in Stations)
                {
                    if (best == null || s.ArrivalS < best.ArrivalS) best = s;
                }

                return best;
            }
        }

        /// <summary>Warning before the first wave, seconds (0 when none came first).</summary>
        public double LeadS
        {
            get
            {
                double first = FirstArrivalS;
                if (double.IsNaN(first)) return 0;
                double warned = !double.IsNaN(WarningS) ? WarningS : Felt ? 0 : double.NaN;
                return double.IsNaN(warned) ? 0 : Math.Max(0, first - warned);
            }
        }

        /// <summary>The share of a station's height standing there at a time: the largest of the waves then, 0 before the first.</summary>
        public double ShareAt(TsunamiStation s, long nowMs)
        {
            double t = (nowMs - StartMs) / 1000d - s.ArrivalS;
            if (t <= 0) return 0;
            double share = 0;
            int waves = Math.Max(1, Math.Min(Waves, WaveShares.Length));
            for (int k = 0; k < waves; k++)
            {
                double tk = t - k * PeriodS;
                if (tk <= 0) break;
                double shape;
                if (tk < RiseS) shape = tk / RiseS;
                else if (tk < RiseS + HoldS) shape = 1;
                else if (tk < RiseS + HoldS + FallS) shape = 1 - (tk - RiseS - HoldS) / FallS;
                else continue;
                share = Math.Max(share, WaveShares[k] * shape);
            }

            return share;
        }

        /// <summary>The wave of the train that is the largest (the second, when there are two or more).</summary>
        public int LargestWave
        {
            get
            {
                int best = 0, waves = Math.Max(1, Math.Min(Waves, WaveShares.Length));
                for (int k = 1; k < waves; k++)
                {
                    if (WaveShares[k] > WaveShares[best]) best = k;
                }

                return best;
            }
        }

        /// <summary>Seconds after the start the largest wave stands at its top at a station.</summary>
        public double LargestTopS(TsunamiStation s) => s.ArrivalS + LargestWave * PeriodS + RiseS;

        /// <summary>The sea's surface at a station at a time, with the tide now (metres above mean sea level); the mean sea level when no wave stands there.</summary>
        public float LevelAt(TsunamiStation s, long nowMs, float tideNow)
        {
            double share = ShareAt(s, nowMs);
            return share > 0 ? SeaLevel + tideNow + (float)(s.HeightM * share) : SeaLevel;
        }

        /// <summary>The highest the sea can stand at a station (the largest wave at the highest tide), metres.</summary>
        public float PeakLevel(TsunamiStation s) => SeaLevel + TideRiseM + s.HeightM;

        /// <summary>Whether the last wave has gone back everywhere and the water is gone.</summary>
        public bool Over(long nowMs)
        {
            if ((nowMs - StartMs) / 1000d < EndS) return false;
            foreach (TsunamiStation s in Stations)
            {
                if (s.BodyId > 0) return false;
            }

            return true;
        }

        /// <summary>Whether any of its water stands on the map now.</summary>
        public bool HasWater
        {
            get
            {
                foreach (TsunamiStation s in Stations)
                {
                    if (s.BodyId > 0) return true;
                }

                return false;
            }
        }

        /// <summary>
        /// Moves the waves on to <paramref name="nowMs"/> with the tide then
        /// (metres above mean sea level): stations a wave reaches get their
        /// flood body, which follows the waves; between waves it stands at the
        /// mean sea level (dry land). Once the last wave has gone everywhere the
        /// bodies go, newest first (so none has to be worked out again).
        /// </summary>
        public void Step(long nowMs, PlayWater water, float tideNow)
        {
            if (water == null) return;
            double t = (nowMs - StartMs) / 1000d;
            if (t >= EndS)
            {
                if (HasWater)
                {
                    Clear(water);
                    m_Events.Add(new TsunamiEvent { Kind = TsunamiEventKind.Over, Station = -1 });
                }

                return;
            }

            for (int k = 0; k < Stations.Count; k++)
            {
                TsunamiStation s = Stations[k];
                if (s.BodyId < 0) continue;
                double share = ShareAt(s, nowMs);
                if (s.BodyId == 0)
                {
                    if (share <= 0) continue;
                    WaterBody body = water.Add(WaterBodyKind.Flood, s.I, s.J, Math.Max(0, s.I - s.Radius), Math.Max(0, s.J - s.Radius),
                        Math.Min(water.SamplesX - 1, s.I + s.Radius), Math.Min(water.SamplesZ - 1, s.J + s.Radius), PeakLevel(s), LevelAt(s, nowMs, tideNow));
                    s.BodyId = body.Id;
                    if (!Arrived)
                    {
                        Arrived = true;
                        m_Events.Add(new TsunamiEvent { Kind = TsunamiEventKind.FirstWave, Station = k });
                    }

                    m_Events.Add(new TsunamiEvent { Kind = TsunamiEventKind.Reached, Station = k });
                }
                else if (water.Get(s.BodyId) != null)
                {
                    water.SetLevel(s.BodyId, LevelAt(s, nowMs, tideNow));
                }
            }
        }

        /// <summary>Takes the water away at once (the end, a new game, the disaster ended by hand), newest body first.</summary>
        public void Clear(PlayWater water)
        {
            var ids = new List<int>();
            foreach (TsunamiStation s in Stations)
            {
                if (s.BodyId > 0) ids.Add(s.BodyId);
                s.BodyId = -1;
            }

            ids.Sort();
            for (int k = ids.Count - 1; k >= 0; k--) water?.Remove(ids[k]);
        }

        // ------------------------------------------------------------------ saving

        public void Write(BinaryWriter w)
        {
            w.Write(FormatVersion);
            w.Write((byte)Cause);
            w.Write(StartMs);
            w.Write(SourceX);
            w.Write(SourceZ);
            w.Write(Magnitude);
            w.Write(SeaLevel);
            w.Write(TideRiseM);
            w.Write(Waves);
            w.Write(PeriodS);
            w.Write(WarningS);
            w.Write(Felt);
            w.Write(Arrived);
            w.Write(Stations.Count);
            foreach (TsunamiStation s in Stations)
            {
                w.Write(s.X);
                w.Write(s.Z);
                w.Write(s.I);
                w.Write(s.J);
                w.Write(s.HeightM);
                w.Write(s.InlandM);
                w.Write(s.ArrivalS);
                w.Write(s.Radius);
                w.Write(s.EvacuatedShare);
                w.Write(s.BodyId);
                w.Write(s.Counted);
            }
        }

        public static Tsunami Read(BinaryReader r)
        {
            byte version = r.ReadByte();
            if (version > FormatVersion) throw new InvalidDataException("Tsunami format " + version + " is newer than this game reads");
            var t = new Tsunami
            {
                Cause = (TsunamiCause)r.ReadByte(), StartMs = r.ReadInt64(), SourceX = r.ReadSingle(), SourceZ = r.ReadSingle(), Magnitude = r.ReadSingle(),
                SeaLevel = r.ReadSingle(), TideRiseM = r.ReadSingle(), Waves = r.ReadInt32(), PeriodS = r.ReadDouble(), WarningS = r.ReadDouble(),
                Felt = r.ReadBoolean(), Arrived = r.ReadBoolean(),
            };
            int n = r.ReadInt32();
            for (int k = 0; k < n; k++)
            {
                t.Stations.Add(new TsunamiStation
                {
                    X = r.ReadSingle(), Z = r.ReadSingle(), I = r.ReadInt32(), J = r.ReadInt32(), HeightM = r.ReadSingle(), InlandM = r.ReadSingle(),
                    ArrivalS = r.ReadDouble(), Radius = r.ReadInt32(), EvacuatedShare = r.ReadSingle(), BodyId = r.ReadInt32(), Counted = r.ReadBoolean(),
                });
            }

            return t;
        }
    }

    /// <summary>What a tsunami is planned from (<see cref="TsunamiPlanner.Plan"/>).</summary>
    public struct TsunamiRequest
    {
        public TsunamiCause Cause;

        /// <summary>Calendar time of the earthquake or slide, ms.</summary>
        public long StartMs;

        /// <summary>Where the waves come from, world X/Z (on the map or beyond it).</summary>
        public float SourceX, SourceZ;

        /// <summary>The earthquake's moment magnitude: each station's height comes from it and its distance (Abe). NaN to give <see cref="HeightM"/> instead.</summary>
        public float Magnitude;

        /// <summary>Without a magnitude: the run-up at the coast nearest the source, metres (falling off with distance beyond it).</summary>
        public float HeightM;

        /// <summary>Seconds between waves; 0 lets the magnitude (or the cause) decide.</summary>
        public double PeriodS;
    }

    /// <summary>
    /// Works out a tsunami (issue #352) from the map: the open sea (sea
    /// samples joined to the map's edge), the coast along it, stations along
    /// the coast, and at each the run-up height, the inland reach, the
    /// arrival time and the warning people had. Heights from the earthquake's
    /// magnitude and distance by Abe (1981): log H = Mw - log Δ - 5.55; the
    /// coast facing away from the source gets less. Inland reach from the
    /// height by Hills and Mader (1997): X = 0.06 H^(4/3) / n² with a
    /// Manning roughness n of 0.025. Waves cross the deep ocean at √(g·4000 m)
    /// ≈ 200 m/s and slow to 25 m/s over the last 20 km of shelf. Pure and
    /// deterministic: the same map and request give the same stations.
    /// </summary>
    public static class TsunamiPlanner
    {
        /// <summary>The waves' speed over the deep ocean and over the shelf, m/s; the shelf's width, metres.</summary>
        public const double DeepSpeedMs = 200, ShelfSpeedMs = 25, ShelfM = 20_000;

        /// <summary>Stations at least this far apart along the coast, metres; at most this many.</summary>
        public const float MinSpacingM = 600f;
        public const int MaxStations = 48;

        /// <summary>Stations whose waves would be lower than this, metres, flood nothing (a tsunami advisory only).</summary>
        public const float MinHeightM = 0.5f;

        /// <summary>No run-up higher than this, metres (Tōhoku 2011 reached about 40 m in narrow bays).</summary>
        public const float MaxHeightM = 30f;

        /// <summary>No wave reaches further inland than this, metres.</summary>
        public const float MaxInlandM = 5_000f;

        /// <summary>Manning's roughness of the land the water crosses (fields, scattered buildings).</summary>
        public const double Roughness = 0.025;

        /// <summary>The coarse grid the coast is looked for on has at most this many cells a side.</summary>
        public const int CoarseCells = 768;

        /// <summary>The run-up at a coast <paramref name="distanceKm"/> from an earthquake of moment magnitude <paramref name="mw"/> (Abe 1981), metres; closer than 50 km counts as 50.</summary>
        public static float HeightFromMagnitude(double mw, double distanceKm)
        {
            if (double.IsNaN(mw)) return 0f;
            double h = Math.Pow(10, mw - Math.Log10(Math.Max(50, distanceKm)) - 5.55);
            return (float)Math.Min(MaxHeightM, h);
        }

        /// <summary>How far inland a wave this high reaches over flat land, metres (Hills and Mader 1997).</summary>
        public static float InlandReachM(double heightM) =>
            heightM <= 0 ? 0f : (float)Math.Min(MaxInlandM, 0.06 * Math.Pow(heightM, 4 / 3d) / (Roughness * Roughness));

        /// <summary>Seconds a wave takes to come <paramref name="distanceM"/> from its source.</summary>
        public static double TravelS(double distanceM)
        {
            distanceM = Math.Max(0, distanceM);
            return Math.Max(0, distanceM - ShelfM) / DeepSpeedMs + Math.Min(distanceM, ShelfM) / ShelfSpeedMs;
        }

        /// <summary>Seconds between waves for an earthquake of this magnitude: about 10 minutes at 7, 40 at 9.</summary>
        public static double PeriodFor(double mw) =>
            double.IsNaN(mw) ? 480 : Math.Max(480, Math.Min(3_600, 600 * Math.Pow(10, 0.3 * (mw - 7))));

        /// <summary>Whether an earthquake makes a tsunami: under the sea, Mw 6.8 or more, its focus no deeper than 70 km.</summary>
        public static bool Generates(double mw, double depthKm, bool atSea) => atSea && mw >= 6.8 && depthKm <= 70;

        /// <summary>A coast sample next to the open sea, the sea sample beside it and the way out to sea.</summary>
        public struct CoastCell
        {
            public int I, J, SeaI, SeaJ;
            public float Nx, Nz;
        }

        /// <summary>
        /// The coast along the open sea, on a coarse grid of at most
        /// <see cref="CoarseCells"/> a side: land samples beside sea samples
        /// that are joined to the map's edge through the sea. Row by row.
        /// Empty on a map with no open sea.
        /// </summary>
        public static List<CoastCell> FindCoast(int samplesX, int samplesZ, Func<int, int, bool> isSea)
        {
            int step = Math.Max(1, (Math.Max(samplesX, samplesZ) + CoarseCells - 1) / CoarseCells);
            int cx = (samplesX - 1) / step + 1, cz = (samplesZ - 1) / step + 1;
            var sea = new bool[cx * cz];
            var open = new bool[cx * cz];
            for (int b = 0; b < cz; b++)
            {
                for (int a = 0; a < cx; a++) sea[b * cx + a] = isSea(a * step, b * step);
            }

            // The open sea: joined to the edge.
            var queue = new Queue<int>();
            for (int b = 0; b < cz; b++)
            {
                for (int a = 0; a < cx; a++)
                {
                    if ((a == 0 || b == 0 || a == cx - 1 || b == cz - 1) && sea[b * cx + a] && !open[b * cx + a])
                    {
                        open[b * cx + a] = true;
                        queue.Enqueue(b * cx + a);
                    }
                }
            }

            while (queue.Count > 0)
            {
                int c = queue.Dequeue();
                int a = c % cx, b = c / cx;
                for (int k = 0; k < 4; k++)
                {
                    int na = a + (k == 0 ? 1 : k == 1 ? -1 : 0), nb = b + (k == 2 ? 1 : k == 3 ? -1 : 0);
                    if (na < 0 || nb < 0 || na >= cx || nb >= cz) continue;
                    int n = nb * cx + na;
                    if (!sea[n] || open[n]) continue;
                    open[n] = true;
                    queue.Enqueue(n);
                }
            }

            var coast = new List<CoastCell>();
            for (int b = 0; b < cz; b++)
            {
                for (int a = 0; a < cx; a++)
                {
                    if (sea[b * cx + a]) continue;
                    int seaA = -1, seaB = -1;
                    float nx = 0f, nz = 0f;
                    for (int db = -2; db <= 2; db++)
                    {
                        for (int da = -2; da <= 2; da++)
                        {
                            int na = a + da, nb = b + db;
                            if (na < 0 || nb < 0 || na >= cx || nb >= cz || !open[nb * cx + na]) continue;
                            nx += da;
                            nz += db;
                            if (Math.Abs(da) + Math.Abs(db) == 1 && seaA < 0)
                            {
                                seaA = na;
                                seaB = nb;
                            }
                        }
                    }

                    if (seaA < 0) continue;
                    float len = (float)Math.Sqrt(nx * nx + nz * nz);
                    if (len > 0f)
                    {
                        nx /= len;
                        nz /= len;
                    }
                    else
                    {
                        nx = seaA - a;
                        nz = seaB - b;
                    }

                    coast.Add(new CoastCell { I = a * step, J = b * step, SeaI = seaA * step, SeaJ = seaB * step, Nx = nx, Nz = nz });
                }
            }

            return coast;
        }

        /// <summary>The direction from the map's centre to the open sea (a unit vector, world X/Z), or (0, 0) when the map has none.</summary>
        public static (float x, float z) SeawardOf(List<CoastCell> coast)
        {
            float x = 0f, z = 0f;
            foreach (CoastCell c in coast)
            {
                x += c.Nx;
                z += c.Nz;
            }

            float len = (float)Math.Sqrt(x * x + z * z);
            return len > 1e-6f ? (x / len, z / len) : (0f, 0f);
        }

        /// <summary>
        /// Plans a tsunami on a grid of <paramref name="samplesX"/> x
        /// <paramref name="samplesZ"/> samples (<paramref name="isSea"/> says
        /// where the map's sea is) from <paramref name="req"/>. A map with no
        /// open sea, or waves too low everywhere, gives a tsunami with no
        /// stations (it floods nothing). Whether the earthquake was felt on
        /// the coast is worked out too (<see cref="TsunamiResponse.FeltAt"/>).
        /// </summary>
        public static Tsunami Plan(TsunamiRequest req, int samplesX, int samplesZ, float originX, float originZ, float cellSize,
            Func<int, int, bool> isSea, float seaLevel, float tideRiseM)
        {
            var t = new Tsunami
            {
                Cause = req.Cause, StartMs = req.StartMs, SourceX = req.SourceX, SourceZ = req.SourceZ, Magnitude = req.Magnitude,
                SeaLevel = seaLevel, TideRiseM = Math.Max(0f, tideRiseM), Waves = 3,
            };
            t.PeriodS = req.PeriodS > 0 ? req.PeriodS : req.Cause == TsunamiCause.Landslide ? 480 : PeriodFor(req.Magnitude);
            if (req.Cause == TsunamiCause.Landslide) t.Waves = 2;

            List<CoastCell> coast = FindCoast(samplesX, samplesZ, isSea);
            if (coast.Count == 0) return t;

            // The coast's distance from the source; the nearest sets the warning and, without a magnitude, the height.
            double nearest = double.MaxValue;
            foreach (CoastCell c in coast) nearest = Math.Min(nearest, Distance(c, req, originX, originZ, cellSize));

            // The run-up all along the coast: the coast facing the source takes the waves; they bend round to the rest, lower.
            var heights = new float[coast.Count];
            float highest = 0f;
            for (int k = 0; k < coast.Count; k++)
            {
                CoastCell c = coast[k];
                double d = Distance(c, req, originX, originZ, cellSize);
                float height = !float.IsNaN(req.Magnitude)
                    ? HeightFromMagnitude(req.Magnitude, d / 1000d)
                    : (float)Math.Min(MaxHeightM, Math.Max(0, req.HeightM) * Math.Max(nearest, 10_000) / Math.Max(d, 10_000));
                float x = originX + c.I * cellSize, z = originZ + c.J * cellSize;
                float ux = req.SourceX - x, uz = req.SourceZ - z;
                float ul = (float)Math.Sqrt(ux * ux + uz * uz);
                float facing = ul > 1e-3f ? (c.Nx * ux + c.Nz * uz) / ul : 1f;
                heights[k] = height * (0.35f + 0.65f * Math.Max(0f, facing));
                highest = Math.Max(highest, heights[k]);
            }

            t.Felt = TsunamiResponse.FeltAt(t, nearest / 1000d);
            if (highest < MinHeightM) return t;

            // Stations: each body's extent reaches as far inland as the highest wave; no station's sea sample in another's
            // extent (else the earlier body would hold it and the later one stay dry). At most MaxStations: wider apart, larger.
            int maxRadius = (int)((Math.Sqrt(PlayWater.MaxExtentSamples) - 1) / 2);
            int radius = (int)Math.Ceiling((InlandReachM(highest) + 2 * cellSize) / cellSize);
            radius = Math.Max(Math.Max(2, (int)Math.Ceiling(MinSpacingM * 0.5f / cellSize)), Math.Min(maxRadius, radius));
            int spacing = radius;
            List<int> picked = null;
            for (int tries = 0; tries < 24; tries++)
            {
                picked = Pick(coast, heights, spacing);
                if (picked.Count <= MaxStations) break;
                spacing = (int)Math.Ceiling(spacing * 1.3);
                radius = Math.Min(maxRadius, Math.Max(radius, spacing));
            }

            foreach (int k in picked)
            {
                CoastCell c = coast[k];
                t.Stations.Add(new TsunamiStation
                {
                    X = originX + c.I * cellSize, Z = originZ + c.J * cellSize, I = c.SeaI, J = c.SeaJ, HeightM = heights[k],
                    InlandM = InlandReachM(heights[k]), ArrivalS = TravelS(Distance(c, req, originX, originZ, cellSize)), Radius = radius,
                });
            }

            return t;
        }

        static double Distance(CoastCell c, TsunamiRequest req, float originX, float originZ, float cellSize)
        {
            double dx = originX + c.I * cellSize - req.SourceX, dz = originZ + c.J * cellSize - req.SourceZ;
            return Math.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>The coast cells (indices) whose waves flood, their sea samples more than <paramref name="spacing"/> samples apart either way, taken row by row.</summary>
        static List<int> Pick(List<CoastCell> coast, float[] heights, int spacing)
        {
            var picked = new List<int>();
            for (int k = 0; k < coast.Count; k++)
            {
                if (heights[k] < MinHeightM) continue;
                CoastCell c = coast[k];
                bool far = true;
                foreach (int p in picked)
                {
                    if (Math.Max(Math.Abs(c.SeaI - coast[p].SeaI), Math.Abs(c.SeaJ - coast[p].SeaJ)) <= spacing)
                    {
                        far = false;
                        break;
                    }
                }

                if (far)
                {
                    picked.Add(k);
                    if (picked.Count > MaxStations) break;
                }
            }

            return picked;
        }
    }

    /// <summary>
    /// The people and the warning (issue #352). The warning itself is the
    /// city's warnings' (issue #357, <see cref="WarningCentre"/>): a tsunami
    /// announces the coast it will reach and when; a working tide gauge in
    /// range gives the sensed lead, sirens reach everyone who hears them and
    /// alerts a share of the rest (<see cref="WarningReach"/>). On top of it,
    /// a strong earthquake felt on the coast is a warning of its own, for
    /// those who know it (more where drills go with the sirens). People need
    /// about half an hour to get out of the water's way (to high ground or
    /// upper floors), so the share out of the way at each station grows with
    /// the lead it had. Those still there when the water comes are hurt or
    /// killed by its depth (after the fragility of Koshimura et al. 2009, simplified).
    /// </summary>
    public static class TsunamiResponse
    {
        /// <summary>Getting everyone out of the zone takes this long from the warning, seconds.</summary>
        public const double EvacuationS = 30 * 60;

        /// <summary>An earthquake of Mw 8 closer to the coast than this is felt strongly there, km (twice as far for each magnitude more).</summary>
        public const double FeltWithinKm = 250;

        /// <summary>The share of those a warning reaches who act on it: where they hear the sirens (with drills and signed routes), and by alerts alone.</summary>
        public static double HeedWarning(bool siren) => siren ? 0.9 : 0.7;

        /// <summary>The share who leave because they felt the earthquake: where sirens and drills taught them, and elsewhere.</summary>
        public static double HeedFelt(bool siren) => siren ? 0.6 : 0.3;

        /// <summary>Whether the earthquake was felt strongly on the coast, the nearest of it this far away.</summary>
        public static bool FeltAt(Tsunami t, double nearestKm) =>
            t.Cause == TsunamiCause.Earthquake && !float.IsNaN(t.Magnitude) && t.Magnitude >= 6.5f && nearestKm <= FeltWithinKm * Math.Pow(2, t.Magnitude - 8);

        /// <summary>
        /// The share of people at a station out of the water's way when its
        /// first wave comes: a warning that reached <paramref name="reachedShare"/>
        /// of them (0 to 1) <paramref name="leadS"/> seconds before, with or
        /// without a <paramref name="siren"/> heard there, and the felt earthquake.
        /// </summary>
        public static double EvacuatedShare(Tsunami t, TsunamiStation s, double reachedShare, double leadS, bool siren)
        {
            double warned = Clamp01(reachedShare) * HeedWarning(siren) * Clamp01(leadS / EvacuationS);
            double felt = t.Felt ? HeedFelt(siren) * Clamp01(s.ArrivalS / EvacuationS) : 0;
            return Math.Max(warned, felt);
        }

        /// <summary>
        /// How hard the moving water and what it carries strike a building,
        /// road or line where it stands this deep, thousandths (with
        /// <see cref="DisasterHazard.Water"/> and <see cref="DisasterHazard.Impact"/>):
        /// nothing below half a metre, damaged from about 1 m, unusable from
        /// about 3.5 m, destroyed from 6 m (after the fragility curves of
        /// Suppasri et al. 2013 for Tōhoku 2011, simplified).
        /// </summary>
        public static int ForcePermille(double depthM) => (int)Math.Round(1000 * Clamp01((depthM - 0.5) / 6));

        /// <summary>The share of people caught in water this deep who die, and who are hurt.</summary>
        public static double FatalShare(double depthM) => Clamp01(0.12 * (depthM - 0.5)) * 0.6;

        public static double InjuredShare(double depthM) => Math.Min(0.25, Math.Max(0, 0.06 * (depthM - 0.3)));

        /// <summary>
        /// The toll among people living where a station's water stands at its
        /// highest: <paramref name="people"/> gives each home's people and the
        /// water's depth there, metres. Expected counts, rounded.
        /// </summary>
        public static DisasterToll Toll(IEnumerable<(int people, float depthM)> people, double evacuatedShare)
        {
            double deaths = 0, injured = 0, evacuated = 0;
            double stay = 1 - Clamp01(evacuatedShare);
            foreach ((int n, float depth) in people)
            {
                if (n <= 0 || !(depth > 0)) continue;
                evacuated += n * (1 - stay);
                deaths += n * stay * FatalShare(depth);
                injured += n * stay * InjuredShare(depth);
            }

            return new DisasterToll { Deaths = (int)Math.Round(deaths), Injured = (int)Math.Round(injured), Evacuated = (int)Math.Round(evacuated) };
        }

        static double Clamp01(double v) => v < 0 ? 0 : v > 1 ? 1 : double.IsNaN(v) ? 0 : v;
    }
}
