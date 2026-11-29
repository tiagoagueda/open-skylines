using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Emergency response times (issue #741), waste at a glance (#743) and
    /// utility demand against capacity (#746). Plain C#; runs in Unity and
    /// with <c>dotnet test DotNet/OpenSkylines.Pure.sln</c>.
    /// </summary>
    public class ServiceFiguresTests
    {
        const ulong Second = SimConstants.TicksPerSecond;

        static ServiceDispatcher Dispatcher()
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory("fire", "Fire"));
            r.Register(new ServiceType
            {
                Id = "fire.station", CategoryId = "fire", Capacity = 10, RangeMetres = 2000,
                Vehicles = new ServiceVehicles { Count = 1, Kind = "fire", LengthMetres = 9f, SpeedKmh = 36f, ServiceSeconds = 30 },
            });
            var d = new ServiceDispatcher();
            d.SetBuildings(new[] { new ServicePoint { Id = 1, TypeKey = r.Find("fire.station").Key, StaffingBp = 10_000, Open = true } }, r);
            return d;
        }

        static void Run(ServiceDispatcher d, ulong from, ulong to)
        {
            for (ulong t = from; t <= to; t++) d.Update(t, null);
        }

        // ---------------------------------------------------------------- response times (#741)

        [Test]
        public void OnlyEmergencyCallsAreTimedAndThoseNobodyCameToCount()
        {
            ServiceDispatcher d = Dispatcher();
            d.Call(new ServiceCall { Category = "fire", X = 100, Emergency = true }, 0); // 13 s away
            Run(d, 0, 100 * Second);
            d.Call(new ServiceCall { Category = "fire", X = 100 }, 100 * Second); // ordinary
            Run(d, 100 * Second + 1, 200 * Second);
            d.Call(new ServiceCall { Category = "ambulance", X = 5, Z = 6, Emergency = true }, 200 * Second); // no such fleet
            d.Update(200 * Second + 1, null);

            var samples = new List<ResponseSample>(d.Responses.Samples);
            Assert.That(samples.Count, Is.EqualTo(2));
            Assert.That((samples[0].Category, samples[0].X, samples[0].Seconds), Is.EqualTo(("fire", 100f, 13)));
            Assert.That((samples[1].Category, samples[1].Z, samples[1].Seconds), Is.EqualTo(("ambulance", 6f, ResponseLog.NeverCame)));
            Assert.That(samples[1].Answered, Is.False);
        }

        [Test]
        public void ResponseTimesAreSavedAndAnOlderSaveHasNone()
        {
            ServiceDispatcher d = Dispatcher();
            d.Call(new ServiceCall { Category = "fire", X = 100, Emergency = true }, 0);
            Run(d, 0, 100 * Second);
            var stream = new MemoryStream();
            d.Write(new BinaryWriter(stream));

            stream.Position = 0;
            var loaded = new ServiceDispatcher();
            loaded.Read(new BinaryReader(stream), ServiceDispatcher.SaveVersion);
            Assert.That(stream.Position, Is.EqualTo(stream.Length));
            Assert.That(loaded.Responses.Count, Is.EqualTo(1));
            foreach (ResponseSample s in loaded.Responses.Samples) Assert.That(s.Seconds, Is.EqualTo(13));

            // Version 3 ends where the calls begin; a loaded older save forgets what was there.
            stream.Position = 0;
            loaded.Read(new BinaryReader(stream), 3);
            Assert.That(loaded.Responses.Count, Is.Zero);
            Assert.That(stream.Position, Is.LessThan(stream.Length));
        }

        [Test]
        public void TheLogKeepsTheLatestCalls()
        {
            var log = new ResponseLog();
            for (int i = 0; i < ResponseLog.Kept + 5; i++) log.Add(i, 0, i, "fire");
            Assert.That(log.Count, Is.EqualTo(ResponseLog.Kept));
            foreach (ResponseSample s in log.Samples)
            {
                Assert.That(s.Seconds, Is.EqualTo(5));
                break;
            }
        }

        [Test]
        public void TheReportAddsUpByDistrictAndService()
        {
            var log = new ResponseLog();
            log.Add(10, 0, 60, "fire");
            log.Add(20, 0, 180, "fire");
            log.Add(30, 0, ResponseLog.NeverCame, "police");
            log.Add(-10, 0, 600, "fire");
            ResponseReport report = ResponseReport.Of(log.Samples, (x, z) => x > 0 ? 1 : 0);

            Assert.That(report.Categories, Is.EqualTo(new[] { "fire", "police" }));
            Assert.That(report.Districts, Is.EqualTo(new[] { 0, 1 }));
            ResponseFigures fire = report.Of(1, "fire");
            Assert.That((fire.Answered, fire.MeanSeconds, fire.SlowestSeconds), Is.EqualTo((2, 120.0, 180)));
            Assert.That((report.Of(1).Calls, report.Of(1).Unanswered), Is.EqualTo((3, 1)));
            Assert.That(report.Of(1, "police").MeanSeconds, Is.Zero);
            Assert.That(report.Of(ResponseReport.Everywhere, "fire").MeanSeconds, Is.EqualTo(280.0));
            Assert.That(report.Of(ResponseReport.Everywhere).Calls, Is.EqualTo(4));
            Assert.That(report.Of(7).Calls, Is.Zero);
        }

        // ---------------------------------------------------------------- waste (#743)

        [Test]
        public void WasteAtAGlanceCountsCoverageDestinationsAndFill()
        {
            var ledger = new WasteLedger();
            var sources = new[]
            {
                new WasteSource { Plot = 1, X = 0, Z = 0, Residents = 100 },
                new WasteSource { Plot = 2, X = 50, Z = 0, Residents = 100 },
            };
            ledger.Day(sources);
            WasteGlance fresh = WasteGlance.Of(ledger, null);
            Assert.That((fresh.Buildings, fresh.KeptUp, fresh.CoveragePermille), Is.EqualTo((2, 2, 1000)));

            for (int day = 0; day < WasteRules.NuisanceFullDays; day++) ledger.Day(sources);
            ledger.Collect(1, long.MaxValue);

            var facilities = new WasteFacilities();
            facilities.SetSites(new[]
            {
                new WasteFacilitySite { Key = 7, Kind = WasteFacilityKind.Landfill, X = 100, Working = true, CapacityGrams = 10_000_000, RecoveryPercent = 100 },
            });
            ledger.Sinks.Add(facilities);
            ledger.Deliver(new WasteLoad { Depot = 1, Grams = 16_000_000 }, null);

            WasteGlance glance = WasteGlance.Of(ledger, facilities);
            Assert.That((glance.Buildings, glance.KeptUp, glance.CoveragePermille), Is.EqualTo((2, 1, 500)));
            Assert.That(glance.WaitingGrams, Is.EqualTo(ledger.WaitingGrams));
            Assert.That(glance.DailyGrams, Is.EqualTo(2L * WasteRules.DailyGrams(100, 0)));
            Assert.That(glance.Landfilled, Is.EqualTo(10_000_000));
            Assert.That(glance.SentAway, Is.EqualTo(6_000_000), "what found no room left the city");
            Assert.That(glance.Delivered, Is.EqualTo(16_000_000));
            Assert.That(glance.Facilities.Count, Is.EqualTo(1));
            Assert.That(glance.Facilities[0].FillPermille, Is.EqualTo(1000));
        }

        // ---------------------------------------------------------------- demand against capacity (#746)

        static NetworkHistory History(int months, System.Func<int, long> demand)
        {
            var h = new NetworkHistory();
            for (int m = 0; m < months; m++)
            {
                long d = demand(m);
                h.ObserveUtilities(new UtilitySample { Demand = new[] { d, 0L, 0L, 0L, 0L, 0L }, Served = new long[6], Capacity = new[] { 2000L, 0L, 0L, 0L, 0L, 0L } });
                h.ObserveUtilities(new UtilitySample { Demand = new[] { d + 100, 0L, 0L, 0L, 0L, 0L }, Served = new long[6], Capacity = new[] { 1000L, 0L, 0L, 0L, 0L, 0L } });
                h.CloseMonth(m);
            }

            return h;
        }

        [Test]
        public void MonthsKeepTheirCapacityAndPeakThroughASave()
        {
            NetworkHistory h = History(2, m => 400);
            h.ObserveUtilities(new UtilitySample { Demand = new[] { 900L, 0L, 0L, 0L, 0L, 0L }, Served = new long[6], Capacity = new[] { 1200L, 0L, 0L, 0L, 0L, 0L } });
            var stream = new MemoryStream();
            h.Write(new BinaryWriter(stream));
            stream.Position = 0;
            var loaded = new NetworkHistory();
            loaded.Read(new BinaryReader(stream));
            Assert.That(stream.Position, Is.EqualTo(stream.Length));
            h.CloseMonth(2);
            loaded.CloseMonth(2);
            foreach (NetworkHistory each in new[] { h, loaded })
            {
                Assert.That((each.Utilities[0].Capacity[0], each.Utilities[0].PeakOf(0), each.Utilities[0].Demand[0]), Is.EqualTo((1500L, 500L, 450L)));
                Assert.That((each.Utilities[2].Capacity[0], each.Utilities[2].PeakOf(0)), Is.EqualTo((1200L, 900L)));
            }
        }

        [Test]
        public void AMonthWithNoCapacityReportedUsesItsAverageForThePeak()
        {
            var h = new NetworkHistory();
            h.ObserveUtilities(new UtilitySample { Demand = new[] { 300L, 0L, 0L, 0L, 0L, 0L }, Served = new long[6] });
            h.CloseMonth(0);
            Assert.That(h.Utilities[0].Capacity, Is.Null);
            Assert.That(h.Utilities[0].PeakOf(0), Is.EqualTo(300));
        }

        [Test]
        public void TwoYearsOfDemandGiveItsOwnTrend()
        {
            NetworkHistory h = History(24, m => m < 12 ? 900 : 1000); // averages 950 and 1050
            DemandOutlook o = DemandOutlook.Of(h.Utilities, 0, 800, 1300, new[] { 1, 1000, 2000, 3000, 4000 });
            Assert.That(o.Basis, Is.EqualTo(OutlookBasis.Demand));
            Assert.That(o.GrowthPermille, Is.EqualTo(105));
            Assert.That(o.Demand[0], Is.EqualTo(1100).Within(1e-9), "the highest of the last year");
            Assert.That(o.Demand[1], Is.EqualTo(1100 * 1.105).Within(1e-6));
            Assert.That(o.ShortfallYear, Is.EqualTo(2));
        }

        [Test]
        public void WithLessHistoryTheResidentsGrowthStandsIn()
        {
            var residents = new List<int>();
            for (int m = 0; m <= 12; m++) residents.Add(1000 + m * 10); // 12 % over the year
            DemandOutlook o = DemandOutlook.Of(null, 0, 500, 5000, residents);
            Assert.That(o.Basis, Is.EqualTo(OutlookBasis.Residents));
            Assert.That(o.GrowthPermille, Is.EqualTo(120));
            Assert.That(o.ShortfallYear, Is.EqualTo(-1));

            DemandOutlook none = DemandOutlook.Of(null, 0, 500, 400, new[] { 100, 200 });
            Assert.That(none.Basis, Is.EqualTo(OutlookBasis.None));
            Assert.That(none.Demand[DemandOutlook.Years], Is.EqualTo(500));
            Assert.That(none.ShortfallYear, Is.Zero);

            DemandOutlook boom = DemandOutlook.Of(null, 0, 500, 5000, new[] { 100, 200, 400, 800 });
            Assert.That(boom.GrowthPermille, Is.EqualTo(DemandOutlook.MaxGrowthPermille), "a boom is not carried forward without end");
        }
    }
}
