using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>
    /// How fast road traffic moves on each lane, as the route costs see it: for
    /// every lane, the share of their free speed its vehicles kept, measured from
    /// the simulated traffic every <see cref="IntervalTicks"/> ticks
    /// (<see cref="Begin"/>, <see cref="Add"/>, <see cref="End"/>) and blended with
    /// the measure before. The pathfinder divides a lane's free-flow time by it, so
    /// routes go round jams. It is simulation state: fed only from the traffic
    /// simulation at fixed ticks (never from what is drawn), saved with the traffic,
    /// and carried across road edits by lane key.
    /// </summary>
    public sealed class LaneCongestion
    {
        /// <summary>Seconds between measures.</summary>
        public const int IntervalSeconds = 10;

        /// <summary>Movement-clock ticks between measures.</summary>
        public const int IntervalTicks = IntervalSeconds * SimConstants.TicksPerSecond;

        /// <summary>Weight of the newest measure against the lane's share before (1: no blending).</summary>
        public const float Blend = 0.5f;

        /// <summary>The lowest share a route cost uses, so a standing queue costs at most five times its free-flow time.</summary>
        public const float MinShare = 0.2f;

        /// <summary>A lane on the way ahead below this share makes a driver look for another way at the next junction.</summary>
        public const float RerouteBelow = 0.5f;

        /// <summary>A new way is taken only if it is at least this share quicker than the way ahead...</summary>
        public const float RerouteGain = 0.15f;

        /// <summary>...and saves at least this many seconds, so drivers do not swap back and forth.</summary>
        public const float RerouteMinSeconds = 20f;

        float[] m_Share;
        float[] m_Sum;
        int[] m_Count;

        public LaneCongestion(int lanes)
        {
            lanes = Math.Max(0, lanes);
            m_Share = new float[lanes];
            m_Sum = new float[lanes];
            m_Count = new int[lanes];
            for (int i = 0; i < lanes; i++)
            {
                m_Share[i] = 1f;
            }
        }

        /// <summary>Lanes it covers.</summary>
        public int Lanes => m_Share.Length;

        /// <summary>Tick of the last measure (0 before the first).</summary>
        public ulong MeasuredTick { get; private set; }

        /// <summary>Changes whenever any share may have changed (a measure, a load, a set), so cached route costs know to look again.</summary>
        public uint Revision { get; private set; }

        /// <summary>Lanes below a share of 1 now.</summary>
        public int SlowedLanes
        {
            get
            {
                int n = 0;
                foreach (float s in m_Share)
                {
                    if (s < 1f)
                    {
                        n++;
                    }
                }

                return n;
            }
        }

        /// <summary>Whether a measure is due at <paramref name="tick"/>.</summary>
        public static bool IsDue(ulong tick) => tick % (ulong)IntervalTicks == 0;

        /// <summary>Share of their free speed the lane's vehicles keep (1 when free or unknown).</summary>
        public float ShareOf(int lane) => (uint)lane < (uint)m_Share.Length ? m_Share[lane] : 1f;

        /// <summary>The share a route cost uses: <see cref="ShareOf"/>, no lower than <see cref="MinShare"/>.</summary>
        public float CostShareOf(int lane) => Math.Max(MinShare, ShareOf(lane));

        /// <summary>Vehicles the last measure counted on the lane (0 before the first, or for an unknown lane); read by <see cref="TypicalCongestion"/>, issue #179.</summary>
        public int MeasuredVehicles(int lane) => (uint)lane < (uint)m_Count.Length ? m_Count[lane] : 0;

        /// <summary>Starts a measure.</summary>
        public void Begin()
        {
            Array.Clear(m_Sum, 0, m_Sum.Length);
            Array.Clear(m_Count, 0, m_Count.Length);
        }

        /// <summary>A vehicle on <paramref name="lane"/> going at <paramref name="speed"/> where it could go at <paramref name="freeSpeed"/> (m/s).</summary>
        public void Add(int lane, float speed, float freeSpeed)
        {
            if ((uint)lane >= (uint)m_Sum.Length || !(freeSpeed > 0f))
            {
                return;
            }

            m_Sum[lane] += Math.Min(1f, Math.Max(0f, speed / freeSpeed));
            m_Count[lane]++;
        }

        /// <summary>
        /// Ends a measure taken at <paramref name="tick"/>: a lane with no vehicle is free
        /// again (share 1); one with vehicles moves halfway (<see cref="Blend"/>) from its
        /// share before to their mean share now. Returns the lanes below a share of 1.
        /// </summary>
        public int End(ulong tick)
        {
            MeasuredTick = tick;
            Revision++;
            int slowed = 0;
            for (int i = 0; i < m_Share.Length; i++)
            {
                if (m_Count[i] == 0)
                {
                    m_Share[i] = 1f;
                    continue;
                }

                float now = m_Sum[i] / m_Count[i];
                m_Share[i] = Math.Min(1f, Math.Max(0f, m_Share[i] + (now - m_Share[i]) * Blend));
                if (m_Share[i] < 1f)
                {
                    slowed++;
                }
            }

            return slowed;
        }

        /// <summary>Whether a new way taking <paramref name="newSeconds"/> is worth leaving the way ahead, which takes <paramref name="currentSeconds"/>.</summary>
        public static bool WorthRerouting(float currentSeconds, float newSeconds) =>
            newSeconds <= currentSeconds * (1f - RerouteGain) && currentSeconds - newSeconds >= RerouteMinSeconds;

        /// <summary>Sets a lane's share directly (loading, tests).</summary>
        public void SetShare(int lane, float share)
        {
            if ((uint)lane < (uint)m_Share.Length)
            {
                m_Share[lane] = Math.Min(1f, Math.Max(0f, share));
                Revision++;
            }
        }

        /// <summary>
        /// Takes the shares of the lanes that are still there after a road edit:
        /// <paramref name="newLaneOf"/> gives the new lane for an old one, or -1.
        /// </summary>
        public void CarryFrom(LaneCongestion old, Func<int, int> newLaneOf)
        {
            MeasuredTick = old.MeasuredTick;
            Revision++;
            for (int l = 0; l < old.m_Share.Length; l++)
            {
                if (old.m_Share[l] < 1f)
                {
                    SetShare(newLaneOf(l), old.m_Share[l]);
                }
            }
        }

        /// <summary>
        /// Writes the tick of the last measure and every lane below a share of 1, in lane
        /// order, with its lane key from <paramref name="keyOf"/>, so the same state always
        /// gives the same bytes and the shares find their lanes on changed roads.
        /// </summary>
        public void Write(BinaryWriter w, Func<int, long> keyOf)
        {
            w.Write(MeasuredTick);
            w.Write(SlowedLanes);
            for (int l = 0; l < m_Share.Length; l++)
            {
                if (m_Share[l] < 1f)
                {
                    w.Write(l);
                    w.Write(keyOf(l));
                    w.Write(m_Share[l]);
                }
            }
        }

        /// <summary>What <see cref="Write"/> wrote, to be put back with <see cref="Restore"/>.</summary>
        public readonly struct Saved
        {
            public readonly ulong MeasuredTick;
            public readonly List<(int lane, long key, float share)> Lanes;

            public Saved(ulong measuredTick, List<(int lane, long key, float share)> lanes)
            {
                MeasuredTick = measuredTick;
                Lanes = lanes;
            }
        }

        /// <summary>Reads what <see cref="Write"/> wrote.</summary>
        public static Saved Read(BinaryReader r)
        {
            ulong tick = r.ReadUInt64();
            int count = global::OpenSkylines.Core.Saving.BoundedRead.Count(r, 16, what: "the congested lanes");
            var lanes = new List<(int, long, float)>(count);
            for (int i = 0; i < count; i++)
            {
                lanes.Add((r.ReadInt32(), r.ReadInt64(), r.ReadSingle()));
            }

            return new Saved(tick, lanes);
        }

        /// <summary>
        /// Puts saved shares back: by lane number when the roads came back the same
        /// (<paramref name="sameLanes"/>), otherwise by lane key through <paramref name="laneOfKey"/> (-1 for gone).
        /// </summary>
        public void Restore(Saved saved, bool sameLanes, Func<long, int> laneOfKey)
        {
            MeasuredTick = saved.MeasuredTick;
            Revision++;
            if (saved.Lanes == null)
            {
                return;
            }

            foreach ((int lane, long key, float share) in saved.Lanes)
            {
                SetShare(sameLanes ? lane : laneOfKey(key), share);
            }
        }
    }
}
