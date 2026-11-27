using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>Cemeteries, crematoria and hearses, pure part (issue #291, docs/design/SERVICES.md "Deathcare").</summary>
    public class DeathcareTests
    {
        const ulong Second = SimConstants.TicksPerSecond;

        static ServiceRegistry Registry(int graves = 2, int cremations = 1, int hearses = 1)
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory(Deathcare.Category, "Deathcare"));
            r.Register(new ServiceType
            {
                Id = "deathcare.cemetery", CategoryId = Deathcare.Category, Demand = ServiceDemand.Graves, Capacity = graves, RangeMetres = 5000,
                Vehicles = hearses > 0 ? new ServiceVehicles { Count = hearses, Kind = "car", LengthMetres = 5f, SpeedKmh = 90f, ServiceSeconds = 10 } : null,
            });
            r.Register(new ServiceType
            {
                Id = "deathcare.crematorium", CategoryId = Deathcare.Category, Demand = ServiceDemand.Cremations, Capacity = cremations, RangeMetres = 5000,
            });
            return r;
        }

        static ServicePoint Point(ServiceRegistry r, string type, int id, float x, float z, int staffingBp = 10_000, bool open = true) =>
            new ServicePoint { Id = id, TypeKey = r.Find(type).Key, X = x, Z = z, StaffingBp = staffingBp, Open = open };

        static (DeathcareLedger ledger, ServiceDispatcher dispatcher) City(ServiceRegistry r, params ServicePoint[] buildings)
        {
            var ledger = new DeathcareLedger();
            var dispatcher = new ServiceDispatcher();
            dispatcher.Handle(Deathcare.CallKind, ledger);
            dispatcher.SetBuildings(buildings, r);
            ledger.SetBuildings(buildings, r);
            return (ledger, dispatcher);
        }

        static void Run(ServiceDispatcher d, ulong from, ulong to)
        {
            for (ulong t = from; t <= to; t++) d.Update(t, null);
        }

        [Test]
        public void ACityWithoutDeathcareLeavesItsDeadToTheRegionAtOnce()
        {
            var ledger = new DeathcareLedger();
            ledger.SetBuildings(null, Registry());
            Assert.That(ledger.Died(10, 10, 5, 1), Is.Zero);
            Assert.That(ledger.Stats.Elsewhere, Is.EqualTo(1));
            Assert.That(ledger.Stats.Overdue, Is.Zero);
            Assert.That(ledger.Uncollected, Is.Zero);
            Assert.That(ledger.PenaltyAt(10, 10), Is.Zero);
        }

        [Test]
        public void HearsesCollectTheDeceasedAndTheCemeteryFillsUp()
        {
            ServiceRegistry r = Registry(graves: 2);
            (DeathcareLedger ledger, ServiceDispatcher d) = City(r, Point(r, "deathcare.cemetery", 1, 0, 0));
            for (uint h = 1; h <= 3; h++) ledger.Died(100, 0, 1, h);
            ledger.Day(1, d, 0);
            Assert.That(d.Waiting, Is.EqualTo(3), "a hearse called for each");
            Run(d, 0, 300 * Second);

            Assert.That(ledger.Stats.Buried, Is.EqualTo(2));
            Assert.That(ledger.GravesUsed(1), Is.EqualTo(2));
            Assert.That(ledger.GravesLeft(), Is.Zero);
            Assert.That(ledger.Uncollected, Is.Zero, "the third was collected too");
            Deceased kept = null;
            foreach (Deceased x in ledger.Deceased) kept = x;
            Assert.That(kept.State, Is.EqualTo(DeceasedState.Stored), "kept in the cold room: the cemetery is full");

            // Nobody waits for ever: the region's undertakers take them.
            ledger.Day(1 + Deathcare.MaxWaitDays, d, 301 * Second);
            Assert.That(ledger.Stats.Elsewhere, Is.EqualTo(1));
            Assert.That(ledger.Stats.Overdue, Is.EqualTo(1));
            Assert.That(ledger.Deceased, Is.Empty);
        }

        [Test]
        public void WithEveryGraveTakenTheDeceasedWaitAtHomeAndTheNeighboursSuffer()
        {
            ServiceRegistry r = Registry(graves: 0);
            (DeathcareLedger ledger, ServiceDispatcher d) = City(r, Point(r, "deathcare.cemetery", 1, 0, 0));
            ledger.Died(500, 0, 1, 7);
            ledger.Day(1, d, 0);
            Assert.That(d.Waiting, Is.Zero, "no hearse while nowhere has room");
            Assert.That(ledger.PenaltyAt(500, 0), Is.Zero, "not on the day they died");

            ledger.Day(2, d, 0);
            Assert.That(ledger.PenaltyAt(500, 0), Is.EqualTo(Deathcare.PenaltyPerBody));
            Assert.That(ledger.PenaltyAt(500 + Deathcare.NuisanceRadiusMetres - 1, 0), Is.EqualTo(Deathcare.PenaltyPerBody));
            Assert.That(ledger.PenaltyAt(500 + Deathcare.NuisanceRadiusMetres + 1, 0), Is.Zero, "out of reach");
            Assert.That(Deathcare.HealthPenalty(Deathcare.PenaltyPerBody), Is.EqualTo(Deathcare.PenaltyPerBody * Deathcare.HealthSharePercent / 100));
            Assert.That(Deathcare.Penalty(100), Is.EqualTo(Deathcare.MaxPenalty));

            // Expansion: a second cemetery with room, and the hearse comes.
            r.Register(new ServiceType
            {
                Id = "deathcare.cemetery2", CategoryId = Deathcare.Category, Demand = ServiceDemand.Graves, Capacity = 10, RangeMetres = 5000,
                Vehicles = new ServiceVehicles { Count = 1, Kind = "car", ServiceSeconds = 10 },
            });
            ServicePoint[] both = { Point(r, "deathcare.cemetery", 1, 0, 0), Point(r, "deathcare.cemetery2", 2, 1000, 0) };
            d.SetBuildings(both, r);
            ledger.SetBuildings(both, r);
            ledger.Day(3, d, 0);
            Run(d, 0, 300 * Second);
            Assert.That(ledger.Stats.Buried, Is.EqualTo(1));
            Assert.That(ledger.GravesUsed(2), Is.EqualTo(1), "the full cemetery's hearse brought them to the one with room");
            Assert.That(ledger.Stats.Overdue, Is.Zero);
        }

        [Test]
        public void CrematoriaCremateTheirMonthsCapacityTimesStaffing()
        {
            ServiceRegistry r = Registry(cremations: 4, hearses: 0);
            ServicePoint crematorium = Point(r, "deathcare.crematorium", 1, 0, 0, staffingBp: 5_000);
            (DeathcareLedger ledger, ServiceDispatcher d) = City(r, crematorium);
            Assert.That(Deathcare.CremationsPerMonth(r.Find("deathcare.crematorium"), 5_000), Is.EqualTo(2));
            for (uint h = 1; h <= 3; h++) ledger.Died(50, 0, 1, h);

            // No hearses: families bring them straight to the crematorium.
            ledger.Day(1, d, 0);
            Assert.That(ledger.Stats.Cremated, Is.EqualTo(2));
            Assert.That(ledger.CremationsThisMonth(1), Is.EqualTo(2));
            Assert.That(ledger.Uncollected, Is.EqualTo(1));

            ledger.NewMonth();
            ledger.Day(2, d, 0);
            Assert.That(ledger.Stats.Cremated, Is.EqualTo(3));
            Assert.That(ledger.Deceased, Is.Empty);
        }

        [Test]
        public void SavedAndLoadedTheLedgerGoesOnTheSame()
        {
            ServiceRegistry r = Registry(graves: 1);
            ServicePoint[] buildings = { Point(r, "deathcare.cemetery", 1, 0, 0) };
            (DeathcareLedger ledger, ServiceDispatcher d) = City(r, buildings);
            ledger.Died(100, 0, 1, 1);
            ledger.Died(200, 0, 1, 2);
            ledger.Day(1, d, 0);
            Run(d, 0, 6 * Second);

            byte[] ledgerBytes, dispatchBytes;
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                ledger.Write(w);
                ledgerBytes = ms.ToArray();
            }

            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                d.Write(w);
                dispatchBytes = ms.ToArray();
            }

            (DeathcareLedger loaded, ServiceDispatcher d2) = City(r, buildings);
            using (var br = new BinaryReader(new MemoryStream(ledgerBytes))) loaded.Read(br);
            using (var br = new BinaryReader(new MemoryStream(dispatchBytes))) d2.Read(br);

            Run(d, 7 * Second, 300 * Second);
            Run(d2, 7 * Second, 300 * Second);
            ledger.Day(2, d, 301 * Second);
            loaded.Day(2, d2, 301 * Second);
            Assert.That(loaded.Stats.Buried, Is.EqualTo(ledger.Stats.Buried));
            Assert.That(loaded.Stats.Buried, Is.EqualTo(1));
            Assert.That(loaded.GravesUsed(1), Is.EqualTo(1));
            Assert.That(loaded.Uncollected, Is.EqualTo(ledger.Uncollected));

            using var a = new MemoryStream();
            using var b = new MemoryStream();
            using (var wa = new BinaryWriter(a, System.Text.Encoding.UTF8, true)) ledger.Write(wa);
            using (var wb = new BinaryWriter(b, System.Text.Encoding.UTF8, true)) loaded.Write(wb);
            Assert.That(b.ToArray(), Is.EqualTo(a.ToArray()));
        }
    }
}
