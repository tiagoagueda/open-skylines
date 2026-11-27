using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>The arithmetic of the before and after comparison (<see cref="BeforeAfter"/>, <see cref="ReplayScript{T}"/>).</summary>
    public class BeforeAfterTests
    {
        static CityTotals Totals(long arrived, double tripSeconds, long failed = 0, long moving = 0, long balance = 0, long residents = 0) =>
            new CityTotals
            {
                Arrived = arrived, TripSeconds = tripSeconds, Failed = failed, Moving = moving, BalanceCents = balance,
                Residents = residents, TripsAdded = arrived + failed + moving,
            };

        [Test]
        public void MeasuresAreTheSpanBetweenTwoReadings()
        {
            DayMeasures m = BeforeAfter.Measure(Totals(100, 6_000, failed: 3, balance: 50_000), Totals(160, 12_000, failed: 5, moving: 7, balance: 20_000, residents: 900));

            Assert.That(m.Values[BeforeAfter.TripsArrived.Id], Is.EqualTo(60));
            Assert.That(m.Values[BeforeAfter.TripTime.Id], Is.EqualTo(100).Within(1e-9), "6,000 s over 60 trips");
            Assert.That(m.Values[BeforeAfter.TripsFailed.Id], Is.EqualTo(2));
            Assert.That(m.Values[BeforeAfter.StillMoving.Id], Is.EqualTo(7), "a level at the end, not a difference");
            Assert.That(m.Values[BeforeAfter.Balance.Id], Is.EqualTo(-30_000));
            Assert.That(m.Values[BeforeAfter.Residents.Id], Is.EqualTo(900));
        }

        [Test]
        public void NoTripTimeWithoutArrivals()
        {
            DayMeasures m = BeforeAfter.Measure(Totals(10, 500), Totals(10, 500));
            Assert.That(m.TryGet(BeforeAfter.TripTime.Id, out _), Is.False);
        }

        [Test]
        public void ComparisonJudgesEachMeasureByItsDirection()
        {
            DayMeasures before = BeforeAfter.Measure(Totals(0, 0), Totals(100, 60_000, failed: 10, moving: 5, residents: 1000));
            DayMeasures after = BeforeAfter.Measure(Totals(0, 0), Totals(120, 60_000, failed: 10, moving: 9, residents: 1000));

            List<ComparisonRow> rows = BeforeAfter.Compare(before, after);
            ComparisonRow Row(MeasureDef d) => rows.Single(r => r.Measure == d);

            Assert.That(Row(BeforeAfter.TripsArrived).Verdict, Is.EqualTo(Verdict.Better));
            Assert.That(Row(BeforeAfter.TripTime).Verdict, Is.EqualTo(Verdict.Better), "600 s down to 500 s");
            Assert.That(Row(BeforeAfter.TripTime).Percent, Is.EqualTo(-100.0 / 6).Within(1e-9));
            Assert.That(Row(BeforeAfter.TripsFailed).Verdict, Is.EqualTo(Verdict.Same));
            Assert.That(Row(BeforeAfter.StillMoving).Verdict, Is.EqualTo(Verdict.Worse));
            Assert.That(Row(BeforeAfter.TripsStarted).Verdict, Is.EqualTo(Verdict.Changed), "no better direction");
            Assert.That(Row(BeforeAfter.Balance).Percent, Is.Null, "nothing to divide by");
            Assert.That(rows.Select(r => System.Array.IndexOf(BeforeAfter.Measures, r.Measure)).ToArray(), Is.Ordered);
        }

        [Test]
        public void ARowNeedsBothSides()
        {
            DayMeasures before = BeforeAfter.Measure(Totals(5, 50), Totals(5, 50));
            DayMeasures after = BeforeAfter.Measure(Totals(5, 50), Totals(6, 150));
            Assert.That(BeforeAfter.Compare(before, after).Select(r => r.Measure), Has.No.Member(BeforeAfter.TripTime));
        }

        [Test]
        public void ADayOfTicksAtEachPace()
        {
            foreach (CalendarPace pace in System.Enum.GetValues(typeof(CalendarPace)).Cast<CalendarPace>())
            {
                int msPerTick = GameCalendar.MsPerTick(pace);
                long ticks = BeforeAfter.TicksPerDay(msPerTick);
                Assert.That(ticks * msPerTick, Is.GreaterThanOrEqualTo(GameCalendar.MsPerDay), pace.ToString());
                Assert.That((ticks - 1) * msPerTick, Is.LessThan(GameCalendar.MsPerDay), pace.ToString());
            }
        }

        [Test]
        public void ScriptHandsOutActionsOnTheirTickInOrder()
        {
            var script = new ReplayScript<string>();
            script.Add(3, "before the snapshot");
            script.Add(10, "a");
            script.Add(10, "b");
            script.Add(12, "c");

            Assert.That(script.SkipBefore(10), Is.EqualTo(1));
            var due = new List<string>();
            Assert.That(script.TakeDue(9, due), Is.EqualTo(0));
            Assert.That(script.TakeDue(10, due), Is.EqualTo(2));
            Assert.That(due, Is.EqualTo(new[] { "a", "b" }));
            script.TakeDue(20, due);
            Assert.That(due, Is.EqualTo(new[] { "a", "b", "c" }));

            script.Rewind();
            due.Clear();
            script.TakeDue(10, due);
            Assert.That(due, Is.EqualTo(new[] { "before the snapshot", "a", "b" }));
        }

        [Test]
        public void ScriptRefusesActionsOutOfOrder()
        {
            var script = new ReplayScript<int>();
            script.Add(5, 1);
            Assert.Throws<System.ArgumentException>(() => script.Add(4, 2));
        }
    }
}
