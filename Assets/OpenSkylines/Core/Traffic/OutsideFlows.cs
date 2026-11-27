using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>
    /// Traffic beyond the governed municipality, as summed flows instead of agents
    /// (docs/design/TRAFFIC.md, "Beyond the municipality"). Every lane carries the
    /// territory its middle lies in (<c>TerritorySet</c>: 1 governed, 0 past every
    /// known boundary, 2 to 254 a neighbour); lanes not in the governed one are
    /// <i>outside</i>. A vehicle whose route reaches an outside lane is handed over:
    /// it leaves the agent simulation, is counted on each outside lane of the stretch
    /// it drives, and takes the time those lanes give at their summed flow; it comes
    /// back as an agent at the first governed lane after the stretch (or arrives, if
    /// its trip ends outside).
    ///
    /// <para><b>Flows.</b> Each outside lane counts the vehicles that entered it in
    /// <see cref="Buckets"/> buckets of <see cref="BucketSeconds"/> seconds (the last
    /// hour, rolling), plus a background flow other models may put on it (through
    /// traffic, the neighbouring municipalities). Travel time follows the BPR
    /// volume-delay curve (Bureau of Public Roads, 1964): free time times
    /// 1 + <see cref="Alpha"/> (flow / capacity)^<see cref="Beta"/>, capped at
    /// <see cref="MaxSlowdown"/>. Capacity comes from the lane's speed limit
    /// (<see cref="CapacityVph"/>); lanes with none (footways, bike lanes, track)
    /// never slow.</para>
    ///
    /// <para><b>Determinism.</b> Counts are whole numbers, changed only by the traffic
    /// simulation at its ticks, kept in lane order, and saved; territory and capacity
    /// are worked out again from the map and the roads; the background is set again by
    /// whoever owns it.</para>
    /// </summary>
    public sealed class OutsideFlows
    {
        /// <summary>Seconds a count bucket covers.</summary>
        public const int BucketSeconds = 300;

        /// <summary>Buckets kept: together, the last hour.</summary>
        public const int Buckets = 12;

        /// <summary>Movement-clock ticks a bucket covers.</summary>
        public const int BucketTicks = BucketSeconds * SimConstants.TicksPerSecond;

        /// <summary>BPR curve: the delay at capacity (0.15: 15 % slower when flow equals capacity)...</summary>
        public const float Alpha = 0.15f;

        /// <summary>...and how sharply it grows past it.</summary>
        public const int Beta = 4;

        /// <summary>The most a lane's flow can multiply its free time by.</summary>
        public const float MaxSlowdown = 10f;

        /// <summary>The territory value of the governed municipality (<c>TerritorySet.Governed</c>).</summary>
        public const byte Governed = 1;

        byte[] m_Territory = Array.Empty<byte>();
        int[] m_Capacity = Array.Empty<int>();
        readonly SortedDictionary<int, int[]> m_Counts = new SortedDictionary<int, int[]>();
        readonly SortedDictionary<int, int> m_Background = new SortedDictionary<int, int>();
        long m_Serial = -1;

        /// <summary>Lanes it knows the territory of (0 until <see cref="SetLanes"/>: every lane governed).</summary>
        public int Lanes => m_Territory.Length;

        /// <summary>Lanes outside the governed municipality.</summary>
        public int OutsideLanes { get; private set; }

        /// <summary>Whether any lane is outside (nothing is handed over otherwise).</summary>
        public bool AnyOutside => OutsideLanes > 0;

        /// <summary>The bucket counts run to (tick / <see cref="BucketTicks"/>), or -1 before any count.</summary>
        public long Serial => m_Serial;

        /// <summary>
        /// Sets each lane's territory and capacity (vehicles an hour; 0 for no limit).
        /// Counts are kept: territory can change under them (the scenario editor).
        /// </summary>
        public void SetLanes(byte[] territory, int[] capacityVph)
        {
            m_Territory = territory ?? Array.Empty<byte>();
            m_Capacity = capacityVph ?? new int[m_Territory.Length];
            int outside = 0;
            foreach (byte t in m_Territory)
            {
                if (t != Governed)
                {
                    outside++;
                }
            }

            OutsideLanes = outside;
        }

        /// <summary>The territory of a lane's middle (<see cref="Governed"/> for a lane it does not know).</summary>
        public byte TerritoryOf(int lane) => (uint)lane < (uint)m_Territory.Length ? m_Territory[lane] : Governed;

        /// <summary>Whether a lane lies outside the governed municipality.</summary>
        public bool IsOutside(int lane) => TerritoryOf(lane) != Governed;

        /// <summary>Capacity of a lane in vehicles an hour (0: no limit).</summary>
        public int CapacityOf(int lane) => (uint)lane < (uint)m_Capacity.Length ? m_Capacity[lane] : 0;

        /// <summary>
        /// Saturation flow of one lane by its speed limit (m/s), vehicles an hour, as
        /// <c>RoadLinkCapacity</c> gives by road class: 1 900 at motorway speeds
        /// (25 m/s and up), 1 500 on fast roads (19.4), 1 200 at 50 km/h and over
        /// (13.8), 900 from 30 km/h (8.3), 600 below.
        /// </summary>
        public static int CapacityVph(float speedLimit) =>
            speedLimit >= 25f ? 1900
            : speedLimit >= 19.4f ? 1500
            : speedLimit >= 13.8f ? 1200
            : speedLimit >= 8.3f ? 900
            : 600;

        /// <summary>
        /// Where a vehicle handed over at step <paramref name="from"/> of a route of
        /// <paramref name="steps"/> steps comes back as an agent: the first later step
        /// that is a lane in the governed municipality (<paramref name="laneOfStep"/>
        /// gives a step's lane, or -1 for a turn through a junction, which is driven
        /// with the stretch it ends). -1 when the route ends outside.
        /// </summary>
        public int ResumeStep(int steps, int from, Func<int, int> laneOfStep)
        {
            for (int s = Math.Max(0, from + 1); s < steps; s++)
            {
                int lane = laneOfStep(s);
                if (lane >= 0 && !IsOutside(lane))
                {
                    return s;
                }
            }

            return -1;
        }

        /// <summary>Rolls the buckets on to <paramref name="tick"/>: buckets an hour old are emptied.</summary>
        public void Advance(ulong tick)
        {
            long serial = (long)(tick / BucketTicks);
            if (m_Serial < 0 || serial <= m_Serial)
            {
                m_Serial = Math.Max(m_Serial, serial);
                return;
            }

            long steps = Math.Min(Buckets, serial - m_Serial);
            List<int> empty = null;
            foreach (KeyValuePair<int, int[]> pair in m_Counts)
            {
                bool any = false;
                for (long s = 1; s <= steps; s++)
                {
                    pair.Value[(int)((m_Serial + s) % Buckets)] = 0;
                }

                foreach (int c in pair.Value)
                {
                    any |= c != 0;
                }

                if (!any)
                {
                    (empty ??= new List<int>()).Add(pair.Key);
                }
            }

            if (empty != null)
            {
                foreach (int lane in empty)
                {
                    m_Counts.Remove(lane);
                }
            }

            m_Serial = serial;
        }

        /// <summary>A vehicle entered <paramref name="lane"/> at <paramref name="tick"/>.</summary>
        public void Count(int lane, ulong tick)
        {
            if (lane < 0)
            {
                return;
            }

            Advance(tick);
            if (!m_Counts.TryGetValue(lane, out int[] counts))
            {
                counts = new int[Buckets];
                m_Counts[lane] = counts;
            }

            counts[(int)(m_Serial % Buckets)]++;
        }

        /// <summary>Vehicles counted on a lane in the last hour (not the background).</summary>
        public int CountedOn(int lane)
        {
            if (!m_Counts.TryGetValue(lane, out int[] counts))
            {
                return 0;
            }

            int n = 0;
            foreach (int c in counts)
            {
                n += c;
            }

            return n;
        }

        /// <summary>Lanes with vehicles counted in the last hour, in lane order.</summary>
        public IEnumerable<int> CountedLanes => m_Counts.Keys;

        /// <summary>
        /// Puts a steady flow of <paramref name="vehiclesPerHour"/> on a lane on top of
        /// what is counted (0 takes it off): through traffic, or the neighbouring
        /// municipalities' own traffic from their model. Not saved: its owner sets it again.
        /// </summary>
        public void SetBackground(int lane, int vehiclesPerHour)
        {
            if (vehiclesPerHour > 0)
            {
                m_Background[lane] = vehiclesPerHour;
            }
            else
            {
                m_Background.Remove(lane);
            }
        }

        /// <summary>Takes every background flow off.</summary>
        public void ClearBackground() => m_Background.Clear();

        public int BackgroundOn(int lane) => m_Background.TryGetValue(lane, out int v) ? v : 0;

        /// <summary>Vehicles an hour a neighbouring municipality puts on its roads, per thousand residents and jobs together (a busy hour: about one car trip in ten people and jobs).</summary>
        public const int NeighbourVphPerThousand = 100;

        /// <summary>The most of a lane's capacity a neighbour's own traffic takes, so the city's vehicles still get through.</summary>
        public const int NeighbourMaxSharePermille = 800;

        /// <summary>
        /// Puts a neighbouring municipality's own traffic on its outside lanes as a background
        /// flow (<c>NeighbourSet</c>, issue #334): <see cref="NeighbourVphPerThousand"/> vehicles an
        /// hour per thousand residents and jobs, shared evenly over its driving lanes on the map,
        /// each held to <see cref="NeighbourMaxSharePermille"/> of its capacity. Replaces what that
        /// territory had. Returns the vehicles an hour put on the lanes.
        /// </summary>
        public int SetNeighbourBackground(byte territory, long population, long jobs)
        {
            var lanes = new List<int>();
            for (int l = 0; l < m_Territory.Length; l++)
            {
                if (m_Territory[l] == territory && territory != Governed && m_Capacity[l] > 0)
                {
                    lanes.Add(l);
                }
            }

            foreach (int l in lanes)
            {
                m_Background.Remove(l);
            }

            long total = Math.Max(0L, population + jobs) * NeighbourVphPerThousand / 1000;
            if (lanes.Count == 0 || total <= 0)
            {
                return 0;
            }

            long each = total / lanes.Count;
            int put = 0;
            foreach (int l in lanes)
            {
                int vph = (int)Math.Min(each, (long)m_Capacity[l] * NeighbourMaxSharePermille / 1000);
                SetBackground(l, vph);
                put += Math.Max(0, vph);
            }

            return put;
        }

        /// <summary>Lanes with a background flow, in lane order.</summary>
        public IEnumerable<int> BackgroundLanes => m_Background.Keys;

        /// <summary>Vehicles an hour on a lane: counted in the last hour, plus its background.</summary>
        public int FlowVph(int lane) => CountedOn(lane) + BackgroundOn(lane);

        /// <summary>How many times its free time a lane takes at its flow now (1 and up).</summary>
        public float SlowdownOf(int lane) => Slowdown(FlowVph(lane), CapacityOf(lane));

        /// <summary>Share of its free speed traffic keeps on a lane at its flow now (0.1 to 1).</summary>
        public float ShareOf(int lane) => 1f / SlowdownOf(lane);

        /// <summary>The BPR slowdown at a flow against a capacity (vehicles an hour; no capacity: 1).</summary>
        public static float Slowdown(int flowVph, int capacityVph)
        {
            if (capacityVph <= 0 || flowVph <= 0)
            {
                return 1f;
            }

            float x = flowVph / (float)capacityVph;
            float x2 = x * x;
            return Math.Min(MaxSlowdown, 1f + Alpha * x2 * x2);
        }

        /// <summary>
        /// Vehicles an hour on the outside lanes of one territory (a neighbour's number, or
        /// 0 past every boundary), all together: what a model of that municipality reads.
        /// </summary>
        public int FlowIn(byte territory)
        {
            int total = 0;
            foreach (KeyValuePair<int, int[]> pair in m_Counts)
            {
                if (TerritoryOf(pair.Key) == territory)
                {
                    total += CountedOn(pair.Key);
                }
            }

            foreach (KeyValuePair<int, int> pair in m_Background)
            {
                if (TerritoryOf(pair.Key) == territory)
                {
                    total += pair.Value;
                }
            }

            return total;
        }

        /// <summary>
        /// Takes the counts of the lanes still there after a road edit:
        /// <paramref name="newLaneOf"/> gives the new lane for an old one, or -1.
        /// </summary>
        public void CarryFrom(OutsideFlows old, Func<int, int> newLaneOf)
        {
            m_Serial = old.m_Serial;
            foreach (KeyValuePair<int, int[]> pair in old.m_Counts)
            {
                int lane = newLaneOf(pair.Key);
                if (lane >= 0 && !m_Counts.ContainsKey(lane))
                {
                    m_Counts[lane] = (int[])pair.Value.Clone();
                }
            }
        }

        /// <summary>
        /// Writes the bucket the counts run to and every counted lane, in lane order, with
        /// its lane key from <paramref name="keyOf"/>, so the counts find their lanes on changed roads.
        /// </summary>
        public void Write(BinaryWriter w, Func<int, long> keyOf)
        {
            w.Write(m_Serial);
            w.Write(m_Counts.Count);
            foreach (KeyValuePair<int, int[]> pair in m_Counts)
            {
                w.Write(pair.Key);
                w.Write(keyOf(pair.Key));
                foreach (int c in pair.Value)
                {
                    w.Write(c);
                }
            }
        }

        /// <summary>What <see cref="Write"/> wrote, to be put back with <see cref="Restore"/>.</summary>
        public readonly struct Saved
        {
            public readonly long Serial;
            public readonly List<(int lane, long key, int[] counts)> Lanes;

            public Saved(long serial, List<(int lane, long key, int[] counts)> lanes)
            {
                Serial = serial;
                Lanes = lanes;
            }
        }

        public static Saved Read(BinaryReader r)
        {
            long serial = r.ReadInt64();
            int count = r.ReadInt32();
            if (count < 0)
            {
                throw new InvalidDataException($"Outside traffic: {count} lanes.");
            }

            var lanes = new List<(int, long, int[])>(Math.Min(count, 1 << 16));
            for (int i = 0; i < count; i++)
            {
                int lane = r.ReadInt32();
                long key = r.ReadInt64();
                var counts = new int[Buckets];
                for (int b = 0; b < Buckets; b++)
                {
                    counts[b] = r.ReadInt32();
                }

                lanes.Add((lane, key, counts));
            }

            return new Saved(serial, lanes);
        }

        /// <summary>
        /// Puts saved counts back: by lane number when the roads came back the same
        /// (<paramref name="sameLanes"/>), otherwise by lane key through <paramref name="laneOfKey"/> (-1 for gone).
        /// </summary>
        public void Restore(Saved saved, bool sameLanes, Func<long, int> laneOfKey)
        {
            m_Counts.Clear();
            m_Serial = saved.Lanes == null ? -1 : saved.Serial;
            if (saved.Lanes == null)
            {
                return;
            }

            foreach ((int lane, long key, int[] counts) in saved.Lanes)
            {
                int at = sameLanes ? lane : laneOfKey(key);
                if (at >= 0 && !m_Counts.ContainsKey(at))
                {
                    m_Counts[at] = (int[])counts.Clone();
                }
            }
        }
    }
}
