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
