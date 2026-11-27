using NUnit.Framework;
using OpenSkylines.Core.Rules;

namespace OpenSkylines.Tests
{
    /// <summary>#86: when the player is asked to keep playing or stop, and what keeping playing means.</summary>
    public class ScenarioEndTests
    {
        [Test]
        public void ThePlayerIsAskedOnceTheScenarioIsWonOrLost()
        {
            Assert.That(ScenarioEnd.ShouldAsk(ScenarioOutcome.Running, false), Is.False, "still running");
            Assert.That(ScenarioEnd.ShouldAsk(ScenarioOutcome.Won, false), Is.True);
            Assert.That(ScenarioEnd.ShouldAsk(ScenarioOutcome.Lost, false), Is.True, "failure asks too");
            Assert.That(ScenarioEnd.ShouldAsk(ScenarioOutcome.Won, true), Is.False, "already playing on");
            Assert.That(ScenarioEnd.ShouldAsk(ScenarioOutcome.Lost, true), Is.False);
        }

        [Test]
        public void PlayingOnAfterAWinFollowsTheScenario()
        {
            Assert.That(ScenarioEnd.ModeAfterPlayingOn(ScenarioOutcome.Won, ScenarioContinuation.ScenarioRules, UnlockMode.ScenarioUnlocks),
                Is.EqualTo(UnlockMode.ScenarioUnlocks));
            Assert.That(ScenarioEnd.ModeAfterPlayingOn(ScenarioOutcome.Won, ScenarioContinuation.Sandbox, UnlockMode.ScenarioUnlocks),
                Is.EqualTo(UnlockMode.AllUnlocked));
        }

        [Test]
        public void PlayingOnAfterALossIsAlwaysASandbox()
        {
            Assert.That(ScenarioEnd.ModeAfterPlayingOn(ScenarioOutcome.Lost, ScenarioContinuation.ScenarioRules, UnlockMode.ScenarioUnlocks),
                Is.EqualTo(UnlockMode.AllUnlocked));
            Assert.That(ScenarioEnd.ModeAfterPlayingOn(ScenarioOutcome.Lost, ScenarioContinuation.Sandbox, UnlockMode.ScenarioUnlocks),
                Is.EqualTo(UnlockMode.AllUnlocked));
        }

        [Test]
        public void ScenarioFilesNameTheContinuationInWords()
        {
            Assert.That(ScenarioEnd.Parse("scenario"), Is.EqualTo(ScenarioContinuation.ScenarioRules));
            Assert.That(ScenarioEnd.Parse("sandbox"), Is.EqualTo(ScenarioContinuation.Sandbox));
            Assert.That(ScenarioEnd.Parse("Sandbox"), Is.Null, "words are snake_case, as everywhere in scripts");
            Assert.That(ScenarioEnd.Parse("freeplay"), Is.Null);
            Assert.That(ScenarioEnd.Parse(null), Is.Null);
        }
    }
}
