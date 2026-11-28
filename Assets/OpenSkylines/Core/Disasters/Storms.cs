using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>The two storms (issue #348): a severe thunderstorm, or a windstorm (a deep Atlantic low).</summary>
    public enum StormType : byte
    {
        /// <summary>A severe thunderstorm: hours of it, downbursts, lightning, a downpour. Summer and autumn.</summary>
        Thunderstorm = 0,

        /// <summary>A windstorm: a deep low passing (Xynthia 2010, Leslie 2018), a day of gales, mostly in winter.</summary>
        Windstorm = 1,
    }

    /// <summary>
    /// A weather warning's colour, as Europe's weather services give them
    /// (Meteoalarm; IPMA in Portugal): yellow be aware, orange be prepared,
    /// red take action.
    /// </summary>
    public enum StormWarningLevel : byte
    {
        None = 0,
        Yellow = 1,
        Orange = 2,
        Red = 3,
    }

    /// <summary>
    /// What storms do (issue #348), pure arithmetic: the warning a forecast
    /// gust earns, and how likely an overhead line, a building and a stand of
    /// trees are to be damaged by an hour of a gust, or a building by
    /// lightning. Fragility curves of the shape used in European windstorm
    /// loss models: nothing below an onset, then growing as a power of the
    /// gust above it. The numbers are orders of magnitude, tuned so that a
    /// red-warning storm leaves tens of thousands of homes dark for a day
    /// (as Leslie did in 2018) and a yellow one almost nothing.
    /// </summary>
    public static class StormRules
    {
        // ------------------------------------------------------------------ warnings

        /// <summary>Gusts of a yellow, orange and red wind warning, m/s: 70, 90 and 130 km/h (IPMA's lowland thresholds).</summary>
        public const float YellowGustMs = 19.4f;
        public const float OrangeGustMs = 25f;
        public const float RedGustMs = 36.1f;

        /// <summary>How far ahead the weather service warns, calendar ms: three days for a windstorm, half a day for a thunderstorm.</summary>
        public const long WindstormLeadMs = 3 * DisasterTime.Day;
        public const long ThunderstormLeadMs = 12 * DisasterTime.Hour;

        /// <summary>The warning a forecast gust earns.</summary>
        public static StormWarningLevel WarningFor(float gustMs) =>
            gustMs >= RedGustMs ? StormWarningLevel.Red
            : gustMs >= OrangeGustMs ? StormWarningLevel.Orange
            : gustMs >= YellowGustMs ? StormWarningLevel.Yellow
            : StormWarningLevel.None;

        // ------------------------------------------------------------------ how strong

        /// <summary>A storm's strongest gust over the city from its severity (0 to 1), m/s.</summary>
        public static float PeakGustMs(StormType type, double severity)
        {
            double s = DisasterKind.Clamp01(severity);
            // A thunderstorm's downbursts: 22 to 38 m/s; a windstorm: 24 to 48 m/s (Klaus 2009 gusted to 55 on the coast).
            return type == StormType.Thunderstorm ? (float)(22 + 16 * s) : (float)(24 + 24 * s);
        }

        /// <summary>How long a storm blows, hours: a thunderstorm 2 to 5, a windstorm 8 to 24.</summary>
        public static int Hours(StormType type, double severity)
        {
            double s = DisasterKind.Clamp01(severity);
            return type == StormType.Thunderstorm ? 2 + (int)Math.Round(3 * s) : 8 + (int)Math.Round(16 * s);
        }

        /// <summary>
        /// The storm's gust at an hour of it, m/s: rising to its peak a third of
        /// the way in and easing off after, never under 60 % of the peak while it blows.
        /// </summary>
        public static float GustAtHour(float peakMs, int hour, int hours)
        {
            if (hours <= 0 || hour < 0 || hour >= hours) return 0f;
            double t = (hour + 0.5) / hours, top = 1.0 / 3.0;
            double shape = t <= top ? 0.6 + 0.4 * t / top : 1.0 - 0.4 * (t - top) / (1 - top);
            return (float)(peakMs * shape);
        }

        /// <summary>Lightning strikes on the map in an hour of a thunderstorm of this severity (a windstorm brings few).</summary>
        public static int StrikesPerHour(StormType type, double severity) =>
            type == StormType.Thunderstorm ? 10 + (int)Math.Round(50 * DisasterKind.Clamp01(severity)) : 2;

        /// <summary>Rain in an hour of the storm, mm: a thunderstorm's downpour, a windstorm's steady rain.</summary>
        public static float RainPerHourMm(StormType type, double severity) =>
            type == StormType.Thunderstorm ? (float)(20 + 40 * DisasterKind.Clamp01(severity)) : (float)(4 + 8 * DisasterKind.Clamp01(severity));

        // ------------------------------------------------------------------ overhead lines

        /// <summary>Gust where low and medium voltage lines on poles start coming down, m/s; and pylons (60 kV and up).</summary>
        public const float PoleOnsetMs = 20f;
        public const float PylonOnsetMs = 33f;

        /// <summary>Faults a kilometre an hour at 10 m/s over the onset: poles, and pylons.</summary>
        public const double PoleFaultsPerKmHour = 0.01;
        public const double PylonFaultsPerKmHour = 0.001;

        /// <summary>How much more often lines through woods fail at full canopy (trees and branches falling on them).</summary>
        public const double TreeFaultFactor = 3.0;

        /// <summary>The share of the tree faults that trimming along the lines (<see cref="StormReadiness.TrimmedLines"/>) prevents.</summary>
        public const double TrimmingCuts = 0.6;

        /// <summary>
        /// The chance, out of a million, that an overhead line of this voltage
        /// (units of 100 V) and length comes down in an hour of this gust, with
        /// this share of canopy (0 to 1) along it.
        /// </summary>
        public static int LineFaultPerMillion(float gustMs, ushort rating, float lengthM, float canopy, bool trimmed)
        {
            bool pylons = rating >= 600;
            float onset = pylons ? PylonOnsetMs : PoleOnsetMs;
            if (!(gustMs > onset) || !(lengthM > 0)) return 0;
            double over = (gustMs - onset) / 10.0;
            double trees = TreeFaultFactor * Math.Max(0, Math.Min(1, canopy)) * (trimmed ? 1 - TrimmingCuts : 1);
            double rate = (pylons ? PylonFaultsPerKmHour : PoleFaultsPerKmHour) * over * over * over * (1 + (pylons ? 0 : trees)) * lengthM / 1000.0;
            double p = 1 - Math.Exp(-rate);
            return (int)Math.Min(1_000_000, Math.Round(p * 1_000_000));
        }

        /// <summary>Crew-hours mending a downed line: a pole line half a day, a pylon line three days.</summary>
        public static int RepairCrewHours(ushort rating) => rating >= 600 ? 72 : rating >= 100 ? 12 : 6;

        /// <summary>Gust above which line crews cannot work (they wait for the storm to pass), m/s.</summary>
        public const float CrewsStandDownMs = 20f;

        // ------------------------------------------------------------------ buildings

        /// <summary>Gust where tiles, sheeting and chimneys start to go, m/s, by construction (<see cref="WindConstruction"/>).</summary>
        public static float RoofOnsetMs(WindConstruction c) => c switch
        {
            WindConstruction.Light => 22f,
            WindConstruction.Engineered => 30f,
            _ => 25f,
        };

        /// <summary>
        /// The chance, out of a million, that a building is damaged in an hour
        /// of this gust at its roof: higher for light construction and the run
        /// down (loose tiles, rotten battens).
        /// </summary>
        public static int BuildingDamagePerMillion(float gustMs, WindConstruction c, int conditionPermille)
        {
            float onset = RoofOnsetMs(c);
            if (!(gustMs > onset)) return 0;
            double over = (gustMs - onset) / 15.0;
            double worn = 1 + 1.5 * (1000 - Math.Max(0, Math.Min(1000, conditionPermille))) / 1000.0;
            double p = Math.Min(0.9, 0.08 * over * over * over * worn);
            return (int)Math.Round(p * 1_000_000);
        }

        /// <summary>
        /// How much of a building a storm's damage costs, thousandths of its
        /// condition: from a few slipped tiles to a roof torn off, larger the
        /// stronger the gust (<paramref name="roll"/>, 0 to 1, picks within).
        /// </summary>
        public static int BuildingDamagePermille(float gustMs, WindConstruction c, double roll)
        {
            float onset = RoofOnsetMs(c);
            if (!(gustMs > onset)) return 0;
            double over = Math.Min(1.0, (gustMs - onset) / 25.0);
            double r = DisasterKind.Clamp01(roll);
            return (int)Math.Round(20 + 280 * over * (0.3 + 0.7 * r * r));
        }

        /// <summary>What putting a building right costs, euro cents a square metre of floor at full damage (roofs and facades: a fifth of rebuilding it).</summary>
        public const long RepairCentsPerM2 = 30_000;

        /// <summary>What mending storm damage to a building costs, euro cents.</summary>
        public static long RepairCostCents(float floorAreaM2, int damagePermille) =>
            (long)Math.Round(Math.Max(0f, floorAreaM2) * (double)RepairCentsPerM2 * Math.Max(0, Math.Min(1000, damagePermille)) / 1000.0);

        /// <summary>What mending a downed line costs (poles, conductors, the crews' materials), euro cents: 5 000 € on poles, 150 000 € on pylons.</summary>
        public static long LineRepairCents(ushort rating) => rating >= 600 ? 15_000_000 : 500_000;

        /// <summary>The gust at a building's roof from the gust at 10 m: taller ones feel more (log law over a city).</summary>
        public static float GustAtRoof(float gust10mMs, int floors)
        {
            double height = Math.Max(10.0, 3.0 * Math.Max(1, floors));
            const double roughness = 1.0;
            return (float)(gust10mMs * Math.Log(height / roughness) / Math.Log(10.0 / roughness));
        }

        // ------------------------------------------------------------------ lightning

        /// <summary>
        /// A building's lightning collection area, m² (IEC 62305-2): its
        /// footprint widened by three times its height all round.
        /// </summary>
        public static double CollectionAreaM2(double footprintRadiusM, int floors)
        {
            double h = 3.0 * Math.Max(1, floors), r = Math.Max(0, footprintRadiusM) + 3 * h;
            return Math.PI * r * r;
        }

        /// <summary>Floors from which a building has a lightning protection system (tall buildings must): strikes do not set it alight.</summary>
        public const int ProtectedFromFloors = 10;

        /// <summary>The share of strikes on an unprotected building that set it on fire.</summary>
        public const double StrikeFireShare = 0.3;

        /// <summary>
        /// The chance, out of a million, that one of <paramref name="strikes"/>
        /// strikes on a map of <paramref name="mapAreaM2"/> hits this building
        /// and sets it on fire.
        /// </summary>
        public static int LightningFirePerMillion(int strikes, double mapAreaM2, double footprintRadiusM, int floors)
        {
            if (strikes <= 0 || !(mapAreaM2 > 0) || floors >= ProtectedFromFloors) return 0;
            double hit = 1 - Math.Pow(1 - Math.Min(1, CollectionAreaM2(footprintRadiusM, floors) / mapAreaM2), strikes);
            return (int)Math.Round(Math.Min(1, hit * StrikeFireShare) * 1_000_000);
        }

        // ------------------------------------------------------------------ trees

        /// <summary>Gust where trees start to be blown down, m/s: conifers (shallow roots, evergreen crowns) before broadleaves.</summary>
        public static float WindthrowOnsetMs(bool conifer) => conifer ? 24f : 27f;

        /// <summary>
        /// The share of a stand's timber blown down in an hour of this gust:
        /// a few per cent an hour at 35 m/s for pines, as in the Landes in 2009.
        /// </summary>
        public static double WindthrowShare(float gustMs, bool conifer)
        {
            float onset = WindthrowOnsetMs(conifer);
            if (!(gustMs > onset)) return 0;
            double over = (gustMs - onset) / 10.0;
            return Math.Min(0.25, (conifer ? 0.03 : 0.015) * over * over * over);
        }

        /// <summary>Trees thrown across a road a kilometre an hour through full canopy, at 10 m/s over the onset (issue #580).</summary>
        public const double TreesOnRoadPerKmHour = 0.05;

        /// <summary>Days a road blocked by fallen trees stays closed until the road crews have cut them up and cleared them.</summary>
        public const int TreeClearanceDays = 1;

        /// <summary>
        /// The chance, out of a million, that in an hour of this gust a tree
        /// falls across a road of <paramref name="lengthM"/> metres through woods
        /// of <paramref name="canopy"/> (0 to 1, the forest stands' canopy at it):
        /// from the onset for broadleaves and conifers alike (the first to go),
        /// as the cube of the gust over it.
        /// </summary>
        public static int TreeOnRoadPerMillion(float gustMs, double lengthM, float canopy)
        {
            float onset = WindthrowOnsetMs(true);
            if (!(gustMs > onset) || !(lengthM > 0) || !(canopy > 0)) return 0;
            double over = (gustMs - onset) / 10.0;
            double expected = TreesOnRoadPerKmHour * over * over * over * Math.Min(1f, canopy) * lengthM / 1000.0;
            return (int)Math.Round(Math.Min(1, 1 - Math.Exp(-expected)) * 1_000_000);
        }

        // ------------------------------------------------------------------ how often

        /// <summary>Severe thunderstorms are about this share of the days with thunder.</summary>
        public const double SevereShareOfThunderDays = 0.05;

        /// <summary>Severe thunderstorms a year from the climate's days with thunder.</summary>
        public static double ThunderstormsPerYear(double thunderDaysPerYear) =>
            Math.Max(0, double.IsNaN(thunderDaysPerYear) ? 0 : thunderDaysPerYear) * SevereShareOfThunderDays;

        /// <summary>
        /// Windstorms (orange warning or worse) a year from the climate's mean
        /// wind, m/s: about one a year on a windy Atlantic coast (5 m/s), one
        /// every few years inland (3 m/s).
        /// </summary>
        public static double WindstormsPerYear(double meanWindMs)
        {
            double w = Math.Max(0, double.IsNaN(meanWindMs) ? 0 : meanWindMs) / 5.0;
            return Math.Min(4, w * w * w);
        }
    }

    /// <summary>What the city does about storms (issue #348), kept with the storm book and saved.</summary>
    public struct StormReadiness
    {
        /// <summary>Trees kept trimmed back from overhead lines: fewer lines brought down, at a yearly cost a kilometre.</summary>
        public bool TrimmedLines;

        /// <summary>Line crews called in when an orange or red warning is out: more crews mend the lines, paid by the hour.</summary>
        public bool StandbyCrews;

        /// <summary>Euro cents a kilometre of overhead pole line a year for trimming.</summary>
        public const long TrimmingCentsPerKmYear = 40_000;

        /// <summary>Euro cents an hour for each extra crew on standby or at work.</summary>
        public const long CrewCentsPerHour = 12_000;

        /// <summary>Crews the network operator always has, and the extra ones on standby.</summary>
        public const int BaseCrews = 2;
        public const int ExtraCrews = 6;
    }

    /// <summary>A storm's own record (a storm <see cref="Disaster"/>'s data): its plan and what it did.</summary>
    public sealed class StormRecord
    {
        public StormType Type;

        /// <summary>The strongest gust at its height, m/s, and the hours it blows.</summary>
        public float PeakGustMs;
        public int Hours;

        /// <summary>The direction it comes from, degrees (the weather's wind when it struck).</summary>
        public float FromDegrees;

        /// <summary>The highest warning given for it, and whether it reached people before it struck.</summary>
        public StormWarningLevel Warning;
        public bool WarnedInTime;

        /// <summary>The last hour of it whose damage was done (calendar hour number), or -1.</summary>
        public long LastHour = -1;

        /// <summary>What it did, totals.</summary>
        public int LinesDown;
        public int BuildingsDamaged;
        public int Fires;
        public double TreesDownM3;

        /// <summary>Whether it set off a storm surge (#345) or a tornado (#349) already.</summary>
        public bool SurgeStarted;
        public bool TornadoStarted;

        /// <summary>Whether the sky was made to match it (the weather forced to a storm or a gale while it blows).</summary>
        public bool WeatherForced;

        /// <summary>Roads blocked by trees it threw across them (format 2, issue #580).</summary>
        public int RoadsBlocked;

        /// <summary>2: <see cref="RoadsBlocked"/> (issue #580).</summary>
        public const byte Format = 2;

        public void Write(BinaryWriter w)
        {
            w.Write(Format);
            w.Write((byte)Type);
            w.Write(PeakGustMs);
            w.Write(Hours);
            w.Write(FromDegrees);
            w.Write((byte)Warning);
            w.Write(WarnedInTime);
            w.Write(LastHour);
            w.Write(LinesDown);
            w.Write(BuildingsDamaged);
            w.Write(Fires);
            w.Write(TreesDownM3);
            w.Write(SurgeStarted);
            w.Write(TornadoStarted);
            w.Write(WeatherForced);
            w.Write(RoadsBlocked);
        }

        public static StormRecord Read(BinaryReader r)
        {
            byte format = r.ReadByte();
            if (format < 1 || format > Format) throw new InvalidDataException($"Unknown storm format {format}.");
            var s = new StormRecord
            {
                Type = (StormType)r.ReadByte(),
                PeakGustMs = r.ReadSingle(),
                Hours = r.ReadInt32(),
                FromDegrees = r.ReadSingle(),
                Warning = (StormWarningLevel)r.ReadByte(),
                WarnedInTime = r.ReadBoolean(),
                LastHour = r.ReadInt64(),
                LinesDown = r.ReadInt32(),
                BuildingsDamaged = r.ReadInt32(),
                Fires = r.ReadInt32(),
                TreesDownM3 = r.ReadDouble(),
                SurgeStarted = r.ReadBoolean(),
                TornadoStarted = r.ReadBoolean(),
                WeatherForced = r.ReadBoolean(),
            };
            if (format >= 2) s.RoadsBlocked = r.ReadInt32();
            return s;
        }

        /// <summary>The gust over the city in an hour of the storm counted from its start, m/s.</summary>
        public float GustAtHour(int hour) => StormRules.GustAtHour(PeakGustMs, hour, Hours);
    }

    /// <summary>A line a storm brought down, waiting for a crew or being mended.</summary>
    public struct DownedLine
    {
        /// <summary>The line's persistent id.</summary>
        public ulong Line;

        /// <summary>Its voltage (units of 100 V), for the repair time.</summary>
        public ushort Rating;

        /// <summary>The calendar hour it came down.</summary>
        public long DownHour;

        /// <summary>Crew-hours of mending still needed.</summary>
        public int CrewHoursLeft;
    }

    /// <summary>
    /// The lines storms brought down and their repair (issue #348): kept
    /// across storms (a second storm may come before the first is mended)
    /// and saved. Crews mend the lines in the order they came down, the
    /// highest voltage first (a pylon line feeds a whole town); they stand
    /// down while it still blows hard. Plain C#, deterministic.
    /// </summary>
    public sealed class StormLines
    {
        readonly List<DownedLine> m_Down = new List<DownedLine>();
        readonly HashSet<ulong> m_Ids = new HashSet<ulong>();

        public StormReadiness Readiness;

        /// <summary>The lines down now, in repair order.</summary>
        public IReadOnlyList<DownedLine> Down => m_Down;

        public int Count => m_Down.Count;

        /// <summary>Lines mended all game, and crew-hours worked on them (extra crews' are paid).</summary>
        public long Mended;
        public long ExtraCrewHours;

        /// <summary>Changes whenever a line comes down or is mended, so the power network is solved again; not saved.</summary>
        public uint Revision { get; private set; } = 1;

        public bool IsDown(ulong line) => m_Ids.Contains(line);

        /// <summary>Brings a line down; false when it already is.</summary>
        public bool BringDown(ulong line, ushort rating, long hour)
        {
            if (line == 0 || !m_Ids.Add(line)) return false;
            var d = new DownedLine { Line = line, Rating = rating, DownHour = hour, CrewHoursLeft = StormRules.RepairCrewHours(rating) };
            int at = m_Down.Count;
            while (at > 0 && Before(d, m_Down[at - 1])) at--;
            m_Down.Insert(at, d);
            Revision++;
            return true;
        }

        static bool Before(in DownedLine a, in DownedLine b) =>
            a.Rating != b.Rating ? a.Rating > b.Rating : a.DownHour != b.DownHour ? a.DownHour < b.DownHour : a.Line < b.Line;

        /// <summary>Forgets a line (it was demolished).</summary>
        public bool Forget(ulong line)
        {
            if (!m_Ids.Remove(line)) return false;
            m_Down.RemoveAll(d => d.Line == line);
            Revision++;
            return true;
        }

        /// <summary>The crews at work in an hour: the operator's, and the extra ones when on standby and a warning or damage calls them in.</summary>
        public int Crews(bool callIn) => StormReadiness.BaseCrews + (Readiness.StandbyCrews && callIn ? StormReadiness.ExtraCrews : 0);

        /// <summary>
        /// An hour of mending: unless it still blows too hard, each crew works
        /// an hour on the first line not yet taken (two crews never on one line
        /// of poles; a pylon line takes up to four). Returns the lines mended.
        /// </summary>
        public List<ulong> RepairHour(float gustMs, bool callIn)
        {
            var mended = new List<ulong>();
            if (m_Down.Count == 0 || gustMs > StormRules.CrewsStandDownMs) return mended;
            int crews = Crews(callIn);
            int extra = crews - StormReadiness.BaseCrews;
            int worked = 0;
            for (int i = 0; i < m_Down.Count && crews > 0; i++)
            {
                DownedLine d = m_Down[i];
                int on = Math.Min(crews, d.Rating >= 600 ? 4 : 1);
                crews -= on;
                worked += on;
                d.CrewHoursLeft -= on;
                m_Down[i] = d;
            }

            ExtraCrewHours += Math.Min(extra, Math.Max(0, worked - StormReadiness.BaseCrews));
            for (int i = m_Down.Count - 1; i >= 0; i--)
            {
                if (m_Down[i].CrewHoursLeft > 0) continue;
                mended.Add(m_Down[i].Line);
                m_Ids.Remove(m_Down[i].Line);
                m_Down.RemoveAt(i);
                Mended++;
            }

            if (mended.Count > 0)
            {
                mended.Reverse();
                Revision++;
            }

            return mended;
        }

        public void Clear()
        {
            m_Down.Clear();
            m_Ids.Clear();
            Readiness = default;
            Mended = ExtraCrewHours = 0;
            Revision++;
        }

        public const byte Format = 1;

        public void Write(BinaryWriter w)
        {
            w.Write(Format);
            w.Write(Readiness.TrimmedLines);
            w.Write(Readiness.StandbyCrews);
            w.Write(Mended);
            w.Write(ExtraCrewHours);
            w.Write(m_Down.Count);
            foreach (DownedLine d in m_Down)
            {
                w.Write(d.Line);
                w.Write(d.Rating);
                w.Write(d.DownHour);
                w.Write(d.CrewHoursLeft);
            }
        }

        public void Read(BinaryReader r)
        {
            byte format = r.ReadByte();
            if (format < 1 || format > Format) throw new InvalidDataException($"Unknown storm lines format {format}.");
            Clear();
            Readiness.TrimmedLines = r.ReadBoolean();
            Readiness.StandbyCrews = r.ReadBoolean();
            Mended = r.ReadInt64();
            ExtraCrewHours = r.ReadInt64();
            int n = r.ReadInt32();
            if (n < 0 || n > 10_000_000) throw new InvalidDataException("Bad downed line count.");
            for (int i = 0; i < n; i++)
            {
                var d = new DownedLine { Line = r.ReadUInt64(), Rating = r.ReadUInt16(), DownHour = r.ReadInt64(), CrewHoursLeft = r.ReadInt32() };
                if (m_Ids.Add(d.Line)) m_Down.Add(d);
            }
        }

        /// <summary>A deterministic draw out of a million for (seed, stream, hour, key): an hour's roll for one line, building or stand.</summary>
        public static int Roll(uint seed, uint stream, long hour, ulong key)
        {
            ulong x = seed * 0x9E3779B97F4A7C15UL ^ stream * 0xC2B2AE3D27D4EB4FUL ^ (ulong)hour * 0x165667B19E3779F9UL ^ key * 0xD6E8FEB86659FD93UL;
            x ^= x >> 30;
            x *= 0xBF58476D1CE4E5B9UL;
            x ^= x >> 27;
            x *= 0x94D049BB133111EBUL;
            x ^= x >> 31;
            return (int)(x % 1_000_000UL);
        }
    }

    /// <summary>
    /// The storm disaster (issue #348, id <see cref="DisasterIds.Storm"/>):
    /// a severe thunderstorm or a windstorm over the whole map. Which one is
    /// drawn when it is scheduled, by the month's thunder days against its
    /// wind (thunderstorms in summer, windstorms in winter); its warning
    /// phase is the weather service's forecast (three days for a windstorm,
    /// half a day for a thunderstorm; one hour when set off by hand). The
    /// damage, the sky and the notices are the simulation's
    /// (<c>Simulation/Disasters/StormSystem.cs</c>), hour by hour while it
    /// strikes, from <see cref="StormRecord"/>.
    /// </summary>
    public sealed class StormKind : DisasterKind
    {
        public override string Id => DisasterIds.Storm;

        public override string Name => Localization.Translations.Mark("Storm");

        public override DisasterHazard Hazards => DisasterHazard.Wind | DisasterHazard.Water | DisasterHazard.Fire;

        /// <summary>For tests: the climate rates are read from instead of the weather's, or null.</summary>
        public static Sky.Climate TestClimate;

        static Sky.Climate ClimateNow => TestClimate ?? Sky.WeatherReport.Climate;

        /// <summary>Storms a year in a climate: its severe thunderstorms and its windstorms.</summary>
        public static double RateFor(Sky.Climate climate)
        {
            if (climate == null) return 0d;
            double thunder = 0, wind = 0;
            for (int m = 0; m < 12; m++)
            {
                thunder += climate.ThunderDays[m];
                wind += climate.WindSpeed[m];
            }

            return StormRules.ThunderstormsPerYear(thunder) + StormRules.WindstormsPerYear(wind / 12);
        }

        public override double YearlyRate => RateFor(ClimateNow);

        /// <summary>The share of a month's storms that are thunderstorms: thunder days against the windstorm rate of its wind.</summary>
        public static double ThunderShare(Sky.Climate climate, int monthIndex)
        {
            if (climate == null) return 0.5;
            int m = ((monthIndex % 12) + 12) % 12;
            double thunder = StormRules.ThunderstormsPerYear(climate.ThunderDays[m] * 12);
            double wind = StormRules.WindstormsPerYear(climate.WindSpeed[m]);
            return thunder + wind > 0 ? thunder / (thunder + wind) : 0.5;
        }

        // Before the type is drawn (OnScheduled sets the real times): a windstorm's.
        public override long LeadTimeMs(double severity) => StormRules.WindstormLeadMs;

        public override long ImpactMs(double severity) => StormRules.Hours(StormType.Windstorm, severity) * DisasterTime.Hour;

        public override long AftermathMs(double severity) => 3 * DisasterTime.Day;

        /// <summary>A storm covers the whole map.</summary>
        public override float RadiusM(double severity) => 100_000f;

        public override bool PostsOwnNotices => true;

        public override void OnScheduled(Disaster d, DisasterContext ctx)
        {
            DisasterRandom random = ctx.Random(d, 0x5708u);
            Sky.Climate climate = ClimateNow;
            Calendar.GameCalendar.CivilFromDays(Calendar.GameCalendar.FloorDiv(d.ScheduledMs, DisasterTime.Day), out _, out int month, out _);
            StormType type = random.NextDouble() < ThunderShare(climate, month - 1) ? StormType.Thunderstorm : StormType.Windstorm;
            var record = new StormRecord
            {
                Type = type,
                PeakGustMs = StormRules.PeakGustMs(type, d.Severity),
                Hours = StormRules.Hours(type, d.Severity),
                FromDegrees = climate != null ? climate.WindFrom[month - 1] : 240f,
            };
            record.Warning = StormRules.WarningFor(record.PeakGustMs);
            d.Data = record;

            long lead = d.Origin == DisasterOrigin.ByHand || d.Origin == DisasterOrigin.Scripted ? DisasterTime.Hour
                : type == StormType.Thunderstorm ? StormRules.ThunderstormLeadMs : StormRules.WindstormLeadMs;
            d.ImpactMs = d.ScheduledMs + lead;
            d.AftermathMs = d.ImpactMs + record.Hours * DisasterTime.Hour;
            d.OverMs = d.AftermathMs + AftermathMs(d.Severity);

            // A strong windstorm on a coast raises the sea (#345): its surge is forecast as far ahead, so it comes with the storm.
            if (type == StormType.Windstorm && record.PeakGustMs >= SurgeFromGustMs && ctx.Site != null && ctx.Site.Has(DisasterFeatures.Coast) && ctx.Scheduler != null)
            {
                record.SurgeStarted = ctx.Scheduler.StartChained(d, DisasterIds.CoastalFlood, SurgeSeverityShare * d.Severity, null, ctx.NowMs) != null;
            }
        }

        /// <summary>A windstorm whose peak gust reaches this on a map with a coast raises a storm surge, m/s.</summary>
        public const float SurgeFromGustMs = 30f;

        /// <summary>The surge's severity against the storm's (a severity 1 surge is the ten-thousand-year one).</summary>
        public const double SurgeSeverityShare = 0.6;

        /// <summary>The chance a severe thunderstorm of severity 1 spawns a tornado; it goes with the square of the severity.</summary>
        public const double TornadoChanceAtFull = 0.25;

        /// <summary>The storm's gust over the city now, m/s: 0 outside its hours.</summary>
        public static float GustNow(Disaster d, long nowMs)
        {
            if (!(d?.Data is StormRecord r) || nowMs < d.ImpactMs || nowMs >= d.AftermathMs) return 0f;
            return r.GustAtHour((int)((nowMs - d.ImpactMs) / DisasterTime.Hour));
        }

        /// <summary>How hard it hits, 0 to 1: the gust between where damage starts (20 m/s) and 50 m/s, the same over the map.</summary>
        public override float IntensityAt(Disaster d, float x, float z, long nowMs)
        {
            if (d == null || d.Phase != DisasterPhase.Impact) return 0f;
            float gust = GustNow(d, nowMs);
            return (float)Clamp01((gust - StormRules.PoleOnsetMs) / 30.0);
        }

        public override void WriteData(Disaster d, BinaryWriter w) => (d.Data as StormRecord ?? new StormRecord()).Write(w);

        public override void ReadData(Disaster d, BinaryReader r, int length)
        {
            if (length > 0) d.Data = StormRecord.Read(r);
        }
    }
}
