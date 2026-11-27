using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>Waste generated and collected (issue #283), and the dispatcher's rounds, pure part (docs/design/SERVICES.md "Garbage").</summary>
    public class WasteCollectionTests
    {
        const ulong Second = SimConstants.TicksPerSecond;

        static ServiceRegistry Registry(int count = 1, int stops = 10, int capacityKg = 1000, float roundMetres = 500f)
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory(WasteRules.Category, "Waste collection"));
            r.Register(new ServiceType
            {
                Id = "garbage.depot", CategoryId = WasteRules.Category, Capacity = 1000, RangeMetres = 4000,
                Vehicles = new ServiceVehicles
                {
                    Count = count, Kind = "refuse", LengthMetres = 10f, SpeedKmh = 36f, ServiceSeconds = 30,
                    Stops = stops, Capacity = capacityKg, RoundMetres = roundMetres,
                },
            });
            return r;
        }

        static ServicePoint Depot(ServiceRegistry r, int id, float x, float z) =>
            new ServicePoint { Id = id, TypeKey = r.Find("garbage.depot").Key, X = x, Z = z, StaffingBp = 10_000, Open = true };

        static ServiceCall Call(float x, float z, int kg, long target = 0) =>
            new ServiceCall { Category = WasteRules.Category, Kind = WasteRules.CallKind, X = x, Z = z, Amount = kg, Target = target };

        sealed class Log : ServiceJobHandler
        {
            public readonly List<string> Lines = new List<string>();
            public override void Arrived(ServiceDispatcher d, ServiceJob job, ulong tick) => Lines.Add($"arrived {job.Id}");
            public override void Completed(ServiceDispatcher d, ServiceJob job, ulong tick) => Lines.Add($"completed {job.Id} {job.Loaded}");
            public override void Returned(ServiceDispatcher d, ServiceJob job, ulong tick) => Lines.Add($"returned {job.Id}");
            public override void Failed(ServiceDispatcher d, ServiceJob job, ServiceJobEnd why, ulong tick) => Lines.Add($"failed {job.Id} {why}");
        }

        static void Run(ServiceDispatcher d, ulong from, ulong to)
        {
            for (ulong t = from; t <= to; t++) d.Update(t, null);
        }

        static WasteSource Home(ulong plot, float x, float z, int residents, int workers = 0) =>
            new WasteSource { Plot = plot, X = x, Z = z, Residents = residents, Workers = workers };

        // ---------------------------------------------------------------- rounds

        [Test]
        public void OneTruckTakesNearbyCallsOnOneRoundAndUnloadsThemAllAtHome()
        {
            ServiceRegistry r = Registry();
            var d = new ServiceDispatcher();
            var log = new Log();
            d.Handle(WasteRules.CallKind, log);
            d.SetBuildings(new[] { Depot(r, 1, 0, 0) }, r);
            long a = d.Call(Call(200, 0, 100), 0);
            long b = d.Call(Call(300, 0, 100), 0);
            long c = d.Call(Call(250, 0, 100), 0);
            d.Update(0, null);
            Assert.That(d.Job(a).Status, Is.EqualTo(ServiceJobStatus.EnRoute));
            Assert.That(d.Waiting, Is.EqualTo(2), "one truck: the others wait");

            Run(d, 1, 600 * Second);
            Assert.That(log.Lines, Is.EqualTo(new[]
            {
                $"arrived {a}", $"completed {a} 100",
                $"arrived {c}", $"completed {c} 100", // the nearest waiting call next (250 m before 300 m)
                $"arrived {b}", $"completed {b} 100",
                $"returned {a}", $"returned {c}", $"returned {b}",
            }));
            Assert.That(d.Stats.Dispatched, Is.EqualTo(3));
            Assert.That(d.Stats.Chained, Is.EqualTo(2));
            Assert.That(d.VehiclesOut, Is.Zero);
            Assert.That(d.Job(a), Is.Null);
        }

        [Test]
        public void ARoundEndsWhenTheTruckIsFullOutOfStopsOrNothingIsNear()
        {
            // Full: 1 000 kg, the first call fills it.
            ServiceRegistry r = Registry(capacityKg: 1000);
            var d = new ServiceDispatcher();
            d.SetBuildings(new[] { Depot(r, 1, 0, 0) }, r);
            d.Call(Call(100, 0, 1500), 0);
            d.Call(Call(110, 0, 100), 0);
            Run(d, 0, 100 * Second);
            Assert.That(d.Stats.Chained, Is.Zero, "a full truck goes home");

            // Stops: 1 is the old one call per run.
            r = Registry(stops: 1);
            d = new ServiceDispatcher();
            d.SetBuildings(new[] { Depot(r, 1, 0, 0) }, r);
            d.Call(Call(100, 0, 10), 0);
            d.Call(Call(110, 0, 10), 0);
            Run(d, 0, 100 * Second);
            Assert.That(d.Stats.Chained, Is.Zero);

            // Too far: 500 m round range, next call 2 km off.
            r = Registry();
            d = new ServiceDispatcher();
            d.SetBuildings(new[] { Depot(r, 1, 0, 0) }, r);
            d.Call(Call(100, 0, 10), 0);
            d.Call(Call(2100, 0, 10), 0);
            Run(d, 0, 100 * Second);
            Assert.That(d.Stats.Chained, Is.Zero);
        }

        [Test]
        public void TheLoadIsClampedToTheRoomLeft()
        {
            ServiceRegistry r = Registry(capacityKg: 150);
            var d = new ServiceDispatcher();
            var log = new Log();
            d.Handle(WasteRules.CallKind, log);
            d.SetBuildings(new[] { Depot(r, 1, 0, 0) }, r);
            long a = d.Call(Call(100, 0, 100), 0);
            long b = d.Call(Call(120, 0, 100), 0);
            Run(d, 0, 300 * Second);
            Assert.That(log.Lines, Has.Member($"completed {a} 100"));
            Assert.That(log.Lines, Has.Member($"completed {b} 50"), "only 50 kg of room left");
        }

        [Test]
        public void ASavedRoundGoesOnExactlyAsTheRunningOne()
        {
            ServiceRegistry r = Registry();
            ServiceDispatcher Make(out Log log)
            {
                var d = new ServiceDispatcher();
                log = new Log();
                d.Handle(WasteRules.CallKind, log);
                d.SetBuildings(new[] { Depot(r, 1, 0, 0) }, r);
                return d;
            }

            ServiceDispatcher running = Make(out Log runningLog);
            running.Call(Call(200, 0, 100), 0);
            running.Call(Call(300, 0, 100), 0);
            running.Call(Call(250, 0, 100), 0);
            Run(running, 0, 90 * Second); // on its second stop

            var buffer = new MemoryStream();
            running.Write(new BinaryWriter(buffer));
            ServiceDispatcher loaded = Make(out Log loadedLog);
            buffer.Position = 0;
            loaded.Read(new BinaryReader(buffer));
            Assert.That(loaded.Vehicles, Has.Exactly(1).Matches<ServiceVehicle>(v => v.Carried.Count == 1 && v.Load == 100));

            runningLog.Lines.Clear();
            Run(running, 90 * Second + 1, 600 * Second);
            Run(loaded, 90 * Second + 1, 600 * Second);
            Assert.That(loadedLog.Lines, Is.EqualTo(runningLog.Lines));
            Assert.That(loaded.Stats.Chained, Is.EqualTo(running.Stats.Chained));
        }

        [Test]
        public void ContentDeclaresRounds()
        {
            var r = new ServiceRegistry();
            var root = new Dictionary<string, object>
            {
                ["categories"] = new List<object> { new Dictionary<string, object> { ["id"] = "garbage", ["name"] = "Waste collection" } },
                ["services"] = new List<object>
                {
                    new Dictionary<string, object>
                    {
                        ["id"] = "garbage.depot", ["category"] = "garbage",
                        ["vehicles"] = new Dictionary<string, object> { ["kind"] = "refuse", ["stops"] = 30.0, ["capacity"] = 9000.0, ["round_range"] = 450.0 },
                    },
                },
            };
            ServiceContentReader.Read(r, root, "test");
            ServiceVehicles v = r.Find("garbage.depot").Vehicles;
            Assert.That(v.Stops, Is.EqualTo(30));
            Assert.That(v.Capacity, Is.EqualTo(9000));
            Assert.That(v.RoundMetres, Is.EqualTo(450f));
            Assert.That(v.Rounds, Is.True);
            Assert.That(new ServiceVehicles().Rounds, Is.False, "one call per run by default");
        }

        // ---------------------------------------------------------------- waste

        [Test]
        public void BuildingsMakeWasteForTheirResidentsAndWorkers()
        {
            var ledger = new WasteLedger();
            ledger.Day(new[] { Home(1, 10, 10, residents: 4), Home(2, 50, 10, 0, workers: 10), Home(1, 10, 10, 1) });
            Assert.That(ledger.Site(1).Grams, Is.EqualTo(5 * WasteRules.ResidentGramsPerDay), "sources on one plot together");
            Assert.That(ledger.Site(2).Grams, Is.EqualTo(10 * WasteRules.WorkerGramsPerDay));
            Assert.That(ledger.Stats.GeneratedGrams, Is.EqualTo(5 * WasteRules.ResidentGramsPerDay + 10 * WasteRules.WorkerGramsPerDay));
            Assert.That(ledger.Due(), Is.Empty, "a day's waste is in the bins");

            ledger.Day(new[] { Home(1, 10, 10, 5), Home(2, 50, 10, 0, 10) });
            ledger.Day(new[] { Home(1, 10, 10, 5), Home(2, 50, 10, 0, 10) });
            Assert.That(ledger.Due(), Has.Count.EqualTo(2), $"called after {WasteRules.CallAfterDays} days");

            // A big block calls the same day.
            var block = new WasteLedger();
            block.Day(new[] { Home(7, 0, 0, residents: 100) });
            Assert.That(block.Due(), Has.Count.EqualTo(1));

            // A building pulled down goes with its waste.
            ledger.SetJob(2, 42);
            List<long> cancel = ledger.Day(new[] { Home(1, 10, 10, 5) });
            Assert.That(cancel, Is.EqualTo(new[] { 42L }));
            Assert.That(ledger.Site(2), Is.Null);
        }

        [Test]
        public void UncollectedWasteHarmsTheBuildingAfterAFewDays()
        {
            var ledger = new WasteLedger();
            WasteSource home = Home(1, 12.3f, 45.6f, residents: 3);
            for (int day = 0; day < WasteRules.NuisanceFromDays; day++) ledger.Day(new[] { home });
            Assert.That(ledger.NuisanceAt(12.3f, 45.6f), Is.Zero);
            for (int day = WasteRules.NuisanceFromDays; day < WasteRules.NuisanceFullDays; day++) ledger.Day(new[] { home });
            Assert.That(ledger.NuisanceAt(12.3f, 45.6f), Is.EqualTo(100));
            Assert.That(ledger.NuisanceAt(500f, 500f), Is.Zero, "nowhere else");

            Assert.That(WasteRules.QualityPenalty(100), Is.EqualTo(WasteRules.QualityLoss));
            Assert.That(WasteRules.HealthPenalty(100), Is.EqualTo(WasteRules.HealthLoss));
            Assert.That(WasteRules.LandValuePermille(0), Is.EqualTo(1000));
            Assert.That(WasteRules.LandValuePermille(100), Is.EqualTo(1000 - WasteRules.LandValueLossPermille));
            Assert.That(WasteRules.Nuisance(WasteRules.ResidentGramsPerDay * 3L * 8, 3 * WasteRules.ResidentGramsPerDay), Is.InRange(1, 99), "8 days: on the way");

            ledger.Collect(1, long.MaxValue);
            Assert.That(ledger.NuisanceAt(12.3f, 45.6f), Is.Zero);
            Assert.That(ledger.Site(1).Days, Is.Zero);
        }

        sealed class HalfSink : IWasteSink
        {
            public long Took;

            public WasteDisposal Accept(in WasteLoad load)
            {
                long g = load.Grams / 2;
                Took += g;
                return new WasteDisposal { Grams = g, CostCents = 0, Line = "disposal:landfill" };
            }
        }

        [Test]
        public void CollectedWasteGoesToTheSinksAndTheRestOutOfTheMapAtACost()
        {
            var ledger = new WasteLedger();
            var paid = new List<string>();
            long cost = ledger.Deliver(new WasteLoad { Grams = 2_000_000 }, (line, cents) => paid.Add($"{line} {cents}"));
            Assert.That(cost, Is.EqualTo(2 * ledger.Export.CentsPerTonne));
            Assert.That(paid, Is.EqualTo(new[] { $"{ExportWasteSink.Line} {2 * ledger.Export.CentsPerTonne}" }));

            var half = new HalfSink();
            ledger.Sinks.Add(half);
            paid.Clear();
            ledger.Deliver(new WasteLoad { Grams = 2_000_000 }, (line, cents) => paid.Add($"{line} {cents}"));
            Assert.That(half.Took, Is.EqualTo(1_000_000));
            Assert.That(paid, Is.EqualTo(new[] { $"{ExportWasteSink.Line} {ledger.Export.CentsPerTonne}" }), "a free sink books nothing");
            Assert.That(ledger.Stats.DeliveredGrams, Is.EqualTo(4_000_000));
        }

        [Test]
        public void TrucksCollectTheWasteOfTheCity()
        {
            ServiceRegistry r = Registry(count: 1, stops: 30, capacityKg: 9000);
            var d = new ServiceDispatcher();
            var ledger = new WasteLedger();
            long paid = 0;
            d.Handle(WasteRules.CallKind, new WasteCollectionHandler(ledger, (line, cents) => paid += cents));
            d.SetBuildings(new[] { Depot(r, 1, 0, 0) }, r);
            var sources = new List<WasteSource>();
            for (int i = 0; i < 10; i++) sources.Add(Home((ulong)(i + 1), 100 + 30 * i, 50, residents: 100));

            ulong tick = 0;
            void Day()
            {
                ledger.Day(sources);
                Assert.That(d.HasFleet(WasteRules.Category), Is.True);
                foreach (WasteSite s in ledger.Due())
                {
                    ledger.SetJob(s.Plot, d.Call(Call(s.X, s.Z, (int)((s.Grams + 999) / 1000), (long)s.Plot), tick));
                }

                for (ulong end = tick + 3600 * Second; tick < end; tick++) d.Update(tick, null);
            }

            for (int day = 0; day < 5; day++) Day();
            Assert.That(d.Stats.Chained, Is.GreaterThan(0), "on rounds");
            Assert.That(ledger.WaitingGrams, Is.Zero, "every building emptied each day");
            Assert.That(ledger.Stats.CollectedGrams, Is.EqualTo(ledger.Stats.GeneratedGrams));
            Assert.That(ledger.Stats.DeliveredGrams, Is.EqualTo(ledger.Stats.CollectedGrams), "piles of 130 kg, whole kilograms");
            Assert.That(paid, Is.EqualTo(ledger.Stats.DisposalCents).And.GreaterThan(0));
            foreach (WasteSite s in ledger.Sites) Assert.That(s.Job, Is.Zero);
        }

        [Test]
        public void WithoutTrucksWastePilesUp()
        {
            var d = new ServiceDispatcher();
            Assert.That(d.HasFleet(WasteRules.Category), Is.False);
            var ledger = new WasteLedger();
            for (int day = 0; day < 20; day++) ledger.Day(new[] { Home(1, 0, 0, 2) });
            Assert.That(ledger.Site(1).Grams, Is.EqualTo(20L * 2 * WasteRules.ResidentGramsPerDay));
            Assert.That(ledger.NuisanceAt(0, 0), Is.EqualTo(100));
        }

        [Test]
        public void ASavedLedgerReadsBackTheSame()
        {
            var ledger = new WasteLedger();
            ledger.Day(new[] { Home(5, 1.5f, 2.5f, 3), Home(9, 100, 0, 0, 7) });
            ledger.SetJob(9, 12);
            ledger.Collect(5, 1000);
            ledger.Deliver(new WasteLoad { Grams = 1000 }, null);

            var buffer = new MemoryStream();
            ledger.Write(new BinaryWriter(buffer));
            var loaded = new WasteLedger();
            buffer.Position = 0;
            loaded.Read(new BinaryReader(buffer));

            var again = new MemoryStream();
            loaded.Write(new BinaryWriter(again));
            Assert.That(again.ToArray(), Is.EqualTo(buffer.ToArray()));
            Assert.That(loaded.Site(9).Job, Is.EqualTo(12));
            Assert.That(loaded.At(1.5f, 2.5f)?.Plot, Is.EqualTo(5UL));
        }
    }
}
