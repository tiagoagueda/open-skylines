using System;
using System.Collections.Generic;
using SignalMode = OpenSkylines.Core.Traffic.SignalMode;

namespace OpenSkylines.Core.Roads.Lanes
{
    /// <summary>
    /// How people cross one road at a junction. Part of the save format: append only.
    /// </summary>
    public enum CrossingRule : byte
    {
        /// <summary>The game decides: marked crossings at junctions of three or more roads, none at bends.</summary>
        Auto,
        /// <summary>A zebra crossing: drivers give way to people on it.</summary>
        Marked,
        /// <summary>People may cross but have no priority.</summary>
        Unmarked,
        /// <summary>No crossing on this road here.</summary>
        None,
    }

    /// <summary>
    /// What the player set at one junction: who goes first, signal timings,
    /// tolls. The default (<see cref="Auto"/>) lets the game choose from the
    /// classes of the roads that meet, as before. Part of the save format.
    /// </summary>
    [Serializable]
    public struct JunctionSettings : IEquatable<JunctionSettings>
    {
        /// <summary>Shortest green the player can set, in milliseconds.</summary>
        public const int MinGreenMs = 5_000;

        /// <summary>Longest green the player can set, in milliseconds.</summary>
        public const int MaxGreenMs = 120_000;

        /// <summary>Time to pay at a staffed toll booth or a ticket machine, in milliseconds.</summary>
        public const int DefaultTollServiceMs = 12_000;

        /// <summary>When false the game chooses the control; <see cref="Control"/> is ignored.</summary>
        public bool Override;

        /// <summary>The control the player chose, when <see cref="Override"/> is set.</summary>
        public IntersectionControl Control;

        /// <summary>Green time of every signal stage in milliseconds; 0 for the game's own (25 s, longer for wide crossings).</summary>
        public int GreenMs;

        /// <summary>Signal cycle offset in milliseconds, to coordinate a green wave; negative for the game's own.</summary>
        public int OffsetMs;

        /// <summary>Toll each vehicle pays at a toll barrier or gantry, in cents.</summary>
        public int TollCents;

        /// <summary>Time each vehicle stops at a toll barrier, in milliseconds; 0 for <see cref="DefaultTollServiceMs"/>.</summary>
        public int TollServiceMs;

        /// <summary>How the signals time their stages: fixed time, actuated or adaptive (issue #162).</summary>
        public SignalMode Mode;

        /// <summary>Transit priority here (#430): as the ruleset says, none, trams, or trams and buses (with queue jumps).</summary>
        public OpenSkylines.Core.Traffic.TransitPrioritySetting TransitPriority;

        /// <summary>No override: the game chooses everything.</summary>
        public static JunctionSettings Auto => new JunctionSettings { OffsetMs = -1 };

        public static JunctionSettings Of(IntersectionControl control) =>
            new JunctionSettings { Override = true, Control = control, OffsetMs = -1 };

        public bool IsAuto => !Override && GreenMs == 0 && OffsetMs < 0 && TollCents == 0 && TollServiceMs == 0 && Mode == SignalMode.FixedTime &&
                              TransitPriority == OpenSkylines.Core.Traffic.TransitPrioritySetting.Auto;

        public bool IsToll => Override && (Control == IntersectionControl.TollBarrier || Control == IntersectionControl.TollGantry);

        /// <summary>Stop time at a toll barrier, in milliseconds.</summary>
        public int TollStopMs => TollServiceMs > 0 ? TollServiceMs : DefaultTollServiceMs;

        /// <summary>The same settings with values clamped to what the game allows.</summary>
        public JunctionSettings Clamped()
        {
            JunctionSettings s = this;
            if (s.GreenMs != 0)
            {
                s.GreenMs = Math.Clamp(s.GreenMs, MinGreenMs, MaxGreenMs);
            }

            s.OffsetMs = s.OffsetMs < 0 ? -1 : s.OffsetMs % 600_000;
            s.TollCents = Math.Max(0, s.TollCents);
            s.TollServiceMs = Math.Clamp(s.TollServiceMs, 0, 300_000);
            s.Mode = s.Mode <= SignalMode.Adaptive ? s.Mode : SignalMode.FixedTime;
            s.TransitPriority = s.TransitPriority <= OpenSkylines.Core.Traffic.TransitPrioritySetting.TramsAndBuses
                ? s.TransitPriority
                : OpenSkylines.Core.Traffic.TransitPrioritySetting.Auto;
            return s;
        }

        /// <summary>
        /// Whether a control can be used where this many roads with vehicle lanes
        /// meet. Tolls need exactly two (a toll is a point along one road);
        /// signals also work between two, as a light-controlled crossing; the
        /// rest need a real junction of three or more.
        /// </summary>
        public static bool Allowed(IntersectionControl control, int vehicleArms) => control switch
        {
            IntersectionControl.None => true,
            IntersectionControl.Uncontrolled => vehicleArms >= 2,
            IntersectionControl.Signal => vehicleArms >= 2,
            IntersectionControl.TollBarrier => vehicleArms == 2,
            IntersectionControl.TollGantry => vehicleArms == 2,
            _ => vehicleArms >= 3,
        };

        public bool Equals(JunctionSettings other) =>
            Override == other.Override && Control == other.Control && GreenMs == other.GreenMs && OffsetMs == other.OffsetMs &&
            TollCents == other.TollCents && TollServiceMs == other.TollServiceMs && Mode == other.Mode && TransitPriority == other.TransitPriority;

        public override bool Equals(object obj) => obj is JunctionSettings other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Override, (int)Control, GreenMs, OffsetMs, TollCents, TollServiceMs, (int)Mode, (int)TransitPriority);

        public override string ToString() =>
            (Override ? Control.ToString() : "Auto") + (GreenMs > 0 ? $" green {GreenMs / 1000f:0.#} s" : string.Empty) +
            (OffsetMs >= 0 ? $" offset {OffsetMs / 1000f:0.#} s" : string.Empty) +
            (Mode != SignalMode.FixedTime ? $" {Mode.ToString().ToLowerInvariant()}" : string.Empty) +
            (TollCents > 0 ? $" toll {TollCents / 100f:0.00}" : string.Empty) +
            (TransitPriority != OpenSkylines.Core.Traffic.TransitPrioritySetting.Auto ? $" transit {TransitPriority.ToString().ToLowerInvariant()}" : string.Empty);
    }

    /// <summary>What the player set for one road where it meets a junction. Part of the save format.</summary>
    [Serializable]
    public struct ArmSettings : IEquatable<ArmSettings>
    {
        /// <summary>When true <see cref="Rule"/> replaces the game's choice for this approach (priority junctions).</summary>
        public bool OverrideRule;

        /// <summary>Major (has priority), yield or stop.</summary>
        public ApproachRule Rule;

        public CrossingRule Crossing;

        /// <summary>
        /// A sign at this approach's signals about turning on red (#563, #138): allowed, forbidden,
        /// or none (the junction's, else the ruleset's rule). Saved in core.junctions version 7.
        /// </summary>
        public OpenSkylines.Core.Traffic.TurnOnRedSign TurnOnRed;

        public bool IsAuto => !OverrideRule && Crossing == CrossingRule.Auto && TurnOnRed == OpenSkylines.Core.Traffic.TurnOnRedSign.None;

        public static ArmSettings WithRule(ApproachRule rule) => new ArmSettings { OverrideRule = true, Rule = rule };

        public bool Equals(ArmSettings other) =>
            OverrideRule == other.OverrideRule && Rule == other.Rule && Crossing == other.Crossing && TurnOnRed == other.TurnOnRed;

        public override bool Equals(object obj) => obj is ArmSettings other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(OverrideRule, (int)Rule, (int)Crossing, (int)TurnOnRed);

        public override string ToString() => (OverrideRule ? Rule.ToString() : "auto") + (Crossing != CrossingRule.Auto ? $", crossing {Crossing}" : string.Empty) +
                                             (TurnOnRed != OpenSkylines.Core.Traffic.TurnOnRedSign.None ? $", turn on red {TurnOnRed.ToString().ToLowerInvariant()}" : string.Empty);
    }

    /// <summary>
    /// The settings of one junction as the lane network builder reads them:
    /// the junction's own, and those of each road meeting it, keyed by the
    /// segment's index in <see cref="NetworkInput.Segments"/>.
    /// </summary>
    public sealed class JunctionInput
    {
        public JunctionSettings Settings = JunctionSettings.Auto;
        public readonly Dictionary<int, ArmSettings> Arms = new Dictionary<int, ArmSettings>();

        /// <summary>The player's signal stages, in order (issue #162); null or empty for the game's.</summary>
        public List<SignalStageInput> Stages;

        /// <summary>
        /// The player's lane rules, in order (issue #160, the lane connector; issue #161's
        /// movement rules use them too); null or empty for the game's connections.
        /// </summary>
        public List<LaneRule> LaneRules;

        public ArmSettings Arm(int segment) => Arms.TryGetValue(segment, out ArmSettings a) ? a : default;
    }

    /// <summary>
    /// One movement of a player's signal stage: from one road to another, or the
    /// crossing over one road (<see cref="Crossing"/>, both roads the same), by
    /// segment index in <see cref="NetworkInput.Segments"/>.
    /// </summary>
    public struct StageMovementInput
    {
        public int FromSegment;
        public int ToSegment;
        public bool Crossing;

        /// <summary>Allowed but giving way to the stage's protected movements (a left turn on a plain green).</summary>
        public bool Yield;
    }

    /// <summary>One stage of a player's signal plan (issue #162): its movements and its green.</summary>
    public sealed class SignalStageInput
    {
        /// <summary>Green time in milliseconds; 0 for the junction's (<see cref="JunctionSettings.GreenMs"/>, else the game's).</summary>
        public int GreenMs;

        public readonly List<StageMovementInput> Movements = new List<StageMovementInput>();
    }
}
