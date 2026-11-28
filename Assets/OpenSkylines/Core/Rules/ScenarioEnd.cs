using System;

namespace OpenSkylines.Core.Rules
{
    /// <summary>Whether features must be unlocked (scenario) or are all open (sandbox).</summary>
    public enum UnlockMode : byte
    {
        /// <summary>Everything is available, as in sandbox games.</summary>
        AllUnlocked,

        /// <summary>Only features in the <c>UnlockedFeature</c> buffer, or never locked by the scenario.</summary>
        ScenarioUnlocks,
    }

    /// <summary>How a scenario stands. Sandbox games stay <see cref="Running"/>.</summary>
    public enum ScenarioOutcome : byte
    {
        Running,
        Won,
        Lost,
    }

    /// <summary>
    /// What "keep playing" means once a scenario is won, as the scenario
    /// says with <c>continue_with</c> (docs/RULESETS.md, "Scenarios").
    /// </summary>
    public enum ScenarioContinuation : byte
    {
        /// <summary>The scenario's rules stay: locked features still unlock as their rules are met.</summary>
        ScenarioRules,

        /// <summary>Everything unlocks, as in a sandbox game.</summary>
        Sandbox,
    }

    /// <summary>
    /// The end of a scenario: when the player is asked whether to keep
    /// playing or stop, and which rules apply if they keep playing. Pure,
    /// so the HUD, the commands and the tests share one answer.
    /// </summary>
    public static class ScenarioEnd
    {
        /// <summary>Word for <see cref="ScenarioContinuation.ScenarioRules"/> in a scenario file.</summary>
        public const string ScenarioWord = "scenario";

        /// <summary>Word for <see cref="ScenarioContinuation.Sandbox"/> in a scenario file.</summary>
        public const string SandboxWord = "sandbox";

        /// <summary>
        /// True when the scenario is won or lost and the player has not yet
        /// chosen to keep playing (<c>RulesState.PlayingOn</c>).
        /// </summary>
        public static bool ShouldAsk(ScenarioOutcome outcome, bool playingOn) =>
            outcome != ScenarioOutcome.Running && !playingOn;

        /// <summary>
        /// The unlock mode after the player keeps playing: a lost scenario
        /// always becomes a sandbox; a won one becomes a sandbox only when
        /// the scenario says so, and otherwise keeps <paramref name="current"/>.
        /// </summary>
        public static UnlockMode ModeAfterPlayingOn(ScenarioOutcome outcome, ScenarioContinuation continuation, UnlockMode current) =>
            outcome == ScenarioOutcome.Lost || continuation == ScenarioContinuation.Sandbox ? UnlockMode.AllUnlocked : current;

        /// <summary>
        /// The outcome once the municipality goes bankrupt (issue #306): a
        /// scenario still running is lost (play then goes on in sandbox, see
        /// docs/ROADMAP.md "Only scenarios can be lost"); a sandbox game, or a
        /// scenario already won or lost, keeps its outcome.
        /// </summary>
        public static ScenarioOutcome OutcomeAfterBankruptcy(ScenarioOutcome outcome, bool scenario) =>
            scenario && outcome == ScenarioOutcome.Running ? ScenarioOutcome.Lost : outcome;

        /// <summary>Reads a scenario's <c>continue_with</c>; null for an unknown word.</summary>
        public static ScenarioContinuation? Parse(string word)
        {
            if (string.Equals(word, ScenarioWord, StringComparison.Ordinal)) return ScenarioContinuation.ScenarioRules;
            if (string.Equals(word, SandboxWord, StringComparison.Ordinal)) return ScenarioContinuation.Sandbox;
            return null;
        }
    }
}
