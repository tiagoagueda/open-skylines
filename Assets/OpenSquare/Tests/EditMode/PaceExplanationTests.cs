using NUnit.Framework;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Notifications;

namespace OpenSquare.Tests
{
    /// <summary>
    /// The pace in play terms (issues #634 and #713), and the Unity-free rules
    /// of the fast speeds (#635): the frame's tick budget and the run until a
    /// notification.
    /// </summary>
    public class PaceExplanationTests
    {
        [Test]
        public void ANewGameStartsAtAMonthAnHourAndABareClockAtADay()
        {
            Assert.That(GameCalendar.DefaultPace, Is.EqualTo(CalendarPace.MonthPerHour));
            Assert.That(GameCalendar.ClockPace, Is.EqualTo(CalendarPace.DayPerHour));
        }

        [Test]
        public void ThePaceButtonGoesRoundTheThreePaces()
        {
            Assert.That(GameCalendar.NextPace(CalendarPace.DayPerHour), Is.EqualTo(CalendarPace.WeekPerHour));
            Assert.That(GameCalendar.NextPace(CalendarPace.WeekPerHour), Is.EqualTo(CalendarPace.MonthPerHour));
            Assert.That(GameCalendar.NextPace(CalendarPace.MonthPerHour), Is.EqualTo(CalendarPace.DayPerHour));
        }

        [Test]
        public void PlayTimeFollowsThePaceAndTheSpeed()
        {
            Assert.That(PaceExplanation.RealSeconds(1, CalendarPace.DayPerHour), Is.EqualTo(3600.0));
            Assert.That(PaceExplanation.RealSeconds(30, CalendarPace.MonthPerHour), Is.EqualTo(3600.0));
            Assert.That(PaceExplanation.RealSeconds(7, CalendarPace.WeekPerHour, 16), Is.EqualTo(225.0));
        }

        [TestCase(0.2, "1 second")]
        [TestCase(45, "45 seconds")]
        [TestCase(120, "2 minutes")]
        [TestCase(1252, "21 minutes")]
        [TestCase(3600, "60 minutes")]
        [TestCase(7200, "2 hours")]
        [TestCase(20040, "5.6 hours")]
        [TestCase(108000, "30 hours")]
        public void ALengthOfPlayIsRoundedAsAPersonSaysIt(double seconds, string said)
        {
            Assert.That(PaceExplanation.Duration(seconds), Is.EqualTo(said));
        }

        [Test]
        public void TheExplanationSaysWhatADayAndAHouseTakeAndWhatTripsDo()
        {
            // A house of 167 days, as the default ruleset's realistic times give.
            string month = PaceExplanation.Full(CalendarPace.MonthPerHour, 167, 16);
            Assert.That(month, Does.Contain("a day on the calendar takes 2 minutes"));
            Assert.That(month, Does.Contain("30 days take 60 minutes"));
            Assert.That(month, Does.Contain("5.6 hours of play, or 21 minutes at 16× speed"));
            Assert.That(month, Does.Contain("one trip in 30"));

            string day = PaceExplanation.Full(CalendarPace.DayPerHour, 167, 16);
            Assert.That(day, Does.Contain("a day on the calendar takes 60 minutes"));
            Assert.That(day, Does.Contain("167 hours of play"));
            Assert.That(day, Does.Contain("every trip people plan is made"));
        }

        [Test]
        public void AFrameAlwaysRunsAFewTicksAndStopsOnceItsTimeIsUsed()
        {
            double over = FrameTickBudget.Seconds * 2;
            Assert.That(FrameTickBudget.MayRunAnother(0, over), Is.True);
            Assert.That(FrameTickBudget.MayRunAnother(FrameTickBudget.GuaranteedTicks - 1, over), Is.True);
            Assert.That(FrameTickBudget.MayRunAnother(FrameTickBudget.GuaranteedTicks, over), Is.False);
            Assert.That(FrameTickBudget.MayRunAnother(60, FrameTickBudget.Seconds / 2), Is.True, "cheap ticks run as the speed asks");
        }

        [Test]
        public void TheSpeedReachedIsMeasuredAndShownOnlyWhenClearlyBehind()
        {
            // #828: 16× asks 480 ticks a second; a heavy city here runs 10 a frame at 30 frames a second.
            var meter = new SpeedMeter();
            Assert.That(meter.Multiplier, Is.Null, "nothing seen yet");
            for (int i = 0; i < 300; i++) meter.Frame(10, 1.0 / 30);
            Assert.That(meter.Multiplier, Is.EqualTo(10.0).Within(0.01));
            Assert.That(SpeedMeter.Behind(meter.Multiplier, 16), Is.EqualTo(10));

            // The window follows what happens now: the city keeps up again.
            for (int i = 0; i < 300; i++) meter.Frame(16, 1.0 / 30);
            Assert.That(meter.Multiplier, Is.EqualTo(16.0).Within(0.1));
            Assert.That(SpeedMeter.Behind(meter.Multiplier, 16), Is.Null);

            meter.Reset();
            Assert.That(meter.Multiplier, Is.Null);
            meter.Frame(5, 0);
            meter.Frame(5, double.NaN);
            Assert.That(meter.Multiplier, Is.Null, "a frame with no time counts for nothing");

            Assert.That(SpeedMeter.Behind(15, 16), Is.Null, "within a tenth is keeping up");
            Assert.That(SpeedMeter.Behind(0.2, 8), Is.EqualTo(1), "never below 1×");
            Assert.That(SpeedMeter.Behind(0.5, 1), Is.Null, "1× is not a fast speed");
            Assert.That(SpeedMeter.Behind(null, 16), Is.Null);
        }

        [Test]
        public void ARunEndsOnceAtItsImportanceAndNotForWhatIsMuted()
        {
            var run = new RunUntilWatch();
            Assert.That(run.Offer(Importance.Critical), Is.False, "nothing is running");
            run.Arm(Importance.Warning);
            Assert.That(run.Offer(Importance.Notable), Is.False);
            Assert.That(run.Offer(Importance.Warning, wanted: false), Is.False);
            Assert.That(run.Armed, Is.True);
            Assert.That(run.Offer(Importance.Critical), Is.True);
            Assert.That(run.Armed, Is.False);
            Assert.That(run.Offer(Importance.Critical), Is.False);
        }
    }
}
