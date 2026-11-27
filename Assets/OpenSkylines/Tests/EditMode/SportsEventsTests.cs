using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Lua;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Sports venues and events (issue #295): when events are held, how many
    /// come and who, the content format, the saved log, and the base game's
    /// sports types (core.europe-landmarks/services/sports.lua, run by the
    /// real Lua interpreter). The ECS side (SportsEventSystem) is Unity only.
    /// </summary>
    public class SportsEventsTests
    {
        static int Day(int year, int month, int day) => (int)GameCalendar.DaysFromCivil(year, month, day);

        static SportsEventSpec Match() => new SportsEventSpec
        {
            Kind = "match", Name = "Home match", DaysMask = 1 << 6, EveryWeeks = 2, StartMinute = 17 * 60, DurationMinutes = 115,
            Seats = 1000, DrawPermille = 100, VisitorsPercent = 20, TicketCents = 2000, CostCents = 50_000,
            SeasonFrom = 8, SeasonTo = 5, Outdoor = true,
        };

        [Test]
        public void EventsFallOnTheirWeekdaysInTheirSeason()
        {
            SportsEventSpec spec = Match();
            int sunday = Day(2026, 10, 4);
            Assert.That(SportsEvents.DayOfWeek(sunday), Is.EqualTo(6));
            Assert.That(SportsEvents.DayOfWeek(Day(1970, 1, 1)), Is.EqualTo(3), "1 January 1970 was a Thursday");

            // Every other week: one Sunday of two, and two venues of different parity take turns.
            bool a = SportsEvents.IsHeld(spec, 1, 0, sunday), b = SportsEvents.IsHeld(spec, 1, 0, sunday + 7);
            Assert.That(a, Is.Not.EqualTo(b));
            Assert.That(SportsEvents.IsHeld(spec, 2, 0, sunday), Is.EqualTo(b));
            Assert.That(SportsEvents.IsHeld(spec, 1, 0, sunday - 1), Is.False, "not on a Saturday");

            // The season runs over the new year, August to May: none in June or July.
            int juneSunday = Day(2026, 6, 7);
            Assert.That(SportsEvents.IsHeld(spec, 1, 0, juneSunday) || SportsEvents.IsHeld(spec, 1, 0, juneSunday + 7), Is.False);
            int januarySunday = Day(2027, 1, 3);
            Assert.That(SportsEvents.IsHeld(spec, 1, 0, januarySunday) || SportsEvents.IsHeld(spec, 1, 0, januarySunday + 7), Is.True);
            Assert.That(SportsEvents.InSeason(spec, 5), Is.True);
            Assert.That(SportsEvents.InSeason(spec, 7), Is.False);

            // Not on the day it was built, nor before.
            int held = a ? sunday : sunday + 7;
            Assert.That(SportsEvents.IsHeld(spec, 1, held, held), Is.False);
            Assert.That(SportsEvents.NextDay(spec, 1, 0, held - 1), Is.EqualTo(held));
            Assert.That(SportsEvents.NextDay(spec, 1, 0, held), Is.EqualTo(held + 14));
        }

        [Test]
        public void AttendanceIsTheDrawWithinTheSeats()
        {
            SportsEventSpec spec = Match();
            SportsAttendance fine = SportsEvents.Attendance(spec, 5000, 10_000, 100);
            Assert.That(fine.Residents, Is.EqualTo(500), "100 per thousand of 5 000");
            Assert.That(fine.Visitors, Is.EqualTo(200), "20 % of 1 000 seats");

            SportsAttendance big = SportsEvents.Attendance(spec, 50_000, 10_000, 100);
            Assert.That(big.Residents, Is.EqualTo(1000), "residents first, up to the seats");
            Assert.That(big.Visitors, Is.EqualTo(0));

            SportsAttendance wet = SportsEvents.Attendance(spec, 5000, 10_000, 60);
            Assert.That(wet.Residents, Is.EqualTo(400), "half the weather's cut keeps fans home");
            spec.Outdoor = false;
            Assert.That(SportsEvents.Attendance(spec, 5000, 10_000, 60).Residents, Is.EqualTo(500), "indoors the weather does not matter");

            SportsAttendance halfStaffed = SportsEvents.Attendance(spec, 50_000, 5000, 100);
            Assert.That(halfStaffed.Total, Is.EqualTo(500), "half the staff, half the seats open");
            Assert.That(SportsEvents.Attendance(spec, 0, 10_000).Residents, Is.EqualTo(0));
        }

        [Test]
        public void WhoGoesIsDeterministicAndOrderFree()
        {
            var people = Enumerable.Range(1, 200).Select(i => (ulong)i * 7919).ToList();
            List<ulong> a = SportsEvents.Choose(people, 30, 42u, 5, 20_000, 0);
            var reversed = new List<ulong>(people);
            reversed.Reverse();
            List<ulong> b = SportsEvents.Choose(reversed, 30, 42u, 5, 20_000, 0);
            Assert.That(a.Count, Is.EqualTo(30));
            Assert.That(b, Is.EqualTo(a));
            Assert.That(a, Is.Ordered);
            Assert.That(SportsEvents.Choose(people, 30, 42u, 5, 20_007, 0), Is.Not.EqualTo(a), "another day, another crowd");
            Assert.That(SportsEvents.Choose(people, 500, 42u, 5, 20_000, 0).Count, Is.EqualTo(200));

            // About one in seven travels at a week an hour, standing for seven.
            int sampled = people.Count(p => SportsEvents.Sampled(SportsEvents.Draw(42u, 5, 20_000, 0, p), 7));
            Assert.That(sampled, Is.InRange(15, 45));
            Assert.That(people.All(p => SportsEvents.Sampled(SportsEvents.Draw(42u, 5, 20_000, 0, p), 1)), Is.True);
        }

        [Test]
        public void FansLeaveBeforeKickOffAndGoHomeAfter()
        {
            SportsEventSpec spec = Match();
            for (ulong d = 0; d < 100; d++)
            {
                int leave = SportsEvents.LeaveMinute(spec, 1200, d * 0x9E3779B97F4A7C15UL);
                int back = SportsEvents.BackMinute(spec, d * 0x9E3779B97F4A7C15UL);
                Assert.That(leave, Is.InRange(17 * 60 - 20 - 44, 17 * 60 - 20 - 15));
                Assert.That(back, Is.InRange(17 * 60 + 115, 17 * 60 + 115 + 24));
            }
        }

        static IDictionary<string, object> Venue(string events) => Tree(Run($@"return {{ categories = {{ {{ id = 'sports', name = 'Sports' }} }},
            services = {{ {{ id = 'sports.x', category = 'sports', capacity = 10, events = {events} }} }} }}"));

        [Test]
        public void TheContentFormatReadsEvents()
        {
            var r = new ServiceRegistry();
            ServiceContentReader.Read(r, Venue(@"{ { kind = 'match', name = 'Derby', days = { 'sat', 'sun' }, every = 2, start = '16:30', duration = 100,
                seats = 2000, draw = 12, visitors = 25, ticket = 9.5, cost = 1200, season = { 9, 5 }, outdoor = true, catchment = 4000 } }"), "test");
            SportsEventSpec e = r.Find("sports.x").Events.Single();
            Assert.That(e.Name, Is.EqualTo("Derby"));
            Assert.That(e.DaysMask, Is.EqualTo((1 << 5) | (1 << 6)));
            Assert.That(e.EveryWeeks, Is.EqualTo(2));
            Assert.That(e.StartMinute, Is.EqualTo(16 * 60 + 30));
            Assert.That(e.DurationMinutes, Is.EqualTo(100));
            Assert.That(e.Seats, Is.EqualTo(2000));
            Assert.That(e.DrawPermille, Is.EqualTo(12));
            Assert.That(e.VisitorsPercent, Is.EqualTo(25));
            Assert.That(e.TicketCents, Is.EqualTo(950));
            Assert.That(e.CostCents, Is.EqualTo(120_000));
            Assert.That((e.SeasonFrom, e.SeasonTo), Is.EqualTo((9, 5)));
            Assert.That(e.Outdoor, Is.True);
            Assert.That(e.CatchmentMetres, Is.EqualTo(4000));

            Assert.Throws<ServiceContentReader.ContentException>(() => ServiceContentReader.Read(new ServiceRegistry(), Venue("{ { kind = 'match' } }"), "test"), "seats are needed");
            Assert.Throws<ServiceContentReader.ContentException>(() => ServiceContentReader.Read(new ServiceRegistry(), Venue("{ { seats = 10, days = { 'funday' } } }"), "test"));
            Assert.Throws<ServiceContentReader.ContentException>(() => ServiceContentReader.Read(new ServiceRegistry(), Venue("{ { seats = 10, start = '25:00' } }"), "test"));
            Assert.Throws<ServiceContentReader.ContentException>(() => ServiceContentReader.Read(new ServiceRegistry(), Venue("{ { seats = 10, season = { 13, 2 } } }"), "test"));
            Assert.Throws<ServiceContentReader.ContentException>(() => ServiceContentReader.Read(new ServiceRegistry(), Venue("{ { seats = 10, start = '23:00', duration = 240 } }"), "test"), "ends after 02:00");
        }

        [Test]
        public void TheLogIsSavedWhole()
        {
            var log = new SportsEventLog { LastDay = 20_000 };
            for (int i = 0; i < SportsEventLog.RecentCount + 5; i++)
            {
                log.Add(new SportsEventRecord
                {
                    Day = 19_000 + i, VenueId = 1 + i % 3, TypeId = "sports.stadium", Kind = "match", Name = "Home match", StartMinute = 1020,
                    Residents = 100 + i, Visitors = 10, Trips = 50, TicketCents = 2000L * (110 + i), CostCents = 50_000,
                });
            }

            Assert.That(log.Recent.Count, Is.EqualTo(SportsEventLog.RecentCount));
            Assert.That(log.Events, Is.EqualTo(SportsEventLog.RecentCount + 5));
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) log.Write(w);
            ms.Position = 0;
            SportsEventLog back;
            using (var r = new BinaryReader(ms)) back = SportsEventLog.Read(r);
            Assert.That(back.LastDay, Is.EqualTo(20_000));
            Assert.That(back.Events, Is.EqualTo(log.Events));
            Assert.That(back.Attendance, Is.EqualTo(log.Attendance));
            Assert.That(back.TicketCents, Is.EqualTo(log.TicketCents));
            Assert.That(back.Of(2).Events, Is.EqualTo(log.Of(2).Events));
            Assert.That(back.Recent.Select(e => e.Day), Is.EqualTo(log.Recent.Select(e => e.Day)));
            Assert.That(back.TryLast(1, out SportsEventRecord last), Is.True);
            Assert.That(last.Name, Is.EqualTo("Home match"));
            Assert.That(last.Attendance, Is.EqualTo(last.Residents + 10));
        }

        [Test]
        public void TheBaseGameShipsSportsVenues()
        {
            string packages = PackagesFolder();
            var r = new ServiceRegistry();
            ServiceContentReader.Read(r, Tree(Run(File.ReadAllText(Path.Combine(packages, "core.europe-landmarks", "services", "sports.lua")))), "sports.lua", "core.europe-landmarks");
            Assert.That(r.FindCategory("sports"), Is.Not.Null);
            ServiceType stadium = r.Find("sports.stadium");
            Assert.That(stadium, Is.Not.Null);
            Assert.That(stadium.Events.Select(e => e.Kind), Has.Member("match"));
            Assert.That(r.Find("sports.hall").Events, Is.Not.Empty);
            Assert.That(r.Find("sports.court").Has(ServiceEffects.Leisure), Is.True);

            // Every asset it names is in the base packages.
            foreach (ServiceType t in r.Types)
            {
                foreach (string asset in t.AssetIds)
                {
                    string[] parts = asset.Split('/');
                    Assert.That(File.Exists(Path.Combine(packages, parts[0], "assets", parts[1], "asset.toml")), Is.True, asset);
                }
            }

            string manifest = File.ReadAllText(Path.Combine(packages, "core.europe-landmarks", "manifest.toml"));
            Assert.That(manifest, Does.Contain("services/sports.lua"));
        }

        static string PackagesFolder()
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    string candidate = Path.Combine(d, "Assets", "StreamingAssets", "Packages");
                    if (Directory.Exists(Path.Combine(candidate, "core.europe-landmarks"))) return candidate;
                }
            }

            Assert.Fail("the base packages were not found");
            return null;
        }

        static LuaValue Run(string source)
        {
            LuaState state = LuaState.Create();
            LuaValue[] returned = state.DoStringAsync(source, "test").AsTask().GetAwaiter().GetResult();
            return returned[0];
        }

        /// <summary>A data-only Lua value as the content readers take it: dictionaries, lists, doubles, strings, booleans.</summary>
        static IDictionary<string, object> Tree(LuaValue v) => (IDictionary<string, object>)Convert(v);

        static object Convert(LuaValue v)
        {
            if (v.TryRead(out bool b) && v.Type == LuaValueType.Boolean) return b;
            if (v.Type == LuaValueType.Number && v.TryRead(out double d)) return d;
            if (v.Type == LuaValueType.String && v.TryRead(out string s)) return s;
            if (v.Type != LuaValueType.Table || !v.TryRead(out LuaTable t)) return null;
            if (t.ArrayLength > 0)
            {
                var list = new List<object>();
                for (int i = 1; i <= t.ArrayLength; i++) list.Add(Convert(t[(double)i]));
                return list;
            }

            var map = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (KeyValuePair<LuaValue, LuaValue> pair in t)
            {
                if (pair.Key.TryRead(out string key)) map[key] = Convert(pair.Value);
            }

            return map;
        }
    }
}
