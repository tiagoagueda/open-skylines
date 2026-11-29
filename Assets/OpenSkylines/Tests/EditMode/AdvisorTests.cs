using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Advisors;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>The advisor board: looks every few minutes of play, no repeats until worse or cooled down, mutes, and the first checks.</summary>
    public class AdvisorTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1, 6);

        /// <summary>A calendar day: an hour of play at the default pace.</summary>
        const long Day = GameCalendar.MsPerDay;

        /// <summary>The play tick of a calendar time in a game that started at <see cref="Start"/> and kept the default pace.</summary>
        static long Tick(long ms) => (ms - Start) / GameCalendar.MsPerTickPerDayOfPace;

        static long PlayMs(int minutes) => AdvisorBoard.Minutes(minutes) * GameCalendar.MsPerTickPerDayOfPace;

        /// <summary>A check that says whatever the test sets.</summary>
        sealed class FakeCheck : AdvisorCheck
        {
            public int Severity;
            public int Evaluations;
            public AdvisorCadence Every = AdvisorCadence.Current;
            public long Cooldown = Tick(Start + 10 * Day);
            public string Name = "test.fake";

            public override string Id => Name;
            public override NotificationArea Area => NotificationArea.Transport;
            public override AdvisorCadence Cadence => Every;
            public override long CooldownTicks => Cooldown;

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
            r.PlayTick = Tick(ms);
            return board.Run(r, muted);
        }

        [Test]
        public void LooksEveryTwoMinutesOfPlayWhateverTheCalendarDoes()
        {
            (AdvisorBoard board, FakeCheck check) = Board();
            check.Severity = 1;
            Assert.That(RunAt(board, Start), Has.Count.EqualTo(1));
            long two = PlayMs(2);
            Assert.That(board.IsDue(Tick(Start + two) - 1), Is.False);
            RunAt(board, Start + two / 2);
            Assert.That(check.Evaluations, Is.EqualTo(1), "a run before the next look is due looks at nothing");
            Assert.That(board.IsDue(Tick(Start + two)), Is.True);
            RunAt(board, Start + two);
            Assert.That(check.Evaluations, Is.EqualTo(2), "looked again within the same calendar day");

            // A day that flies past at the fast pace does not bring the next look any sooner.
            var r = new AdvisorReadings { CalendarMs = Start + 3 * Day, PlayTick = Tick(Start + two) + 10 };
            board.Run(r);
            Assert.That(check.Evaluations, Is.EqualTo(2));
        }

        [Test]
        public void NewTroubleIsHeardWithinMinutes()
        {
            (AdvisorBoard board, FakeCheck check) = Board();
            RunAt(board, Start);
            check.Severity = 1;
            Assert.That(RunAt(board, Start + PlayMs(2)), Has.Count.EqualTo(1));
        }

        [Test]
        public void AMonthsFiguresAreRepeatedOnlyAboutANewMonth()
        {
            (AdvisorBoard board, FakeCheck check) = Board();
            check.Every = AdvisorCadence.Monthly;
            check.Cooldown = AdvisorBoard.Minutes(30);
            check.Severity = 1;
            Assert.That(RunAt(board, Start), Has.Count.EqualTo(1));
            Assert.That(RunAt(board, Start + 10 * Day), Is.Empty, "cooled down, but the same month's figures");
            Assert.That(check.Evaluations, Is.EqualTo(2), "still looked at, so a change is seen at once");
            Assert.That(RunAt(board, GameCalendar.ToMilliseconds(2026, 2, 1, 7)), Has.Count.EqualTo(1));
        }

        [Test]
        public void OneLookDoesNotSayEverythingAtOnce()
        {
            var board = new AdvisorBoard();
            var checks = new[] { 1, 2, 1, 3 }.Select((s, i) => new FakeCheck { Severity = s, Name = "test." + i }).ToArray();
            board.Checks.AddRange(checks);
            Assert.That(RunAt(board, Start).Select(p => p.CheckId), Is.EqualTo(new[] { "test.1", "test.3" }), "the two most severe, in check order");
            Assert.That(RunAt(board, Start + PlayMs(2)).Select(p => p.CheckId), Is.EqualTo(new[] { "test.0", "test.2" }), "the rest next");
            Assert.That(RunAt(board, Start + PlayMs(4)), Is.Empty);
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
            Assert.That(RunAt(board, Start + 2 * Day + PlayMs(10)), Is.Empty, "it stayed better: believed");
            Assert.That(board.Remembered(check.Id), Is.EqualTo(1));
            check.Severity = 2;
            Assert.That(RunAt(board, Start + 2 * Day + PlayMs(12)), Has.Count.EqualTo(1), "worse again is news");
        }

        [Test]
        public void ClearedAdviceIsGivenAgainWhenItReturnsAfterAWhile()
        {
            (AdvisorBoard board, FakeCheck check) = Board();
            check.Severity = 1;
            RunAt(board, Start);
            check.Severity = 0;
            Assert.That(RunAt(board, Start + PlayMs(2)), Is.Empty);
            Assert.That(RunAt(board, Start + PlayMs(12)), Is.Empty);
            Assert.That(board.Remembered(check.Id), Is.Zero, "clear for ten minutes: forgotten");
            check.Severity = 1;
            Assert.That(RunAt(board, Start + PlayMs(14)), Has.Count.EqualTo(1));
        }

        [Test]
        public void AFlickeringProblemIsNotRepeated()
        {
            (AdvisorBoard board, FakeCheck check) = Board();
            check.Severity = 2;
            int posted = RunAt(board, Start).Count;
            for (int look = 1; look <= 20; look++)
            {
                check.Severity = look % 3 == 0 ? 2 : look % 3 == 1 ? 0 : 1;
                posted += RunAt(board, Start + PlayMs(2 * look)).Count;
            }

            Assert.That(posted, Is.EqualTo(1));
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

        // ---- By area (issue #96) ----

        [Test]
        public void EveryAreaHasAnAdvisor()
        {
            List<AdvisorCheck> checks = AdvisorBoard.FirstChecks().ToList();
            foreach (NotificationArea area in new[] { NotificationArea.Finance, NotificationArea.Planning, NotificationArea.Transport,
                         NotificationArea.Utilities, NotificationArea.Services, NotificationArea.Politics })
            {
                Assert.That(checks.Select(c => c.Area), Has.Member(area));
            }

            foreach (AdvisorCheck c in checks)
            {
                Assert.That(c.Id, Does.StartWith(c.Area.ToString().ToLowerInvariant() + "."), "ids are area.topic");
            }
        }

        [Test]
        public void UncollectedCountsAgainstWhatWasDue()
        {
            var check = new UncollectedCheck();
            var r = new AdvisorReadings { HasBudget = true, HasClosedMonth = true, LastMonthRevenueCents = 98_000_00, LastMonthUncollectedCents = 2_000_00 };
            Assert.That(check.Evaluate(r, out _), Is.False, "2 % is the odd household");
            r.LastMonthUncollectedCents = 10_000_00;
            Assert.That(check.Evaluate(r, out Advice a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(1));
            Assert.That(a.Fix, Is.Not.Empty);
            r.LastMonthUncollectedCents = 30_000_00;
            Assert.That(check.Evaluate(r, out a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(2));
        }

        static AdvisorReadings WithDepartment(DepartmentReading d)
        {
            var r = new AdvisorReadings { HasBudget = true };
            r.Departments.Add(d);
            return r;
        }

        [Test]
        public void DepartmentAdviceWaitsForASecondMonthOver()
        {
            var roads = new DepartmentCheck(Departments.Roads);
            Assert.That(roads.Area, Is.EqualTo(NotificationArea.Transport));
            var d = new DepartmentReading
            {
                Id = Departments.Roads, Name = "Roads", Rule = OverrunRule.DeferMaintenance,
                NeedCents = 10_000_00, AllocationCents = 6_000_00, BacklogCents = 12_000_00, Over = true, WasOver = false,
            };
            Assert.That(roads.Evaluate(WithDepartment(d), out _), Is.False, "the budget's own alert tells the first month");
            d.WasOver = true;
            Assert.That(roads.Evaluate(WithDepartment(d), out Advice a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(1));
            d.BacklogCents = 35_000_00;
            Assert.That(roads.Evaluate(WithDepartment(d), out a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(2), "three months of upkeep behind");
            d.BacklogCents = 4_000_00;
            Assert.That(roads.Evaluate(WithDepartment(d), out _), Is.False, "less than a month behind");

            var transport = new DepartmentCheck(Departments.Transport);
            var t = new DepartmentReading
            {
                Id = Departments.Transport, Name = "Transport", Rule = OverrunRule.CutService,
                NeedCents = 10_000_00, AllocationCents = 6_000_00, ServiceLevelBp = 6_000, Over = true, WasOver = true,
            };
            Assert.That(transport.Evaluate(WithDepartment(t), out a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(2));
            Assert.That(roads.Evaluate(WithDepartment(t), out _), Is.False, "each check reads its own department");

            var services = new DepartmentCheck(Departments.Services);
            Assert.That(services.Area, Is.EqualTo(NotificationArea.Services));
            var s = new DepartmentReading
            {
                Id = Departments.Services, Name = "Services and administration", Rule = OverrunRule.Overspend,
                NeedCents = 10_000_00, AllocationCents = 6_000_00, Over = true, WasOver = true,
            };
            Assert.That(services.Evaluate(WithDepartment(s), out a), Is.True);
            Assert.That(a.Fix, Is.Not.Empty);
            AdvisorReadings unlimited = WithDepartment(s);
            unlimited.UnlimitedMoney = true;
            Assert.That(services.Evaluate(unlimited, out _), Is.False);
        }

        [Test]
        public void HousingAdviceNeedsHomelessAndFewEmptyHomes()
        {
            var check = new HousingCheck();
            Assert.That(check.Evaluate(new AdvisorReadings { Households = 1000, HomelessHouseholds = 5 }, out _), Is.False);
            Assert.That(check.Evaluate(new AdvisorReadings { Households = 1000, HomelessHouseholds = 30, VacantHomes = 40 }, out _), Is.False,
                "empty homes enough: they are moving in");
            Assert.That(check.Evaluate(new AdvisorReadings { Households = 1000, HomelessHouseholds = 30, VacantHomes = 2 }, out Advice a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(1));
            Assert.That(check.Evaluate(new AdvisorReadings { Households = 1000, HomelessHouseholds = 80 }, out a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(2));
        }

        [Test]
        public void EmptyHomesAndWorkerShortage()
        {
            var empty = new EmptyHomesCheck();
            Assert.That(empty.Evaluate(new AdvisorReadings { Households = 1000, VacantHomes = 60 }, out _), Is.False, "6 % is a healthy spare");
            Assert.That(empty.Evaluate(new AdvisorReadings { Households = 1000, VacantHomes = 250 }, out Advice a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(1));
            Assert.That(empty.Evaluate(new AdvisorReadings { Households = 100, VacantHomes = 30 }, out _), Is.False, "too few to tell");

            var workers = new WorkerShortageCheck();
            Assert.That(workers.Evaluate(new AdvisorReadings { Workers = 1000, JobVacancies = 300, JobSeekers = 10 }, out a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(1));
            Assert.That(workers.Evaluate(new AdvisorReadings { Workers = 1000, JobVacancies = 300, JobSeekers = 200 }, out _), Is.False,
                "as many looking as open jobs: a mismatch, not a shortage");
            Assert.That(workers.Evaluate(new AdvisorReadings { Workers = 1000, JobVacancies = 50 }, out _), Is.False);
        }

        [Test]
        public void SnowAdviceOnlyWhenTheServiceCanDoMore()
        {
            var check = new SnowCheck();
            var r = new AdvisorReadings { RoadsSnowSlowed = 50, RoadsSnowBad = 5, WinterService = 1 };
            Assert.That(check.Evaluate(r, out Advice a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(1));
            r.RoadsSnowBad = 30;
            Assert.That(check.Evaluate(r, out a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(2));
            r.WinterService = 0;
            Assert.That(check.Evaluate(r, out Advice none), Is.True);
            Assert.That(none.Fix, Is.Not.EqualTo(a.Fix), "no service at all gets its own fix");
            r.WinterService = r.WinterServiceTop;
            Assert.That(check.Evaluate(r, out _), Is.False, "the full fleet already");
            r.WinterService = 1;
            r.RoadsSnowSlowed = 5;
            Assert.That(check.Evaluate(r, out _), Is.False);
        }

        [Test]
        public void TransitChecks()
        {
            var crowd = new TransitCrowdingCheck();
            Assert.That(crowd.Evaluate(new AdvisorReadings { TransitBoardings = 10_000, TransitLeftBehind = 100 }, out _), Is.False);
            Assert.That(crowd.Evaluate(new AdvisorReadings { TransitBoardings = 1_000, TransitLeftBehind = 100 }, out Advice a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(1));
            Assert.That(crowd.Evaluate(new AdvisorReadings { TransitBoardings = 1_000, TransitLeftBehind = 400 }, out a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(2));

            var quiet = new QuietLinesCheck();
            Assert.That(quiet.Evaluate(new AdvisorReadings(), out _), Is.False);
            Assert.That(quiet.Evaluate(new AdvisorReadings { TransitQuietLines = 2, TransitQuietestLine = 7, TransitQuietestLoadBp = 200 }, out a), Is.True);
            Assert.That(a.Body, Does.Contain("7"));

            var fares = new FareRecoveryCheck();
            var r = new AdvisorReadings { HasBudget = true, HasClosedMonth = true, LastMonthTransitCostCents = 100_000_00, LastMonthFaresCents = 30_000_00 };
            Assert.That(fares.Evaluate(r, out _), Is.False);
            r.LastMonthFaresCents = 15_000_00;
            Assert.That(fares.Evaluate(r, out a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(1));
            r.LastMonthFaresCents = 0;
            Assert.That(fares.Evaluate(r, out a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(2));
            r.LastMonthTransitCostCents = 500_00;
            Assert.That(fares.Evaluate(r, out _), Is.False, "too small to bother");
        }

        [Test]
        public void GasHeatAndBroadband()
        {
            var heat = new UtilityShortfallCheck(UtilityShortfallCheck.Utility.Heat);
            var gas = new UtilityShortfallCheck(UtilityShortfallCheck.Utility.Gas);
            Assert.That(heat.Id, Is.EqualTo("utilities.heat"));
            Assert.That(gas.Id, Is.EqualTo("utilities.gas"));
            var r = new AdvisorReadings { Heat = new UtilityReading { Demand = 1000, Served = 500, Capacity = 600 } };
            Assert.That(heat.Evaluate(r, out Advice a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(2));
            Assert.That(gas.Evaluate(r, out _), Is.False, "each reads its own utility");

            var broadband = new BroadbandCheck();
            var b = new AdvisorReadings { BroadbandExpectedKbps = 10_000, BroadbandBuildings = 100, BroadbandShort = 10 };
            Assert.That(broadband.Evaluate(b, out _), Is.False);
            b.BroadbandShort = 30;
            Assert.That(broadband.Evaluate(b, out a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(1));
            b.BroadbandShort = 60;
            Assert.That(broadband.Evaluate(b, out a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(2));
            b.BroadbandExpectedKbps = 0;
            Assert.That(broadband.Evaluate(b, out _), Is.False, "before the web nobody expects any");
        }

        [Test]
        public void PoliticsChecks()
        {
            var approval = new ApprovalCheck();
            var r = new AdvisorReadings { HasPolitics = true, PlayerIsMayor = true, ApprovalBp = 4_500 };
            Assert.That(approval.Evaluate(r, out _), Is.False);
            r.ApprovalBp = 3_500;
            r.WorstTopic = (int)Topic.Housing;
            Assert.That(approval.Evaluate(r, out Advice a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(1));
            Assert.That(a.Fix, Is.EqualTo(ApprovalCheck.FixFor((int)Topic.Housing)));
            Assert.That(ApprovalCheck.FixFor((int)Topic.Taxes), Is.Not.EqualTo(a.Fix), "the fix follows what people mind");
            r.InCampaign = true;
            Assert.That(approval.Evaluate(r, out a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(2), "an election is coming");
            r.PlayerIsMayor = false;
            Assert.That(approval.Evaluate(r, out _), Is.False, "someone else's approval");

            var decisions = new DecisionsCheck();
            var d = new AdvisorReadings { HasPolitics = true, PlayerIsMayor = true, DecisionsWaiting = 2, NearestDecisionDays = 10 };
            Assert.That(decisions.Evaluate(d, out a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(1));
            d.NearestDecisionDays = 2;
            Assert.That(decisions.Evaluate(d, out a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(2));
            d.DecisionsWaiting = 0;
            Assert.That(decisions.Evaluate(d, out _), Is.False);

            var promises = new PromisesCheck();
            var p = new AdvisorReadings { HasPolitics = true, PromisesDueSoon = 1, NearestPromise = "Build a park", NearestPromiseDays = 40 };
            Assert.That(promises.Evaluate(p, out a), Is.True);
            Assert.That(a.Body, Does.Contain("Build a park"));
            Assert.That(a.Severity, Is.EqualTo(1));
            p.NearestPromiseDays = 5;
            Assert.That(promises.Evaluate(p, out a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(2));
        }

        [Test]
        public void GatherReadsTheBudgetMonthAndDepartments()
        {
            var rules = new FixedFiscalRules();
            rules.TransferList.Clear();
            long now = Start;
            var budget = new MunicipalBudget(rules, now);
            budget.Receive("tax:income", 50_000_00);
            budget.Receive(AdvisorGather.FareLine, 3_000_00);
            budget.Pay("transit:operations", 8_000_00);
            budget.Pay("transit:concessions", 1_000_00);
            budget.NoteUncollected(4_000_00);
            budget.CloseMonth(now += 31 * Day, 0, _ => true);

            var r = new AdvisorReadings();
            AdvisorGather.Budget(r, budget, new[] { true, false, false, false });
            Assert.That(r.HasBudget && r.HasClosedMonth, Is.True);
            Assert.That(r.LastMonthFaresCents, Is.EqualTo(3_000_00));
            Assert.That(r.LastMonthTransitCostCents, Is.EqualTo(9_000_00));
            Assert.That(r.LastMonthUncollectedCents, Is.EqualTo(4_000_00));
            Assert.That(r.Departments, Has.Count.EqualTo(Departments.Count));
            Assert.That(r.Departments[0].Id, Is.EqualTo(Departments.Roads));
            Assert.That(r.Departments[0].WasOver, Is.True);
            Assert.That(r.Departments[1].WasOver, Is.False);

            AdvisorGather.Budget(r, null);
            Assert.That(r.HasBudget, Is.False);
            Assert.That(r.Departments, Is.Empty);
        }

        [Test]
        public void GatherFindsTheWorstGridlockSpot()
        {
            var log = new GridlockLog();
            log.Record(10f, 0f, 10f, false, 1);
            log.Record(500f, 2f, 500f, false, 2);
            log.Record(500f, 2f, 500f, true, 3);
            var r = new AdvisorReadings();
            AdvisorGather.Gridlocks(r, log);
            Assert.That(r.WorstJam.HasValue, Is.True);
            Assert.That(r.WorstJam.Value.X, Is.EqualTo(500f));

            r.TripsEnded = 1_000;
            r.TripsJammed = 100;
            Assert.That(new TrafficJamCheck().Evaluate(r, out Advice a), Is.True);
            Assert.That(a.Where.HasValue, Is.True, "the advice points at the worst junction");

            AdvisorGather.Gridlocks(r, new GridlockLog());
            Assert.That(r.WorstJam.HasValue, Is.False);
        }

        static byte[] Saved(AdvisorBoard board)
        {
            using var stream = new System.IO.MemoryStream();
            using (var w = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                board.Write(w);
            }

            return stream.ToArray();
        }

        static AdvisorBoard Loaded(byte[] bytes, FakeCheck check)
        {
            var board = new AdvisorBoard();
            board.Checks.Add(check);
            board.Read(new System.IO.BinaryReader(new System.IO.MemoryStream(bytes)));
            return board;
        }

        /// <summary>#447: a loaded game posts nothing it posted before (until worse or cooled down), and the same day runs no checks again.</summary>
        [Test]
        public void ALoadedBoardDoesNotRepeatItself()
        {
            (AdvisorBoard board, FakeCheck check) = Board();
            check.Severity = 2;
            Assert.That(RunAt(board, Start), Has.Count.EqualTo(1));

            byte[] saved = Saved(board);
            AdvisorBoard loaded = Loaded(saved, check);
            Assert.That(loaded.IsDue(Tick(Start) + 10), Is.False, "the look it was saved on has run");
            Assert.That(RunAt(loaded, Start + Day), Is.Empty, "the same advice, within its cool-down");
            Assert.That(loaded.Remembered(check.Id), Is.EqualTo(2));

            // Without the memory (as before #447) it would have said it again.
            var fresh = new AdvisorBoard();
            fresh.Checks.Add(check);
            Assert.That(RunAt(fresh, Start + Day), Has.Count.EqualTo(1));

            // Worse is still news after a load, and so is the end of the cool-down.
            check.Severity = 3;
            Assert.That(RunAt(Loaded(saved, check), Start + Day), Has.Count.EqualTo(1));
            check.Severity = 2;
            Assert.That(RunAt(Loaded(saved, check), Start + 11 * Day), Has.Count.EqualTo(1));
        }

        [Test]
        public void TheSameMemorySavesTheSameBytes()
        {
            var a = new AdvisorBoard();
            var b = new AdvisorBoard();
            var one = new FakeCheck { Severity = 1 };
            a.Checks.Add(one);
            b.Checks.Add(one);
            RunAt(a, Start);
            RunAt(b, Start);
            CollectionAssert.AreEqual(Saved(a), Saved(b));
            CollectionAssert.AreEqual(Saved(a), Saved(Loaded(Saved(a), one)));
        }

        [Test]
        public void AHostileMemoryIsRefused()
        {
            using var stream = new System.IO.MemoryStream();
            using (var w = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                w.Write(0L);
                w.Write(int.MaxValue);
            }

            Assert.Throws<System.IO.InvalidDataException>(() => new AdvisorBoard().Read(new System.IO.BinaryReader(new System.IO.MemoryStream(stream.ToArray()))));
        }

        [Test]
        public void AMemoryFromBeforePlayTimeDoesNotRepeatItself()
        {
            using var stream = new System.IO.MemoryStream();
            using (var w = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                w.Write(GameCalendar.DayNumber(Start)); // layout 2: the day and month it last ran
                w.Write(GameCalendar.MonthNumber(Start));
                w.Write(1);
                w.Write("test.fake");
                w.Write(2);
                w.Write(Start);
            }

            stream.Position = 0;
            (AdvisorBoard board, FakeCheck check) = Board();
            board.Read(new System.IO.BinaryReader(stream), 2);
            check.Severity = 2;
            Assert.That(RunAt(board, Start + 5 * Day), Is.Empty, "the cool-down counts from the first look after the load");
            Assert.That(RunAt(board, Start + 5 * Day + 10 * Day), Has.Count.EqualTo(1));
        }

        [Test]
        public void DeficitSpeaksBeforeTheFirstMonthClosesWhenTheCashIsShort()
        {
            var check = new BudgetDeficitCheck();
            var r = new AdvisorReadings { HasBudget = true, BalanceCents = 100_000_00, CommittedMonthlyCents = 10_000_00 };
            Assert.That(check.Evaluate(r, out _), Is.False, "ten months of cash");
            r.CommittedMonthlyCents = 20_000_00;
            Assert.That(check.Evaluate(r, out Advice a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(1));
            r.CommittedMonthlyCents = 60_000_00;
            Assert.That(check.Evaluate(r, out a), Is.True);
            Assert.That(a.Severity, Is.EqualTo(2));
            r.CommittedMonthlyCents = 0;
            Assert.That(check.Evaluate(r, out _), Is.False);

            var budget = new MunicipalBudget(new FixedFiscalRules(), Start);
            budget.SetRecurring("test:upkeep", "Upkeep", 5_000_00);
            var gathered = new AdvisorReadings();
            AdvisorGather.Budget(gathered, budget);
            Assert.That(gathered.CommittedMonthlyCents, Is.EqualTo(5_000_00));
        }

        [Test]
        public void TheTrafficWindowIsTenMinutesOfPlay()
        {
            var window = new AdvisorTrafficWindow();
            var r = new AdvisorReadings();
            window.Observe(r, 0, 100, 10);
            window.Observe(r, AdvisorBoard.Minutes(8), 600, 60);
            Assert.That(r.TripsEnded, Is.Zero, "no full window yet");
            window.Observe(r, AdvisorBoard.Minutes(10), 1_100, 90);
            Assert.That((r.TripsEnded, r.TripsJammed, r.TrafficMinutes), Is.EqualTo((1_000, 80, 10)));
            window.Observe(r, AdvisorBoard.Minutes(12), 1_200, 90);
            Assert.That(r.TripsEnded, Is.EqualTo(1_000), "held until the next window is full");

            using var stream = new System.IO.MemoryStream();
            window.Write(new System.IO.BinaryWriter(stream));
            stream.Position = 0;
            var loaded = new AdvisorTrafficWindow();
            loaded.Read(new System.IO.BinaryReader(stream));
            var again = new AdvisorReadings();
            loaded.Observe(again, AdvisorBoard.Minutes(20), 2_100, 190);
            Assert.That((again.TripsEnded, again.TripsJammed), Is.EqualTo((1_000, 100)));
        }
    }
}
