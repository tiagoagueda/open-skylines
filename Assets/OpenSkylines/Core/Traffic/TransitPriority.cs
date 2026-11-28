using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>
    /// The player's transit priority at one junction (#430; the junction panel). Part of the save
    /// format (core.junctions version 7): append only.
    /// </summary>
    public enum TransitPrioritySetting : byte
    {
        /// <summary>As the ruleset says (<c>transit_signal_priority</c>, <c>tram_priority</c>).</summary>
        Auto,

        /// <summary>None here: trams and buses wait as everyone does.</summary>
        Off,

        /// <summary>Trams only, whatever the ruleset.</summary>
        Trams,

        /// <summary>Trams, then buses on bus lanes; and queue jumps for buses in mixed traffic.</summary>
        TramsAndBuses,
    }

    /// <summary>One transit mode's priority at junctions (a row of <see cref="TransitPriority.Modes"/>).</summary>
    public readonly struct TransitModePriority
    {
        /// <summary>The mode, as a <c>TravelMode</c>'s name in lower case ("tram", "bus").</summary>
        public readonly string Mode;

        /// <summary>Its level on its own lane: tram track, a bus lane.</summary>
        public readonly TransitLevel OnOwnLane;

        /// <summary>Its level in mixed traffic.</summary>
        public readonly TransitLevel InMixedTraffic;

        /// <summary>Right of way at junctions without signals (others give way to it).</summary>
        public readonly bool RightOfWay;

        /// <summary>In mixed traffic, it jumps the queue at red where the junction has queue jumps.</summary>
        public readonly bool QueueJumps;

        public TransitModePriority(string mode, TransitLevel onOwnLane, TransitLevel inMixedTraffic, bool rightOfWay, bool queueJumps)
        {
            Mode = mode;
            OnOwnLane = onOwnLane;
            InMixedTraffic = inMixedTraffic;
            RightOfWay = rightOfWay;
            QueueJumps = queueJumps;
        }
    }

    /// <summary>Who a junction's delay is counted for (<see cref="JunctionDelays"/>).</summary>
    public enum DelayGroup : byte
    {
        Tram,
        Bus,
        General,
    }

    /// <summary>
    /// How long road users waited at each junction (#430): from asking for their turn to being
    /// let through, for trams, buses and general traffic apart, so the junction and line panels
    /// show what transit priority does. Statistics only: the traffic never reads them, and they
    /// start again with the traffic (a road edit, a load).
    /// </summary>
    public sealed class JunctionDelays
    {
        const int Groups = 3;
        readonly long[] m_Ticks;
        readonly int[] m_Count;

        public JunctionDelays(int junctions)
        {
            m_Ticks = new long[Math.Max(0, junctions) * Groups];
            m_Count = new int[m_Ticks.Length];
        }

        /// <summary>Junctions counted.</summary>
        public int Junctions => m_Ticks.Length / Groups;

        /// <summary>Notes one road user let through at <paramref name="junction"/> after waiting <paramref name="ticks"/>.</summary>
        public void Record(int junction, DelayGroup group, long ticks)
        {
            if ((uint)junction >= (uint)Junctions) return;
            int i = junction * Groups + (int)group;
            m_Ticks[i] += Math.Max(0, ticks);
            m_Count[i]++;
        }

        /// <summary>How many of a group were let through at a junction, and their mean wait in seconds (0 when none).</summary>
        public (int count, float meanSeconds) At(int junction, DelayGroup group)
        {
            if ((uint)junction >= (uint)Junctions) return (0, 0f);
            int i = junction * Groups + (int)group;
            return (m_Count[i], m_Count[i] == 0 ? 0f : m_Ticks[i] / (float)m_Count[i] / SimConstants.TicksPerSecond);
        }

        /// <summary>The same over every junction.</summary>
        public (int count, float meanSeconds) All(DelayGroup group)
        {
            long ticks = 0;
            int count = 0;
            for (int i = (int)group; i < m_Ticks.Length; i += Groups)
            {
                ticks += m_Ticks[i];
                count += m_Count[i];
            }

            return (count, count == 0 ? 0f : ticks / (float)count / SimConstants.TicksPerSecond);
        }
    }

    /// <summary>How much priority a transit vehicle has at junctions (#430): trams over buses on their own lanes, buses over general traffic.</summary>
    public enum TransitLevel : byte
    {
        /// <summary>General traffic (and buses in mixed traffic).</summary>
        None = 0,

        /// <summary>A bus or trolleybus on a bus lane (BRT, #421).</summary>
        Bus = 1,

        /// <summary>A tram.</summary>
        Tram = 2,
    }

    /// <summary>
    /// Transit priority at junctions (#430; docs/design/TRAFFIC.md, "Transit priority"):
    /// the rules, pure so they are tested in .NET; the traffic applies them
    /// (TrafficSim.TransitPriority.cs).
    /// <list type="bullet">
    /// <item><b>Signals.</b> A tram, or a bus on a bus lane, coming up to a signalled
    /// junction asks for its stage. When its stage shows green but would turn before it
    /// gets there, the green is held for it (an extension); when another stage shows green
    /// and has had its shortest green, that one ends early and the transit stage comes next
    /// (an early green). Either way the green is held while the vehicle calls, at most
    /// <see cref="MaxGreenTicks"/>, and the junction then runs its plan for
    /// <see cref="CooldownTicks"/> before it answers transit again, so general traffic
    /// keeps most of its time. Trams go before buses: one call is answered per junction at
    /// a time, the tram's when both ask in the same tick. Emergency vehicles' pre-emption
    /// goes before both (<see cref="SignalPreemption"/>).</item>
    /// <item><b>Junctions without signals.</b> Where the ruleset says so
    /// (<c>tram_priority</c>, TrafficPriorityRules.TramPriority, on unless it says otherwise) trams
    /// have right of way: other vehicles give way to a tram waiting to cross their way,
    /// and a tram gives way only to trams (and to people on foot who go first).</item>
    /// </list>
    /// Everything follows from positions and the plan, and the junctions served are saved
    /// with the pre-emptions, so it is deterministic.
    /// </summary>
    public static class TransitPriority
    {
        /// <summary>Green is held this long after the vehicle's last call (it has crossed).</summary>
        public static readonly int HoldTicks = SimConstants.TicksPerSecond;

        /// <summary>The longest a transit vehicle holds a green.</summary>
        public static readonly int MaxGreenTicks = 20 * SimConstants.TicksPerSecond;

        /// <summary>After each transit green the junction runs its plan this long before answering transit again.</summary>
        public static readonly int CooldownTicks = 20 * SimConstants.TicksPerSecond;

        /// <summary>A transit vehicle asks for its green this many seconds (at its speed, or the lane's limit) before the line.</summary>
        public const float LeadSeconds = 8f;

        /// <summary>The state machine of the junctions transit vehicles are served at (saved with the pre-emptions).</summary>
        public static SignalPreemption NewServed() => new SignalPreemption(HoldTicks, MaxGreenTicks, CooldownTicks, true);

        /// <summary>
        /// The priority of each transit mode, by the mode's name (a <c>TravelMode</c> in lower case).
        /// A table, so that #434 (transit systems as data) can move each row into its system's
        /// definition; modes not listed have none.
        /// </summary>
        public static readonly IReadOnlyList<TransitModePriority> Modes = new[]
        {
            new TransitModePriority("tram", onOwnLane: TransitLevel.Tram, inMixedTraffic: TransitLevel.Tram, rightOfWay: true, queueJumps: false),
            new TransitModePriority("bus", onOwnLane: TransitLevel.Bus, inMixedTraffic: TransitLevel.None, rightOfWay: false, queueJumps: true),
        };

        /// <summary>A mode's row of <see cref="Modes"/>, or none (no priority).</summary>
        public static TransitModePriority For(string mode)
        {
            foreach (TransitModePriority m in Modes)
            {
                if (string.Equals(m.Mode, mode, StringComparison.Ordinal)) return m;
            }

            return default;
        }

        /// <summary>The level of a vehicle of <paramref name="mode"/> on its own lane (tram track, a bus lane) or in mixed traffic.</summary>
        public static TransitLevel LevelOf(string mode, bool onOwnLane)
        {
            TransitModePriority m = For(mode);
            return onOwnLane ? m.OnOwnLane : m.InMixedTraffic;
        }

        /// <summary>The level of a tram, of a bus (on a bus lane or not), or of anything else.</summary>
        public static TransitLevel LevelOf(bool tram, bool bus, bool onBusLane) =>
            tram ? LevelOf("tram", true) : bus ? LevelOf("bus", onBusLane) : TransitLevel.None;

        /// <summary>
        /// Whether a junction with <paramref name="setting"/> answers a call of <paramref name="level"/> at
        /// its signals; <paramref name="rulesetOn"/> is the ruleset's <c>transit_signal_priority</c>, for
        /// <see cref="TransitPrioritySetting.Auto"/>.
        /// </summary>
        public static bool Serves(TransitPrioritySetting setting, TransitLevel level, bool rulesetOn) =>
            level != TransitLevel.None && setting switch
            {
                TransitPrioritySetting.Off => false,
                TransitPrioritySetting.Trams => level >= TransitLevel.Tram,
                TransitPrioritySetting.TramsAndBuses => level >= TransitLevel.Bus,
                _ => rulesetOn,
            };

        /// <summary>Whether modes with right of way (<see cref="TransitModePriority.RightOfWay"/>) have it at a junction without signals.</summary>
        public static bool RightOfWay(TransitPrioritySetting setting, bool rulesetOn) => setting switch
        {
            TransitPrioritySetting.Off => false,
            TransitPrioritySetting.Auto => rulesetOn,
            _ => true,
        };

        /// <summary>
        /// Whether a junction has queue jumps for buses in mixed traffic (a short bus lane and a
        /// pre-signal on each approach): only where the player chose priority for buses too.
        /// </summary>
        public static bool HasQueueJumps(TransitPrioritySetting setting) => setting == TransitPrioritySetting.TramsAndBuses;

        /// <summary>A bus in mixed traffic jumps to the front of the queue at red from no further than this from the line, metres.</summary>
        public const float QueueJumpMetres = 60f;

        /// <summary>
        /// Whether a transit vehicle <paramref name="ticksToLine"/> from the line should call for
        /// <paramref name="stage"/> now, given what the plan shows: <paramref name="planStage"/>,
        /// <paramref name="planPhase"/>, <paramref name="planTicksLeft"/>; the green it gets
        /// arrives after the clearance (<paramref name="amber"/> and <paramref name="allRed"/>).
        /// <list type="bullet">
        /// <item>Its stage green: only when that green ends before it gets there (an extension).</item>
        /// <item>Another stage green: once that stage has shown its shortest green
        /// (<paramref name="planGreenShown"/> of <paramref name="planMinGreen"/>), and not so early
        /// that the green would wait long for it.</item>
        /// <item>Amber or all-red: when the clearance would end about as it arrives.</item>
        /// </list>
        /// </summary>
        public static bool ShouldCall(int stage, int ticksToLine, int planStage, SignalPhase planPhase, int planTicksLeft,
            int planGreenShown, int planMinGreen, int amber, int allRed)
        {
            ticksToLine = Math.Max(0, ticksToLine);
            int lead = (int)(LeadSeconds * SimConstants.TicksPerSecond);
            switch (planPhase)
            {
                case SignalPhase.Green when planStage == stage:
                    return planTicksLeft <= ticksToLine + SimConstants.TicksPerSecond;
                case SignalPhase.Green:
                    return planGreenShown >= planMinGreen && ticksToLine <= amber + allRed + lead;
                case SignalPhase.Amber:
                    return ticksToLine <= planTicksLeft + allRed + lead;
                default:
                    return ticksToLine <= planTicksLeft + lead;
            }
        }
    }
}
