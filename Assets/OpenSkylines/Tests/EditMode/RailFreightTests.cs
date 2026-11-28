using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Freight trains (issue #207): the train against its models, where it may
    /// run, how long its wagons take to handle, and the book of goods waiting
    /// for and aboard the trains (first come first served, split when a train
    /// is full, released when their service goes, saved and read back).
    /// </summary>
    public class RailFreightTests
    {
        const int Line = RailFreight.LineNumberBase + 5;
        const long Yard = 77;
        const long Edge = -(1L << 40) - Line;

        static string PackageFolder(string id)
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    string candidate = Path.Combine(d, "Assets", "StreamingAssets", "Packages", id);
                    if (Directory.Exists(candidate)) return candidate;
                }
            }

            Assert.Fail($"{id} not found");
            return null;
        }

        static FreightRoute Route(int trains = 2) => new FreightRoute
        {
            Line = Line, YardKey = Yard, Yard = new MapPoint(100, 200), EdgeKey = Edge, Edge = new MapPoint(-4990, 12), Trains = trains,
        };

        static Consignment Import(long shipment, long kg) => new Consignment
        {
            Shipment = shipment, MassKg = kg, Cargo = CargoClass.General, ToFirm = 3, LinkId = 1 << 20, To = new MapPoint(50, 60), Yard = new MapPoint(100, 200),
            Line = Line, BoardKey = Edge, AlightKey = Yard,
        };

        static Consignment Export(long shipment, long kg, ulong ready = 0) => new Consignment
        {
            Shipment = shipment, MassKg = kg, Cargo = CargoClass.Bulk, ToFirm = -1, LinkId = 1 << 20, Yard = new MapPoint(100, 200),
            Line = Line, BoardKey = Yard, AlightKey = Edge, ReadyTick = ready,
        };

        [Test]
        public void TheFreightTrainIsALocomotiveAndContainerWagonsOfThePack()
        {
            TransitVehicleType t = RailFreight.Train;
            Assert.That(t.Mode, Is.EqualTo(TransitMode.Freight));
            Assert.That(TransitVehicleCatalog.Type(RailFreight.TypeId), Is.SameAs(t));
            Assert.That(TransitVehicleCatalog.ChoicesFor(TransitMode.Freight), Is.Empty, "no passenger line is offered it");
            Assert.That(t.Capacity, Is.EqualTo(0));
            Assert.That(t.Cars, Is.EqualTo(RailFreight.Wagons + 1));
            Assert.That(t.EndCars, Is.EqualTo(1), "a locomotive at the front");
            Assert.That(t.MaxSpeedKmh, Is.LessThan(TransitVehicleCatalog.Type("intercity.loco").MaxSpeedKmh), "slower than the passenger trains");

            using ModPackage package = ModPackage.Open(PackageFolder(TransitVehicleCatalog.VehiclesPack));
            var errors = new List<string>();
            Dictionary<string, AssetDefinition> assets = AssetDefinition.ReadAll(package, errors).ToDictionary(a => AssetDefinition.FullId(package.Id, a.Id));
            Assert.That(errors, Is.Empty);
            AssetDefinition loco = assets[t.AssetId];
            AssetDefinition wagon = assets[t.MiddleAssetId];
            Assert.That(wagon.CargoTonnes * 1000, Is.EqualTo(RailFreight.KgPerWagon).Within(0.5));
            Assert.That(t.LengthMetres, Is.EqualTo((float)(loco.DepthMetres + RailFreight.Wagons * wagon.DepthMetres)).Within(0.01f));
            Assert.That(RailFreight.MaxSpeedKmh, Is.LessThanOrEqualTo(wagon.MaxSpeedKmh));
            Assert.That(RailFreight.TrainKg, Is.EqualTo(960_000));
        }

        [Test]
        public void FreightTrainsRunOnMainLinesWiredOrNotButNotOnHighSpeedOrMetroTrack()
        {
            TransitVehicleType t = RailFreight.Train;
            Assert.That(TrainRoutes.KindOf(TransitMode.Freight), Is.EqualTo(RailKind.Heavy));
            int gauge = TrainRoutes.GaugeOf(t, null);
            byte Lane(RailKind k) => (byte)((int)k + 1);
            Assert.That(TrainRoutes.CanRun(t, gauge, Lane(RailKind.Heavy), gauge, wired: true, thirdRail: false, gaugeChanger: false), Is.True);
            Assert.That(TrainRoutes.CanRun(t, gauge, Lane(RailKind.Commuter), gauge, wired: false, thirdRail: false, gaugeChanger: false), Is.True, "its diesel engine off the wires");
            Assert.That(TrainRoutes.CanRun(t, gauge, Lane(RailKind.HighSpeed), gauge, wired: true, thirdRail: false, gaugeChanger: false), Is.False);
            Assert.That(TrainRoutes.CanRun(t, gauge, Lane(RailKind.Metro), gauge, wired: false, thirdRail: true, gaugeChanger: false), Is.False);
            Assert.That(OutsideLinks.ByRail(TransitMode.Freight), Is.True);
            Assert.That(OutsideLinks.CanLeaveMap(TransitMode.Freight), Is.False, "players' lines are not freight services");
        }

        [Test]
        public void WagonsTakeTimeToHandleAndTheServiceRunsDayAndNight()
        {
            Assert.That(RailFreight.HandlingSeconds(0), Is.EqualTo(0));
            Assert.That(RailFreight.WagonsFor(1), Is.EqualTo(1));
            Assert.That(RailFreight.WagonsFor(RailFreight.KgPerWagon + 1), Is.EqualTo(2));
            Assert.That(RailFreight.HandlingSeconds(RailFreight.TrainKg), Is.EqualTo(5 * 60 + 16 * 30), "shunting, then 16 wagons");
            Assert.That(RailFreight.HandlingSeconds(1), Is.LessThan(RailFreight.HandlingSeconds(RailFreight.TrainKg)));
            Timetable timetable = RailFreight.Timetable();
            Assert.That(timetable.HeadwayAt(ServiceDay.Weekday, 3 * 60), Is.EqualTo(RailFreight.HeadwaySeconds));
            Assert.That(timetable.HeadwayAt(ServiceDay.Sunday, 23 * 60), Is.EqualTo(RailFreight.HeadwaySeconds));
            Assert.That(RailFreight.IsFreightLine(RailFreight.LineNumberFor(12345)), Is.True);
            Assert.That(RailFreight.IsFreightLine(999), Is.False);
        }

        [Test]
        public void GoodsFindTheServiceByTheRailwayEndTheyComeInBy()
        {
            var book = new RailFreightBook();
            book.SetRoutes(new[] { Route() });
            Assert.That(book.TryRoute(new MapPoint(-4989, 13), out FreightRoute r), Is.True);
            Assert.That(r.Line, Is.EqualTo(Line));
            Assert.That(book.TryRoute(new MapPoint(-4900, 12), out _), Is.False, "another railway end");
        }

        [Test]
        public void TrainsLoadFirstComeFirstServedAndSplitWhatDoesNotFit()
        {
            var book = new RailFreightBook();
            book.SetRoutes(new[] { Route() });
            book.Consign(Import(1, 600_000));
            book.Consign(Import(2, 500_000));
            book.Consign(Export(3, 100_000));
            book.Consign(Export(4, 50_000, ready: 100));

            // At the map edge: the imports, the first whole, the second in part.
            Assert.That(book.Load(Line, 0, Edge, 10, RailFreight.TrainKg), Is.EqualTo(RailFreight.TrainKg));
            Assert.That(book.AboardKg(Line, 0), Is.EqualTo(960_000));
            Assert.That(book.Waiting.Count, Is.EqualTo(3));
            Assert.That(book.Waiting[0].Shipment, Is.EqualTo(2), "the rest of shipment 2 keeps its place");
            Assert.That(book.Waiting[0].MassKg, Is.EqualTo(140_000));

            // At the yard: the imports come off; the export ready now goes, the one still on its lorry waits.
            Assert.That(book.KgToUnload(Line, 0, Yard), Is.EqualTo(960_000));
            Assert.That(book.Unload(Line, 0, Yard, 500), Is.EqualTo(960_000));
            Assert.That(book.Load(Line, 0, Yard, 50, RailFreight.TrainKg), Is.EqualTo(100_000));
            Assert.That(book.Load(Line, 0, Yard, 100, RailFreight.TrainKg), Is.EqualTo(50_000), "loaded as the train leaves");

            var off = new List<FreightUnloaded>();
            var splits = new List<long>();
            book.TakeUnloaded(off, splits);
            Assert.That(off.Select(o => o.Goods.Shipment), Is.EqualTo(new long[] { 1, 2 }));
            Assert.That(off.All(o => o.Tick == 500 && !o.Released), Is.True);
            Assert.That(splits, Is.EqualTo(new long[] { 2 }), "one more part of shipment 2 to come");
            Assert.That(book.Stats.Splits, Is.EqualTo(1));

            // The second train takes the rest of shipment 2.
            Assert.That(book.Load(Line, 1, Edge, 20, RailFreight.TrainKg), Is.EqualTo(140_000));
            Assert.That(book.WaitingKg(Line), Is.EqualTo(0));
        }

        [Test]
        public void GoodsOfAServiceThatWentAreReleasedNotLost()
        {
            var book = new RailFreightBook();
            book.SetRoutes(new[] { Route(trains: 2) });
            book.Consign(Import(1, 10_000));
            book.Consign(Export(2, 20_000));
            book.Load(Line, 1, Edge, 0, RailFreight.TrainKg);

            // One train fewer: the goods aboard the second are released.
            book.SetRoutes(new[] { Route(trains: 1) });
            var off = new List<FreightUnloaded>();
            book.TakeUnloaded(off, null);
            Assert.That(off.Count, Is.EqualTo(1));
            Assert.That(off[0].Released, Is.True);
            Assert.That(off[0].Goods.Shipment, Is.EqualTo(1));

            // No service any more: the goods waiting at the yard are released too.
            book.SetRoutes(new FreightRoute[0]);
            off.Clear();
            book.TakeUnloaded(off, null);
            Assert.That(off.Select(o => o.Goods.Shipment), Is.EqualTo(new long[] { 2 }));
            Assert.That(book.Waiting, Is.Empty);
            Assert.That(book.Stats.Released, Is.EqualTo(2));
        }

        [Test]
        public void TheBookReadsBackAsItWasWritten()
        {
            var book = new RailFreightBook();
            book.SetRoutes(new[] { Route() });
            book.Consign(Import(1, 700_000));
            book.Consign(Import(2, 400_000));
            book.Consign(Export(3, 30_000, ready: 9));
            book.Load(Line, 1, Edge, 0, RailFreight.TrainKg);
            book.AddLorry(42, Export(4, 9_000));

            byte[] Bytes(RailFreightBook b)
            {
                using var stream = new MemoryStream();
                using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true)) b.Write(w);
                return stream.ToArray();
            }

            byte[] saved = Bytes(book);
            var loaded = new RailFreightBook();
            loaded.SetRoutes(new[] { Route() });
            using (var r = new BinaryReader(new MemoryStream(saved))) loaded.Read(r);
            Assert.That(Bytes(loaded), Is.EqualTo(saved));
            Assert.That(loaded.AboardKg(Line, 1), Is.EqualTo(RailFreight.TrainKg));
            Assert.That(loaded.TakeLorry(42, out Consignment lorry), Is.True);
            Assert.That(lorry.Shipment, Is.EqualTo(4));

            // Both go on alike.
            Assert.That(loaded.Load(Line, 0, Edge, 5, RailFreight.TrainKg), Is.EqualTo(book.Load(Line, 0, Edge, 5, RailFreight.TrainKg)));
        }
    }
}
