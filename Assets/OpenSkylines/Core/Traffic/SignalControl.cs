using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>
    /// How a signalled junction times its stages (issue #162). Part of the save format
    /// (junction settings): append only.
    /// </summary>
    public enum SignalMode : byte
    {
        /// <summary>Every stage gets its green in turn, the same every cycle (<see cref="SignalPlan.StateAt"/>).</summary>
        FixedTime,

        /// <summary>Detectors on the approaches: a green lasts while traffic keeps coming (between its minimum and maximum), stages nobody waits for are skipped, and an empty junction rests on green.</summary>
        Actuated,

        /// <summary>Fixed order, but the cycle and the share of each stage are worked out again every cycle from the flows measured in the last one (Webster).</summary>
        Adaptive,
    }

    /// <summary>The timing of one junction's stages, in movement-clock ticks, as <see cref="SignalControl"/> reads it.</summary>
    public sealed class SignalTiming
    {
        public SignalMode Mode;
        public int AmberTicks;
        public int AllRedTicks;

        /// <summary>Per stage: the planned green (fixed time, and adaptive control's first split).</summary>
        public int[] Green = Array.Empty<int>();

        /// <summary>Per stage: the shortest and longest green (actuated and adaptive control).</summary>
        public int[] Min = Array.Empty<int>();
        public int[] Max = Array.Empty<int>();

        /// <summary>Per stage: the lanes it lets go, for its saturation flow (adaptive control).</summary>
        public int[] Lanes = Array.Empty<int>();

        public int Stages => Green.Length;

        /// <summary>A timing of <paramref name="stages"/> stages, all arrays allocated.</summary>
        public static SignalTiming Of(SignalMode mode, int stages, int amber, int allRed) => new SignalTiming
        {
            Mode = mode,
            AmberTicks = Math.Max(0, amber),
            AllRedTicks = Math.Max(0, allRed),
            Green = new int[stages],
            Min = new int[stages],
            Max = new int[stages],
            Lanes = new int[stages],
        };

        /// <summary>The stage's minimum, at least one tick.</summary>
        public int MinOf(int stage) => Math.Max(1, Min[stage]);

        /// <summary>The stage's maximum, never under its minimum.</summary>
        public int MaxOf(int stage) => Math.Max(MinOf(stage), Max[stage]);
    }

    /// <summary>
    /// Signals that react to demand (issue #162, docs/design/TRAFFIC.md "Junctions"):
    /// the running state of every junction whose plan is actuated or adaptive. Fixed-time
    /// plans need none (their state is a function of the tick).
    ///
    /// <para><b>Actuated.</b> Detectors on each approach count who wants each stage
    /// (vehicles within <c>TrafficSim.DetectorMetres</c> of the line heading for one of
    /// its movements, people waiting to cross). A green runs at least its minimum. While
    /// no other stage is wanted it rests on green, always promising its minimum ahead (so
    /// people may start across). Once another stage is wanted, the green is extended by
    /// <see cref="ExtensionTicks"/> for as long as its own detectors see traffic, up to its
    /// maximum counted from its start; then amber, all-red, and the next stage in order
    /// that someone wants (stages nobody wants are skipped).</para>
    ///
    /// <para><b>Adaptive.</b> Stages run in order with their amber and all-red, but at
    /// the start of every cycle the cycle and the splits are worked out again from the
    /// vehicles each stage let through in the last one (<see cref="Served"/>): Webster's
    /// cycle (1.5 L + 5 s) / (1 − Y), with L the lost time and Y the sum of the stages'
    /// flow ratios against <see cref="SaturationTicksPerVehicle"/> per lane, shared in
    /// proportion to the flow ratios, each kept between its minimum and maximum, and
    /// averaged with the last split so it does not swing.</para>
    ///
    /// <para>Integer arithmetic on ticks and counts only, so it is deterministic; the
    /// state is saved (<see cref="Write"/>). Pre-emption by emergency vehicles
    /// (<see cref="SignalPreemption"/>) overrides whatever this shows, and this keeps
    /// running underneath it.</para>
    /// </summary>
    public sealed class SignalControl
    {
        /// <summary>1: the first.</summary>
        public const int SaveVersion = 1;

        /// <summary>An actuated green with traffic on its detectors is promised this much more, up to its maximum.</summary>
        public static readonly int ExtensionTicks = 3 * SimConstants.TicksPerSecond;

        /// <summary>One lane at saturation lets a vehicle through this often (1800 an hour).</summary>
        public static readonly int SaturationTicksPerVehicle = 2 * SimConstants.TicksPerSecond;

        /// <summary>The fixed part of Webster's cycle (the + 5 s).</summary>
        public static readonly int WebsterExtraTicks = 5 * SimConstants.TicksPerSecond;

        /// <summary>The longest cycle adaptive control chooses.</summary>
        public static readonly int MaxCycleTicks = 180 * SimConstants.TicksPerSecond;

        /// <summary>Flow ratios are capped at this (per mille) in Webster's formula, so an oversaturated junction gets the longest cycle rather than none.</summary>
        public const int MaxFlowRatioPermille = 900;

        sealed class State
        {
            public int Stage;
            public SignalPhase Phase;
            public ulong PhaseStart;

            /// <summary>When the phase ends; for an actuated green, the end promised so far.</summary>
            public ulong PhaseEnd;

            /// <summary>Adaptive: each stage's green this cycle, and the vehicles each let through since <see cref="CycleStart"/>.</summary>
            public int[] Split;
            public int[] Served;
            public ulong CycleStart;
        }

        readonly SortedDictionary<int, State> m_Junctions = new SortedDictionary<int, State>();
        readonly List<int> m_Drop = new List<int>();

        /// <summary>Junctions with a running state.</summary>
        public int Count => m_Junctions.Count;

        /// <summary>Cycles adaptive control has worked out again.</summary>
        public long Recomputed { get; private set; }

        public bool Has(int junction) => m_Junctions.ContainsKey(junction);

        /// <summary>
        /// Starts a junction where its fixed-time plan is at <paramref name="tick"/>
        /// (<paramref name="stage"/>, <paramref name="phase"/>, <paramref name="ticksLeft"/>),
        /// so control taking over does not jump.
        /// </summary>
        public void Start(int junction, ulong tick, SignalTiming timing, int stage, SignalPhase phase, int ticksLeft)
        {
            int n = timing.Stages;
            var s = new State
            {
                Stage = n == 0 ? 0 : Math.Clamp(stage, 0, n - 1),
                Phase = phase,
                PhaseStart = tick,
                PhaseEnd = tick + (ulong)Math.Max(1, Math.Min(ticksLeft, 24 * 3600 * SimConstants.TicksPerSecond)),
                Split = new int[n],
                Served = new int[n],
                CycleStart = tick,
            };

            for (int i = 0; i < n; i++)
            {
                s.Split[i] = Math.Clamp(timing.Green[i], timing.MinOf(i), timing.MaxOf(i));
            }

            m_Junctions[junction] = s;
        }

        /// <summary>
        /// Moves a junction on to <paramref name="tick"/>, once per tick.
        /// <paramref name="demand"/> holds, per stage, who its detectors see now (actuated
        /// control reads it; adaptive control does not need it and it may be null).
        /// </summary>
        public void Step(int junction, ulong tick, SignalTiming timing, int[] demand)
        {
            int n = timing.Stages;
            if (n == 0 || !m_Junctions.TryGetValue(junction, out State s))
            {
                return;
            }

            if (s.Split.Length != n || s.Stage >= n)
            {
                Start(junction, tick, timing, 0, SignalPhase.Green, timing.MinOf(0));
                s = m_Junctions[junction];
            }

            // A zero amber or all-red passes at once, so up to a whole round of phases in one tick.
            for (int guard = 0; guard < 4; guard++)
            {
                if (s.Phase == SignalPhase.Green && timing.Mode == SignalMode.Actuated)
                {
                    Extend(s, tick, timing, demand);
                }

                if (tick < s.PhaseEnd)
                {
                    return;
                }

                switch (s.Phase)
                {
                    case SignalPhase.Green:
                        Begin(s, SignalPhase.Amber, tick, timing.AmberTicks);
                        break;
                    case SignalPhase.Amber:
                        Begin(s, SignalPhase.AllRed, tick, timing.AllRedTicks);
                        break;
                    default:
                        int next = timing.Mode == SignalMode.Actuated ? NextWanted(s.Stage, n, demand) : (s.Stage + 1) % n;
                        if (timing.Mode == SignalMode.Adaptive && next <= s.Stage)
                        {
                            Recompute(s, tick, timing);
                        }

                        s.Stage = next;
                        int green = timing.Mode == SignalMode.Actuated ? timing.MinOf(next)
                            : timing.Mode == SignalMode.Adaptive ? s.Split[next]
                            : Math.Max(1, timing.Green[next]);
                        Begin(s, SignalPhase.Green, tick, green);
                        break;
                }
            }
        }

        static void Begin(State s, SignalPhase phase, ulong tick, int ticks)
        {
            s.Phase = phase;
            s.PhaseStart = tick;
            s.PhaseEnd = tick + (ulong)Math.Max(0, ticks);
        }

        /// <summary>An actuated green: rests while nobody else waits, extends while its own traffic comes, up to its maximum.</summary>
        static void Extend(State s, ulong tick, SignalTiming timing, int[] demand)
        {
            int stage = s.Stage;
            bool others = false;
            for (int i = 0; demand != null && i < demand.Length && i < timing.Stages; i++)
            {
                if (i != stage && demand[i] > 0)
                {
                    others = true;
                    break;
                }
            }

            if (!others)
            {
                s.PhaseEnd = Math.Max(s.PhaseEnd, tick + (ulong)timing.MinOf(stage)); // resting on green
                return;
            }

            bool own = demand != null && stage < demand.Length && demand[stage] > 0;
            if (own)
            {
                ulong cap = s.PhaseStart + (ulong)timing.MaxOf(stage);
                s.PhaseEnd = Math.Max(s.PhaseEnd, Math.Min(tick + (ulong)ExtensionTicks, cap));
            }
        }

        /// <summary>The next stage after <paramref name="stage"/>, in order, that someone wants; the next in order when nobody wants any.</summary>
        static int NextWanted(int stage, int n, int[] demand)
        {
            for (int k = 1; k <= n; k++)
            {
                int i = (stage + k) % n;
                if (demand != null && i < demand.Length && demand[i] > 0)
                {
                    return i;
                }
            }

            return (stage + 1) % n;
        }

        /// <summary>Webster's cycle and splits from what each stage let through since the cycle began.</summary>
        void Recompute(State s, ulong tick, SignalTiming timing)
        {
            int n = timing.Stages;
            long cycle = (long)(tick - s.CycleStart);
            s.CycleStart = tick;
            if (cycle <= 0)
            {
                Array.Clear(s.Served, 0, s.Served.Length);
                return;
            }

            long lost = (long)n * (timing.AmberTicks + timing.AllRedTicks);
            var ratio = new long[n];
            long sum = 0;
            for (int i = 0; i < n; i++)
            {
                long capacity = Math.Max(1, timing.Lanes[i]) * cycle / SaturationTicksPerVehicle;
                ratio[i] = capacity > 0 ? Math.Min(1000L, s.Served[i] * 1000L / capacity) : 0;
                sum += ratio[i];
            }

            long y = Math.Min(sum, MaxFlowRatioPermille);
            long target = (3 * lost / 2 + WebsterExtraTicks) * 1000 / (1000 - y);
            long minCycle = lost, maxCycle = lost;
            for (int i = 0; i < n; i++)
            {
                minCycle += timing.MinOf(i);
                maxCycle += timing.MaxOf(i);
            }

            maxCycle = Math.Max(minCycle, Math.Min(maxCycle, MaxCycleTicks));
            target = Math.Clamp(target, minCycle, maxCycle);
            long green = target - lost;
            for (int i = 0; i < n; i++)
            {
                long g = sum > 0 ? green * ratio[i] / sum : green / n;
                g = Math.Clamp(g, timing.MinOf(i), timing.MaxOf(i));
                s.Split[i] = (int)Math.Clamp((s.Split[i] + g + 1) / 2, timing.MinOf(i), timing.MaxOf(i));
                s.Served[i] = 0;
            }

            Recomputed++;
        }

        /// <summary>A vehicle went through on <paramref name="stage"/>'s green (adaptive control counts the flows).</summary>
        public void Served(int junction, int stage)
        {
            if (m_Junctions.TryGetValue(junction, out State s) && stage >= 0 && stage < s.Served.Length && s.Served[stage] < int.MaxValue)
            {
                s.Served[stage]++;
            }
        }

        /// <summary>What a junction shows at <paramref name="tick"/>; false when it has no running state.</summary>
        public bool TryState(int junction, ulong tick, out int stage, out SignalPhase phase, out int ticksLeft)
        {
            if (!m_Junctions.TryGetValue(junction, out State s))
            {
                stage = 0;
                phase = SignalPhase.AllRed;
                ticksLeft = 0;
                return false;
            }

            stage = s.Stage;
            phase = s.Phase;
            ticksLeft = s.PhaseEnd > tick ? (int)Math.Min(int.MaxValue, s.PhaseEnd - tick) : 1;
            return true;
        }

        /// <summary>Adaptive control's green for a stage this cycle, in ticks; false when it has none.</summary>
        public bool TrySplit(int junction, int stage, out int ticks)
        {
            ticks = 0;
            if (!m_Junctions.TryGetValue(junction, out State s) || stage < 0 || stage >= s.Split.Length)
            {
                return false;
            }

            ticks = s.Split[stage];
            return true;
        }

        /// <summary>Forgets every junction (the traffic was rebuilt).</summary>
        public void Clear() => m_Junctions.Clear();

        /// <summary>Drops junctions that <paramref name="refuse"/> refuses (junction, stage count): no longer controlled, or a different plan.</summary>
        public void RemoveWhere(Func<int, int, bool> refuse)
        {
            m_Drop.Clear();
            foreach (KeyValuePair<int, State> kv in m_Junctions)
            {
                if (refuse(kv.Key, kv.Value.Split.Length)) m_Drop.Add(kv.Key);
            }

            foreach (int j in m_Drop) m_Junctions.Remove(j);
        }

        /// <summary>Saves every junction's state, in junction order.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(Recomputed);
            w.Write(m_Junctions.Count);
            foreach (KeyValuePair<int, State> kv in m_Junctions)
            {
                State s = kv.Value;
                w.Write(kv.Key);
                w.Write(s.Stage);
                w.Write((byte)s.Phase);
                w.Write(s.PhaseStart);
                w.Write(s.PhaseEnd);
                w.Write(s.CycleStart);
                w.Write(s.Split.Length);
                for (int i = 0; i < s.Split.Length; i++)
                {
                    w.Write(s.Split[i]);
                    w.Write(s.Served[i]);
                }
            }
        }

        /// <summary>Reads what <see cref="Write"/> saved, replacing what there was.</summary>
        public void Read(BinaryReader r, int version)
        {
            m_Junctions.Clear();
            Recomputed = r.ReadInt64();
            int count = r.ReadInt32();
            for (int k = 0; k < count; k++)
            {
                int junction = r.ReadInt32();
                var s = new State
                {
                    Stage = r.ReadInt32(),
                    Phase = (SignalPhase)r.ReadByte(),
                    PhaseStart = r.ReadUInt64(),
                    PhaseEnd = r.ReadUInt64(),
                    CycleStart = r.ReadUInt64(),
                };

                int n = global::OpenSkylines.Core.Saving.BoundedRead.Count(r, 8, 4096, "a signal plan");
                s.Split = new int[n];
                s.Served = new int[n];
                for (int i = 0; i < n; i++)
                {
                    s.Split[i] = r.ReadInt32();
                    s.Served[i] = r.ReadInt32();
                }

                m_Junctions[junction] = s;
            }
        }
    }
}
