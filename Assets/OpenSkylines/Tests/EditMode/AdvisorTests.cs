using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Advisors;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Notifications;

namespace OpenSkylines.Tests
{
    /// <summary>The advisor board: calendar cadence, no repeats until worse or cooled down, mutes, and the first checks.</summary>
    public class AdvisorTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1, 6);
        const long Day = GameCalendar.MsPerDay;

        /// <summary>A check that says whatever the test sets.</summary>
        sealed class FakeCheck : AdvisorCheck
        {
            public int Severity;
            public int Evaluations;
            public AdvisorCadence Every = AdvisorCadence.Daily;
            public long Cooldown = 10 * Day;

            public override string Id => "test.fake";
            public override NotificationArea Area => NotificationArea.Transport;
            public override AdvisorCadence Cadence => Every;
            public override long CooldownMs => Cooldown;

            public override bool Evaluate(AdvisorReadings readings, out Advice advice)
            {
                Evaluations++;
                advice = new Advice(Severity, Importance.Warning, "Title", "Body", "Fix");
                return Severity > 0;
            }
        }

        static (AdvisorBoard board, FakeCheck check) Board()
        {
            var board = new AdvisorBoard();
            var check = new FakeCheck();
            board.Checks.Add(check);
            return (board, check);
        }

        static List<PostedAdvice> RunAt(AdvisorBoard board, long ms, AdvisorReadings r = null, System.Func<NotificationArea, bool> muted = null)
        {
            r ??= new AdvisorReadings();
            r.CalendarMs = ms;
            return board.Run(r, muted);
        }

        [Test]
        public void RunsOncePerDay()
        {
            (AdvisorBoard board, FakeCheck check) = Board();
            check.Severity = 1;
            Assert.That(RunAt(board, Start), Has.Count.EqualTo(1));
            Assert.That(board.IsDue(Start + 1000), Is.False);
            Assert.That(RunAt(board, Start + 1000), Is.Empty);
            Assert.That(check.Evaluations, Is.EqualTo(1), "a second run the same day looks at nothing");
            Assert.That(board.IsDue(Start + Day), Is.True);
        }

        [Test]
        public void MonthlyChecksRunOnANewMonthOnly()
        {
            (AdvisorBoard board, FakeCheck check) = Board();
            check.Every = AdvisorCadence.Monthly;
            RunAt(board, Start);
            RunAt(board, Start + Day);
            RunAt(board, Start + 2 * Day);
            Assert.That(check.Evaluations, Is.EqualTo(1));
            RunAt(board, GameCalendar.ToMilliseconds(2026, 2, 1, 0));
            Assert.That(check.Evaluations, Is.EqualTo(2));
        }

        [Test]
        public void SameAdviceWaitsForTheCooldown()
        {
            (AdvisorBoard board, FakeCheck check) = Board();
            check.Severity = 1;
            Assert.That(RunAt(board, Start), Has.Count.EqualTo(1));
            for (int d = 1; d < 10; d++)
            {
                Assert.That(RunAt(board, Start + d * Day), Is.Empty, "day " + d);
            }

            Assert.That(RunAt(board, Start + 10 * Day), Has.Count.EqualTo(1), "the cool-down passed");
        }

        [Test]
        public void GettingWorseIsPostedAtOnce()
        {
            (AdvisorBoard board, FakeCheck check) = Board();
            check.Severity = 1;
            RunAt(board, Start);
            check.Severity = 2;
            Assert.That(RunAt(board, Start + Day), Has.Count.EqualTo(1));
            check.Severity = 1;
            Assert.That(RunAt(board, Start + 2 * Day), Is.Empty, "better is not news");
            check.Severity = 2;
            Assert.That(RunAt(board, Start + 3 * Day), Has.Count.EqualTo(1), "worse again is");
        }

        [Test]
        public void ClearedAdviceIsGivenAgainWhenItReturns()
        {
            (AdvisorBoard board, FakeCheck check) = Board();
            check.Severity = 1;
            RunAt(board, Start);
            check.Severity = 0;
            Assert.That(RunAt(board, Start + Day), Is.Empty);
            check.Severity = 1;
            Assert.That(RunAt(board, Start + 2 * Day), Has.Count.EqualTo(1));
        }

        [Test]
        public void MutedAreasAreNotLookedAt()
        {
            (AdvisorBoard board, FakeCheck check) = Board();
            check.Severity = 1;
            Assert.That(RunAt(board, Start, muted: a => a == NotificationArea.Transport), Is.Empty);
            Assert.That(check.Evaluations, Is.Zero);
            Assert.That(RunAt(board, Start + Day, muted: a => a == NotificationArea.Finance), Has.Count.EqualTo(1));
        }

        [Test]
        public void ResetForgetsEverything()
        {
            (AdvisorBoard board, FakeCheck check) = Board();
            check.Severity = 1;
            RunAt(board, Start);
            board.Reset();
            Assert.That(RunAt(board, Start), Has.Count.EqualTo(1));
        }

        [Test]
        public void AdvisorSourcesRoundTrip()
        {
            string source = AdvisorBoard.SourceOf(NotificationArea.Utilities);
            Assert.That(source, Is.EqualTo("advisor.utilities"));
            Assert.That(AdvisorBoard.IsAdvisorSource(source, out NotificationArea area), Is.True);
            Assert.That(area, Is.EqualTo(NotificationArea.Utilities));
            Assert.That(AdvisorBoard.IsAdvisorSource("finance", out _), Is.False, "plain sources are news, not advisors");
            Assert.That(AdvisorBoard.IsAdvisorSource("advisor.nowhere", out _), Is.False);
            Assert.That(AdvisorBoard.IsAdvisorSource(null, out _), Is.False);
        }

        [Test]
        public void FirstChecksHaveUniqueIds()
        {
            List<AdvisorCheck> checks = AdvisorBoard.FirstChecks().ToList();
            Assert.That(checks.Select(c => c.Id).Distinct().Count(), Is.EqualTo(checks.Count));
            Assert.That(checks.Select(c => c.Id), Has.None.StartsWith("utilities.unconnected"), "never connected is UnconnectedBuildingSystem's warning");
        }

        [Test]
        public void QuietCityDrawsNoAdvice()
        {
            AdvisorBoard board = AdvisorBoard.WithFirstChecks();
            var r = new AdvisorReadings
            {
                HasBudget = true, BalanceCents = 1_000_000_00, HasClosedMonth = true, LastMonthNetCents = 5_000_00,
                DebtCents = 0, DebtLimitCents = 10_000_000_00,
                Workers = 950, JobSeekers = 50,
                TripsEnded = 1000, TripsJammed = 5,
                Power = new UtilityReading { Demand = 100, Served = 100, Capacity = 150 },
                Water = new UtilityReading { Demand = 100, Served = 99, Capacity = 150 },
            };
            Assert.That(RunAt(board, Start, r), Is.Empty);
        }

        [Test]
        public void DeficitSaysHowLongTheCashLasts()
        {
            var check = new BudgetDeficitCheck();
            var r = new AdvisorReadings { HasBudget = true, HasClosedMonth = true, BalanceCents = 100_000_00, LastMonthNetCents = -50_000_00 };
            Assert.That(check.Evaluate(r, out Advice a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(3), "two months of cash left");
            Assert.That(a.Fix, Is.Not.Empty);
            Assert.That(a.FullBody, Does.Contain(a.Fix));

            r.BalanceCents = 10_000_000_00;
            Assert.That(check.Evaluate(r, out a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(1));
            Assert.That(a.Importance, Is.EqualTo(Importance.Notable));

            r.UnlimitedMoney = true;
            Assert.That(check.Evaluate(r, out _), Is.False, "the unlimited-money cheat has no deficits");
            r.UnlimitedMoney = false;
            r.LastMonthNetCents = 0;
            Assert.That(check.Evaluate(r, out _), Is.False);
        }

        [Test]
        public void DebtAdviceOnlyNearTheLimitNotOverIt()
        {
            var check = new DebtNearLimitCheck();
            var r = new AdvisorReadings { HasBudget = true, DebtLimitCents = 1_000_000, DebtCents = 700_000 };
            Assert.That(check.Evaluate(r, out _), Is.False);
            r.DebtCents = 850_000;
            Assert.That(check.Evaluate(r, out Advice a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(1));
            r.DebtCents = 990_000;
            Assert.That(check.Evaluate(r, out a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(2));
            r.DebtCents = 1_100_000;
            Assert.That(check.Evaluate(r, out _), Is.False, "over the limit is the budget's critical alert");
        }

        [Test]
        public void UnemploymentNeedsALabourForceAndAHighRate()
        {
            var check = new UnemploymentCheck();
            Assert.That(check.Evaluate(new AdvisorReadings { Workers = 10, JobSeekers = 40 }, out _), Is.False, "too few people to tell");
            Assert.That(check.Evaluate(new AdvisorReadings { Workers = 920, JobSeekers = 80 }, out _), Is.False);
            Assert.That(check.Evaluate(new AdvisorReadings { Workers = 850, JobSeekers = 150 }, out Advice a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(1));
            Assert.That(check.Evaluate(new AdvisorReadings { Workers = 700, JobSeekers = 300 }, out a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(2));
        }

        [Test]
        public void TrafficJamsCountTheDaysGridlockedTrips()
        {
            var check = new TrafficJamCheck();
            Assert.That(check.Evaluate(new AdvisorReadings { TripsEnded = 100, TripsJammed = 5 }, out _), Is.False, "a handful is noise");
            Assert.That(check.Evaluate(new AdvisorReadings { TripsEnded = 10_000, TripsJammed = 100 }, out _), Is.False, "1 % is not a jam");
            Assert.That(check.Evaluate(new AdvisorReadings { TripsEnded = 1_000, TripsJammed = 80 }, out Advice a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(1));
            Assert.That(check.Evaluate(new AdvisorReadings { TripsEnded = 1_000, TripsJammed = 300 }, out a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(2));
        }

        [Test]
        public void UtilityShortfallTellsSupplyFromNetwork()
        {
            var power = new UtilityShortfallCheck(UtilityShortfallCheck.Utility.Power);
            var r = new AdvisorReadings { Power = new UtilityReading { Demand = 1000, Served = 980, Capacity = 2000 } };
            Assert.That(power.Evaluate(r, out _), Is.False, "98 % is fine");

            r.Power = new UtilityReading { Demand = 1000, Served = 600, Capacity = 700 };
            Assert.That(power.Evaluate(r, out Advice shortOfPlants), Is.True);
            Assert.That(shortOfPlants.Severity, Is.EqualTo(2));

            r.Power = new UtilityReading { Demand = 1000, Served = 900, Capacity = 2000 };
            Assert.That(power.Evaluate(r, out Advice shortOfLines), Is.True);
            Assert.That(shortOfLines.Severity, Is.EqualTo(1));
            Assert.That(shortOfLines.Fix, Is.Not.EqualTo(shortOfPlants.Fix), "a grid problem gets a different fix from a supply problem");

            r.Power = new UtilityReading { Demand = 1000, Served = 900, Capacity = 2000, NotConnected = 12 };
            Assert.That(power.Evaluate(r, out _), Is.False, "unconnected buildings are the never-connected warning's");

            r.Power = new UtilityReading { Demand = 1000, Served = 0, Capacity = 0 };
            Assert.That(power.Evaluate(r, out _), Is.False, "no supply built at all: not nagged");

            var water = new UtilityShortfallCheck(UtilityShortfallCheck.Utility.Water);
            Assert.That(water.Id, Is.Not.EqualTo(power.Id));
            r.Water = new UtilityReading { Demand = 1000, Served = 500, Capacity = 400 };
            Assert.That(water.Evaluate(r, out _), Is.True);
        }
    }
}
