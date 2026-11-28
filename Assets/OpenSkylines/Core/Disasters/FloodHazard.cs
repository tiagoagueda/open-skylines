using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>The danger of flood water to people (Defra/Environment Agency FD2320 classes).</summary>
    public enum FloodHazardClass : byte
    {
        /// <summary>Below 0.75: caution, shallow or still water.</summary>
        Low = 0,

        /// <summary>0.75 to 1.25: dangerous for some (children, the elderly, the infirm).</summary>
        DangerForSome = 1,

        /// <summary>1.25 to 2: dangerous for most.</summary>
        DangerForMost = 2,

        /// <summary>2 and up: dangerous for all, the emergency services too.</summary>
        DangerForAll = 3,
    }

    /// <summary>
    /// How fast flood water runs and how dangerous it is to the people caught
    /// in it (issue #580, docs/design/DISASTERS.md "Flood water and people").
    /// The velocity is Manning's over the flood plain, the water following
    /// the ground's slope; the hazard rating is FD2320's,
    /// HR = d × (v + 0.5) + DF; the casualties FD2321's (Risk to People),
    /// simplified: of the people in water of rating HR, 2 × HR in a hundred
    /// are hurt (times their vulnerability), and of those 2 × HR in a hundred die.
    /// </summary>
    public static class FloodHazard
    {
        /// <summary>Manning's roughness of a built-up flood plain (buildings, walls, cars in the way).</summary>
        public const double ManningN = 0.06;

        /// <summary>The flattest slope the water is taken to run down, and the steepest (beyond it, it is a torrent).</summary>
        public const double MinSlope = 0.0002, MaxSlope = 0.05;

        /// <summary>The fastest flood water counted, m/s.</summary>
        public const double MaxVelocityMs = 5;

        /// <summary>Ratings from which the classes start.</summary>
        public const double SomeFrom = 0.75, MostFrom = 1.25, AllFrom = 2.0;

        /// <summary>How much less a warning that reached people leaves of their vulnerability (they moved upstairs, kept out of the water).</summary>
        public const double WarnedVulnerability = 0.5;

        /// <summary>The water's speed, m/s, at <paramref name="depthM"/> over ground sloping <paramref name="slope"/> (rise over run).</summary>
        public static double VelocityMs(double depthM, double slope)
        {
            if (!(depthM > 0)) return 0;
            double s = double.IsNaN(slope) ? MinSlope : Math.Max(MinSlope, Math.Min(MaxSlope, Math.Abs(slope)));
            return Math.Min(MaxVelocityMs, Math.Pow(depthM, 2.0 / 3.0) * Math.Sqrt(s) / ManningN);
        }

        /// <summary>
        /// The water's speed from its own flow (issue #580), m/s: Manning's
        /// velocity at <paramref name="depthM"/> down the water surface's own
        /// slope <paramref name="waterSlope"/> (a river's fall along its
        /// stretch, which the flood follows, not the ground's slope across the
        /// plain), but no more than the flow over the banks,
        /// <paramref name="overbankM3s"/>, spread over the wet width
        /// <paramref name="wetWidthM"/> at this depth could carry
        /// (continuity: v ≤ Q / (W × d)). Without a flow (NaN or none over the
        /// banks) the water stands: 0. Without a slope, the flattest.
        /// </summary>
        public static double VelocityFromFlowMs(double depthM, double waterSlope, double overbankM3s, double wetWidthM)
        {
            if (!(depthM > 0) || !(overbankM3s > 0)) return 0;
            double manning = VelocityMs(depthM, double.IsNaN(waterSlope) ? MinSlope : waterSlope);
            if (!(wetWidthM > 0)) return manning;
            return Math.Min(manning, overbankM3s / (wetWidthM * depthM));
        }

        /// <summary>
        /// The water's speed behind a dam break's wave (issue #580), m/s: the
        /// front's own speed (<see cref="Terrain.DamBreakPlanner.WaveSpeedMs"/>)
        /// times the share of the station's depth standing there
        /// (<see cref="Terrain.DamBreakWave.ShareAt"/>): fastest as the wave
        /// stands at its height, slowing as the water goes down again.
        /// </summary>
        public static double DamBreakVelocityMs(double share) =>
            double.IsNaN(share) ? 0 : Terrain.DamBreakPlanner.WaveSpeedMs * Math.Max(0, Math.Min(1, share));

        /// <summary>
        /// How fast a storm surge's level rises or falls now, m/s (issue #580):
        /// its height over its rise, nothing while it stands at its height, its
        /// height over its fall as it goes, nothing before and after.
        /// </summary>
        public static double SurgeLevelRateMs(CoastalSurge s, long nowMs)
        {
            if (s == null || !(s.SurgeM > 0)) return 0;
            if (nowMs < s.ArriveMs || nowMs >= s.GoneMs) return 0;
            if (nowMs < s.PeakFromMs) return s.RiseS > 0 ? s.SurgeM / s.RiseS : 0;
            if (nowMs < s.PeakToMs) return 0;
            return s.RecedeS > 0 ? s.SurgeM / s.RecedeS : 0;
        }

        /// <summary>
        /// The speed of water spreading over land as the level rises (or
        /// draining off it as it falls), m/s: the front moves the rate of
        /// rise over the ground's slope (the flattest taken at
        /// <see cref="MinSlope"/>), at most <see cref="MaxVelocityMs"/>.
        /// </summary>
        public static double FrontVelocityMs(double levelRateMs, double slope)
        {
            if (!(Math.Abs(levelRateMs) > 0)) return 0;
            double s = double.IsNaN(slope) ? MinSlope : Math.Max(MinSlope, Math.Min(MaxSlope, Math.Abs(slope)));
            return Math.Min(MaxVelocityMs, Math.Abs(levelRateMs) / s);
        }

        /// <summary>
        /// People in a vehicle stalled in flood water (issue #580), by the water's
        /// depth over the road: none under 0.3 m (where a car starts to float;
        /// a bus 0.2 m later), then rising through 2 in a hundred drowned and a
        /// tenth hurt at 0.6 m (most cars swept away), a tenth drowned and a
        /// fifth hurt at 1.2 m, a quarter drowned from 2 m. After the vehicle
        /// stability limits drivers are warned of; rounded.
        /// </summary>
        public static CasualtyChance InVehicle(double depthM, bool bus)
        {
            double d = bus ? depthM - 0.2 : depthM;
            if (!(d >= s_VehicleDepth[0])) return default;
            for (int k = 1; k < s_VehicleDepth.Length; k++)
            {
                if (d > s_VehicleDepth[k]) continue;
                double t = (d - s_VehicleDepth[k - 1]) / (s_VehicleDepth[k] - s_VehicleDepth[k - 1]);
                return new CasualtyChance(Lerp(s_VehicleDeath, k, t), Lerp(s_VehicleInjury, k, t));
            }

            return new CasualtyChance(s_VehicleDeath[s_VehicleDeath.Length - 1], s_VehicleInjury[s_VehicleInjury.Length - 1]);
        }

        /// <summary>The chances of the water rising from <paramref name="beforeM"/> to <paramref name="depthM"/> for the people of a vehicle who came through the first.</summary>
        public static CasualtyChance InVehicleBetween(double beforeM, double depthM, bool bus) =>
            depthM <= beforeM ? default : CasualtyChance.Beyond(InVehicle(depthM, bus), InVehicle(beforeM, bus));

        static readonly double[] s_VehicleDepth = { 0.3, 0.6, 1.2, 2.0 };
        static readonly double[] s_VehicleDeath = { 0, 0.02, 0.1, 0.25 };
        static readonly double[] s_VehicleInjury = { 0.02, 0.1, 0.2, 0.25 };

        static double Lerp(double[] v, int k, double t) => v[k - 1] + (v[k] - v[k - 1]) * t;

        /// <summary>Water from this deep can be dangerous at all (the debris factor starts), metres.</summary>
        public const float DangerFromDepthM = 0.25f;

        /// <summary>FD2320's debris factor: none in shallow water, 0.5 from 0.25 m, 1 from 0.75 m (what deep water carries in a town).</summary>
        public static double DebrisFactor(double depthM) => depthM >= 0.75 ? 1.0 : depthM >= DangerFromDepthM ? 0.5 : 0.0;

        /// <summary>The hazard rating of water <paramref name="depthM"/> deep running at <paramref name="velocityMs"/>.</summary>
        public static double Rating(double depthM, double velocityMs)
        {
            if (!(depthM > 0)) return 0;
            double v = double.IsNaN(velocityMs) ? 0 : Math.Max(0, velocityMs);
            return depthM * (v + 0.5) + DebrisFactor(depthM);
        }

        public static FloodHazardClass ClassOf(double rating) =>
            rating >= AllFrom ? FloodHazardClass.DangerForAll
            : rating >= MostFrom ? FloodHazardClass.DangerForMost
            : rating >= SomeFrom ? FloodHazardClass.DangerForSome
            : FloodHazardClass.Low;

        /// <summary>
        /// One person's chances in water of this rating (nothing below
        /// <see cref="SomeFrom"/>): hurt 2 × HR %, times the vulnerability
        /// (<see cref="WarnedVulnerability"/> when warned), at most half;
        /// of the hurt, 2 × HR % die.
        /// </summary>
        public static CasualtyChance Chance(double rating, bool warned)
        {
            if (!(rating >= SomeFrom)) return default;
            double vulnerability = warned ? WarnedVulnerability : 1.0;
            double hurt = Math.Min(0.5, 0.02 * rating * vulnerability);
            double death = Math.Min(0.5, hurt * 0.02 * rating);
            return new CasualtyChance(death, hurt);
        }

        /// <summary>The chances of water rising from <paramref name="beforeRating"/> to <paramref name="rating"/> for someone who came through the first.</summary>
        public static CasualtyChance ChanceBetween(double beforeRating, double rating, bool warned) =>
            rating <= beforeRating ? default : CasualtyChance.Beyond(Chance(rating, warned), Chance(beforeRating, warned));

        /// <summary>A rating as the hundredths kept in <see cref="FloodExposure"/>.</summary>
        public static int Centis(double rating) => double.IsNaN(rating) || rating <= 0 ? 0 : (int)Math.Min(100_000, Math.Round(rating * 100));
    }

    /// <summary>
    /// The plain a river flood warning clears (issue #580): along a stretch,
    /// how far either side the ground stays below the water a flood of twice
    /// the bankfull flow would bring, with half a metre to spare.
    /// </summary>
    public static class FloodPlain
    {
        /// <summary>Points along a stretch the evacuation zone is centred on, metres apart.</summary>
        public const float SpacingM = 400f;

        /// <summary>Steps across the plain, metres, and the least half-width cleared.</summary>
        public const float StepM = 25f, MinHalfWidthM = 50f;

        /// <summary>Above the expected flood level, metres: the zone's margin.</summary>
        public const float FreeboardM = 0.5f;

        /// <summary>The flow the warning plans for, times the bankfull flow.</summary>
        public const double DesignFlowShare = 2.0;

        /// <summary>The water level the warning plans for over the river's surface <paramref name="bankLevel"/>.</summary>
        public static float LevelOver(float bankLevel, double bankfullM3s, float bankfullDepthM) =>
            bankLevel + RiverFloodDesignRise(bankfullM3s, bankfullDepthM) + FreeboardM;

        static float RiverFloodDesignRise(double bankfullM3s, float bankfullDepthM) =>
            Terrain.RiverFloodDesign.RiseM(bankfullM3s * DesignFlowShare, bankfullM3s, bankfullDepthM);

        /// <summary>
        /// How far from (x, z) along (dirX, dirZ) (a unit vector) the ground
        /// stays below <paramref name="level"/>, in steps of <see cref="StepM"/>,
        /// up to <paramref name="maxM"/>, metres: the first step above it ends the plain.
        /// </summary>
        public static float ReachM(Func<float, float, float> groundAt, float x, float z, float dirX, float dirZ, float level, float maxM)
        {
            if (groundAt == null || !(maxM > 0)) return 0f;
            float reach = 0f;
            for (float d = StepM; d <= maxM; d += StepM)
            {
                if (!(groundAt(x + dirX * d, z + dirZ * d) < level)) break;
                reach = d;
            }

            return reach;
        }

        /// <summary>The half-width to clear at a point of the river heading (dx, dz): the wider side, at least <see cref="MinHalfWidthM"/>.</summary>
        public static float HalfWidthM(Func<float, float, float> groundAt, float x, float z, float dx, float dz, float level, float maxM)
        {
            float len = (float)Math.Sqrt(dx * dx + dz * dz);
            if (!(len > 0)) return MinHalfWidthM;
            float nx = -dz / len, nz = dx / len;
            float left = ReachM(groundAt, x, z, nx, nz, level, maxM), right = ReachM(groundAt, x, z, -nx, -nz, level, maxM);
            return Math.Max(MinHalfWidthM, Math.Max(left, right));
        }
    }

    /// <summary>
    /// Where the flood water's own flow is known (issue #580): the plain beside
    /// each place of a river in flood, with the water surface's slope along
    /// the river, the flow over the banks and the wet width there, so the
    /// water's speed comes from its flow (<see cref="FloodHazard.VelocityFromFlowMs"/>)
    /// rather than the ground's slope. Built afresh by the game while it
    /// needs it, in a fixed order; never saved.
    /// </summary>
    public sealed class FloodFlowField
    {
        const float CellM = 256f;

        readonly List<Entry> m_Entries = new List<Entry>();
        readonly Dictionary<long, List<int>> m_Grid = new Dictionary<long, List<int>>();

        enum EntryKind : byte { Flow, Speed, Front }

        struct Entry
        {
            public EntryKind Kind;
            public float X, Z, HalfSideM;

            /// <summary>Flow: the water's fall, the flow over the banks, the wet width. Speed: <see cref="WaterSlope"/> holds the speed. Front: the level's rate.</summary>
            public double WaterSlope, OverbankM3s, WetWidthM;
        }

        public int Count => m_Entries.Count;

        public void Clear()
        {
            m_Entries.Clear();
            m_Grid.Clear();
        }

        /// <summary>
        /// The plain within a square <paramref name="halfSideM"/> either side of
        /// (x, z), its water falling <paramref name="waterSlope"/> along the
        /// river, <paramref name="overbankM3s"/> over the banks across
        /// <paramref name="wetWidthM"/>. Where squares overlap, the nearest centre wins.
        /// </summary>
        public void Add(float x, float z, float halfSideM, double waterSlope, double overbankM3s, double wetWidthM) =>
            Put(new Entry { Kind = EntryKind.Flow, X = x, Z = z, HalfSideM = halfSideM, WaterSlope = waterSlope, OverbankM3s = overbankM3s, WetWidthM = wetWidthM });

        /// <summary>Water whose speed is known outright within the square (a dam break's wave, <see cref="FloodHazard.DamBreakVelocityMs"/>), m/s.</summary>
        public void AddSpeed(float x, float z, float halfSideM, double velocityMs) =>
            Put(new Entry { Kind = EntryKind.Speed, X = x, Z = z, HalfSideM = halfSideM, WaterSlope = Math.Max(0, Math.Min(FloodHazard.MaxVelocityMs, velocityMs)) });

        /// <summary>Water whose level rises or falls at <paramref name="levelRateMs"/> within the square (a storm surge, <see cref="FloodHazard.SurgeLevelRateMs"/>): its speed is the front's over the ground's slope there.</summary>
        public void AddFront(float x, float z, float halfSideM, double levelRateMs) =>
            Put(new Entry { Kind = EntryKind.Front, X = x, Z = z, HalfSideM = halfSideM, WaterSlope = levelRateMs });

        void Put(Entry entry)
        {
            float x = entry.X, z = entry.Z, halfSideM = entry.HalfSideM;
            if (!(halfSideM > 0) || float.IsNaN(x) || float.IsNaN(z)) return;
            int index = m_Entries.Count;
            m_Entries.Add(entry);
            int i0 = Cell(x - halfSideM), i1 = Cell(x + halfSideM), j0 = Cell(z - halfSideM), j1 = Cell(z + halfSideM);
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    long key = Key(i, j);
                    if (!m_Grid.TryGetValue(key, out List<int> list)) m_Grid[key] = list = new List<int>();
                    list.Add(index);
                }
            }
        }

        static int Cell(float v) => (int)Math.Floor(v / CellM);

        static long Key(int i, int j) => ((long)i << 32) ^ (uint)j;

        /// <summary>
        /// The water's speed at (x, z), <paramref name="depthM"/> deep, from its
        /// own flow; false where it is not known. <paramref name="slopeAt"/>
        /// gives the ground's slope there, for a surge's front (none: the flattest).
        /// </summary>
        public bool TryVelocity(float x, float z, double depthM, out double velocityMs, Func<float, float, double> slopeAt = null)
        {
            velocityMs = 0;
            if (!m_Grid.TryGetValue(Key(Cell(x), Cell(z)), out List<int> list)) return false;
            int best = -1;
            float bestD2 = float.MaxValue;
            foreach (int k in list)
            {
                Entry e = m_Entries[k];
                float dx = x - e.X, dz = z - e.Z;
                if (Math.Abs(dx) > e.HalfSideM || Math.Abs(dz) > e.HalfSideM) continue;
                float d2 = dx * dx + dz * dz;
                if (d2 < bestD2)
                {
                    bestD2 = d2;
                    best = k;
                }
            }

            if (best < 0) return false;
            Entry b = m_Entries[best];
            velocityMs = !(depthM > 0) ? 0
                : b.Kind == EntryKind.Speed ? b.WaterSlope
                : b.Kind == EntryKind.Front ? FloodHazard.FrontVelocityMs(b.WaterSlope, slopeAt != null ? slopeAt(x, z) : double.NaN)
                : FloodHazard.VelocityFromFlowMs(depthM, b.WaterSlope, b.OverbankM3s, b.WetWidthM);
            return true;
        }
    }

    /// <summary>
    /// Who the flood water has caught (issue #580): one flood event at a time
    /// (from the first hour anyone stands in dangerous water to
    /// <see cref="EventEndsHours"/> after the last), with the worst rating
    /// each person has been drawn for, so a person is drawn again only
    /// for what deeper or faster water adds. Kept by the game, saved.
    /// </summary>
    public sealed class FloodExposure
    {
        public const byte Format = 1;

        /// <summary>An event ends this long after the last hour anyone was caught, hours.</summary>
        public const long EventEndsHours = 72;

        /// <summary>Most people a save may hold.</summary>
        public const int MaxPeople = 4_000_000;

        readonly SortedDictionary<ulong, int> m_Worst = new SortedDictionary<ulong, int>();

        /// <summary>The event now (its id keys the draws), 0 when none; the next id.</summary>
        public int EventId { get; private set; }
        public int NextEventId { get; private set; } = 1;

        /// <summary>The calendar hour anyone was last caught, and the last hour stepped.</summary>
        public long LastExposedHour { get; private set; } = long.MinValue;
        public long LastHour { get; set; } = long.MinValue;

        /// <summary>Since the last notice: the drowned and hurt; the hour of the last notice.</summary>
        public int UnreportedDeaths, UnreportedInjured;
        public long LastNoticeHour = long.MinValue;

        /// <summary>The event's totals.</summary>
        public int Deaths, Injured;

        public int Count => m_Worst.Count;

        /// <summary>The worst rating (hundredths) a person has been drawn for in this event, 0 for none.</summary>
        public int WorstOf(ulong person) => m_Worst.TryGetValue(person, out int c) ? c : 0;

        /// <summary>Someone is caught this hour: opens an event if none is open.</summary>
        public void Exposed(long hour)
        {
            if (EventId == 0)
            {
                EventId = NextEventId++;
                Deaths = Injured = 0;
            }

            LastExposedHour = hour;
        }

        /// <summary>Raises the worst rating a person was drawn for.</summary>
        public void Raise(ulong person, int centis)
        {
            if (EventId == 0 || centis <= WorstOf(person)) return;
            m_Worst[person] = centis;
        }

        /// <summary>The event closes once nobody has been caught for <see cref="EventEndsHours"/>. Whether it closed now.</summary>
        public bool CloseIfQuiet(long hour)
        {
            if (EventId == 0 || LastExposedHour == long.MinValue || hour - LastExposedHour < EventEndsHours) return false;
            EventId = 0;
            m_Worst.Clear();
            return true;
        }

        public void Write(BinaryWriter w)
        {
            w.Write(Format);
            w.Write(EventId);
            w.Write(NextEventId);
            w.Write(LastExposedHour);
            w.Write(LastHour);
            w.Write(UnreportedDeaths);
            w.Write(UnreportedInjured);
            w.Write(LastNoticeHour);
            w.Write(Deaths);
            w.Write(Injured);
            w.Write(m_Worst.Count);
            foreach (KeyValuePair<ulong, int> p in m_Worst)
            {
                w.Write(p.Key);
                w.Write(p.Value);
            }
        }

        public static FloodExposure Read(BinaryReader r)
        {
            byte format = r.ReadByte();
            if (format < 1 || format > Format) throw new InvalidDataException("Flood exposure format " + format + " is not one this game reads.");
            var e = new FloodExposure
            {
                EventId = r.ReadInt32(),
                NextEventId = r.ReadInt32(),
                LastExposedHour = r.ReadInt64(),
                LastHour = r.ReadInt64(),
                UnreportedDeaths = r.ReadInt32(),
                UnreportedInjured = r.ReadInt32(),
                LastNoticeHour = r.ReadInt64(),
                Deaths = r.ReadInt32(),
                Injured = r.ReadInt32(),
            };
            int n = r.ReadInt32();
            if (n < 0 || n > MaxPeople) throw new InvalidDataException("The people caught by the flood are damaged.");
            for (int i = 0; i < n; i++)
            {
                ulong id = r.ReadUInt64();
                int c = r.ReadInt32();
                if (c > 0) e.m_Worst[id] = c;
            }

            if (e.NextEventId < 1) e.NextEventId = 1;
            if (e.EventId < 0) e.EventId = 0;
            return e;
        }
    }
}
