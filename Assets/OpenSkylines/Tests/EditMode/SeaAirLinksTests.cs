using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;

namespace OpenSkylines.Tests
{
    /// <summary>Ports' sea lanes and airports' air routes as external connections (issue #223). Plain C#.</summary>
    public class SeaAirLinksTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);

        [Test]
        public void APortCarriesByItsBerths()
        {
            Assert.That(SeaLinkCapacity.FreightKgPerDay(2), Is.EqualTo(6_000_000), "two cargo berths of 3 000 t a day");
            Assert.That(SeaLinkCapacity.FreightKgPerDay(0), Is.LessThan(0), "no cargo berth: no freight");
            Assert.That(SeaLinkCapacity.PassengersPerDay(3), Is.EqualTo(6_000));
            Assert.That(SeaLinkCapacity.PassengersPerDay(0), Is.LessThan(0));

            var view = new ExternalLinkView { Mode = TransportMode.Sea };
            SeaLinkCapacity.Apply(ref view, new PortSite { CargoBerths = 1, PassengerBerths = 1 });
            Assert.That(view.CapacityKgPerDay, Is.EqualTo(SeaLinkCapacity.KgPerCargoBerthPerDay));
            Assert.That(view.CommutersPerDay, Is.EqualTo(SeaLinkCapacity.PassengersPerBerthPerDay));

            // Ferry passengers are travellers, not in-commuters.
            Assert.That(new ExternalLink { View = view }.CarriesCommuters, Is.False);
        }

        [Test]
        public void AnAirportCarriesByItsRunways()
        {
            var airfield = new AirportSite { Runways = 1, LongestRunwayM = 600 };
            Assert.That(AirLinkCapacity.FreightKgPerDay(airfield), Is.LessThan(0), "no airliner lands on 600 m");
            Assert.That(AirLinkCapacity.PassengersPerDay(airfield), Is.LessThan(0));

            var regional = new AirportSite { Runways = 1, LongestRunwayM = 1_500 };
            // 40 movements x 200 kg; 20 landings x 50 seats x 80 %.
            Assert.That(AirLinkCapacity.FreightKgPerDay(regional), Is.EqualTo(8_000));
            Assert.That(AirLinkCapacity.PassengersPerDay(regional), Is.EqualTo(800));

            var main = new AirportSite { Runways = 2, LongestRunwayM = 3_000 };
            // 2 x 300 movements x 3 t; 300 landings x 200 seats x 80 %.
            Assert.That(AirLinkCapacity.FreightKgPerDay(main), Is.EqualTo(1_800_000));
            Assert.That(AirLinkCapacity.PassengersPerDay(main), Is.EqualTo(48_000));
            Assert.That(AirLinkCapacity.PassengersPerDay(new AirportSite { Runways = 2, LongestRunwayM = 3_000, TerminalPassengersPerDay = 20_000 }),
                Is.EqualTo(10_000), "the terminals take 20 000 a day both ways: 10 000 coming in");

            var view = new ExternalLinkView { Mode = TransportMode.Air };
            AirLinkCapacity.Apply(ref view, main);
            Assert.That(new ExternalLink { View = view }.CarriesCommuters, Is.False);
        }

        /// <summary>A map of 10 x 8 cells: land, with the sea in the columns from <paramref name="seaFrom"/> on, and a lake at (2..3, 3..4).</summary>
        static bool Coast(int x, int z, int seaFrom) => x >= seaFrom || (x >= 2 && x <= 3 && z >= 3 && z <= 4);

        [Test]
        public void ASeaLaneLeavesByTheNearestEdgeOverTheSea()
        {
            // A port on the quay at column 6, the sea from column 7: the lane starts in the first sea cell
            // next to it (row-major: (7, 3)) and goes out east.
            Assert.That(SeaLanes.TryFindExit(10, 8, (x, z) => Coast(x, z, 7), 6, 4, 2, out int col, out int row), Is.True);
            Assert.That((col, row), Is.EqualTo((9, 3)));

            // The same water gives the same exit.
            SeaLanes.TryFindExit(10, 8, (x, z) => Coast(x, z, 7), 6, 4, 2, out int again, out int againRow);
            Assert.That((again, againRow), Is.EqualTo((col, row)));

            // A port on the lake has no sea lane; nor one too far from any water.
            Assert.That(SeaLanes.TryFindExit(10, 8, (x, z) => Coast(x, z, 7), 1, 3, 1, out _, out _), Is.False, "the lake does not reach the edge");
            Assert.That(SeaLanes.TryFindExit(10, 8, (x, z) => Coast(x, z, 9), 5, 0, 1, out _, out _), Is.False, "the sea is out of reach");

            // A bay that opens to the edge only far along: the lane follows the water.
            bool Bay(int x, int z) => (z == 4 && x >= 3 && x <= 7) || (x == 7 && z >= 4);
            Assert.That(SeaLanes.TryFindExit(10, 8, Bay, 3, 5, 1, out col, out row), Is.True);
            Assert.That((col, row), Is.EqualTo((7, 7)));
        }

        static GoodsCatalog Goods()
        {
            var c = new GoodsCatalog();
            c.Add(new GoodDef { Id = "grain", Sector = GoodSector.Primary, Cargo = CargoClass.Bulk, WorldPriceCents = 230_00 });
            var farm = new IndustryDef { Id = "farm", LandUse = "agricultural", SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 2 };
            farm.Outputs.Add(new GoodRate(0, 1000));
            c.Add(farm);
            return c;
        }

        static (EconomyWorld world, Firm farm) Farm(params ExternalLinkView[] links)
        {
            GoodsCatalog c = Goods();
            var connections = new FixedConnections();
            connections.Set(links);
            var services = new EconomyServices { Households = new SyntheticHouseholds(0, new MapPoint(0, 0), 1500, 3), Sites = new VirtualSites(), Connections = connections };
            var w = new EconomyWorld(c, new FixedFiscalRules(), services, 3, Start);
            ((VirtualSites)services.Sites).TryFindSite("agricultural", 0, 100, null, new MapPoint(100, 0), out FirmSite site);
            Firm farm = w.Found(c.Industry("farm"), site);
            for (int i = 0; i < 2; i++) farm.Employees.Add(new Employee { PersonId = -10 - i, HouseholdId = -1, Skill = SkillLevel.Basic, RegionId = -1 });
            farm.Stock[0] = 50_000;
            long now = w.NowMs;
            for (int h = 0; h < 24; h++) w.Step(now += EconomyMath.MsPerHour);
            return (w, farm);
        }

        [Test]
        public void BulkGoesBySeaButNotByAir()
        {
            var port = new ExternalLinkView { Id = 2 << 20, Mode = TransportMode.Sea, Position = new MapPoint(3000, 0) };
            SeaLinkCapacity.Apply(ref port, new PortSite { CargoBerths = 1 });
            var road = new ExternalLinkView { Id = 1, Mode = TransportMode.Road, Position = new MapPoint(-3000, 0) };
            (EconomyWorld bySea, Firm farm) = Farm(road, port);
            long bySeaKg = bySea.Links.Single(l => l.Id == port.Id).UsedKgToday;
            Assert.That(bySeaKg, Is.GreaterThan(0), "sea freight is cheaper: the grain goes by the port");
            Assert.That(bySea.Links.Single(l => l.Id == 1).UsedKgToday, Is.LessThan(bySeaKg));
            Assert.That(farm.Stock[0], Is.LessThan(50_000));

            var airport = new ExternalLinkView { Id = 3 << 20, Mode = TransportMode.Air, Position = new MapPoint(500, 0) };
            AirLinkCapacity.Apply(ref airport, new AirportSite { Runways = 1, LongestRunwayM = 3_000 });
            (EconomyWorld byAir, _) = Farm(airport);
            Assert.That(byAir.Links.Single().UsedKgToday, Is.EqualTo(0), "grain is not worth flying");
        }

        static Gateway Gate(GatewayKind kind, int id, int x) => new Gateway { Kind = kind, Id = id, Position = new MapPoint(x, 0) };

        [Test]
        public void HotelGuestsFlyInButDayVisitorsDoNot()
        {
            var land = new List<Gateway> { Gate(GatewayKind.Road, 1, -4000), Gate(GatewayKind.Rail, 2, 0) };
            var all = new List<Gateway>(land) { Gate(GatewayKind.Sea, 2 << 20, 2000), Gate(GatewayKind.Air, 3 << 20, 5000) };
            var kinds = new Dictionary<GatewayKind, int>();
            for (ulong d = 0; d < 1300; d++)
            {
                Assert.That(OutsideVisitors.PickKind(land, d, staying: true), Is.EqualTo(OutsideVisitors.PickKind(land, d)), "no port or airport: as before");
                Assert.That(OutsideVisitors.PickKind(all, d), Is.Not.EqualTo(GatewayKind.Air).And.Not.EqualTo(GatewayKind.Sea), "nobody flies in for a day out");
                GatewayKind k = OutsideVisitors.PickKind(all, d, staying: true);
                kinds[k] = kinds.TryGetValue(k, out int n) ? n + 1 : 1;
            }

            // Of 130 shares: road 70, rail 20, sea 7, air 33 (ten times over).
            Assert.That(kinds[GatewayKind.Air], Is.EqualTo(330));
            Assert.That(kinds[GatewayKind.Sea], Is.EqualTo(70));
            Assert.That(kinds[GatewayKind.Road], Is.EqualTo(700));

            var moves = new List<GuestMove>();
            for (int p = 1; p <= 200; p++) moves.Add(new GuestMove { PartyId = p, FirmId = 7, Hotel = new MapPoint(1000, 0), Guests = 2, Arriving = true });
            var trips = new List<VisitorTrip>();
            int planned = OutsideVisitors.PlanHotelGuests(20_000, 42u, 1, moves, all, trips);
            Assert.That(planned, Is.EqualTo(200));
            List<VisitorTrip> flown = trips.Where(t => t.Gateway.Kind == GatewayKind.Air).ToList();
            Assert.That(flown.Count, Is.GreaterThan(20));
            Assert.That(flown.All(t => !t.Car && t.Gateway.Id == 3 << 20 && t.Inbound), Is.True, "they land at the airport and come on without a car");
            Assert.That(trips.Count(t => t.Gateway.Kind == GatewayKind.Sea), Is.GreaterThan(0));
        }

        [Test]
        public void FixedSitesReportWhatTheyWereGiven()
        {
            var sites = new FixedSeaAirSites();
            int before = sites.Version;
            sites.Set(new[] { new PortSite { Position = new MapPoint(1, 2), CargoBerths = 2 } }, new[] { new AirportSite { Runways = 1, LongestRunwayM = 2_000 } });
            Assert.That(sites.Version, Is.Not.EqualTo(before));
            var ports = new List<PortSite>();
            var airports = new List<AirportSite>();
            sites.GetPorts(ports);
            sites.GetAirports(airports);
            Assert.That(ports.Single().CargoBerths, Is.EqualTo(2));
            Assert.That(airports.Single().LongestRunwayM, Is.EqualTo(2_000));
        }
    }
}
