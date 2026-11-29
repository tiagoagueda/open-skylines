using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>Public holidays per ruleset (issue #760).</summary>
    public class PublicHolidayTests
    {
        static int Day(int year, int month, int day) => (int)GameCalendar.DayNumber(GameCalendar.ToMilliseconds(year, month, day, 12));

        [Test]
        public void TheDefaultIsNewYearsDayOnly()
        {
            PublicHolidayCalendar d = PublicHolidayCalendar.Default;
            int count = 0;
            for (int day = Day(2026, 1, 1); day <= Day(2026, 12, 31); day++)
            {
                if (d.IsHoliday(day)) count++;
            }

            Assert.That(count, Is.EqualTo(1));
            Assert.That(d.IsHoliday(Day(2027, 1, 1)), Is.True);
        }

        [Test]
        public void DatesAndEasterDaysFollowTheYear()
        {
            PublicHoliday goodFriday = PublicHoliday.FromEaster("Good Friday", -2);
            Assert.That(goodFriday.FallsOn(Day(2026, 4, 3)), Is.True, "Easter 2026 is 5 April");
            Assert.That(goodFriday.FallsOn(Day(2027, 3, 26)), Is.True, "Easter 2027 is 28 March");
            Assert.That(goodFriday.FallsOn(Day(2027, 4, 3)), Is.False);
            PublicHoliday date = PublicHoliday.OnDate("Day", 4, 25);
            Assert.That(date.FallsOn(Day(2026, 4, 25)) && date.FallsOn(Day(2031, 4, 25)), Is.True);
            Assert.That(date.FallsOn(Day(2026, 4, 24)), Is.False);
        }

        [Test]
        public void AWeekdayOfAMonthIsTheNthOrTheLast()
        {
            // May 2026 has Mondays on the 4th, 11th, 18th and 25th; August 2026 five, the last on the 31st.
            PublicHoliday second = PublicHoliday.OnWeekday("Second", 5, 0, 2);
            Assert.That(second.FallsOn(Day(2026, 5, 11)), Is.True);
            Assert.That(second.FallsOn(Day(2026, 5, 4)) || second.FallsOn(Day(2026, 5, 18)), Is.False);
            PublicHoliday last = PublicHoliday.OnWeekday("Last", 8, 0, -1);
            Assert.That(last.FallsOn(Day(2026, 8, 31)), Is.True);
            Assert.That(last.FallsOn(Day(2026, 8, 24)), Is.False);
            Assert.That(() => PublicHoliday.OnWeekday("Bad", 5, 0, 5), Throws.InstanceOf<System.ArgumentOutOfRangeException>());
            Assert.That(() => PublicHoliday.OnDate("Bad", 2, 30), Throws.InstanceOf<System.ArgumentOutOfRangeException>());
        }

        [Test]
        public void ADayKnowsItsHolidayEveAndFestival()
        {
            var calendar = new PublicHolidayCalendar(new[]
            {
                PublicHoliday.OnDate("Quiet", 6, 10), PublicHoliday.OnDate("Party", 6, 10, festival: true),
            });
            Assert.That(calendar.On(Day(2026, 6, 10)).Name, Is.EqualTo("Party"), "a festival comes first");
            HolidayDay eve = calendar.At(Day(2026, 6, 9));
            Assert.That((eve.IsHoliday, eve.Eve, eve.Festival), Is.EqualTo((false, (byte)1, (byte)0)));
            HolidayDay day = calendar.At(Day(2026, 6, 10));
            Assert.That((day.IsHoliday, day.Eve, day.Festival), Is.EqualTo((true, (byte)0, (byte)1)));
            Assert.That(default(HolidayDay).IsHoliday, Is.False);
        }

        [Test]
        public void TheNightBeforeAHolidayIsAFridayNightAndAFestivalsASaturday()
        {
            var eve = new HolidayDay { Eve = 1 };
            Assert.That(eve.NightDayOfWeek(1), Is.EqualTo(4), "a Tuesday before a holiday");
            Assert.That(eve.NightDayOfWeek(5), Is.EqualTo(5), "Saturday stays Saturday");
            Assert.That(new HolidayDay { Holiday = 1, Festival = 1 }.NightDayOfWeek(2), Is.EqualTo(5));
            Assert.That(default(HolidayDay).NightDayOfWeek(2), Is.EqualTo(2));
        }

        [Test]
        public void PublicTransportRunsASundayTimetable()
        {
            int wednesday = Day(2026, 6, 10);
            Assert.That(Timetable.DayOf(wednesday), Is.EqualTo(ServiceDay.Weekday));
            var calendar = new PublicHolidayCalendar(new[] { PublicHoliday.OnDate("Portugal Day", 6, 10) });
            Assert.That(Timetable.DayOf(wednesday, calendar.IsHoliday(wednesday)), Is.EqualTo(ServiceDay.Sunday));
        }
    }
}
