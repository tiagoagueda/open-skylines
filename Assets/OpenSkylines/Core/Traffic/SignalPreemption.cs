using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>What a signal shows at a given tick.</summary>
    public enum SignalPhase : byte
    {
        Green,
        Amber,
        AllRed,
    }

    /// <summary>
    /// Signal pre-emption for emergency vehicles (issue #157, docs/design/TRAFFIC.md
    /// "Junctions"): an emergency vehicle approaching a signalled junction calls for
    /// the stage that lets its movement go. The stage showing green runs its amber
    /// and all-red at once (clearance), then the called stage shows green for as long
    /// as the vehicle keeps calling (approaching and crossing), up to
    /// <see cref="MaxGreenTicks"/>. Then the called stage runs its own amber and
    /// all-red and the junction goes back to its fixed-time plan, wherever that is
    /// by then. One call per junction at a time: a vehicle wanting another stage
    /// meanwhile waits (or goes through red with care, which the traffic decides).
    ///
    /// <para>Everything is in movement-clock ticks and follows from the calls alone, so
    /// it is deterministic; the junctions being pre-empted are saved
    /// (<see cref="Write"/>). Pure: the plan's own state is passed in.</para>
    /// </summary>
    public sealed class SignalPreemption
    {
        /// <summary>1: the first.</summary>
        public const int SaveVersion = 1;

        /// <summary>Green is held this long after the last call (the vehicle has left the junction).</summary>
        public static readonly int HoldTicks = SimConstants.TicksPerSecond;

        /// <summary>The longest a pre-empted green is held, however long the vehicle calls (it may be stuck).</summary>
        public static readonly int MaxGreenTicks = 60 * SimConstants.TicksPerSecond;

        /// <summary>After a green cut short by <see cref="MaxGreenTicks"/>, the junction runs its plan this long before answering a call again.</summary>
        public static readonly int CooldownTicks = 30 * SimConstants.TicksPerSecond;

        struct Entry
        {
            /// <summary>The stage called for.</summary>
            public int Stage;

            /// <summary>The stage being cleared before it (its amber, then all-red).</summary>
            public int FromStage;

            /// <summary>Clearance: amber until this tick, all-red until <see cref="GreenFrom"/>.</summary>
            public ulong AmberUntil;
            public ulong GreenFrom;

            /// <summary>The last tick a vehicle called.</summary>
            public ulong LastCall;

            /// <summary>When the called stage's own amber began, or <see cref="ulong.MaxValue"/> while it is held.</summary>
            public ulong ReleaseFrom;

            /// <summary>Its amber and all-red, ticks (the plan's, at the call).</summary>
            public int Amber;
            public int AllRed;

            /// <summary>Calls are not answered until this tick (after a green cut short), or 0.</summary>
            public ulong CooldownUntil;

            public ulong ReleaseEnd => ReleaseFrom == ulong.MaxValue ? ulong.MaxValue : ReleaseFrom + (ulong)Amber + (ulong)AllRed;
        }

        readonly SortedDictionary<int, Entry> m_Junctions = new SortedDictionary<int, Entry>();

        readonly int m_HoldTicks;
        readonly int m_MaxGreenTicks;
        readonly int m_CooldownTicks;
        readonly bool m_CooldownAlways;

        /// <summary>Pre-emption for emergency vehicles: <see cref="HoldTicks"/>, <see cref="MaxGreenTicks"/>, <see cref="CooldownTicks"/> after a green cut short.</summary>
        public SignalPreemption() : this(HoldTicks, MaxGreenTicks, CooldownTicks, false)
        {
        }

        /// <summary>
        /// The same state machine with other limits (transit signal priority, #430,
        /// <see cref="TransitPriority"/>): green held <paramref name="holdTicks"/> after the last
        /// call and at most <paramref name="maxGreenTicks"/>, then <paramref name="cooldownTicks"/>
        /// on the plan before the next call is answered: after every release when
        /// <paramref name="cooldownAlways"/>, else only after a green cut short.
        /// </summary>
        public SignalPreemption(int holdTicks, int maxGreenTicks, int cooldownTicks, bool cooldownAlways)
        {
            m_HoldTicks = Math.Max(0, holdTicks);
            m_MaxGreenTicks = Math.Max(1, maxGreenTicks);
            m_CooldownTicks = Math.Max(0, cooldownTicks);
            m_CooldownAlways = cooldownAlways;
        }

        /// <summary>Whether a junction is cooling down after a pre-emption (calls are not answered).</summary>
        public bool IsCoolingDown(int junction) => m_Junctions.TryGetValue(junction, out Entry e) && e.CooldownUntil != 0;

        /// <summary>Whether a junction has a pre-emption of any kind now (clearance, green, release or cooldown).</summary>
        public bool Has(int junction) => m_Junctions.ContainsKey(junction);

        /// <summary>Junctions pre-empted now (in clearance, green or release), or cooling down.</summary>
        public int Count => m_Junctions.Count;

        /// <summary>Times a junction's plan was pre-empted.</summary>
        public long Preemptions { get; private set; }

        /// <summary>
        /// An emergency vehicle calls at <paramref name="junction"/> for <paramref name="stage"/>.
        /// <paramref name="planStage"/>, <paramref name="planPhase"/> and <paramref name="planTicksLeft"/>
        /// are what the plan alone shows at <paramref name="tick"/>; <paramref name="amber"/> and
        /// <paramref name="allRed"/> its clearance times. Returns whether the call is answered
        /// (false while the junction serves another stage, releases, or cools down).
        /// </summary>
        public bool Call(int junction, int stage, ulong tick, int planStage, SignalPhase planPhase, int planTicksLeft, int amber, int allRed)
        {
            if (m_Junctions.TryGetValue(junction, out Entry e))
            {
                if (e.CooldownUntil != 0 || e.Stage != stage || e.ReleaseFrom != ulong.MaxValue)
                {
                    return false;
                }

                e.LastCall = tick;
                m_Junctions[junction] = e;
                return true;
            }

            amber = Math.Max(0, amber);
            allRed = Math.Max(0, allRed);
            planTicksLeft = Math.Max(0, planTicksLeft);
            e = new Entry { Stage = stage, FromStage = planStage, LastCall = tick, ReleaseFrom = ulong.MaxValue, Amber = amber, AllRed = allRed };
            switch (planPhase)
            {
                case SignalPhase.Green when planStage == stage:
                    e.AmberUntil = tick;
                    e.GreenFrom = tick;
                    break;
                case SignalPhase.Green:
                    e.AmberUntil = tick + (ulong)amber;
                    e.GreenFrom = e.AmberUntil + (ulong)allRed;
                    break;
                case SignalPhase.Amber:
                    e.AmberUntil = tick + (ulong)planTicksLeft;
                    e.GreenFrom = e.AmberUntil + (ulong)allRed;
                    break;
                default:
                    e.AmberUntil = tick;
                    e.GreenFrom = tick + (ulong)planTicksLeft;
                    break;
            }

            m_Junctions[junction] = e;
            Preemptions++;
            return true;
        }

        /// <summary>
        /// What a pre-empted junction shows at <paramref name="tick"/>; false when it runs its
        /// plan. A held green reports one tick left: nobody on foot starts across on it.
        /// </summary>
        public bool TryState(int junction, ulong tick, out int stage, out SignalPhase phase, out int ticksLeft)
        {
            stage = 0;
            phase = SignalPhase.AllRed;
            ticksLeft = 0;
            if (!m_Junctions.TryGetValue(junction, out Entry e) || e.CooldownUntil != 0)
            {
                return false;
            }

            if (tick < e.AmberUntil)
            {
                (stage, phase, ticksLeft) = (e.FromStage, SignalPhase.Amber, (int)(e.AmberUntil - tick));
                return true;
            }

            if (tick < e.GreenFrom)
            {
                (stage, phase, ticksLeft) = (e.FromStage, SignalPhase.AllRed, (int)(e.GreenFrom - tick));
                return true;
            }

            if (e.ReleaseFrom == ulong.MaxValue || tick < e.ReleaseFrom)
            {
                (stage, phase, ticksLeft) = (e.Stage, SignalPhase.Green, 1);
                return true;
            }

            ulong amberEnd = e.ReleaseFrom + (ulong)e.Amber;
            if (tick < amberEnd)
            {
                (stage, phase, ticksLeft) = (e.Stage, SignalPhase.Amber, (int)(amberEnd - tick));
                return true;
            }

            if (tick < e.ReleaseEnd)
            {
                (stage, phase, ticksLeft) = (e.Stage, SignalPhase.AllRed, (int)(e.ReleaseEnd - tick));
                return true;
            }

            return false;
        }

        /// <summary>The stage a junction is being cleared for or holds green for (not yet releasing), or -1.</summary>
        public int CalledStage(int junction) =>
            m_Junctions.TryGetValue(junction, out Entry e) && e.CooldownUntil == 0 && e.ReleaseFrom == ulong.MaxValue ? e.Stage : -1;

        /// <summary>Whether a junction is pre-empted at <paramref name="tick"/> (not running its plan).</summary>
        public bool IsPreempted(int junction, ulong tick) => TryState(junction, tick, out _, out _, out _);

        readonly List<int> m_Done = new List<int>();
        readonly List<KeyValuePair<int, Entry>> m_Changed = new List<KeyValuePair<int, Entry>>();

        /// <summary>
        /// Moves every pre-emption on, once per tick after the calls: a green nobody called
        /// for in <see cref="HoldTicks"/>, or held <see cref="MaxGreenTicks"/>, starts its
        /// release; a finished release hands the junction back to its plan.
        /// </summary>
        public void Update(ulong tick)
        {
            m_Done.Clear();
            m_Changed.Clear();
            foreach (KeyValuePair<int, Entry> kv in m_Junctions)
            {
                Entry e = kv.Value;
                if (e.CooldownUntil != 0)
                {
                    if (tick >= e.CooldownUntil) m_Done.Add(kv.Key);
                    continue;
                }

                if (e.ReleaseFrom == ulong.MaxValue)
                {
                    if (tick < e.GreenFrom) continue;
                    bool quiet = tick > e.LastCall + (ulong)m_HoldTicks;
                    bool tooLong = tick >= e.GreenFrom + (ulong)m_MaxGreenTicks;
                    if (quiet || tooLong)
                    {
                        e.ReleaseFrom = tick;
                        m_Changed.Add(new KeyValuePair<int, Entry>(kv.Key, e));
                    }

                    continue;
                }

                if (tick >= e.ReleaseEnd)
                {
                    bool cutShort = e.ReleaseFrom >= e.GreenFrom + (ulong)m_MaxGreenTicks;
                    if ((cutShort || m_CooldownAlways) && m_CooldownTicks > 0)
                    {
                        e.CooldownUntil = tick + (ulong)m_CooldownTicks;
                        m_Changed.Add(new KeyValuePair<int, Entry>(kv.Key, e));
                    }
                    else
                    {
                        m_Done.Add(kv.Key);
                    }
                }
            }

            foreach (KeyValuePair<int, Entry> kv in m_Changed) m_Junctions[kv.Key] = kv.Value;
            foreach (int j in m_Done) m_Junctions.Remove(j);
        }

        /// <summary>Forgets every pre-emption (the junctions were rebuilt).</summary>
        public void Clear() => m_Junctions.Clear();

        /// <summary>Saves the junctions being pre-empted, in junction order.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(Preemptions);
            w.Write(m_Junctions.Count);
            foreach (KeyValuePair<int, Entry> kv in m_Junctions)
            {
                Entry e = kv.Value;
                w.Write(kv.Key);
                w.Write(e.Stage);
                w.Write(e.FromStage);
                w.Write(e.AmberUntil);
                w.Write(e.GreenFrom);
                w.Write(e.LastCall);
                w.Write(e.ReleaseFrom);
                w.Write(e.Amber);
                w.Write(e.AllRed);
                w.Write(e.CooldownUntil);
            }
        }

        /// <summary>Reads what <see cref="Write"/> saved, replacing what there was.</summary>
        public void Read(BinaryReader r, int version)
        {
            m_Junctions.Clear();
            Preemptions = r.ReadInt64();
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                int junction = r.ReadInt32();
                var e = new Entry
                {
                    Stage = r.ReadInt32(),
                    FromStage = r.ReadInt32(),
                    AmberUntil = r.ReadUInt64(),
                    GreenFrom = r.ReadUInt64(),
                    LastCall = r.ReadUInt64(),
                    ReleaseFrom = r.ReadUInt64(),
                    Amber = r.ReadInt32(),
                    AllRed = r.ReadInt32(),
                    CooldownUntil = r.ReadUInt64(),
                };
                m_Junctions[junction] = e;
            }
        }

        /// <summary>Drops pre-emptions that <paramref name="refuse"/> refuses (junction, stage) (no longer signalled, or the stage gone).</summary>
        public void RemoveWhere(Func<int, int, bool> refuse)
        {
            m_Done.Clear();
            foreach (KeyValuePair<int, Entry> kv in m_Junctions)
            {
                if (refuse(kv.Key, kv.Value.Stage) || refuse(kv.Key, kv.Value.FromStage)) m_Done.Add(kv.Key);
            }

            foreach (int j in m_Done) m_Junctions.Remove(j);
        }
    }
}
