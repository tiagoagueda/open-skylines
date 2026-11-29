using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>Running traffic totals as the traffic simulation counts them (since it started).</summary>
    public struct TrafficTotals
    {
        /// <summary>Trips that arrived, all modes.</summary>
        public long Arrived;

        /// <summary>Bike rides that arrived (counted in <see cref="Arrived"/> too).</summary>
        public long Bikes;

        /// <summary>Public transport riders who reached their stop.</summary>
        public long Riders;

        /// <summary>Trips given up: no route, gridlock, stuck, flooded streets, road works.</summary>
        public long GivenUp;

        /// <summary>Gridlocks found.</summary>
        public long Gridlocks;

        /// <summary>Seconds the arrived trips took, summed.</summary>
        public double TripSeconds;

        /// <summary>Road vehicles' speed over their lane's limit, summed over the samples the traffic took (#590), and how many.</summary>
        public double SpeedShareSum;
        public long SpeedSamples;

        /// <summary>Household trips on foot that arrived (counted in <see cref="Arrived"/> too; version 3).</summary>
        public long Walks;
    }

    /// <summary>One closed month of traffic (issue #590).</summary>
    public struct TrafficMonth
    {
        /// <summary>Months since January 1970, as <see cref="Calendar.GameCalendar.MonthNumber"/>.</summary>
        public int Month;
        public long Arrived;
        public long Bikes;
        public long Riders;
        public long GivenUp;
        public long Gridlocks;

        /// <summary>The month's average trip, in seconds (0 with no trip).</summary>
        public double AverageTripSeconds;

        /// <summary>Road vehicles' average speed against their lane's limit over the month, 0 to 1 (NaN with no sample; version 2).</summary>
        public double AverageSpeedShare;

        /// <summary>Trips on foot that arrived; -1 for a month from before version 3, which did not count them.</summary>
        public long Walks;

        /// <summary>Trips by car and the other road vehicles: arrived trips that were neither bike rides nor on foot.</summary>
        public long Driven => Math.Max(0, Arrived - Bikes - Math.Max(0, Walks));
    }

    /// <summary>What the utility networks report at one solve: each utility's demand and supply, and the outages.</summary>
    public struct UtilitySample
    {
        public const int Kinds = 6;

        /// <summary>Power, water, sewers, gas, heat, fibre: what is asked for and what is served.</summary>
        public long[] Demand;
        public long[] Served;

        /// <summary>What each could supply (issue #746); null when not reported.</summary>
        public long[] Capacity;

        /// <summary>Lines tripped, loads shed, buildings dry (no water pressure), buildings with a supply problem.</summary>
        public int Tripped;
        public int Shed;
        public int Dry;
        public int Problems;
    }

    /// <summary>One closed month of the utilities: averages over the month's solves, outages at their worst.</summary>
    public struct UtilityMonth
    {
        public int Month;
        public long[] Demand;
        public long[] Served;
        public int Tripped;
        public int Shed;
        public int Dry;
        public int Problems;

        /// <summary>The month's average capacity and highest demand (version 4, issue #746); null for months from before.</summary>
        public long[] Capacity;
        public long[] Peak;

        /// <summary>The highest demand of <paramref name="kind"/> seen in the month; the average where the peak was not kept.</summary>
        public long PeakOf(int kind) => Peak != null ? Peak[kind] : Demand?[kind] ?? 0;

        /// <summary>The share of <paramref name="kind"/>'s demand met, 0 to 1, or NaN when nothing asked for it.</summary>
        public double Met(int kind) => Demand == null || Demand[kind] <= 0 ? double.NaN : Math.Min(1.0, Served[kind] / (double)Demand[kind]);
    }

    /// <summary>
    /// Monthly history of traffic and the utilities for the statistics window
    /// (issue #590). Traffic counts running totals, so this keeps the month so
    /// far as differences of what it last saw (<see cref="ObserveTraffic"/>);
    /// a total lower than the last one seen means the counts started again (a
    /// load) and counts from zero. Utilities are averaged over the solves of the
    /// month (<see cref="ObserveUtilities"/>), outages kept at their worst.
    /// <see cref="CloseMonth"/> turns the month so far into a record; the last
    /// <see cref="Kept"/> months are kept. Saved; one machine's own figures
    /// (never hashed in a multiplayer game), since the traffic totals restart
    /// on each machine when it loads.
    /// </summary>
    public sealed class NetworkHistory
    {
        /// <summary>
        /// 1: the first; 2 (#590): speed against the limit in the totals and each month; 3 (#590): trips on foot;
        /// 4 (#746): the utilities' capacity and peak demand, in the month so far and each month.
        /// </summary>
        public const int Version = 4;

        /// <summary>Ten years of months.</summary>
        public const int Kept = 120;

        readonly List<TrafficMonth> m_Traffic = new List<TrafficMonth>();
        readonly List<UtilityMonth> m_Utilities = new List<UtilityMonth>();

        TrafficTotals m_Seen;
        TrafficTotals m_Month;

        readonly long[] m_DemandSum = new long[UtilitySample.Kinds];
        readonly long[] m_ServedSum = new long[UtilitySample.Kinds];
        readonly long[] m_CapacitySum = new long[UtilitySample.Kinds];
        readonly long[] m_Peak = new long[UtilitySample.Kinds];
        int m_Samples;
        int m_CapacitySamples;
        int m_Tripped, m_Shed, m_Dry, m_Problems;

        public IReadOnlyList<TrafficMonth> Traffic => m_Traffic;
        public IReadOnlyList<UtilityMonth> Utilities => m_Utilities;

        /// <summary>The traffic of the month so far.</summary>
        public TrafficTotals TrafficSoFar => m_Month;

        /// <summary>Solves of the utilities seen this month.</summary>
        public int UtilitySamples => m_Samples;

        /// <summary>Adds what the totals grew by since they were last seen.</summary>
        public void ObserveTraffic(TrafficTotals now)
        {
            m_Month.Arrived += Grown(now.Arrived, m_Seen.Arrived);
            m_Month.Bikes += Grown(now.Bikes, m_Seen.Bikes);
            m_Month.Walks += Grown(now.Walks, m_Seen.Walks);
            m_Month.Riders += Grown(now.Riders, m_Seen.Riders);
            m_Month.GivenUp += Grown(now.GivenUp, m_Seen.GivenUp);
            m_Month.Gridlocks += Grown(now.Gridlocks, m_Seen.Gridlocks);
            m_Month.TripSeconds += now.TripSeconds >= m_Seen.TripSeconds ? now.TripSeconds - m_Seen.TripSeconds : Math.Max(0, now.TripSeconds);

            // The speed samples count again from zero with the counts (a load): the sum then starts again too.
            bool restarted = now.SpeedSamples < m_Seen.SpeedSamples;
            m_Month.SpeedSamples += Grown(now.SpeedSamples, m_Seen.SpeedSamples);
            m_Month.SpeedShareSum += restarted ? Math.Max(0, now.SpeedShareSum) : Math.Max(0, now.SpeedShareSum - m_Seen.SpeedShareSum);
            m_Seen = now;
        }

        static long Grown(long now, long seen) => now >= seen ? now - seen : Math.Max(0, now);

        /// <summary>Adds one solve of the networks to the month.</summary>
        public void ObserveUtilities(in UtilitySample s)
        {
            for (int k = 0; k < UtilitySample.Kinds; k++)
            {
                m_DemandSum[k] += s.Demand != null && k < s.Demand.Length ? Math.Max(0, s.Demand[k]) : 0;
                m_ServedSum[k] += s.Served != null && k < s.Served.Length ? Math.Max(0, s.Served[k]) : 0;
                m_Peak[k] = Math.Max(m_Peak[k], s.Demand != null && k < s.Demand.Length ? s.Demand[k] : 0);
                m_CapacitySum[k] += s.Capacity != null && k < s.Capacity.Length ? Math.Max(0, s.Capacity[k]) : 0;
            }

            m_Samples++;
            if (s.Capacity != null) m_CapacitySamples++;
            m_Tripped = Math.Max(m_Tripped, s.Tripped);
            m_Shed = Math.Max(m_Shed, s.Shed);
            m_Dry = Math.Max(m_Dry, s.Dry);
            m_Problems = Math.Max(m_Problems, s.Problems);
        }

        /// <summary>Closes month <paramref name="month"/>: its traffic, and its utilities if a solve was seen.</summary>
        public void CloseMonth(int month)
        {
            m_Traffic.Add(new TrafficMonth
            {
                Month = month,
                Arrived = m_Month.Arrived,
                Bikes = m_Month.Bikes,
                Riders = m_Month.Riders,
                GivenUp = m_Month.GivenUp,
                Gridlocks = m_Month.Gridlocks,
                AverageTripSeconds = m_Month.Arrived > 0 ? m_Month.TripSeconds / m_Month.Arrived : 0,
                AverageSpeedShare = m_Month.SpeedSamples > 0 ? m_Month.SpeedShareSum / m_Month.SpeedSamples : double.NaN,
                Walks = m_Month.Walks,
            });
            Trim(m_Traffic);
            m_Month = default;

            if (m_Samples > 0)
            {
                var u = new UtilityMonth
                {
                    Month = month, Demand = new long[UtilitySample.Kinds], Served = new long[UtilitySample.Kinds],
                    Tripped = m_Tripped, Shed = m_Shed, Dry = m_Dry, Problems = m_Problems,
                };
                for (int k = 0; k < UtilitySample.Kinds; k++)
                {
                    u.Demand[k] = m_DemandSum[k] / m_Samples;
                    u.Served[k] = m_ServedSum[k] / m_Samples;
                }

                if (m_CapacitySamples > 0)
                {
                    u.Capacity = new long[UtilitySample.Kinds];
                    u.Peak = (long[])m_Peak.Clone();
                    for (int k = 0; k < UtilitySample.Kinds; k++) u.Capacity[k] = m_CapacitySum[k] / m_CapacitySamples;
                }

                m_Utilities.Add(u);
                Trim(m_Utilities);
            }

            Array.Clear(m_DemandSum, 0, m_DemandSum.Length);
            Array.Clear(m_ServedSum, 0, m_ServedSum.Length);
            Array.Clear(m_CapacitySum, 0, m_CapacitySum.Length);
            Array.Clear(m_Peak, 0, m_Peak.Length);
            m_Samples = m_CapacitySamples = 0;
            m_Tripped = m_Shed = m_Dry = m_Problems = 0;
        }

        static void Trim<T>(List<T> list)
        {
            if (list.Count > Kept) list.RemoveRange(0, list.Count - Kept);
        }

        public void Clear()
        {
            m_Traffic.Clear();
            m_Utilities.Clear();
            m_Seen = default;
            m_Month = default;
            Array.Clear(m_DemandSum, 0, m_DemandSum.Length);
            Array.Clear(m_ServedSum, 0, m_ServedSum.Length);
            Array.Clear(m_CapacitySum, 0, m_CapacitySum.Length);
            Array.Clear(m_Peak, 0, m_Peak.Length);
            m_Samples = m_CapacitySamples = 0;
            m_Tripped = m_Shed = m_Dry = m_Problems = 0;
        }

        // ---- saving ------------------------------------------------------------

        public void Write(BinaryWriter o)
        {
            o.Write(Version);
            WriteTotals(o, m_Seen);
            WriteTotals(o, m_Month);
            o.Write(m_Samples);
            for (int k = 0; k < UtilitySample.Kinds; k++)
            {
                o.Write(m_DemandSum[k]);
                o.Write(m_ServedSum[k]);
            }

            o.Write(m_Tripped);
            o.Write(m_Shed);
            o.Write(m_Dry);
            o.Write(m_Problems);
            o.Write(m_CapacitySamples); // version 4
            for (int k = 0; k < UtilitySample.Kinds; k++)
            {
                o.Write(m_CapacitySum[k]);
                o.Write(m_Peak[k]);
            }

            o.Write(m_Traffic.Count);
            foreach (TrafficMonth t in m_Traffic)
            {
                o.Write(t.Month);
                o.Write(t.Arrived);
                o.Write(t.Bikes);
                o.Write(t.Riders);
                o.Write(t.GivenUp);
                o.Write(t.Gridlocks);
                o.Write(t.AverageTripSeconds);
                o.Write(t.AverageSpeedShare); // version 2
                o.Write(t.Walks); // version 3
            }

            o.Write(m_Utilities.Count);
            foreach (UtilityMonth u in m_Utilities)
            {
                o.Write(u.Month);
                for (int k = 0; k < UtilitySample.Kinds; k++)
                {
                    o.Write(u.Demand[k]);
                    o.Write(u.Served[k]);
                }

                o.Write(u.Tripped);
                o.Write(u.Shed);
                o.Write(u.Dry);
                o.Write(u.Problems);
                o.Write(u.Capacity != null); // version 4
                if (u.Capacity == null) continue;
                for (int k = 0; k < UtilitySample.Kinds; k++)
                {
                    o.Write(u.Capacity[k]);
                    o.Write(u.Peak[k]);
                }
            }
        }

        /// <summary>Reads what <see cref="Write"/> wrote, replacing everything; refuses a newer version or counts out of bounds.</summary>
        public void Read(BinaryReader i)
        {
            int version = i.ReadInt32();
            if (version < 1 || version > Version)
            {
                throw new InvalidDataException($"network history version {version} is not supported");
            }

            Clear();
            m_Seen = ReadTotals(i, version);
            m_Month = ReadTotals(i, version);
            m_Samples = Math.Max(0, i.ReadInt32());
            for (int k = 0; k < UtilitySample.Kinds; k++)
            {
                m_DemandSum[k] = i.ReadInt64();
                m_ServedSum[k] = i.ReadInt64();
            }

            m_Tripped = i.ReadInt32();
            m_Shed = i.ReadInt32();
            m_Dry = i.ReadInt32();
            m_Problems = i.ReadInt32();
            if (version >= 4)
            {
                m_CapacitySamples = Math.Max(0, i.ReadInt32());
                for (int k = 0; k < UtilitySample.Kinds; k++)
                {
                    m_CapacitySum[k] = i.ReadInt64();
                    m_Peak[k] = i.ReadInt64();
                }
            }

            int traffic = Count(i);
            for (int n = 0; n < traffic; n++)
            {
                var month = new TrafficMonth
                {
                    Month = i.ReadInt32(), Arrived = i.ReadInt64(), Bikes = i.ReadInt64(), Riders = i.ReadInt64(),
                    GivenUp = i.ReadInt64(), Gridlocks = i.ReadInt64(), AverageTripSeconds = i.ReadDouble(),
                    AverageSpeedShare = double.NaN, // a month from before version 2 has none
                    Walks = -1, // nor one from before version 3 its trips on foot
                };
                if (version >= 2)
                {
                    month.AverageSpeedShare = i.ReadDouble();
                }

                if (version >= 3)
                {
                    month.Walks = Math.Max(0, i.ReadInt64());
                }

                m_Traffic.Add(month);
            }

            int utilities = Count(i);
            for (int n = 0; n < utilities; n++)
            {
                var u = new UtilityMonth { Month = i.ReadInt32(), Demand = new long[UtilitySample.Kinds], Served = new long[UtilitySample.Kinds] };
                for (int k = 0; k < UtilitySample.Kinds; k++)
                {
                    u.Demand[k] = i.ReadInt64();
                    u.Served[k] = i.ReadInt64();
                }

                u.Tripped = i.ReadInt32();
                u.Shed = i.ReadInt32();
                u.Dry = i.ReadInt32();
                u.Problems = i.ReadInt32();
                if (version >= 4 && i.ReadBoolean())
                {
                    u.Capacity = new long[UtilitySample.Kinds];
                    u.Peak = new long[UtilitySample.Kinds];
                    for (int k = 0; k < UtilitySample.Kinds; k++)
                    {
                        u.Capacity[k] = i.ReadInt64();
                        u.Peak[k] = i.ReadInt64();
                    }
                }

                m_Utilities.Add(u);
            }
        }

        static int Count(BinaryReader i)
        {
            int n = i.ReadInt32();
            if (n < 0 || n > Kept)
            {
                throw new InvalidDataException($"network history: {n} months, at most {Kept}");
            }

            return n;
        }

        static void WriteTotals(BinaryWriter o, TrafficTotals t)
        {
            o.Write(t.Arrived);
            o.Write(t.Bikes);
            o.Write(t.Riders);
            o.Write(t.GivenUp);
            o.Write(t.Gridlocks);
            o.Write(t.TripSeconds);
            o.Write(t.SpeedShareSum); // version 2
            o.Write(t.SpeedSamples);
            o.Write(t.Walks); // version 3
        }

        static TrafficTotals ReadTotals(BinaryReader i, int version)
        {
            var t = new TrafficTotals
            {
                Arrived = i.ReadInt64(), Bikes = i.ReadInt64(), Riders = i.ReadInt64(),
                GivenUp = i.ReadInt64(), Gridlocks = i.ReadInt64(), TripSeconds = i.ReadDouble(),
            };
            if (version >= 2)
            {
                t.SpeedShareSum = i.ReadDouble();
                t.SpeedSamples = i.ReadInt64();
            }

            if (version >= 3)
            {
                t.Walks = i.ReadInt64();
            }

            return t;
        }
    }
}
