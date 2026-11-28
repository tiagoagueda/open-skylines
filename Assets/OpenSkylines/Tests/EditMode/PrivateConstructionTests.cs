using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>Private construction through the economy (issue #276): building firms, outside builders, materials, shortages.</summary>
    public class PrivateConstructionTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 3, 2);
        const long Hour = EconomyMath.MsPerHour;

        const int Materials = 0, Construction = 1;

        static GoodsCatalog Catalog(bool withConstruction = true)
        {
            var c = new GoodsCatalog();
            c.Add(new GoodDef { Id = "building_materials", Cargo = CargoClass.Bulk, WorldPriceCents = 100_00 });
            if (!withConstruction)
            {
                var plant = new IndustryDef { Id = "plant", SkillMixMilli = new[] { 1000, 0, 0, 0 } };
                plant.Outputs.Add(new GoodRate(Materials, 5000));
                c.Add(plant);
                return c;
            }

            c.Add(new GoodDef { Id = EconomyWorld.ConstructionGoodId, Sector = GoodSector.Service, Cargo = CargoClass.None, Unit = "h", WorldPriceCents = 45_00 });
            var builder = new IndustryDef
            {
                Id = "builder", Kind = IndustryKind.Office, LandUse = "industrial", SkillMixMilli = new[] { 1000, 0, 0, 0 },
                StartWorkers = 6, FloorAreaPerWorkerM2 = 40, InputsOnSale = true,
            };
            builder.Inputs.Add(new GoodRate(Materials, 1000));
            builder.Outputs.Add(new GoodRate(Construction, 8000));
            c.Add(builder);
            return c;
        }

        static EconomyWorld World(GoodsCatalog catalog)
        {
            var services = new EconomyServices { Households = new NoHouseholds(), Sites = new VirtualSites() };
            var links = new FixedConnections();
            links.Set(new[] { new ExternalLinkView { Id = 1, Mode = TransportMode.Road, Position = new MapPoint(-5000, 0), RegionId = 0 } });
            services.Connections = links;
            return new EconomyWorld(catalog, new FixedFiscalRules(), services, 5, Start);
        }

        static void RunHours(EconomyWorld w, long hours)
        {
            long now = w.NowMs;
            for (long h = 0; h < hours; h++) w.Step(now += Hour);
        }

        static Firm Builder(EconomyWorld w, long materialsMu)
        {
            var sites = (VirtualSites)w.Services.Sites;
            sites.TryFindSite("industrial", 1, 240, null, new MapPoint(300, 0), out FirmSite site);
            Firm f = w.Found(w.Catalog.Industry("builder"), site);
            // Staff it by hand: there are no households.
            for (int i = 0; i < 6; i++) f.Employees.Add(new Employee { PersonId = -100 - i, HouseholdId = -1, Skill = SkillLevel.Basic, RegionId = -1 });
            f.Stock[Materials] = materialsMu;
            return f;
        }

        static SiteWorkOrder Site(ulong id, int floorAreaM2, int buildDays) =>
            new SiteWorkOrder { SiteId = id, Position = new MapPoint(0, 0), FloorAreaM2 = floorAreaM2, BuildDays = buildDays };

        [Test]
        public void ADaysWorkFollowsFloorAreaAndBuildTime()
        {
            EconomyWorld w = World(Catalog());
            Assert.That(w.SiteDailyWorkMu(1000, 100), Is.EqualTo(150_000), "1000 m2 at 15 h a square metre over 100 days: 150 h a day");
            Assert.That(w.SiteDailyWorkMu(1000, 0), Is.EqualTo(15_000_000), "never over less than a day");
        }

        [Test]
        public void OutsideBuildersTakeOnOnlySoMuch()
        {
            EconomyWorld w = World(Catalog());
            w.Tuning.OutsideBuildersMuPerDay = 1_000_000;
            var orders = new List<SiteWorkOrder>();
            for (int i = 0; i < 10; i++) orders.Add(Site((ulong)i + 1, 1000, 100)); // 150 h a day each, 1500 h in all
            int[] done = new int[orders.Count];
            w.WorkSites(orders, done);

            Assert.That(done[0], Is.EqualTo(1000), "the first sites get all their work");
            Assert.That(done[6], Is.EqualTo(666), "the seventh gets what is left of the outside builders' day");
            Assert.That(done[9], Is.EqualTo(0), "the last wait");
            Assert.That(w.LastConstructionDay.OutsideMu, Is.EqualTo(1_000_000));
            Assert.That(w.LastConstructionDay.ShortMu, Is.EqualTo(500_000));
            Assert.That(w.LastConstructionDay.WorkPermille, Is.EqualTo(666));
            Assert.That(w.LastConstructionDay.PaidCents, Is.EqualTo(EconomyMath.Value(1_000_000, 45_00 + 45_00 / 4)), "outside builders charge a quarter more");
            Assert.That(w.GoodsThisMonth[Construction].ImportedMu, Is.EqualTo(1_000_000));
            Assert.That(w.GoodsThisMonth[Construction].UnmetMu, Is.EqualTo(500_000));
            Assert.That(w.GoodsThisMonth[Construction].ImportValueCents, Is.GreaterThan(0), "room for a local building firm");
        }

        [Test]
        public void LocalBuildersWorkFirstAndUseTheirMaterials()
        {
            EconomyWorld w = World(Catalog());
            Firm builder = Builder(w, 20_000);
            RunHours(w, 24);
            Assert.That(builder.Stock[Construction], Is.EqualTo(48_000), "six workers offer 48 h a day");
            Assert.That(builder.Stock[Materials], Is.GreaterThanOrEqualTo(20_000), "materials are not used while nobody buys the work");

            long materials = builder.Stock[Materials];
            long cash = builder.Cash;
            long price = builder.Price[Construction];
            int[] done = new int[1];
            w.WorkSites(new[] { Site(1, 200, 100) }, done); // 30 h

            Assert.That(done[0], Is.EqualTo(1000));
            Assert.That(w.LastConstructionDay.LocalMu, Is.EqualTo(30_000));
            Assert.That(w.LastConstructionDay.OutsideMu, Is.EqualTo(0), "nothing from outside while a local firm has room");
            Assert.That(builder.Stock[Construction], Is.EqualTo(18_000));
            Assert.That(builder.Stock[Materials], Is.EqualTo(materials - 3_750), "a tonne a worker-day: 3.75 t for 30 h");
            Assert.That(builder.Cash - cash, Is.EqualTo(EconomyMath.Value(30_000, price)), "the developer pays the builder");
            Assert.That(builder.SoldToday[Construction], Is.EqualTo(30_000));
        }

        [Test]
        public void BuildersShortOfMaterialsDoLess()
        {
            EconomyWorld w = World(Catalog());
            w.Tuning.OutsideBuildersMuPerDay = 0;
            Firm builder = Builder(w, 20_000);
            RunHours(w, 24);
            builder.Stock[Materials] = 1_000; // a tonne left: 8 h of work
            int[] done = new int[1];
            w.WorkSites(new[] { Site(1, 200, 100) }, done);

            Assert.That(w.LastConstructionDay.LocalMu, Is.EqualTo(8_000), "the materials go as far as 8 h");
            Assert.That(done[0], Is.EqualTo(266), "the rest of the day's work waits");
            Assert.That(builder.Stock[Materials], Is.EqualTo(0));
        }

        [Test]
        public void WithoutAConstructionGoodSitesAreNotHeldUp()
        {
            EconomyWorld w = World(Catalog(withConstruction: false));
            int[] done = new int[2];
            w.WorkSites(new[] { Site(1, 5000, 10), Site(2, 100, 10) }, done);
            Assert.That(done, Is.EqualTo(new[] { 1000, 1000 }));
        }

        [Test]
        public void SameSitesSameDay()
        {
            string Run()
            {
                EconomyWorld w = World(Catalog());
                w.Tuning.OutsideBuildersMuPerDay = 200_000;
                Builder(w, 50_000);
                RunHours(w, 24);
                var orders = new[] { Site(3, 400, 80), Site(1, 900, 120), Site(2, 300, 60) };
                int[] done = new int[orders.Length];
                w.WorkSites(orders, done);
                return string.Join(",", done) + "|" + w.LastConstructionDay.PaidCents;
            }

            Assert.That(Run(), Is.EqualTo(Run()));
        }

        [Test]
        public void ContentReaderReadsInputsOnSale()
        {
            Dictionary<string, object> Root(object flag) => new Dictionary<string, object>
            {
                ["goods"] = new List<object>
                {
                    new Dictionary<string, object> { ["id"] = "bricks", ["price"] = 100.0 },
                    new Dictionary<string, object> { ["id"] = "construction", ["sector"] = "service", ["unit"] = "h", ["price"] = 45.0 },
                },
                ["industries"] = new List<object>
                {
                    new Dictionary<string, object>
                    {
                        ["id"] = "builder", ["kind"] = "office", ["inputs_on_sale"] = flag,
                        ["inputs"] = new Dictionary<string, object> { ["bricks"] = 1.0 },
                        ["outputs"] = new Dictionary<string, object> { ["construction"] = 8.0 },
                    },
                },
            };

            var c = new GoodsCatalog();
            GoodsContentReader.Read(c, Root(true), "test");
            Assert.That(c.Industry("builder").InputsOnSale, Is.True);
            Assert.Throws<GoodsContentReader.ContentException>(() => GoodsContentReader.Read(new GoodsCatalog(), Root("yes"), "test"));
        }
    }
}
