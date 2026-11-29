using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Notifications;

namespace OpenSkylines.Tests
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
