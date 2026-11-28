using System;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>
    /// Who goes first, from the <c>traffic</c> table of the ruleset in force:
    /// at junctions without signs, at roundabouts, at pedestrian crossings, and
    /// whether vehicles may turn on red at signals.
    /// Scripting sets <see cref="Current"/> when a ruleset is activated; the
    /// traffic system rebuilds its network whenever the values change.
    /// </summary>
    public sealed class TrafficPriorityRules : IEquatable<TrafficPriorityRules>
    {
        /// <summary>Priority to the right, the ring first, pedestrians first: the rules with no ruleset.</summary>
        public static readonly TrafficPriorityRules Default = new TrafficPriorityRules();

        static TrafficPriorityRules s_Current;

        /// <summary>The rules in force. Setting null goes back to <see cref="Default"/>.</summary>
        public static TrafficPriorityRules Current
        {
            get => s_Current ?? Default;
            set => s_Current = value;
        }

        /// <summary><c>junction_priority</c>: the rule where no sign says otherwise.</summary>
        public readonly PriorityRule Junction;

        /// <summary><c>roundabout_priority</c>: true for "circulating", false for "entering".</summary>
        public readonly bool RoundaboutEntriesGiveWay;

        /// <summary><c>pedestrian_priority_at_crossings</c>.</summary>
        public readonly bool PedestriansFirstAtCrossings;

        /// <summary><c>turn_on_red</c>: whether a vehicle may turn to the near side against a red signal.</summary>
        public readonly TurnOnRedRule TurnOnRed;

        /// <summary>
        /// <c>emergency_signal_preemption</c>: whether emergency vehicles turn signals green
        /// for their approach (issue #157). Read by the traffic every tick, not built into the
        /// network, so it is left out of <see cref="Equals(TrafficPriorityRules)"/>: changing it
        /// alone never rebuilds the traffic.
        /// </summary>
        public readonly bool EmergencyPreemption;

        /// <summary>
        /// <c>transit_signal_priority</c> (#430): whether trams, and buses on bus lanes, get green
        /// held or brought forward at signals (<see cref="TransitPriority"/>). Read every tick, like
        /// <see cref="EmergencyPreemption"/>, so it is left out of <see cref="Equals(TrafficPriorityRules)"/>.
        /// </summary>
        public readonly bool TransitSignalPriority;

        /// <summary>
        /// <c>tram_priority</c> (#430): whether trams have right of way at junctions without signals
        /// (others give way to them). Read every tick; left out of <see cref="Equals(TrafficPriorityRules)"/>.
        /// </summary>
        public readonly bool TramPriority;

        public TrafficPriorityRules(PriorityRule junction = PriorityRule.YieldToRight, bool roundaboutEntriesGiveWay = true,
            bool pedestriansFirstAtCrossings = true, TurnOnRedRule turnOnRed = TurnOnRedRule.Never, bool emergencyPreemption = true,
            bool transitSignalPriority = true, bool tramPriority = true)
        {
            Junction = junction;
            RoundaboutEntriesGiveWay = roundaboutEntriesGiveWay;
            PedestriansFirstAtCrossings = pedestriansFirstAtCrossings;
            TurnOnRed = turnOnRed;
            EmergencyPreemption = emergencyPreemption;
            TransitSignalPriority = transitSignalPriority;
            TramPriority = tramPriority;
        }

        public bool Equals(TrafficPriorityRules other) =>
            other != null && Junction == other.Junction && RoundaboutEntriesGiveWay == other.RoundaboutEntriesGiveWay &&
            PedestriansFirstAtCrossings == other.PedestriansFirstAtCrossings && TurnOnRed == other.TurnOnRed;

        public override bool Equals(object obj) => Equals(obj as TrafficPriorityRules);

        public override int GetHashCode() => HashCode.Combine((int)Junction, RoundaboutEntriesGiveWay, PedestriansFirstAtCrossings, (int)TurnOnRed);
    }

    /// <summary>
    /// Turning on red, from the ruleset: a vehicle facing a red signal may turn to the
    /// near side (right where traffic keeps right, left where it keeps left) after
    /// stopping and giving way to the traffic and pedestrians the signal lets go.
    /// </summary>
    public enum TurnOnRedRule : byte
    {
        /// <summary>Red means wait, whatever the turn.</summary>
        Never,

        /// <summary>Only at signals with a sign (or flashing arrow) that allows it (<see cref="TurnOnRedSign.Allowed"/>).</summary>
        WhereSigned,

        /// <summary>Everywhere after stopping, unless a sign forbids it (<see cref="TurnOnRedSign.Forbidden"/>).</summary>
        NearSideAfterStop,
    }

    /// <summary>A junction's own sign about turning on red, over the ruleset's rule.</summary>
    public enum TurnOnRedSign : byte
    {
        /// <summary>No sign: the ruleset's rule applies.</summary>
        None,

        /// <summary>Allowed here (a "right turn on red" sign, a flashing amber arrow).</summary>
        Allowed,

        /// <summary>Forbidden here ("no turn on red").</summary>
        Forbidden,
    }
}
