using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Notifications;

namespace OpenSkylines.Tests
{
    /// <summary>The auto-pause rules (#709), the importance a run stops at (#710) and the "paused" banner's words (#639).</summary>
    public class PauseRulesTests
    {
        [TestCase(AlertKind.DisasterWarning, true, false, false)]
        [TestCase(AlertKind.Election, false, true, false)]
        [TestCase(AlertKind.BankruptcyWarning, false, false, true)]
        public void EachRulePausesForItsOwnAlertOnly(AlertKind alert, bool disasters, bool elections, bool bankruptcy)
        {
            Assert.IsTrue(new PauseChoices(disasters, elections, bankruptcy).ShouldPause(alert, paused: false, mayPause: true));
            Assert.IsFalse(new PauseChoices(!disasters, !elections, !bankruptcy).ShouldPause(alert, paused: false, mayPause: true));
        }

        [Test]
        public void OrdinaryNewsPausesNothing() =>
            Assert.IsFalse(new PauseChoices(true, true, true).ShouldPause(AlertKind.None, paused: false, mayPause: true));

        [Test]
        public void APlayerWhoMayNotSetThePaceDoesNotPause() =>
            Assert.IsFalse(new PauseChoices(true, true, true).ShouldPause(AlertKind.DisasterWarning, paused: false, mayPause: false));

        [Test]
        public void APausedGameIsLeftAlone() =>
            Assert.IsFalse(new PauseChoices(true, true, true).ShouldPause(AlertKind.DisasterWarning, paused: true, mayPause: true));

        [Test]
        public void TheRunTargetGoesRoundEveryImportance()
        {
            var seen = new List<Importance>();
            Importance target = Importance.Warning;
            for (int i = 0; i < 4; i++) seen.Add(target = RunTargets.Next(target));
            Assert.AreEqual(new[] { Importance.Critical, Importance.Info, Importance.Notable, Importance.Warning }, seen);
        }

        [TestCase(Importance.Info)]
        [TestCase(Importance.Notable)]
        [TestCase(Importance.Warning)]
        [TestCase(Importance.Critical)]
        public void ARunStopsAtTheChosenImportanceAndNotBelow(Importance chosen)
        {
            var watch = new RunUntilWatch();
            watch.Arm(chosen);
            if (chosen > Importance.Info) Assert.IsFalse(watch.Offer(chosen - 1));
            Assert.IsTrue(watch.Offer(chosen));
            Assert.IsFalse(watch.Armed);
        }

        [Test]
        public void TheBannerNamesSpaceOnlyToWhoMayResume()
        {
            Assert.AreEqual("Paused: press Space to run", PauseBanner.Words(true, null));
            Assert.AreEqual("Paused", PauseBanner.Words(false, null));
            Assert.AreEqual("Paused (Tornado warning): press Space to run", PauseBanner.Words(true, "Tornado warning"));
            Assert.AreEqual("Paused (Tornado warning)", PauseBanner.Words(false, "Tornado warning"));
        }

        [Test]
        public void OverdrawnWarnsOfBankruptcyOnceAndInsolvencyAgain()
        {
            var rules = new FixedFiscalRules { StartingCashCents = 0 };
            rules.TransferList.Clear();
            long now = GameCalendar.ToMilliseconds(2026, 1, 1);
            var budget = new MunicipalBudget(rules, now);
            var warnings = new List<string>();
            var other = new List<string>();
            budget.Notify = (_, title, _, _) => other.Add(title);
            budget.NotifyBankruptcyWarning = (_, title, _, _) => warnings.Add(title);

            for (int month = 0; month < MunicipalBudget.OverdrawnMonthsToInsolvency; month++)
            {
                budget.Receive("tax:income", 100_000_00);
                budget.Pay("construction:roads", 150_000_00);
                budget.CloseMonth(now += 31 * EconomyMath.MsPerDay, 0, _ => true);
            }

            Assert.AreEqual(1, warnings.FindAll(t => t == "The municipality is overdrawn").Count, "a warning the first month only");
            Assert.AreEqual(MunicipalBudget.OverdrawnMonthsToInsolvency - 1, other.FindAll(t => t == "The municipality is overdrawn").Count, "still told every month");
            Assert.That(warnings, Has.Member("The municipality is insolvent"));
        }
    }
}
