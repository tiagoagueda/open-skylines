using System;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>How freely traffic moves on a lane, for the traffic map mode.</summary>
    public enum TrafficFlowLevel : byte
    {
        /// <summary>No vehicle on it when last looked at.</summary>
        Empty,

        /// <summary>Vehicles keep at least <see cref="TrafficFlowMap.FreeFrom"/> of the speed they could go there.</summary>
        Free,

        /// <summary>Slowed, from <see cref="TrafficFlowMap.BusyFrom"/>.</summary>
        Busy,

        /// <summary>Slow, from <see cref="TrafficFlowMap.SlowFrom"/>.</summary>
        Slow,

        /// <summary>Crawling or standing.</summary>
        Jammed,
    }

    /// <summary>
    /// The traffic map mode's reading of the roads: for every lane, how fast its
    /// vehicles go against the speed they could go there (the limit, lowered by
    /// water and capped by what the vehicle can do), and how many there are.
    /// Fed a few times a second with every vehicle (<see cref="Begin"/>,
    /// <see cref="Add"/>, <see cref="End"/>); each look is blended with the one
    /// before, so a car stopping at a red light does not paint the street red at
    /// once. Reads nothing and changes nothing in the simulation.
    /// </summary>
    public sealed class TrafficFlowMap
    {
        /// <summary>Share of the free speed from which a lane counts as flowing freely, busy and slow; below slow it is jammed.</summary>
        public const float FreeFrom = 0.75f, BusyFrom = 0.5f, SlowFrom = 0.25f;

        /// <summary>Weight of the newest look against what the lane showed before (1: no blending).</summary>
        public const float Blend = 0.5f;

        float[] m_Sum = Array.Empty<float>();
        int[] m_Count = Array.Empty<int>();
        float[] m_Ratio = Array.Empty<float>();
        TrafficFlowLevel[] m_Level = Array.Empty<TrafficFlowLevel>();
        float m_TotalRatio;

        /// <summary>Lanes it covers.</summary>
        public int Lanes => m_Ratio.Length;

        /// <summary>Vehicles counted in the last look.</summary>
        public int Vehicles { get; private set; }

        /// <summary>Average share of their free speed the vehicles kept in the last look (1 with none).</summary>
        public float MeanRatio => Vehicles == 0 ? 1f : m_TotalRatio / Vehicles;

        /// <summary>Starts afresh for a network of <paramref name="lanes"/> lanes, every lane empty.</summary>
        public void Reset(int lanes)
        {
            lanes = Math.Max(0, lanes);
            m_Sum = new float[lanes];
            m_Count = new int[lanes];
            m_Ratio = new float[lanes];
            m_Level = new TrafficFlowLevel[lanes];
            for (int i = 0; i < lanes; i++)
            {
                m_Ratio[i] = 1f;
            }

            Vehicles = 0;
            m_TotalRatio = 0f;
        }

        /// <summary>Starts a look: forgets the vehicles counted in the one before, keeps what each lane showed.</summary>
        public void Begin()
        {
            Array.Clear(m_Sum, 0, m_Sum.Length);
            Array.Clear(m_Count, 0, m_Count.Length);
            Vehicles = 0;
            m_TotalRatio = 0f;
        }

        /// <summary>A vehicle on <paramref name="lane"/> going at <paramref name="speed"/> where it could go at <paramref name="freeSpeed"/> (m/s).</summary>
        public void Add(int lane, float speed, float freeSpeed)
        {
            if ((uint)lane >= (uint)m_Sum.Length || !(freeSpeed > 0f))
            {
                return;
            }

            float ratio = Math.Min(1f, Math.Max(0f, speed / freeSpeed));
            m_Sum[lane] += ratio;
            m_Count[lane]++;
            Vehicles++;
            m_TotalRatio += ratio;
        }

        /// <summary>Ends a look: works out each lane's speed share and level. Returns how many lanes changed level.</summary>
        public int End()
        {
            int changed = 0;
            for (int i = 0; i < m_Ratio.Length; i++)
            {
                TrafficFlowLevel before = m_Level[i];
                if (m_Count[i] == 0)
                {
                    m_Ratio[i] = 1f;
                    m_Level[i] = TrafficFlowLevel.Empty;
                }
                else
                {
                    float now = m_Sum[i] / m_Count[i];
                    m_Ratio[i] = before == TrafficFlowLevel.Empty ? now : m_Ratio[i] + (now - m_Ratio[i]) * Blend;
                    m_Level[i] = Classify(m_Ratio[i]);
                }

                if (m_Level[i] != before)
                {
                    changed++;
                }
            }

            return changed;
        }

        /// <summary>Share of their free speed the lane's vehicles keep (1 when empty).</summary>
        public float RatioOf(int lane) => m_Ratio[lane];

        /// <summary>Vehicles on the lane in the last look.</summary>
        public int VehiclesOn(int lane) => m_Count[lane];

        public TrafficFlowLevel LevelOf(int lane) => m_Level[lane];

        /// <summary>Lanes at a level now.</summary>
        public int LanesAt(TrafficFlowLevel level)
        {
            int n = 0;
            foreach (TrafficFlowLevel l in m_Level)
            {
                if (l == level)
                {
                    n++;
                }
            }

            return n;
        }

        /// <summary>The level for a share of the free speed.</summary>
        public static TrafficFlowLevel Classify(float ratio) =>
            ratio >= FreeFrom ? TrafficFlowLevel.Free
            : ratio >= BusyFrom ? TrafficFlowLevel.Busy
            : ratio >= SlowFrom ? TrafficFlowLevel.Slow
            : TrafficFlowLevel.Jammed;
    }
}
