using System.Collections.Generic;
using NUnit.Framework;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Economy;

namespace OpenSquare.Tests
{
    /// <summary>Firms' opening hours, night venues and the shifts that follow them (issue #272). Plain C#.</summary>
    public class OpeningHoursTests
    {
        // 1 January 2026 was a Thursday, so the 2nd is a Friday and the 5th a Monday.
        // Day 1 is a Thursday, 4 a Sunday: the second week of January 2026, clear of New Year's Day, which counts as a Sunday (#829).
        static long At(int day, int hour, int minute = 0) => GameCalendar.ToMilliseconds(2026, 1, day + 7, hour, minute);

        static OpeningHours Bar => new OpeningHours(21 * 60, 4 * 60, 0x38); // Thursday to Saturday nights

        [Test]
        public void KindsHaveUsualHours()
        {
            OpeningHours shop = OpeningHours.For(IndustryKind.Retail);
            Assert.That(shop.ToString(), Is.EqualTo("09:00-20:00 mon,tue,wed,thu,fri,sat"));
            Assert.That(shop.IsOpenAt(At(2, 10)), "Friday morning");
            Assert.That(shop.IsOpenAt(At(2, 20)), Is.False, "shut at closing time");
            Assert.That(shop.IsOpenAt(At(4, 12)), Is.False, "Sunday");
            Assert.That(OpeningHours.For(IndustryKind.Office).IsOpenAt(At(3, 11)), Is.False, "offices shut on Saturday");
            Assert.That(OpeningHours.For(IndustryKind.Service).IsOpenAt(At(4, 22)), "restaurants open on Sunday night");
            Assert.That(OpeningHours.For(IndustryKind.Retail).Nightlife, Is.False);
        }

        [Test]
        public void NightVenuesStayOpenPastMidnight()
        {
            OpeningHours bar = Bar;
            Assert.That(bar.PastMidnight && bar.Nightlife);
            Assert.That(bar.LengthMinutes, Is.EqualTo(7 * 60));
            Assert.That(bar.IsOpenAt(At(1, 23)), "Thursday night");
            Assert.That(bar.IsOpenAt(At(2, 2)), "still open early Friday from Thursday night");
            Assert.That(bar.IsOpenAt(At(2, 4)), Is.False, "closed at four");
            Assert.That(bar.IsOpenAt(At(2, 12)), Is.False, "closed by day");
            Assert.That(bar.IsOpenAt(At(4, 3)), "early Sunday, from Saturday night");
            Assert.That(bar.IsOpenAt(At(4, 22)), Is.False, "not on Sunday night");
            Assert.That(bar.IsOpenAt(At(5, 1)), Is.False, "so not early Monday either");
            Assert.That(OpeningHours.Always.IsOpenAt(At(4, 3)) && OpeningHours.Always.AlwaysOpen);
        }

        [Test]
        public void DaysAreRead()
        {
            Assert.That(OpeningHours.TryParseDays("daily", out byte d) && d == OpeningHours.EveryDay);
            Assert.That(OpeningHours.TryParseDays("Mon-Fri", out d) && d == OpeningHours.Weekdays);
            Assert.That(OpeningHours.TryParseDays("mon-sat", out d) && d == OpeningHours.MondayToSaturday);
            Assert.That(OpeningHours.TryParseDays("fri-sun", out d) && d == 0x70);
            Assert.That(OpeningHours.TryParseDays("sat-mon", out d) && d == 0x61, "ranges wrap round the week");
            Assert.That(OpeningHours.TryParseDays("mon-wed, sat", out d) && d == 0x27);
            Assert.That(OpeningHours.TryParseDays("weekends", out d) && d == 0x60);
            Assert.That(OpeningHours.TryParseDays("someday", out _), Is.False);
            Assert.That(OpeningHours.TryParseDays("", out _), Is.False);
            Assert.Throws<System.ArgumentException>(() => new OpeningHours(9 * 60, 9 * 60, OpeningHours.EveryDay));
        }

        [Test]
        public void FirmsVaryAFewMinutesAndAlwaysTheSame()
        {
            OpeningHours shop = OpeningHours.For(IndustryKind.Retail);
            var seen = new HashSet<int>();
            for (int id = 0; id < 50; id++)
            {
                OpeningHours v = shop.VariedFor(id);
                Assert.That(v, Is.EqualTo(shop.VariedFor(id)), "deterministic");
                Assert.That(v.OpenMinute - shop.OpenMinute, Is.EqualTo(v.CloseMinute - shop.CloseMinute));
                Assert.That(System.Math.Abs(v.OpenMinute - shop.OpenMinute), Is.LessThanOrEqualTo(30));
                Assert.That(v.Days, Is.EqualTo(shop.Days));
                seen.Add(v.OpenMinute);
            }

            Assert.That(seen.Count, Is.EqualTo(3), "earlier, on time and later");
            Assert.That(OpeningHours.Always.VariedFor(7), Is.EqualTo(OpeningHours.Always));
        }

        [Test]
        public void ShiftsFollowTheHours()
        {
            var starts = new HashSet<int>();
            for (long p = 1; p < 60; p++) starts.Add(OpeningHours.Always.ShiftStartMinute(p, false));
            Assert.That(starts, Is.EquivalentTo(new[] { 6 * 60, 14 * 60, 22 * 60 }), "three shifts round the clock");

            Assert.That(Bar.ShiftStartMinute(5, true), Is.EqualTo(20 * 60), "bar staff come an hour before opening");

            var shortShop = new OpeningHours(10 * 60, 18 * 60, OpeningHours.EveryDay);
            Assert.That(shortShop.ShiftStartMinute(5, true), Is.EqualTo(9 * 60 + 30));

            OpeningHours shop = OpeningHours.For(IndustryKind.Retail);
            starts.Clear();
            for (long p = 1; p < 60; p++) starts.Add(shop.ShiftStartMinute(p, true));
            Assert.That(starts, Is.EquivalentTo(new[] { 8 * 60 + 30, 12 * 60 }), "an early shift and one to closing");

            OpeningHours office = OpeningHours.For(IndustryKind.Office);
            for (long p = 1; p < 60; p++)
            {
                Assert.That(office.ShiftStartMinute(p, false), Is.InRange(8 * 60, 9 * 60 + 30), "flexible office hours");
            }
        }

        [Test]
        public void ContentGivesHours()
        {
            Dictionary<string, object> Industry(string id, object hours) => new Dictionary<string, object>
            {
                ["id"] = id, ["kind"] = "service", ["outputs"] = new Dictionary<string, object> { ["fun"] = 1.0 }, ["hours"] = hours,
            };

            var root = new Dictionary<string, object>
            {
                ["goods"] = new List<object> { new Dictionary<string, object> { ["id"] = "fun", ["sector"] = "service", ["price"] = 30.0 } },
                ["industries"] = new List<object>
                {
                    Industry("club", new Dictionary<string, object> { ["open"] = 22.5, ["close"] = 5.0, ["days"] = "fri,sat" }),
                    Industry("cafe", null),
                    Industry("works", new Dictionary<string, object> { ["open"] = 0.0, ["close"] = 24.0 }),
                },
            };
            var c = new GoodsCatalog();
            GoodsContentReader.Read(c, root, "test");
            Assert.That(c.Industry("club").Hours, Is.EqualTo(new OpeningHours(22 * 60 + 30, 5 * 60, 0x30)));
            Assert.That(c.Industry("cafe").Hours, Is.EqualTo(OpeningHours.For(IndustryKind.Service)), "the kind's hours without any");
            Assert.That(c.Industry("works").Hours.AlwaysOpen);

            root["industries"] = new List<object> { Industry("bad", new Dictionary<string, object> { ["open"] = 9.0, ["close"] = 20.0, ["days"] = "someday" }) };
            var ex = Assert.Throws<GoodsContentReader.ContentException>(() => GoodsContentReader.Read(new GoodsCatalog(), root, "test"));
            StringAssert.Contains("days", ex.Message);
            root["industries"] = new List<object> { Industry("bad", new Dictionary<string, object> { ["open"] = 9.0, ["close"] = 9.0 }) };
            Assert.Throws<GoodsContentReader.ContentException>(() => GoodsContentReader.Read(new GoodsCatalog(), root, "test"));
        }

        sealed class OneWorker : IHouseholdDirectory, IWorkShifts
        {
            public int Shift = -1;
            public bool Hired;
            public int Population => 1;
            public void GetHouseholds(List<HouseholdView> into) { }
            public void GetJobSeekers(List<JobSeeker> into)
            {
                if (!Hired) into.Add(new JobSeeker { PersonId = 7, HouseholdId = 0, Skill = SkillLevel.Basic, Home = new MapPoint(0, 0) });
            }

            public void Credit(int householdId, long cents, MoneyReason reason) { }
            public bool TryDebit(int householdId, long cents, MoneyReason reason) => true;
            public void SetEmployment(long personId, int firmId, MapPoint workplace, long monthlyWageCents) => Hired = firmId >= 0;
            public void TakeLeavers(List<JobLeaver> into) { }
            public void SetShiftStart(long personId, int minuteOfDay) => Shift = minuteOfDay;
        }

        [Test]
        public void FirmsAndSitesSayWhetherTheyAreOpen()
        {
            var c = new GoodsCatalog();
            c.Add(new GoodDef { Id = "drinks", Sector = GoodSector.Service, Cargo = CargoClass.None, Unit = "h", WorldPriceCents = 30_00, HouseholdMicroPerPersonDay = 1000 });
            var bar = new IndustryDef { Id = "bar", Kind = IndustryKind.Service, LandUse = "commercial", SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 1, Hours = Bar };
            bar.Outputs.Add(new GoodRate(0, 4000));
            c.Add(bar);

            var people = new OneWorker();
            long start = At(1, 0);
            var w = new EconomyWorld(c, new FixedFiscalRules(), new EconomyServices { Households = people, Sites = new VirtualSites() }, 3, start);
            ((VirtualSites)w.Services.Sites).TryFindSite("commercial", 0, 100, null, new MapPoint(100, 0), out FirmSite site);
            Firm f = w.Found(bar, site);
            for (long now = start, h = 0; h < 25; h++) w.Step(now += EconomyMath.MsPerHour);

            Assert.That(people.Hired, "hired on the first day");
            Assert.That(people.Shift, Is.EqualTo(f.ShiftStartMinute(7)), "the shift follows the bar's hours");
            Assert.That(people.Shift, Is.InRange(19 * 60 + 30, 20 * 60 + 30));

            OpeningHours hours = f.Hours;
            long friday = At(2, hours.OpenMinute / 60, hours.OpenMinute % 60);
            Assert.That(w.IsFirmOpen(f.Id, friday), Is.EqualTo(f.IsOpenAt(friday)));
            Assert.That(f.IsOpenAt(friday), "open on Friday night");
            Assert.That(f.IsOpenAt(At(2, 12)), Is.False, "closed at noon");
            Assert.That(w.TryIsSiteOpen(site.Id, friday, out bool open) && open);
            Assert.That(w.TryIsSiteOpen(site.Id, At(2, 12), out open) && !open);
            Assert.That(w.TryIsSiteOpen(site.Id + 1000, friday, out _), Is.False, "no firm works there");
            Assert.That(w.IsFirmOpen(-1, friday) || w.IsFirmOpen(99, friday), Is.False);
        }
    }
}
