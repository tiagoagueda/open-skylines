using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>Waste facilities: landfills, recycling, composting, incineration and transfer stations (issue #284), pure part (docs/design/SERVICES.md "Waste facilities").</summary>
    public class WasteFacilitiesTests
    {
        const long Tonne = 1_000_000;

        static WasteFacilitySite Site(long key, WasteFacilityKind kind, float x, float z, long tonnes, int recovery = 100, long fee = 0, long price = 0, int nuisance = 0, bool working = true) =>
            new WasteFacilitySite
            {
                Key = key, Kind = kind, X = x, Z = z, Working = working, CapacityGrams = tonnes * Tonne,
                RecoveryPercent = recovery, FeeCentsPerTonne = fee, PriceCentsPerTonne = price, NuisanceMetres = nuisance,
            };

        static WasteLoad Load(long tonnes, float x = 0, float z = 0) => new WasteLoad { Depot = 1, X = x, Z = z, Grams = tonnes * Tonne };

        sealed class Books
        {
            public readonly SortedDictionary<string, long> Paid = new SortedDictionary<string, long>();
            public readonly SortedDictionary<string, long> Received = new SortedDictionary<string, long>();

            public void Attach(WasteFacilities f)
            {
                f.Pay = (line, c) => Paid[line] = (Paid.TryGetValue(line, out long v) ? v : 0) + c;
                f.Receive = (line, c) => Received[line] = (Received.TryGetValue(line, out long v) ? v : 0) + c;
            }

            public long PaidOn(string line) => Paid.TryGetValue(line, out long v) ? v : 0;
        }

        [Test]
        public void MixedWasteSplitsIntoStreamsThatAddUp()
        {
            (long r, long o, long res) = WasteFacilityRules.Split(1001);
            Assert.That(r, Is.EqualTo(400));
            Assert.That(o, Is.EqualTo(350));
            Assert.That(r + o + res, Is.EqualTo(1001), "the residual takes the rounding");
        }

        [Test]
        public void WithNoFacilitiesNothingIsTaken()
        {
            var f = new WasteFacilities();
            Assert.That(f.Accept(Load(9)).Grams, Is.Zero);
        }

        [Test]
        public void RecyclablesAreSoldAndTheRestIsLandfilledAtItsTax()
        {
            var f = new WasteFacilities();
            var books = new Books();
            books.Attach(f);
            f.SetSites(new[]
            {
                Site(1, WasteFacilityKind.Recycling, 0, 0, 100, recovery: 80, price: 3_000),
                Site(2, WasteFacilityKind.Landfill, 0, 0, 1000, fee: 3_500),
            });

            WasteDisposal d = f.Accept(Load(10));
            Assert.That(d.Grams, Is.EqualTo(10 * Tonne), "all of it found a place");
            Assert.That(f.Stats.Recycled, Is.EqualTo(3_200_000), "80 % of the 4 t recyclable stream");
            Assert.That(f.Stats.Rejects, Is.EqualTo(800_000));
            Assert.That(f.Stats.Landfilled, Is.EqualTo(6_800_000), "organic, residual and the rejects");
            Assert.That(f.Filled(2), Is.EqualTo(6_800_000));
            Assert.That(f.Today(1), Is.EqualTo(4 * Tonne));
            Assert.That(books.Received["sales:recycling"], Is.EqualTo(9_600), "3.2 t at EUR 30");
            Assert.That(books.PaidOn("disposal:landfill"), Is.EqualTo(23_800), "6.8 t at EUR 35");
            Assert.That(books.PaidOn(WasteFacilityRules.HaulLine), Is.Zero, "the facilities are at the depot");
        }

        [Test]
        public void OrganicsAreCompostedAndResidualIsBurnedBeforeLandfilling()
        {
            var f = new WasteFacilities();
            f.SetSites(new[]
            {
                Site(3, WasteFacilityKind.Landfill, 0, 0, 1000),
                Site(4, WasteFacilityKind.Composting, 0, 0, 100, recovery: 100),
                WasteFacilitySite.WasteToEnergy(77, 0, 0),
            });

            f.Accept(Load(10));
            Assert.That(f.Stats.Composted, Is.EqualTo(3_500_000));
            Assert.That(f.Stats.Incinerated, Is.EqualTo(6_500_000), "the waste-to-energy plant has room for all the rest");
            Assert.That(f.Stats.Landfilled, Is.Zero);
            Assert.That(WasteFacilities.UtilityKey(77), Is.LessThan(0), "utility plants are keyed apart from service buildings");
        }

        [Test]
        public void ADailyFacilityTakesOnlyItsTonnesADayUntilTheNextDay()
        {
            var f = new WasteFacilities();
            f.SetSites(new[] { Site(1, WasteFacilityKind.Incinerator, 0, 0, 5) });
            Assert.That(f.Accept(Load(4)).Grams, Is.EqualTo(4 * Tonne));
            Assert.That(f.Accept(Load(4)).Grams, Is.EqualTo(1 * Tonne), "1 t of room left today; the rest goes on");
            Assert.That(f.Room(1), Is.Zero);

            f.NewDay();
            Assert.That(f.Yesterday(1), Is.EqualTo(5 * Tonne));
            Assert.That(f.Today(1), Is.Zero);
            Assert.That(f.Room(1), Is.EqualTo(5 * Tonne));
        }

        [Test]
        public void ALandfillFillsUpForGoodAndAFullOneTakesNoMore()
        {
            var f = new WasteFacilities();
            f.SetSites(new[] { Site(1, WasteFacilityKind.Landfill, 0, 0, 15) });
            Assert.That(f.Accept(Load(9)).Grams, Is.EqualTo(9 * Tonne));
            f.NewDay();
            Assert.That(f.Accept(Load(9)).Grams, Is.EqualTo(6 * Tonne), "a new day frees no room in a landfill");
            Assert.That(f.LandfillRoom(), Is.Zero);
            Assert.That(f.Accept(Load(9)).Grams, Is.Zero);
        }

        [Test]
        public void ClosedOrUnstaffedFacilitiesTakeNothing()
        {
            var f = new WasteFacilities();
            f.SetSites(new[] { Site(1, WasteFacilityKind.Landfill, 0, 0, 100, working: false) });
            Assert.That(f.Accept(Load(9)).Grams, Is.Zero);
        }

        [Test]
        public void WasteGoesToTheFacilityCheapestToHaulTo()
        {
            var f = new WasteFacilities();
            var books = new Books();
            books.Attach(f);
            f.SetSites(new[]
            {
                Site(1, WasteFacilityKind.Landfill, 5000, 0, 1000),
                Site(2, WasteFacilityKind.Landfill, 1000, 0, 1000),
            });

            f.Accept(Load(10));
            Assert.That(f.Filled(2), Is.EqualTo(10 * Tonne), "1 km away beats 5 km");
            Assert.That(f.Filled(1), Is.Zero);
            Assert.That(books.PaidOn(WasteFacilityRules.HaulLine), Is.EqualTo(WasteFacilityRules.Haul(10 * Tonne, 1000, WasteFacilityRules.TruckCentsPerTonneKm)));
            Assert.That(books.PaidOn(WasteFacilityRules.HaulLine), Is.EqualTo(780), "10 t over 1.3 km of road at 60 cents a tonne-km");
        }

        [Test]
        public void ATransferStationNearTheDepotMakesTheLongHaulABulkOne()
        {
            var direct = new WasteFacilities();
            var directBooks = new Books();
            directBooks.Attach(direct);
            direct.SetSites(new[] { Site(1, WasteFacilityKind.Landfill, 20_000, 0, 1000) });
            direct.Accept(Load(9));

            var via = new WasteFacilities();
            var viaBooks = new Books();
            viaBooks.Attach(via);
            via.SetSites(new[]
            {
                Site(1, WasteFacilityKind.Landfill, 20_000, 0, 1000),
                Site(2, WasteFacilityKind.Transfer, 500, 0, 300),
            });
            via.Accept(Load(9));

            Assert.That(via.Stats.Transferred, Is.EqualTo(9 * Tonne));
            Assert.That(via.Today(2), Is.EqualTo(9 * Tonne), "the station's tonnes a day are used");
            Assert.That(via.Filled(1), Is.EqualTo(9 * Tonne));
            Assert.That(viaBooks.PaidOn(WasteFacilityRules.HaulLine), Is.LessThan(directBooks.PaidOn(WasteFacilityRules.HaulLine)));
        }

        [Test]
        public void ATransferStationIsNotUsedWhereTheFacilityIsCloseBy()
        {
            var f = new WasteFacilities();
            f.SetSites(new[]
            {
                Site(1, WasteFacilityKind.Landfill, 300, 0, 1000),
                Site(2, WasteFacilityKind.Transfer, 200, 0, 300),
            });
            f.Accept(Load(9));
            Assert.That(f.Stats.Transferred, Is.Zero, "handling costs more than it saves");
        }

        [Test]
        public void WhatNoFacilityTakesLeavesInBulkThroughANearbyTransferStation()
        {
            var f = new WasteFacilities();
            var books = new Books();
            books.Attach(f);
            f.SetSites(new[] { Site(2, WasteFacilityKind.Transfer, 100, 0, 300) });
            Assert.That(f.Accept(Load(10)).Grams, Is.EqualTo(10 * Tonne));
            Assert.That(f.Stats.ExportedInBulk, Is.EqualTo(10 * Tonne));
            long trucks = 10 * f.ExportCentsPerTonne;
            long bulk = books.PaidOn(ExportWasteSink.Line) + books.PaidOn(WasteFacilityRules.HaulLine);
            Assert.That(bulk, Is.LessThan(trucks), "cheaper than the trucks taking it out");

            var far = new WasteFacilities();
            far.SetSites(new[] { Site(2, WasteFacilityKind.Transfer, 30_000, 0, 300) });
            Assert.That(far.Accept(Load(10)).Grams, Is.Zero, "a station 30 km off saves nothing: the trucks take it out");
        }

        [Test]
        public void TheLedgerSendsLoadsToTheFacilitiesFirstAndExportsTheRest()
        {
            var ledger = new WasteLedger();
            var f = new WasteFacilities();
            f.SetSites(new[] { Site(1, WasteFacilityKind.Landfill, 0, 0, 4) });
            ledger.Sinks.Add(f);
            var paid = new List<string>();
            long cost = ledger.Deliver(Load(10), (line, c) => paid.Add($"{line} {c}"));
            Assert.That(f.Filled(1), Is.EqualTo(4 * Tonne));
            Assert.That(cost, Is.EqualTo(6 * ledger.Export.CentsPerTonne), "the 6 t no facility had room for were trucked out");
        }

        [Test]
        public void SmellFadesWithDistanceAndAFilledLandfillSmellsEvenClosed()
        {
            var f = new WasteFacilities();
            f.SetSites(new[] { Site(1, WasteFacilityKind.Landfill, 0, 0, 100, nuisance: 600) });
            Assert.That(f.NuisanceAt(0, 0), Is.EqualTo(100));
            Assert.That(f.NuisanceAt(300, 0), Is.EqualTo(50));
            Assert.That(f.NuisanceAt(700, 0), Is.Zero);
            f.Accept(Load(5));
            f.SetSites(new[] { Site(1, WasteFacilityKind.Landfill, 0, 0, 100, nuisance: 600, working: false) });
            Assert.That(f.NuisanceAt(300, 0), Is.EqualTo(50), "the waste is still there");

            Assert.That(WasteFacilityRules.QualityPenalty(100), Is.EqualTo(WasteFacilityRules.QualityLoss));
            Assert.That(WasteFacilityRules.LandValuePermille(0), Is.EqualTo(1000));
            Assert.That(WasteFacilityRules.LandValuePermille(100), Is.EqualTo(1000 - WasteFacilityRules.LandValueLossPermille));
        }

        [Test]
        public void AServiceBuildingIsASiteByItsTypesWasteTable()
        {
            var type = new ServiceType { Id = "garbage.sorting", Capacity = 150, Waste = new WasteFacilitySpec { Kind = WasteFacilityKind.Recycling, RecoveryPercent = 80 } };
            var half = new ServicePoint { Id = 7, X = 1, Z = 2, Open = true, StaffingBp = 5_000 };
            Assert.That(WasteFacilitySite.From(half, type, out WasteFacilitySite s), Is.True);
            Assert.That(s.CapacityGrams, Is.EqualTo(75 * Tonne), "tonnes a day times the staff at work");
            Assert.That(s.Working, Is.True);

            type.Waste.Kind = WasteFacilityKind.Landfill;
            WasteFacilitySite.From(half, type, out s);
            Assert.That(s.CapacityGrams, Is.EqualTo(150 * Tonne), "a landfill's room is not its staff's");

            half.StaffingBp = 0;
            WasteFacilitySite.From(half, type, out s);
            Assert.That(s.Working, Is.False);
            Assert.That(WasteFacilitySite.From(half, new ServiceType { Id = "garbage.depot" }, out _), Is.False);
        }

        [Test]
        public void ContentDeclaresAFacilityWithAWasteTable()
        {
            var r = new ServiceRegistry();
            var root = new Dictionary<string, object>
            {
                ["categories"] = new List<object> { new Dictionary<string, object> { ["id"] = "garbage", ["name"] = "Waste collection" } },
                ["services"] = new List<object>
                {
                    new Dictionary<string, object>
                    {
                        ["id"] = "garbage.landfill", ["category"] = "garbage", ["demand"] = "waste", ["capacity"] = 500000.0,
                        ["waste"] = new Dictionary<string, object> { ["kind"] = "landfill", ["fee"] = 35.0, ["nuisance"] = 600.0 },
                    },
                },
            };
            ServiceContentReader.Read(r, root, "test");
            ServiceType t = r.Find("garbage.landfill");
            Assert.That(t.Demand, Is.EqualTo(ServiceDemand.Waste));
            Assert.That(t.Waste.Kind, Is.EqualTo(WasteFacilityKind.Landfill));
            Assert.That(t.Waste.FeeCentsPerTonne, Is.EqualTo(3_500));
            Assert.That(t.Waste.NuisanceMetres, Is.EqualTo(600));
            Assert.That(t.Waste.RecoveryPercent, Is.EqualTo(100));
            Assert.That(new ServiceSite { Residents = 10, Households = 4 }.DemandFor(ServiceDemand.Waste), Is.Zero, "city-wide: no home is a client");

            ((Dictionary<string, object>)((Dictionary<string, object>)((List<object>)root["services"])[0])["waste"])["kind"] = "dump";
            Assert.Throws<ServiceContentReader.ContentException>(() => ServiceContentReader.Read(new ServiceRegistry(), root, "test"));
        }

        [Test]
        public void SavedAndReadItGoesOnTheSame()
        {
            WasteFacilitySite[] sites =
            {
                Site(1, WasteFacilityKind.Recycling, 0, 0, 3, recovery: 80, price: 3_000),
                Site(2, WasteFacilityKind.Landfill, 2000, 0, 1000, fee: 3_500),
                Site(3, WasteFacilityKind.Transfer, 300, 0, 300),
            };
            var a = new WasteFacilities();
            a.SetSites(sites);
            a.Accept(Load(9));
            a.NewDay();
            a.Accept(Load(6));

            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) a.Write(w);
            ms.Position = 0;
            var b = new WasteFacilities();
            b.SetSites(sites);
            using (var r = new BinaryReader(ms)) b.Read(r);

            Assert.That(b.Filled(2), Is.EqualTo(a.Filled(2)));
            Assert.That(b.Today(1), Is.EqualTo(a.Today(1)));
            Assert.That(b.Yesterday(3), Is.EqualTo(a.Yesterday(3)));
            Assert.That(b.Stats.CostCents, Is.EqualTo(a.Stats.CostCents));
            Assert.That(b.Stats.Recycled, Is.EqualTo(a.Stats.Recycled));

            a.Accept(Load(7));
            b.Accept(Load(7));
            Assert.That(b.Filled(2), Is.EqualTo(a.Filled(2)));
            Assert.That(b.Stats.CostCents, Is.EqualTo(a.Stats.CostCents));
            Assert.That(b.Stats.Transferred, Is.EqualTo(a.Stats.Transferred));
        }

        [Test]
        public void TheFillOfALandfillPulledDownIsForgotten()
        {
            var f = new WasteFacilities();
            f.SetSites(new[] { Site(1, WasteFacilityKind.Landfill, 0, 0, 100) });
            f.Accept(Load(5));
            f.SetSites(new WasteFacilitySite[0]);
            f.NewDay();
            Assert.That(f.Filled(1), Is.Zero);
        }
    }
}
