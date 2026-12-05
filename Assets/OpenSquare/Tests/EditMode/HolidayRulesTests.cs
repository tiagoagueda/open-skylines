using System.Collections.Generic;
using NUnit.Framework;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Economy;
using OpenSquare.Core.People;
using OpenSquare.Core.Utilities;

namespace OpenSquare.Tests
{
    /// <summary>Substitute days, regional and lunar holidays, and holidays as Sundays (issue #829).</summary>
    public class HolidayRulesTests
    {
        static int Day(int year, int month, int day) => (int)GameCalendar.DaysFromCivil(year, month, day);

        [TearDown]
        public void ResetCalendar() => PublicHolidayCalendar.Current = null;

        // ---- substitute days -----------------------------------------------------

        [Test]
        public void ANextMondayHolidayMovesFromTheWeekend()
        {
            PublicHoliday christmas = PublicHoliday.OnDate("Christmas Day", 12, 25).WithSubstitute(SubstituteRule.NextMonday);
            Assert.That(christmas.FallsOn(Day(2027, 12, 25)), Is.True, "it stays on its own day");
            Assert.That(christmas.FallsOn(Day(2027, 12, 27)), Is.True, "Saturday's goes to Monday");
            Assert.That(christmas.FallsOn(Day(2027, 12, 24)), Is.False);
            Assert.That(christmas.FallsOn(Day(2027, 12, 28)), Is.False);

            PublicHoliday newYear = PublicHoliday.OnDate("New Year's Day", 1, 1).WithSubstitute(SubstituteRule.NextMonday);
            Assert.That(newYear.FallsOn(Day(2023, 1, 2)), Is.True, "Sunday's goes to Monday");
            Assert.That(newYear.FallsOn(Day(2026, 1, 5)), Is.False, "a Thursday one stays");
        }

        [Test]
        public void ANearestWeekdayHolidayMovesToFridayOrMonday()
        {
            PublicHoliday july = PublicHoliday.OnDate("Independence Day", 7, 4).WithSubstitute(SubstituteRule.NearestWeekday);
            Assert.That(july.FallsOn(Day(2026, 7, 3)), Is.True, "Saturday's goes to the Friday before");
            Assert.That(july.FallsOn(Day(2026, 7, 6)), Is.False);
            Assert.That(july.FallsOn(Day(2027, 7, 5)), Is.True, "Sunday's goes to the Monday after");
            Assert.That(july.FallsOn(Day(2027, 7, 2)), Is.False);
            Assert.That(july.FallsOn(Day(2028, 7, 4)), Is.True);
            Assert.That(july.FallsOn(Day(2028, 7, 3)), Is.False, "a Tuesday one stays");
        }

        [Test]
        public void ADayWithoutASubstituteRuleStaysPut()
        {
            PublicHoliday christmas = PublicHoliday.OnDate("Christmas Day", 12, 25);
            Assert.That(christmas.Substitute, Is.EqualTo(SubstituteRule.None));
            Assert.That(christmas.FallsOn(Day(2027, 12, 27)), Is.False);
        }

        // ---- regions and municipalities ------------------------------------------

        [Test]
        public void ARegionalHolidayCountsOnlyInItsRegion()
        {
            PublicHoliday[] days =
            {
                PublicHoliday.OnDate("Labour Day", 5, 1),
                PublicHoliday.OnDate("Saint Anthony's Day", 6, 13).InRegion("Lisbon"),
            };
            var elsewhere = new PublicHolidayCalendar(days);
            var lisbon = new PublicHolidayCalendar(days, new[] { "Lisbon" });
            var porto = new PublicHolidayCalendar(days, new[] { "Porto" });
            Assert.That(elsewhere.IsHoliday(Day(2026, 6, 13)), Is.False);
            Assert.That(porto.IsHoliday(Day(2026, 6, 13)), Is.False);
            Assert.That(lisbon.IsHoliday(Day(2026, 6, 13)), Is.True);
            Assert.That(lisbon.On(Day(2026, 6, 13)).Name, Is.EqualTo("Saint Anthony's Day"));
            Assert.That(elsewhere.IsHoliday(Day(2026, 5, 1)), Is.True, "a national one counts everywhere");
            Assert.That(lisbon.Regions, Is.EqualTo(new[] { "Lisbon" }));
        }

        // ---- the Islamic calendar -------------------------------------------------

        [Test]
        public void TheTabularIslamicCalendarConvertsKnownDates()
        {
            LunarCalendars.IslamicFromDays(Day(2024, 4, 10), out long year, out int month, out int day);
            Assert.That((year, month, day), Is.EqualTo((1445L, 10, 1)), "Eid al-Fitr 2024");
            LunarCalendars.IslamicFromDays(Day(2024, 7, 7), out year, out month, out day);
            Assert.That((year, month), Is.EqualTo((1445L, 12)));
            LunarCalendars.IslamicFromDays(Day(1970, 1, 1), out year, out month, out day);
            Assert.That((year, month, day), Is.EqualTo((1389L, 10, 22)));
            // Every day of a year and more falls in a month of 1 to 30 days, and they run forward.
            long previous = 0;
            for (int d = Day(2000, 1, 1); d < Day(2000, 1, 1) + 400; d++)
            {
                LunarCalendars.IslamicFromDays(d, out long y, out int m, out int dom);
                Assert.That(m, Is.InRange(1, 12));
                Assert.That(dom, Is.InRange(1, 30));
                long ordinal = y * 400 + m * 31 + dom;
                Assert.That(ordinal, Is.GreaterThan(previous), "days run forward");
                previous = ordinal;
            }
        }

        [Test]
        public void AnIslamicHolidayMovesEarlierThroughTheGregorianYear()
        {
            PublicHoliday eid = PublicHoliday.OnIslamicDate("Eid al-Fitr", 10, 1);
            Assert.That(eid.FallsOn(Day(2024, 4, 10)), Is.True);
            Assert.That(eid.FallsOn(Day(2025, 3, 31)), Is.True, "about eleven days earlier the next year");
            Assert.That(eid.FallsOn(Day(2026, 3, 20)), Is.True);
            Assert.That(eid.FallsOn(Day(2024, 4, 11)), Is.False);

            int total = 0;
            for (int d = Day(1990, 1, 1); d < Day(2020, 1, 1); d++)
            {
                if (eid.FallsOn(d)) total++;
            }

            Assert.That(total, Is.InRange(30, 32), "once a lunar year of 354 days, 30 Gregorian years hold about 31");
            Assert.Throws<System.ArgumentOutOfRangeException>(() => PublicHoliday.OnIslamicDate("Bad", 13, 1));
        }

        // ---- the Chinese New Year ------------------------------------------------

        [TestCase(1900, 1, 31)]
        [TestCase(1984, 2, 2)]
        [TestCase(2000, 2, 5)]
        [TestCase(2012, 1, 23)]
        [TestCase(2019, 2, 5)]
        [TestCase(2020, 1, 25)]
        [TestCase(2023, 1, 22)]
        [TestCase(2024, 2, 10)]
        [TestCase(2025, 1, 29)]
        [TestCase(2026, 2, 17)]
        [TestCase(2033, 1, 31)]
        [TestCase(2100, 2, 9)]
        public void TheChineseNewYearIsOnItsKnownDates(int year, int month, int day)
        {
            Assert.That(LunarCalendars.ChineseNewYear(year), Is.EqualTo(Day(year, month, day)));
        }

        [Test]
        public void TheChineseNewYearTableIsSane()
        {
            Assert.That(LunarCalendars.ChineseNewYear(1899), Is.EqualTo(-1));
            Assert.That(LunarCalendars.ChineseNewYear(2101), Is.EqualTo(-1));
            int previous = LunarCalendars.ChineseNewYear(LunarCalendars.FirstChineseYear);
            for (int year = LunarCalendars.FirstChineseYear + 1; year <= LunarCalendars.LastChineseYear; year++)
            {
                int day = LunarCalendars.ChineseNewYear(year);
                Assert.That(day, Is.InRange(Day(year, 1, 21), Day(year, 2, 20)), "always between 21 January and 20 February");
                int gap = day - previous;
                Assert.That((gap >= 353 && gap <= 355) || (gap >= 383 && gap <= 385), Is.True, "twelve or thirteen lunar months from the year before, not " + gap + " days (" + year + ")");
                previous = day;
            }
        }

        [Test]
        public void AHolidayCanFollowTheChineseNewYear()
        {
            PublicHoliday newYear = PublicHoliday.FromChineseNewYear("Chinese New Year");
            PublicHoliday lantern = PublicHoliday.FromChineseNewYear("Lantern Festival", 14);
            Assert.That(newYear.FallsOn(Day(2024, 2, 10)), Is.True);
            Assert.That(newYear.FallsOn(Day(2024, 2, 11)), Is.False);
            Assert.That(lantern.FallsOn(Day(2024, 2, 24)), Is.True);
            Assert.That(lantern.FallsOn(Day(2024, 2, 10)), Is.False);
            Assert.That(newYear.FallsOn(Day(2150, 2, 1)), Is.False, "outside the table there is none");
        }

        // ---- holidays act as Sundays ---------------------------------------------

        [Test]
        public void AHolidayHasASundaysOpeningHours()
        {
            var office = new OpeningHours(8 * 60, 19 * 60, OpeningHours.Weekdays);
            long wednesdayNoon = GameCalendar.ToMilliseconds(2026, 6, 10, 12);
            Assert.That(office.IsOpenAt(wednesdayNoon), Is.True);

            PublicHolidayCalendar.Current = new PublicHolidayCalendar(new[] { PublicHoliday.OnDate("Portugal Day", 6, 10) });
            Assert.That(office.IsOpenAt(wednesdayNoon), Is.False, "closed on the holiday");
            Assert.That(office.IsOpenAt(GameCalendar.ToMilliseconds(2026, 6, 11, 12)), Is.True);

            var shop = new OpeningHours(10 * 60, 23 * 60, OpeningHours.MondayToSaturday);
            Assert.That(shop.IsOpenAt(wednesdayNoon), Is.False, "a Monday-to-Saturday shop is shut on a holiday");
        }

        [Test]
        public void AHolidayOpensASundaysShop()
        {
            var sundayShop = new OpeningHours(10 * 60, 18 * 60, (byte)(1 << 6));
            long wednesdayNoon = GameCalendar.ToMilliseconds(2026, 6, 10, 12);
            Assert.That(sundayShop.IsOpenAt(wednesdayNoon), Is.False);
            PublicHolidayCalendar.Current = new PublicHolidayCalendar(new[] { PublicHoliday.OnDate("Portugal Day", 6, 10) });
            Assert.That(sundayShop.IsOpenAt(wednesdayNoon), Is.True);
        }

        [Test]
        public void AHolidayHasTheWeekendsPowerAndWaterShape()
        {
            long wednesday = GameCalendar.ToMilliseconds(2026, 6, 10, 8);
            Assert.That(DemandModel.IsRestDay(wednesday), Is.False);
            PublicHolidayCalendar.Current = new PublicHolidayCalendar(new[] { PublicHoliday.OnDate("Portugal Day", 6, 10) });
            Assert.That(DemandModel.IsRestDay(wednesday), Is.True);
            Assert.That(DemandModel.IsRestDay(GameCalendar.ToMilliseconds(2026, 6, 13, 8)), Is.True, "Saturday");
            Assert.That(DemandModel.IsRestDay(GameCalendar.ToMilliseconds(2026, 6, 11, 8)), Is.False);
        }

        // ---- yearly line costs -----------------------------------------------------

        [Test]
        public void TheDaysOfAYearFollowTheHolidays()
        {
            int[] plain = new PublicHolidayCalendar(new PublicHoliday[0]).ServiceDaysPerYear();
            Assert.That(plain[0] + plain[1] + plain[2], Is.InRange(364, 366));
            Assert.That(plain[0], Is.EqualTo(261));
            Assert.That(plain[1], Is.EqualTo(52));

            var many = new List<PublicHoliday>();
            for (int month = 1; month <= 10; month++) many.Add(PublicHoliday.OnDate("Day " + month, month, 15));
            int[] holidays = new PublicHolidayCalendar(many).ServiceDaysPerYear();
            Assert.That(holidays[0] + holidays[1] + holidays[2], Is.InRange(364, 366));
            Assert.That(holidays[0], Is.InRange(plain[0] - 8, plain[0] - 6), "ten holidays, five sevenths of them on weekdays");
            Assert.That(holidays[2], Is.GreaterThan(plain[2]));
        }
    }
}
