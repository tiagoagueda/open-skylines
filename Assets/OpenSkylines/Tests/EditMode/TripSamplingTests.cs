using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// How sampled trips scale back up into statistics at each pace
    /// (docs/PEOPLE.md, "Sampling and statistics"). Unity-free.
    /// </summary>
    public class TripSamplingTests
    {
        [Test]
        public void EachPaceSamplesOneTripInItsDaysPerHour()
        {
            Assert.That(TripSampling.SampleEvery(CalendarPace.DayPerHour), Is.EqualTo(1));
            Assert.That(TripSampling.SampleEvery(CalendarPace.WeekPerHour), Is.EqualTo(7));
            Assert.That(TripSampling.SampleEvery(CalendarPace.MonthPerHour), Is.EqualTo(30));
        }

        [Test]
        public void AnOutcomeWithoutAWeightCountsAsTheDaysRate()
        {
            Assert.That(TripSampling.WeightOf(7, 30), Is.EqualTo(7), "its own weight first");
            Assert.That(TripSampling.WeightOf(0, 30), Is.EqualTo(30), "older saves: the day's rate");
            Assert.That(TripSampling.WeightOf(0, 0), Is.EqualTo(1), "never less than one trip");
        }

        /// <summary>The part of a trip split off to go another way (#541) is told apart from its trip, and from riders from beyond the map.</summary>
        [Test]
        public void APartSplitOffATripIsToldApart()
        {
            ulong trip = ((ulong)740_123 << 32) | 57;
            Assert.That(TripSampling.IsSplitOff(trip), Is.False);
            ulong rest = TripSampling.SplitOff(trip);
            Assert.That(rest, Is.Not.EqualTo(trip));
            Assert.That(TripSampling.IsSplitOff(rest), Is.True);
            Assert.That(TripSampling.SplitOff(rest), Is.EqualTo(rest), "split again, the same tag");
            Assert.That(rest & ~TripSampling.SplitBit, Is.EqualTo(trip));
            Assert.That(TripSampling.SplitBit & OutsideLinks.RiderTag, Is.Zero, "not a rider from beyond the map");
        }

        [Test]
        public void WeightedCountersGiveTheSameAverageAtEveryPace()
        {
            // The same day of trips: 30 trips of 600 s and 30 of 1 200 s.
            int dayTrips = 0, monthTrips = 0;
            long daySeconds = 0, monthSeconds = 0;
            for (int i = 0; i < 30; i++)
            {
                TripSampling.Count(ref dayTrips, ref daySeconds, 600, 1);
                TripSampling.Count(ref dayTrips, ref daySeconds, 1_200, 1);
            }

            // At a month an hour, one of each is driven and stands for 30.
            TripSampling.Count(ref monthTrips, ref monthSeconds, 600, 30);
            TripSampling.Count(ref monthTrips, ref monthSeconds, 1_200, 30);

            Assert.That(monthTrips, Is.EqualTo(dayTrips), "trips per day");
            Assert.That(monthSeconds, Is.EqualTo(daySeconds), "time spent travelling");
            Assert.That(TripSampling.AverageSeconds(monthTrips, monthSeconds), Is.EqualTo(900));
            Assert.That(TripSampling.AverageSeconds(0, 0), Is.EqualTo(0));
        }

        [Test]
        public void ARiderStandsForTheSameRealTripsPerCalendarDayAtEveryPace()
        {
            // Calendar ms per tick: a day, a week and a month per hour.
            long day = 800, week = 5_600, month = 24_000;
            Assert.That(TransitSampling.RealTripsPerRider(day, TripSampling.SampleEvery(CalendarPace.DayPerHour)), Is.EqualTo(24));
            Assert.That(TransitSampling.RealTripsPerRider(week, TripSampling.SampleEvery(CalendarPace.WeekPerHour)), Is.EqualTo(168));
            Assert.That(TransitSampling.RealTripsPerRider(month, TripSampling.SampleEvery(CalendarPace.MonthPerHour)), Is.EqualTo(720));

            // Requests per rider stay 24, so loads on each vehicle do not change with pace.
            Assert.That(TransitSampling.Factor(week, 7), Is.EqualTo(24));
            Assert.That(TransitSampling.RealTripsPerRider(10, 0), Is.EqualTo(1), "a slow clock: every trip rides and counts once");
        }
    }
}
