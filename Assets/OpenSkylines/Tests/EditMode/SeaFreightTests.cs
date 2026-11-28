using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Transit;
using PortBudget = OpenSkylines.Core.Transport.PortBudget;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Cargo ships (issue #216): the feeder against its model, the cranes'
    /// time, which port each sea link's service goes to, and the ships' round
    /// (in at the sea link, at anchor while the berths are taken, worked at the
    /// berth, out again) carrying the economy's goods in the freight book,
    /// saved and read back.
    /// </summary>
    public class SeaFreightTests
    {
        const int LinkId = (2 << 20) + 3;
        static readonly MapPoint Quay = new MapPoint(1200, -800);

        static ulong Ticks(long seconds) => (ulong)seconds * SimConstants.TicksPerSecond;

        static CargoPort Port(int berths = 1, MapPoint? at = null) => CargoPort.At(at ?? Quay, berths);

        static ExternalLinkView SeaLink(int id = LinkId, MapPoint? at = null, long capacity = SeaLinkCapacity.KgPerCargoBerthPerDay) =>
            new ExternalLinkView { Id = id, Mode = TransportMode.Sea, Position = at ?? Quay, CapacityKgPerDay = capacity, CommutersPerDay = -1 };

        static SeaService Service(int id = LinkId, int berths = 1, int ships = 1, int voyageSeconds = 600) => new SeaService
        {
            Line = SeaFreight.LineNumberFor(id), LinkId = id, Link = Quay, Port = Port(berths), Ships = ships, VoyageSeconds = voyageSeconds,
        };

        static Consignment Import(SeaService s, long shipment, long kg) => new Consignment
        {
            Shipment = shipment, MassKg = kg, Cargo = CargoClass.General, ToFirm = 4, LinkId = s.LinkId, To = new MapPoint(10, 10), Yard = s.Port.Gate,
            Line = s.Line, BoardKey = SeaFreight.LinkKeyFor(s.Line), AlightKey = s.Port.Key,
        };

        static Consignment Export(SeaService s, long shipment, long kg, ulong ready = 0) => new Consignment
        {
            Shipment = shipment, MassKg = kg, Cargo = CargoClass.Bulk, ToFirm = -1, LinkId = s.LinkId, Yard = s.Port.Gate,
            Line = s.Line, BoardKey = s.Port.Key, AlightKey = SeaFreight.LinkKeyFor(s.Line), ReadyTick = ready,
        };

        static List<FreightUnloaded> Off(SeaFreightFleet fleet)
        {
            var off = new List<FreightUnloaded>();
            fleet.Book.TakeUnloaded(off, null);
            return off;
        }

        static CargoShip Ship(SeaFreightFleet fleet, int index = 0)
        {
            foreach (CargoShip c in fleet.Ships)
            {
                if (c.Index == index) return c;
            }

            Assert.Fail($"no ship {index}");
            return default;
        }

        [Test]
        public void TheShipIsTheContainerFeederOfThePack()
        {
            string toml = File.ReadAllText(Path.Combine(PackPath("core.europe-vehicles"), "assets", "container-feeder", "asset.toml"));
            StringAssert.Contains("cargo_t = 12000.0", toml);
            StringAssert.Contains("depth_m = 140.0", toml);
            StringAssert.Contains("mode = \"water\"", toml);
            Assert.AreEqual("core.europe-vehicles/container-feeder", SeaFreight.AssetId);
            Assert.AreEqual(12_000_000, SeaFreight.ShipKg);
            Assert.AreEqual(1000, SeaFreight.MovesFor(SeaFreight.ShipKg), "1 000 containers of 12 t");
            Assert.Less(SeaFreight.SpeedMetresPerHour, 33_000, "service speed below the model's top speed");
        }

        static string PackPath(string id)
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

        [Test]
        public void TheCranesTakeTimeByContainersMoved()
        {
            Assert.AreEqual(0, SeaFreight.HandlingSeconds(0, 2, 90));
            Assert.AreEqual(90, SeaFreight.HandlingSeconds(1, 2, 90), "one container, one lift");
            Assert.AreEqual(90, SeaFreight.HandlingSeconds(24_000, 2, 90), "two containers, two cranes at once");
            Assert.AreEqual(180, SeaFreight.HandlingSeconds(36_000, 2, 90), "three containers: one crane lifts twice");
            Assert.AreEqual(500 * 90, SeaFreight.HandlingSeconds(SeaFreight.ShipKg, 2, 90));
            CargoPort port = Port();
            Assert.AreEqual(2 * SeaFreight.MooringMinutes * 60, SeaFreight.BerthSeconds(0, 0, port), "an empty ship still moors and leaves");
            Assert.AreEqual(2 * SeaFreight.MooringMinutes * 60 + 90 + 90, SeaFreight.BerthSeconds(12_000, 12_000, port));
        }

        [Test]
        public void EachSeaLinkGoesToTheNearestPortDeepEnough()
        {
            var near = new MapPoint(1000, 0);
            var far = new MapPoint(5000, 0);
            CargoPort shallow = CargoPort.At(new MapPoint(900, 0), 2);
            shallow.DepthMetres = 6f; // a feeder draws 8.5 m
            CargoPort deep = CargoPort.At(near, 1);
            deep.DepthMetres = 12f;
            CargoPort other = CargoPort.At(far, 3);
            var links = new List<ExternalLinkView>
            {
                SeaLink(10, new MapPoint(800, 0)),
                SeaLink(11, far),
                SeaLink(12, new MapPoint(0, 0), capacity: -1), // a ferry port: no freight
                new ExternalLinkView { Id = 13, Mode = TransportMode.Road, Position = near },
            };

            List<SeaService> services = SeaFreight.Services(new[] { shallow, deep, other }, links);
            Assert.AreEqual(2, services.Count);
            Assert.AreEqual(SeaFreight.LineNumberFor(10), services[0].Line);
            Assert.AreEqual(deep.Key, services[0].Port.Key, "the shallower, nearer port cannot take the ship");
            Assert.AreEqual(SeaFreight.VoyageSeconds(200 * SeaFreight.DetourMilli / 1000), services[0].VoyageSeconds);
            Assert.AreEqual(SeaFreight.ShipsFor(1), services[0].Ships);
            Assert.AreEqual(other.Key, services[1].Port.Key);
            Assert.AreEqual(SeaFreight.VoyageSeconds(SeaFreight.InMapMetres), services[1].VoyageSeconds, "a link at its port: the default voyage in the map");
            Assert.AreEqual(SeaFreight.ShipsFor(3), services[1].Ships);

            List<SeaService> laned = SeaFreight.Services(new[] { other }, new[] { SeaLink(11, far) }, (l, p) => 52_000);
            Assert.AreEqual(SeaFreight.VoyageSeconds(52_000), laned[0].VoyageSeconds, "where the lane leaves the map");
            Assert.AreEqual(2 * 3600, laned[0].VoyageSeconds, "52 km at 26 km/h");

            Assert.IsEmpty(SeaFreight.Services(new[] { shallow }, links), "no port deep enough: no service");
            Assert.IsEmpty(SeaFreight.Services(new CargoPort[0], links));
        }

        [Test]
        public void SeaLinksStandForTheirPortsWhenThePortsSayNothingMore()
        {
            List<CargoPort> ports = CargoPort.FromLinks(new[]
            {
                SeaLink(5, new MapPoint(1, 2), 3 * SeaLinkCapacity.KgPerCargoBerthPerDay),
                SeaLink(4, new MapPoint(3, 4), -1),
                SeaLink(3, new MapPoint(5, 6)),
            });
            Assert.AreEqual(2, ports.Count);
            Assert.AreEqual(new MapPoint(5, 6), ports[0].Quay, "by link id");
            Assert.AreEqual(1, ports[0].Berths);
            Assert.AreEqual(3, ports[1].Berths);
            Assert.AreEqual(SeaFreight.CranesPerBerth, ports[1].CranesPerBerth);
            Assert.IsTrue(ports[1].Takes(SeaFreight.DraughtMetres), "not surveyed: taken as deep enough");
            Assert.GreaterOrEqual(ports[0].Key, 0);
            Assert.AreNotEqual(ports[0].Key, ports[1].Key);
        }

        [Test]
        public void AnImportComesInByShipAndOffAtThePort()
        {
            var fleet = new SeaFreightFleet();
            SeaService s = Service();
            Assert.IsTrue(fleet.SetServices(new[] { s }, 0));
            Assert.IsFalse(fleet.SetServices(new[] { s }, 5), "the same services change nothing");
            Assert.IsTrue(fleet.Book.TryRoute(Quay, out FreightRoute route));
            Assert.AreEqual(s.Line, route.Line);
            Assert.AreEqual(SeaFreight.LorryGates, fleet.Book.LorryGatesAt(s.Port.Gate));

            fleet.Book.Consign(Import(s, 1, 24_000));
            CargoShip ship = Ship(fleet);
            Assert.AreEqual(ShipPhase.Away, ship.Phase);
            ulong atLink = ship.UntilTick;

            fleet.Advance(atLink);
            ship = Ship(fleet);
            Assert.AreEqual(ShipPhase.Inbound, ship.Phase);
            Assert.AreEqual(24_000, fleet.Book.AboardKg(s.Line, 0), "loaded as it came in");

            ulong atPort = atLink + Ticks(s.VoyageSeconds);
            Assert.AreEqual(atPort, ship.UntilTick);
            fleet.Advance(atPort);
            ship = Ship(fleet);
            Assert.AreEqual(ShipPhase.Berthed, ship.Phase);
            List<FreightUnloaded> off = Off(fleet);
            Assert.AreEqual(1, off.Count);
            Assert.AreEqual(1, off[0].Goods.Shipment);
            Assert.AreEqual(atPort + Ticks(SeaFreight.MooringMinutes * 60 + 90), off[0].Tick, "off once moored and the two containers lifted");
            Assert.AreEqual(atPort + Ticks(SeaFreight.BerthSeconds(24_000, 0, s.Port)), ship.UntilTick);
            Assert.AreEqual(1, fleet.Berthed(s.Port.Key));
            Assert.AreEqual(1, fleet.Stats.PortCalls);
            Assert.AreEqual(24_000, fleet.Stats.KgOff);
        }

        /// <summary>Issue #570: each call at the port pays its harbour dues, by the call and the tonnes lifted, once.</summary>
        [Test]
        public void EachCallPaysTheHarbourDues()
        {
            var fleet = new SeaFreightFleet();
            SeaService s = Service();
            fleet.SetServices(new[] { s }, 0);
            fleet.Book.Consign(Import(s, 1, 24_000));
            var budget = new MunicipalBudget(new FixedFiscalRules(), Core.Calendar.GameCalendar.DefaultStartMs);
            var calls = new List<(int line, long off, long on)>();
            fleet.Called = (service, off, on) =>
            {
                calls.Add((service.Line, off, on));
                budget.Receive(PortBudget.DuesLine, PortBudget.CargoCallDues(off, on));
            };

            ulong atPort = Ship(fleet).UntilTick + Ticks(s.VoyageSeconds);
            fleet.Advance(atPort);
            fleet.Advance(atPort + Ticks(60)); // still alongside: no second call
            Assert.That(calls, Is.EqualTo(new[] { (s.Line, 24_000L, 0L) }));
            Assert.AreEqual(PortBudget.CallDuesCents + 24 * PortBudget.DuesCentsPerTonne, budget.Current.Income[PortBudget.DuesLine]);
            Assert.That(PortBudget.CargoCallDues(12_000_000, 12_000_000), Is.EqualTo(PortBudget.CallDuesCents + 24_000 * PortBudget.DuesCentsPerTonne), "a full feeder each way");
        }

        [Test]
        public void AnExportGoesOutOnTheNextShipAndLeavesAtTheSeaLink()
        {
            var fleet = new SeaFreightFleet();
            SeaService s = Service();
            fleet.SetServices(new[] { s }, 0);
            ulong atLink = Ship(fleet).UntilTick;
            ulong atPort = atLink + Ticks(s.VoyageSeconds);

            fleet.Book.Consign(Export(s, 7, 30_000, ready: atPort + 10));
            fleet.Advance(atPort);
            Assert.AreEqual(0, fleet.Book.AboardKg(s.Line, 0), "not ready when the ship came alongside");
            ulong leaves = Ship(fleet).UntilTick;
            fleet.Advance(leaves);
            Assert.AreEqual(30_000, fleet.Book.AboardKg(s.Line, 0), "handed in while it was worked: it goes too");
            Assert.AreEqual(ShipPhase.Outbound, Ship(fleet).Phase);
            Assert.AreEqual(0, fleet.Berthed(s.Port.Key));

            ulong outAt = leaves + Ticks(s.VoyageSeconds);
            fleet.Advance(outAt);
            List<FreightUnloaded> off = Off(fleet);
            Assert.AreEqual(1, off.Count);
            Assert.AreEqual(7, off[0].Goods.Shipment);
            Assert.AreEqual(outAt, off[0].Tick, "off the map at the sea link");
            Assert.IsFalse(off[0].Goods.IsImport);
            Assert.AreEqual(ShipPhase.Away, Ship(fleet).Phase);
            Assert.AreEqual(outAt + Ticks(SeaFreight.AwaySeconds), Ship(fleet).UntilTick);
            Assert.AreEqual(1, fleet.Stats.Voyages);
        }

        [Test]
        public void ShipsWaitAtAnchorWhileTheBerthsAreTaken()
        {
            var fleet = new SeaFreightFleet();
            SeaService s = Service(ships: 2, voyageSeconds: 60);
            fleet.SetServices(new[] { s }, 0);
            CargoShip first = Ship(fleet, 0), second = Ship(fleet, 1);
            Assert.Less(first.UntilTick, second.UntilTick, "spread over the round");

            // A full ship in and a full ship out keep the first at the berth when the second comes.
            fleet.Book.Consign(Import(s, 1, SeaFreight.ShipKg));
            fleet.Book.Consign(Export(s, 3, SeaFreight.ShipKg));
            fleet.Advance(first.UntilTick);
            fleet.Book.Consign(Import(s, 2, 12_000));
            fleet.Advance(second.UntilTick);
            ulong secondAtPort = second.UntilTick + Ticks(60);
            fleet.Advance(secondAtPort);
            Assert.AreEqual(ShipPhase.Berthed, Ship(fleet, 0).Phase);
            Assert.AreEqual(ShipPhase.AtAnchor, Ship(fleet, 1).Phase);
            Assert.AreEqual(ulong.MaxValue, Ship(fleet, 1).UntilTick);
            Assert.AreEqual(1, fleet.AtAnchor(s.Port.Key));
            Assert.AreEqual(1, fleet.Stats.AnchorWaits);

            ulong firstLeaves = Ship(fleet, 0).UntilTick;
            fleet.Advance(firstLeaves);
            Assert.AreEqual(ShipPhase.Outbound, Ship(fleet, 0).Phase);
            Assert.AreEqual(ShipPhase.Berthed, Ship(fleet, 1).Phase, "takes the berth as it frees");
            Assert.AreEqual(firstLeaves, Ship(fleet, 1).SinceTick);
            Assert.AreEqual((long)((firstLeaves - secondAtPort) / SimConstants.TicksPerSecond), fleet.Stats.AnchorSeconds);
        }

        [Test]
        public void AFullShipLeavesTheRestForTheNext()
        {
            var fleet = new SeaFreightFleet();
            SeaService s = Service();
            fleet.SetServices(new[] { s }, 0);
            fleet.Book.Consign(Import(s, 1, SeaFreight.ShipKg - 1000));
            fleet.Book.Consign(Import(s, 2, 5000));
            fleet.Advance(Ship(fleet).UntilTick);
            Assert.AreEqual(SeaFreight.ShipKg, fleet.Book.AboardKg(s.Line, 0));
            Assert.AreEqual(4000, fleet.Book.WaitingKg(s.Line));
            var off = new List<FreightUnloaded>();
            var splits = new List<long>();
            fleet.Book.TakeUnloaded(off, splits);
            CollectionAssert.AreEqual(new[] { 2L }, splits);
        }

        [Test]
        public void GoodsOfAServiceThatWentAreHandedOn()
        {
            var fleet = new SeaFreightFleet();
            SeaService s = Service();
            fleet.SetServices(new[] { s }, 0);
            fleet.Book.Consign(Import(s, 1, 1000));
            fleet.Advance(Ship(fleet).UntilTick);
            fleet.Book.Consign(Export(s, 2, 2000));
            Assert.IsTrue(fleet.SetServices(new SeaService[0], 100));
            Assert.IsEmpty(fleet.Ships);
            List<FreightUnloaded> off = Off(fleet);
            Assert.AreEqual(2, off.Count);
            Assert.IsTrue(off[0].Released && off[1].Released);
            Assert.IsFalse(fleet.Book.TryRoute(Quay, out _));
        }

        [Test]
        public void AChangedServiceStartsItsShipsAgainAndOthersKeepTheirs()
        {
            var fleet = new SeaFreightFleet();
            SeaService a = Service(LinkId), b = Service(LinkId + 1);
            b.Link = new MapPoint(-50, -50);
            fleet.SetServices(new[] { a, b }, 0);
            fleet.Advance(fleet.Ships[0].UntilTick);
            CargoShip keptA = fleet.Ships[0];
            Assert.AreEqual(ShipPhase.Inbound, keptA.Phase);

            b.VoyageSeconds = 1200;
            fleet.SetServices(new[] { b, a }, 1000);
            Assert.AreEqual(keptA.Phase, fleet.Ships[0].Phase);
            Assert.AreEqual(keptA.UntilTick, fleet.Ships[0].UntilTick);
            Assert.AreEqual(ShipPhase.Away, fleet.Ships[1].Phase);
            Assert.AreEqual(1000, fleet.Ships[1].SinceTick);
        }

        [Test]
        public void SavedShipsAndGoodsCarryOnAsTheyWould()
        {
            SeaFreightFleet Run(bool saveHalfway)
            {
                var fleet = new SeaFreightFleet();
                SeaService s = Service(ships: 2, voyageSeconds: 900);
                fleet.SetServices(new[] { s }, 0);
                long id = 0;
                for (ulong t = 0; t < Ticks(8 * 24 * 3600); t += Ticks(3 * 3600))
                {
                    fleet.Book.Consign(Import(s, ++id, 150_000));
                    fleet.Book.Consign(Export(s, ++id, 90_000, t));
                    fleet.Advance(t);
                    if (saveHalfway && t == Ticks(4 * 24 * 3600))
                    {
                        var stream = new MemoryStream();
                        fleet.Write(new BinaryWriter(stream));
                        stream.Position = 0;
                        var loaded = new SeaFreightFleet();
                        loaded.Read(new BinaryReader(stream));
                        Assert.IsFalse(loaded.SetServices(new[] { s }, t), "the saved services are the services");
                        fleet = loaded;
                    }
                }

                return fleet;
            }

            SeaFreightFleet straight = Run(false), reloaded = Run(true);
            Assert.Greater(straight.Stats.PortCalls, 2);
            Assert.Greater(straight.Stats.Voyages, 2);
            Assert.AreEqual(straight.Stats.PortCalls, reloaded.Stats.PortCalls);
            Assert.AreEqual(straight.Stats.KgOff, reloaded.Stats.KgOff);
            Assert.AreEqual(straight.Stats.KgOn, reloaded.Stats.KgOn);
            Assert.AreEqual(straight.Stats.AnchorSeconds, reloaded.Stats.AnchorSeconds);
            Assert.AreEqual(straight.Book.Stats.KgCarried, reloaded.Book.Stats.KgCarried);
            Assert.AreEqual(straight.Book.Waiting.Count, reloaded.Book.Waiting.Count);
            Assert.AreEqual(straight.Ships.Count, reloaded.Ships.Count);
            for (int i = 0; i < straight.Ships.Count; i++)
            {
                Assert.AreEqual(straight.Ships[i].Phase, reloaded.Ships[i].Phase);
                Assert.AreEqual(straight.Ships[i].UntilTick, reloaded.Ships[i].UntilTick);
            }

            var a = new MemoryStream();
            straight.Write(new BinaryWriter(a));
            var b = new MemoryStream();
            reloaded.Write(new BinaryWriter(b));
            CollectionAssert.AreEqual(a.ToArray(), b.ToArray(), "bit for bit the same");
        }

        [Test]
        public void ANewerLayoutIsRefused()
        {
            var stream = new MemoryStream();
            new BinaryWriter(stream).Write((byte)(SeaFreightFleet.SaveVersion + 1));
            stream.Position = 0;
            Assert.Throws<InvalidDataException>(() => new SeaFreightFleet().Read(new BinaryReader(stream)));
        }
    }
}
