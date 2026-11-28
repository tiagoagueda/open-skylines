using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Territory;

namespace OpenSkylines.Tests
{
    /// <summary>Neighbouring municipalities trade with the city as regions, through the links nearest them (issue #304). Plain C#.</summary>
    public class NeighbourTradeTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);

        static GoodsCatalog Grain()
        {
            var c = new GoodsCatalog();
            c.Add(new GoodDef { Id = "grain", Sector = GoodSector.Primary, Cargo = CargoClass.Bulk, WorldPriceCents = 230_00 });
            var farm = new IndustryDef { Id = "farm", LandUse = "agricultural", SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 2 };
            farm.Outputs.Add(new GoodRate(0, 1000));
            c.Add(farm);
            return c;
        }

        /// <summary>Four neighbours (north 2, east 3, south 4, west 5) and a road leaving the map on each side.</summary>
        static NeighbourRegionView[] Around(int northPopulation = 10_000) => new[]
        {
            new NeighbourRegionView { Territory = 2, Name = "North", Population = northPopulation, Jobs = northPopulation * 2 / 5, UnemploymentPermille = 65, HasAnchor = true, Anchor = new MapPoint(0, 5000) },
            new NeighbourRegionView { Territory = 3, Name = "East", Population = 20_000, Jobs = 8_000, UnemploymentPermille = 65, HasAnchor = true, Anchor = new MapPoint(5000, 0) },
            new NeighbourRegionView { Territory = 4, Name = "South", Population = 30_000, Jobs = 12_000, UnemploymentPermille = 165, HasAnchor = true, Anchor = new MapPoint(0, -5000) },
            new NeighbourRegionView { Territory = 5, Name = "West", Population = 40_000, Jobs = 16_000, UnemploymentPermille = 65, HasAnchor = true, Anchor = new MapPoint(-5000, 0) },
        };

        static EconomyWorld World(out FixedConnections connections, out Firm farm)
        {
            GoodsCatalog c = Grain();
            connections = new FixedConnections();
            connections.Set(new[]
            {
                new ExternalLinkView { Id = 1, Mode = TransportMode.Road, Position = new MapPoint(0, 5000) },
                new ExternalLinkView { Id = 2, Mode = TransportMode.Road, Position = new MapPoint(5000, 100) },
                new ExternalLinkView { Id = 3, Mode = TransportMode.Rail, Position = new MapPoint(4800, -1000) },
                new ExternalLinkView { Id = 4, Mode = TransportMode.Sea, Position = new MapPoint(-4000, -4000) },
            });
            var services = new EconomyServices { Households = new SyntheticHouseholds(0, new MapPoint(0, 0), 1500, 3), Sites = new VirtualSites(), Connections = connections };
            var w = new EconomyWorld(c, new FixedFiscalRules(), services, 3, Start);
            ((VirtualSites)services.Sites).TryFindSite("agricultural", 0, 100, null, new MapPoint(0, 4000), out FirmSite site);
            farm = w.Found(c.Industry("farm"), site);
            for (int i = 0; i < 2; i++) farm.Employees.Add(new Employee { PersonId = -10 - i, HouseholdId = -1, Skill = SkillLevel.Basic, RegionId = -1 });
            return w;
        }

        static void RunHours(EconomyWorld w, long hours)
        {
            long now = w.NowMs;
            for (long h = 0; h < hours; h++) w.Step(now += EconomyMath.MsPerHour);
        }

        static byte[] Save(EconomyWorld w)
        {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream)) w.Write(writer);
            return stream.ToArray();
        }

        [Test]
        public void EachNeighbourBecomesARegionScaledByItsResidentsAndJobs()
        {
            EconomyWorld w = World(out _, out _);
            w.SyncNeighbours(Around());
            Assert.That(w.Regions.Count, Is.EqualTo(5), "the outside world and four neighbours");
            Assert.That(w.Regions[0].Kind, Is.EqualTo(RegionKind.OutsideWorld));

            ExternalRegion north = w.NeighbourRegion(2), west = w.NeighbourRegion(5);
            Assert.That(north.Name, Is.EqualTo("North"));
            Assert.That(north.Kind, Is.EqualTo(RegionKind.Neighbour));
            // A person's daily need of grain is one milli-unit: residents plus twice the jobs bought, twice the jobs sold.
            Assert.That(north.DemandMuPerDay[0], Is.EqualTo(10_000 + 2 * 4_000));
            Assert.That(north.SupplyMuPerDay[0], Is.EqualTo(2 * 4_000));
            Assert.That(west.DemandMuPerDay[0], Is.EqualTo(4 * north.DemandMuPerDay[0]), "four times the town, four times the trade");
            Assert.That(north.CommutersAvailable, Is.EqualTo(new[] { 120, 140, 70, 20 }));
            Assert.That(w.NeighbourRegion(4).WageCents[0], Is.LessThan(north.WageCents[0]), "where work is scarce, commuters ask for less");

            // The same figures again change nothing; new ones scale it, and ids never move.
            byte[] before = Save(w);
            w.SyncNeighbours(Around());
            Assert.That(Save(w), Is.EqualTo(before));
            w.SyncNeighbours(Around(northPopulation: 20_000));
            Assert.That(w.NeighbourRegion(2).Id, Is.EqualTo(north.Id));
            Assert.That(north.DemandMuPerDay[0], Is.EqualTo(20_000 + 2 * 8_000));
            Assert.That(north.CommutersAvailable[0], Is.EqualTo(240));

            // A neighbour no longer summed (governed, #305) keeps its region but trades nothing.
            w.SyncNeighbours(Around().Where(v => v.Territory != 2).ToArray());
            Assert.That(w.Regions.Count, Is.EqualTo(5));
            Assert.That(north.DemandMuPerDay[0], Is.EqualTo(0));
            Assert.That(north.SupplyMuPerDay[0], Is.EqualTo(0));
            Assert.That(north.CommutersAvailable.All(c => c <= 0), Is.True);
            Assert.That(w.Links.Any(l => l.Serves(north.Id)), Is.False);
        }

        [Test]
        public void NeighboursTradeThroughTheLinksNearestThem()
        {
            EconomyWorld w = World(out _, out _);
            RunHours(w, 1);
            w.SyncNeighbours(Around());
            int north = w.NeighbourRegion(2).Id, east = w.NeighbourRegion(3).Id, south = w.NeighbourRegion(4).Id, west = w.NeighbourRegion(5).Id;

            ExternalLink road1 = w.Links.Single(l => l.Id == 1), road2 = w.Links.Single(l => l.Id == 2), rail = w.Links.Single(l => l.Id == 3), port = w.Links.Single(l => l.Id == 4);
            // The eastern road and railway are nearest the eastern town; the southern and western towns have no
            // road of their own, so they trade through the one nearest them.
            Assert.That(road1.Regions, Is.EqualTo(new[] { 0, north, west }), "the northern road leads to the world, the northern town and (nearest it) the western one");
            Assert.That(road2.Serves(east) && rail.Serves(east), Is.True);
            Assert.That(rail.Serves(south), Is.True, "the railway is the link nearest the southern town");
            Assert.That(road2.Serves(south), Is.False);
            Assert.That(port.Regions, Is.EqualTo(new[] { 0 }), "ports lead only to the world");
            Assert.That(w.Links.Count(l => l.Serves(west)), Is.EqualTo(1), "the western town trades through one link");
            Assert.That(w.Links.All(l => l.Serves(0)), Is.True, "every link still leads to the world");
        }

        [Test]
        public void ANeighbourBuysBeforeTheWorldAtTheSamePrice()
        {
            EconomyWorld w = World(out _, out Firm farm);
            w.SyncNeighbours(Around());
            farm.Stock[0] = 200_000;
            RunHours(w, 24);

            ExternalRegion north = w.NeighbourRegion(2);
            // The road nearest the farm leads to the northern and western towns and the world: the towns take all they want first.
            Assert.That(north.BoughtToday[0], Is.EqualTo(north.DemandMuPerDay[0]));
            ExternalRegion west = w.NeighbourRegion(5);
            Assert.That(west.BoughtToday[0], Is.EqualTo(west.DemandMuPerDay[0]));
            Assert.That(w.Regions[0].BoughtToday[0], Is.GreaterThan(0), "the world takes the rest");
        }

        [Test]
        public void NeighbourRegionsAreSavedAndTradeTheSameAfterLoading()
        {
            EconomyWorld a = World(out _, out Firm farmA);
            a.SyncNeighbours(Around());
            farmA.Stock[0] = 200_000;
            RunHours(a, 30);

            byte[] saved = Save(a);
            var loaded = new EconomyWorld(Grain(), new FixedFiscalRules(), new EconomyServices(), a.Seed, 0);
            using (var reader = new BinaryReader(new MemoryStream(saved))) loaded.Read(reader);
            Assert.That(loaded.Regions.Select(r => (r.Territory, r.Jobs, r.HasAnchor, r.Anchor, r.UnemploymentPermille)),
                Is.EqualTo(a.Regions.Select(r => (r.Territory, r.Jobs, r.HasAnchor, r.Anchor, r.UnemploymentPermille))));
            Assert.That(loaded.Links.Select(l => l.Regions), Is.EqualTo(a.Links.Select(l => l.Regions)));

            // Syncing the same figures after loading (as the simulation does) leaves it as saved, and both run on alike.
            loaded.SyncNeighbours(Around());
            Assert.That(Save(loaded), Is.EqualTo(saved));
            RunHours(a, 30);
            RunHours(loaded, 30);
            Assert.That(Save(loaded), Is.EqualTo(Save(a)));
        }

        [Test]
        public void AGovernedNeighbourRetiresItsRegionAndGetsItBackWhenSummedAgain()
        {
            // The views the simulation hands over: the summed neighbours only (issue #305).
            var territory = new TerritorySet { Kind = TerritoryKind.Default };
            territory.Add(new Municipality { Number = TerritorySet.Governed });
            foreach (byte n in new byte[] { 2, 3, 4, 5 }) territory.Add(new Municipality { Number = n });
            NeighbourSet neighbours = NeighbourSet.Seed(territory, 3);
            MapPoint[] anchors = { new MapPoint(0, 5000), new MapPoint(5000, 0), new MapPoint(0, -5000), new MapPoint(-5000, 0) };
            NeighbourRegionView[] Views() => neighbours.Summed.Select(n => new NeighbourRegionView
            {
                Territory = n.Number, Population = n.Population, Jobs = n.Jobs, UnemploymentPermille = n.UnemploymentPermille,
                HasAnchor = true, Anchor = anchors[n.Number - 2],
            }).ToArray();

            EconomyWorld w = World(out _, out _);
            w.SyncNeighbours(Views());
            ExternalRegion north = w.NeighbourRegion(2);
            long demand = north.DemandMuPerDay[0];
            int[] links = w.Links.Select(l => l.Regions.Length).ToArray();
            Assert.That(demand, Is.GreaterThan(0));

            neighbours.Govern(2);
            w.SyncNeighbours(Views());
            Assert.That(north.DemandMuPerDay[0], Is.EqualTo(0), "retired: trades nothing");
            Assert.That(north.Jobs, Is.EqualTo(0), "offers no jobs to out-commuters");
            Assert.That(w.Links.Any(l => l.Serves(north.Id)), Is.False);

            neighbours.Release(2);
            w.SyncNeighbours(Views());
            Assert.That(w.NeighbourRegion(2), Is.SameAs(north), "the same region, the same id");
            Assert.That(north.DemandMuPerDay[0], Is.EqualTo(demand));
            Assert.That(w.Links.Select(l => l.Regions.Length).ToArray(), Is.EqualTo(links));
        }

        [Test]
        public void AnchorsLieWhereEachNeighbourMeetsTheMapEdge()
        {
            TerritorySet territory = TerritorySet.Default(8000, 8000);
            var anchors = NeighbourAnchors.Find((x, z) => territory.ValueAt(x, z), 8000, 8000, 50);
            Assert.That(anchors.Keys, Is.EqualTo(new byte[] { 2, 3, 4, 5 }));
            Assert.That(anchors[2].Z, Is.GreaterThan(3000), "north");
            Assert.That(anchors[2].X, Is.InRange(-100, 100));
            Assert.That(anchors[3].X, Is.GreaterThan(3000), "east");
            Assert.That(anchors[4].Z, Is.LessThan(-3000), "south");
            Assert.That(anchors[5].X, Is.LessThan(-3000), "west");
            Assert.That(NeighbourAnchors.Find((x, z) => territory.ValueAt(x, z), 8000, 8000, 50), Is.EqualTo(anchors), "the same every time");

            // A neighbour that does not reach the edge is placed at the middle of its land.
            var inland = NeighbourAnchors.Find((x, z) => x > 1000 && x < 2000 && z > -500 && z < 500 ? (byte)7 : TerritorySet.Governed, 8000, 8000, 50);
            Assert.That(inland.Keys, Is.EqualTo(new byte[] { 7 }));
            Assert.That(inland[7].X, Is.InRange(1300, 1700));
            Assert.That(inland[7].Z, Is.InRange(-200, 200));
        }
    }
}
