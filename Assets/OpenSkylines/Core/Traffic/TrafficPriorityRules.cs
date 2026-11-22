using System;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>
    /// Who goes first, from the <c>traffic</c> table of the ruleset in force:
    /// at junctions without signs, at roundabouts and at pedestrian crossings.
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

        public TrafficPriorityRules(PriorityRule junction = PriorityRule.YieldToRight, bool roundaboutEntriesGiveWay = true,
            bool pedestriansFirstAtCrossings = true)
        {
            Junction = junction;
            RoundaboutEntriesGiveWay = roundaboutEntriesGiveWay;
            PedestriansFirstAtCrossings = pedestriansFirstAtCrossings;
        }

        public bool Equals(TrafficPriorityRules other) =>
            other != null && Junction == other.Junction && RoundaboutEntriesGiveWay == other.RoundaboutEntriesGiveWay &&
            PedestriansFirstAtCrossings == other.PedestriansFirstAtCrossings;

        public override bool Equals(object obj) => Equals(obj as TrafficPriorityRules);

        public override int GetHashCode() => HashCode.Combine((int)Junction, RoundaboutEntriesGiveWay, PedestriansFirstAtCrossings);
    }
}
