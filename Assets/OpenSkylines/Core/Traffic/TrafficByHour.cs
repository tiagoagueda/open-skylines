using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>One road's traffic by hour of the day (<see cref="TrafficByHour{TKey}"/>).</summary>
    public sealed class RoadDay
    {
        /// <summary>For each hour, the mean number of road vehicles on it at a time.</summary>
        public readonly float[] Vehicles = new float[24];

        /// <summary>For each hour, the mean share of their free speed those vehicles kept (1 with none).</summary>
        public readonly float[] Share = new float[24];

        public RoadDay()
        {
            for (int i = 0; i < Share.Length; i++) Share[i] = 1f;
        }
    }

    /// <summary>The busiest hour of a road's day.</summary>
    public readonly struct RoadPeak
    {
        /// <summary>The hour, 0 to 23; -1 when no vehicle has been seen.</summary>
        public readonly int Hour;

        public readonly float Vehicles;
        public readonly float Share;

        public RoadPeak(int hour, float vehicles, float share)
        {
            Hour = hour;
            Vehicles = vehicles;
            Share = share;
        }

        public bool Seen => Hour >= 0;
    }

    /// <summary>
    /// Traffic by hour of the day on every road (issue #731): how many road
    /// vehicles were on each, and how fast they went against the speed they
    /// could, hour by hour. Fed from the traffic's measures
    /// (<see cref="Sample"/> then <see cref="Add"/> for each road with
    /// vehicles); when the calendar hour changes the hour's mean is folded into
    /// the road's day, blended with the days before (<see cref="Blend"/>), so the
    /// day shown is a typical one. Roads never driven on take no room.
    /// Deterministic, and saved with the game.
    /// </summary>
    public sealed class TrafficByHour<TKey> where TKey : IEquatable<TKey>
    {
        /// <summary>The weight of the newest day's hour against the days before.</summary>
        public const float Blend = 0.3f;

        /// <summary>A road whose busiest hour averages fewer vehicles than this is forgotten.</summary>
        public const float Quiet = 0.02f;

        /// <summary>An hour of a road being gathered: vehicle counts over the samples, and their speed shares.</summary>
        public struct Gathered
        {
            public int Vehicles;
            public float ShareSum;
        }

        readonly Dictionary<TKey, RoadDay> m_Days = new Dictionary<TKey, RoadDay>();
        readonly Dictionary<TKey, Gathered> m_Pending = new Dictionary<TKey, Gathered>();

        /// <summary>The calendar hour being gathered (since the calendar's start), long.MinValue before the first sample.</summary>
        public long PendingHour { get; private set; } = long.MinValue;

        /// <summary>Samples gathered in <see cref="PendingHour"/>.</summary>
        public int PendingSamples { get; private set; }

        /// <summary>The hours of the day folded at least once, a bit each.</summary>
        public int HoursSeen { get; private set; }

        public IReadOnlyDictionary<TKey, RoadDay> Days => m_Days;
        public IReadOnlyDictionary<TKey, Gathered> Pending => m_Pending;

        /// <summary>Changes whenever a road's day may have changed, for views.</summary>
        public uint Revision { get; private set; }

        public static int HourOfDay(long calendarHour) => (int)(((calendarHour % 24) + 24) % 24);

        /// <summary>An hour with this share of the busiest hour's vehicles is a rush hour.</summary>
        public const float RushShare = 0.75f;

        /// <summary>A road whose busiest hour has fewer vehicles than this at a time has no rush.</summary>
        public const float RushVehicles = 1f;

        /// <summary>
        /// A road's rush hours: the stretches of hours with at least
        /// <see cref="RushShare"/> of its busiest hour's vehicles, each from its
        /// first hour to the hour it ends (24 for midnight), in order; one running
        /// over midnight is given as two. None where traffic is next to nothing,
        /// or as heavy all day.
        /// </summary>
        public static List<(int from, int to)> RushHours(RoadDay day)
        {
            var rush = new List<(int, int)>();
            if (day == null) return rush;
            float most = Busiest(day).Vehicles;
            if (most < RushVehicles) return rush;
            int from = -1;
            for (int h = 0; h <= 24; h++)
            {
                bool busy = h < 24 && day.Vehicles[h] >= most * RushShare;
                if (busy && from < 0) from = h;
                if (!busy && from >= 0)
                {
                    rush.Add((from, h));
                    from = -1;
                }
            }

            if (rush.Count == 1 && rush[0] == (0, 24)) rush.Clear();
            return rush;
        }

        public bool Seen(int hour) => (HoursSeen & (1 << hour)) != 0;

        /// <summary>Starts a sample of the roads in calendar hour <paramref name="calendarHour"/>, folding the hour before when it is over.</summary>
        public void Sample(long calendarHour)
        {
            if (calendarHour != PendingHour)
            {
                FoldPending();
                PendingHour = calendarHour;
            }

            PendingSamples++;
        }

        /// <summary>In the current sample, <paramref name="vehicles"/> on a road, their shares of free speed adding up to <paramref name="shareSum"/>.</summary>
        public void Add(TKey road, int vehicles, float shareSum)
        {
            if (vehicles <= 0)
            {
                return;
            }

            m_Pending.TryGetValue(road, out Gathered g);
            g.Vehicles += vehicles;
            g.ShareSum += Math.Max(0f, Math.Min(vehicles, shareSum));
            m_Pending[road] = g;
        }

        void FoldPending()
        {
            if (PendingHour == long.MinValue || PendingSamples <= 0)
            {
                m_Pending.Clear();
                PendingSamples = 0;
                return;
            }

            int hour = HourOfDay(PendingHour);
            bool seen = Seen(hour);

            // A road driven on for the first time: at an hour watched before, it had none then.
            foreach (KeyValuePair<TKey, Gathered> kv in m_Pending)
            {
                if (!m_Days.ContainsKey(kv.Key)) m_Days[kv.Key] = new RoadDay();
            }

            var gone = new List<TKey>();
            foreach (KeyValuePair<TKey, RoadDay> kv in m_Days)
            {
                RoadDay day = kv.Value;
                m_Pending.TryGetValue(kv.Key, out Gathered g);
                float mean = g.Vehicles / (float)PendingSamples;
                day.Vehicles[hour] = seen ? day.Vehicles[hour] + (mean - day.Vehicles[hour]) * Blend : mean;
                if (g.Vehicles > 0)
                {
                    float share = g.ShareSum / g.Vehicles;
                    // The first vehicles of an hour set its speed; later ones blend into it.
                    day.Share[hour] = seen && day.Share[hour] < 1f ? day.Share[hour] + (share - day.Share[hour]) * Blend : share;
                }
                else if (day.Vehicles[hour] < Quiet)
                {
                    day.Share[hour] = 1f;
                }

                if (Busiest(day).Vehicles < Quiet) gone.Add(kv.Key);
            }

            foreach (TKey key in gone) m_Days.Remove(key);
            HoursSeen |= 1 << hour;
            m_Pending.Clear();
            PendingSamples = 0;
            Revision++;
        }

        static RoadPeak Busiest(RoadDay day)
        {
            int best = -1;
            for (int h = 0; h < 24; h++)
            {
                if (day.Vehicles[h] > 0f && (best < 0 || day.Vehicles[h] > day.Vehicles[best])) best = h;
            }

            return best < 0 ? new RoadPeak(-1, 0f, 1f) : new RoadPeak(best, day.Vehicles[best], day.Share[best]);
        }

        /// <summary>The road's day, or null when nothing has driven on it in the hours watched.</summary>
        public RoadDay DayOf(TKey road) => m_Days.TryGetValue(road, out RoadDay day) ? day : null;

        /// <summary>The road's busiest hour (the earliest of equals).</summary>
        public RoadPeak PeakOf(TKey road) => m_Days.TryGetValue(road, out RoadDay day) ? Busiest(day) : new RoadPeak(-1, 0f, 1f);

        /// <summary>Forgets roads that are gone.</summary>
        public void Keep(Func<TKey, bool> exists)
        {
            var gone = new List<TKey>();
            foreach (TKey key in m_Days.Keys)
            {
                if (!exists(key)) gone.Add(key);
            }

            foreach (TKey key in m_Pending.Keys)
            {
                if (!exists(key) && !gone.Contains(key)) gone.Add(key);
            }

            foreach (TKey key in gone)
            {
                m_Days.Remove(key);
                m_Pending.Remove(key);
            }

            if (gone.Count > 0) Revision++;
        }

        public void Clear()
        {
            m_Days.Clear();
            m_Pending.Clear();
            PendingHour = long.MinValue;
            PendingSamples = 0;
            HoursSeen = 0;
            Revision++;
        }

        /// <summary>
        /// Writes the gathering hour and every road's day; roads in
        /// <paramref name="order"/> (every key of <see cref="Days"/> and
        /// <see cref="Pending"/>, in an order that is the same on every machine),
        /// each key written by <paramref name="writeKey"/>.
        /// </summary>
        public void Write(BinaryWriter w, IReadOnlyList<TKey> order, Action<TKey> writeKey)
        {
            w.Write(PendingHour);
            w.Write(PendingSamples);
            w.Write(HoursSeen);
            w.Write(order.Count);
            foreach (TKey key in order)
            {
                writeKey(key);
                bool has = m_Days.TryGetValue(key, out RoadDay day);
                w.Write(has);
                if (has)
                {
                    for (int h = 0; h < 24; h++)
                    {
                        w.Write(day.Vehicles[h]);
                        w.Write(day.Share[h]);
                    }
                }

                m_Pending.TryGetValue(key, out Gathered g);
                w.Write(g.Vehicles);
                w.Write(g.ShareSum);
            }
        }

        /// <summary>Reads what <see cref="Write"/> wrote; a road <paramref name="readKey"/> says is gone (false) is dropped.</summary>
        public void Read(BinaryReader r, Func<(bool ok, TKey key)> readKey)
        {
            Clear();
            PendingHour = r.ReadInt64();
            PendingSamples = r.ReadInt32();
            HoursSeen = r.ReadInt32();
            int count = global::OpenSkylines.Core.Saving.BoundedRead.Count(r, 13, what: "the roads' traffic by hour");
            for (int i = 0; i < count; i++)
            {
                (bool ok, TKey key) = readKey();
                RoadDay day = null;
                if (r.ReadBoolean())
                {
                    day = new RoadDay();
                    for (int h = 0; h < 24; h++)
                    {
                        day.Vehicles[h] = r.ReadSingle();
                        day.Share[h] = r.ReadSingle();
                    }
                }

                var g = new Gathered { Vehicles = r.ReadInt32(), ShareSum = r.ReadSingle() };
                if (!ok) continue;
                if (day != null) m_Days[key] = day;
                if (g.Vehicles > 0) m_Pending[key] = g;
            }
        }
    }
}
