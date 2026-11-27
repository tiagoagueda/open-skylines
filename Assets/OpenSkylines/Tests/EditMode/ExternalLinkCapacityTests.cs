using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Tests
{
    /// <summary>Roads at the map edge carry trade and in-commuters by their class and lanes (issue #210). Plain C#.</summary>
    public class ExternalLinkCapacityTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);

        [Test]
        public void CapacityFollowsTheRoadClassAndLanes()
        {
            Assert.That(RoadLinkCapacity.VehiclesPerHourPerLane(RoadClass.Motorway), Is.EqualTo(1900));
            Assert.That(RoadLinkCapacity.VehiclesPerHourPerLane(RoadClass.Trunk), Is.EqualTo(1500));
            Assert.That(RoadLinkCapacity.VehiclesPerHourPerLane(RoadClass.Collector), Is.EqualTo(900));
            Assert.That(RoadLinkCapacity.VehiclesPerHourPerLane(RoadClass.Local), Is.EqualTo(600));
            Assert.That(RoadLinkCapacity.VehiclesPerHourPerLane(RoadClass.Footway), Is.EqualTo(0));

            // 4 lanes x 1 900 an hour x 12 hours x 15 % lorries x 10 t.
            Assert.That(RoadLinkCapacity.FreightKgPerDay(RoadClass.Motorway, 4), Is.EqualTo(136_800_000));
            // 2 lanes x 600 x 12 x 2 % x 10 t.
            Assert.That(RoadLinkCapacity.FreightKgPerDay(RoadClass.Local, 2), Is.EqualTo(2_880_000));
            Assert.That(RoadLinkCapacity.FreightKgPerDay(RoadClass.Trunk, 2), Is.GreaterThan(RoadLinkCapacity.FreightKgPerDay(RoadClass.Collector, 2)));
            Assert.That(RoadLinkCapacity.FreightKgPerDay(RoadClass.Collector, 4), Is.EqualTo(2 * RoadLinkCapacity.FreightKgPerDay(RoadClass.Collector, 2)), "each lane adds as much");

            // 1 lane in x 600 x 98 % cars x 2 peak hours x 1.2 people.
            Assert.That(RoadLinkCapacity.CommutersPerDay(RoadClass.Local, 1), Is.EqualTo(1411));
            Assert.That(RoadLinkCapacity.CommutersPerDay(RoadClass.Motorway, 2), Is.GreaterThan(RoadLinkCapacity.CommutersPerDay(RoadClass.Local, 2)));
            Assert.That(RoadLinkCapacity.CommutersPerDay(RoadClass.Collector, 0), Is.EqualTo(-1), "a one-way road out brings nobody in");

            var view = new ExternalLinkView();
            RoadLinkCapacity.Apply(ref view, RoadClass.Trunk, 1, 1);
            Assert.That(view.CapacityKgPerDay, Is.EqualTo(RoadLinkCapacity.FreightKgPerDay(RoadClass.Trunk, 2)));
            Assert.That(view.CommutersPerDay, Is.EqualTo(RoadLinkCapacity.CommutersPerDay(RoadClass.Trunk, 1)));

            var link = new ExternalLink { View = view, UsedKgToday = view.CapacityKgPerDay / 2 };
            Assert.That(RoadLinkCapacity.UseShare(link), Is.EqualTo(0.5f).Within(1e-4f));
            link.Commuters = view.CommutersPerDay;
            Assert.That(RoadLinkCapacity.UseShare(link), Is.EqualTo(1f).Within(1e-4f));
        }

        static GoodsCatalog Grain()
        {
            var c = new GoodsCatalog();
            c.Add(new GoodDef { Id = "grain", Sector = GoodSector.Primary, Cargo = CargoClass.Bulk, WorldPriceCents = 230_00 });
            var farm = new IndustryDef { Id = "farm", LandUse = "agricultural", SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 2 };
            farm.Outputs.Add(new GoodRate(0, 1000));
            c.Add(farm);
            return c;
        }

        static void RunHours(EconomyWorld w, long hours)
        {
            long now = w.NowMs;
            for (long h = 0; h < hours; h++) w.Step(now += EconomyMath.MsPerHour);
        }

        [Test]
        public void ExportsAFullRoadCannotTakeGoByTheNextOne()
        {
            GoodsCatalog c = Grain();
            var connections = new FixedConnections();
            connections.Set(new[]
            {
                new ExternalLinkView { Id = 1, Mode = TransportMode.Road, Position = new MapPoint(-2000, 0), CapacityKgPerDay = 10_000 },
                new ExternalLinkView { Id = 2, Mode = TransportMode.Road, Position = new MapPoint(-6000, 0) },
            });
            var services = new EconomyServices { Households = new SyntheticHouseholds(0, new MapPoint(0, 0), 1500, 3), Sites = new VirtualSites(), Connections = connections };
            var w = new EconomyWorld(c, new FixedFiscalRules(), services, 3, Start);
            ((VirtualSites)services.Sites).TryFindSite("agricultural", 0, 100, null, new MapPoint(100, 0), out FirmSite site);
            Firm farm = w.Found(c.Industry("farm"), site);
            for (int i = 0; i < 2; i++) farm.Employees.Add(new Employee { PersonId = -10 - i, HouseholdId = -1, Skill = SkillLevel.Basic, RegionId = -1 });
            farm.Stock[0] = 50_000;

            RunHours(w, 24);
            ExternalLink near = w.Links.Single(l => l.Id == 1), far = w.Links.Single(l => l.Id == 2);
            Assert.That(near.UsedKgToday, Is.EqualTo(10_000), "the nearer road is filled first");
            Assert.That(far.UsedKgToday, Is.GreaterThan(0), "the rest goes by the farther road");
            Assert.That(farm.Stock[0], Is.LessThan(50_000));
        }

        static EconomyWorld CommuterWorld(int commutersPerDay, out FixedConnections connections)
        {
            GoodsCatalog c = Grain();
            connections = new FixedConnections();
            var services = new EconomyServices { Households = new SyntheticHouseholds(0, new MapPoint(0, 0), 1500, 4), Sites = new VirtualSites(), Connections = connections };
            var w = new EconomyWorld(c, new FixedFiscalRules(), services, 4, Start);
            ExternalRegion town = w.AddRegion(new ExternalRegion { Name = "Town", Kind = RegionKind.Neighbour, Population = 100_000 });
            connections.Set(new[]
            {
                new ExternalLinkView { Id = 1, Mode = TransportMode.Road, Position = new MapPoint(-3000, 0), RegionId = town.Id, CommutersPerDay = commutersPerDay },
                new ExternalLinkView { Id = 2, Mode = TransportMode.Road, Position = new MapPoint(9000, 0), RegionId = town.Id, CommutersPerDay = commutersPerDay },
            });
            ((VirtualSites)services.Sites).TryFindSite("agricultural", 0, 100, null, new MapPoint(0, 0), out FirmSite site);
            Firm farm = w.Found(c.Industry("farm"), site);
            farm.TargetWorkers = 20;
            farm.Cash = 1_000_000_000_00;
            return w;
        }

        [Test]
        public void InCommutersComeByTheNearestRoadUpToItsCapacity()
        {
            EconomyWorld open = CommuterWorld(0, out _);
            RunHours(open, 24 * 3);
            Assert.That(open.Labour[0].InCommuters, Is.GreaterThan(3), "no limit: the jobs fill from the town");
            Assert.That(open.Links.Single(l => l.Id == 1).Commuters, Is.EqualTo(open.Labour[0].InCommuters), "all by the road nearest the farm");

            EconomyWorld capped = CommuterWorld(3, out _);
            RunHours(capped, 24 * 3);
            Assert.That(capped.Labour[0].InCommuters, Is.EqualTo(3), "the nearest road brings three a morning; the other jobs wait");
            Assert.That(capped.Links.Single(l => l.Id == 1).Commuters, Is.EqualTo(3));
            Assert.That(capped.Links.Single(l => l.Id == 2).Commuters, Is.EqualTo(0));
            Assert.That(capped.Labour[0].Vacancies, Is.GreaterThan(0));

            // Saved and loaded, the capacity and the count come back.
            using var stream = new System.IO.MemoryStream();
            using (var writer = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, true)) capped.Write(writer);
            var loaded = new EconomyWorld(Grain(), new FixedFiscalRules(), new EconomyServices(), capped.Seed, 0);
            stream.Position = 0;
            using (var reader = new System.IO.BinaryReader(stream)) loaded.Read(reader);
            Assert.That(loaded.Links.Select(l => (l.Id, l.View.CommutersPerDay, l.Commuters)), Is.EqualTo(capped.Links.Select(l => (l.Id, l.View.CommutersPerDay, l.Commuters))));
        }
    }
}
