using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Tests
{
    /// <summary>Oil pipelines (issue #255, <see cref="OilPipelines"/>): networks, outside connections and the crude oil and fuel the economy moves through them.</summary>
    public class OilPipelinesTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 3, 2);
        const long Hour = EconomyMath.MsPerHour;
        const int Crude = 0, Fuel = 1;

        static readonly MapPoint Min = new MapPoint(-4_000, -4_000), Max = new MapPoint(4_000, 4_000);

        static OilPipelines Pipes()
        {
            var p = new OilPipelines();
            p.SetBounds(Min, Max);
            return p;
        }

        static GoodDef CrudeGood => new GoodDef { Id = "crude_oil", Sector = GoodSector.Primary, Cargo = CargoClass.Liquid, WorldPriceCents = 550_00, Pipeline = "crude" };

        [Test]
        public void SegmentsSharingEndsMakeANetworkAsWideAsItsNarrowestPart()
        {
            OilPipelines p = Pipes();
            PipelineSegment a = p.Build("oil.crude_600", new MapPoint(0, 0), new MapPoint(1_000, 0), 3, out string reason);
            Assert.That(reason, Is.Null);
            Assert.That(a.Id, Is.EqualTo(1));
            Assert.That(a.BuiltDay, Is.EqualTo(3));

            // 20 m off the first one's end: it joins it.
            PipelineSegment b = p.Build("oil.crude_300", new MapPoint(1_020, 0), new MapPoint(1_000, 2_000), 3, out _);
            Assert.That(b.A, Is.EqualTo(new MapPoint(1_000, 0)), "snapped onto the end within 25 m");
            Assert.That(p.Networks.Count, Is.EqualTo(1));
            PipelineNetwork n = p.Networks[0];
            Assert.That(n.Id, Is.EqualTo(a.Id), "named after its first segment");
            Assert.That(n.Segments, Is.EqualTo(new[] { 1, 2 }));
            Assert.That(n.CapacityKgPerDay, Is.EqualTo(8_000_000), "as wide as the 300 mm line");
            Assert.That(n.LengthM, Is.EqualTo(1_000 + 2_000));
            Assert.That(n.Nodes.Count, Is.EqualTo(3));

            // A products line through the same point is a network of its own.
            PipelineSegment c = p.Build("oil.products_250", new MapPoint(1_000, 0), new MapPoint(1_000, -1_000), 4, out _);
            Assert.That(p.Networks.Count, Is.EqualTo(2), "crude and products lines never mix");
            Assert.That(p.NetworkOf(c.Id).Product, Is.EqualTo("products"));

            Assert.That(p.Build("oil.crude_300", new MapPoint(1_000, 2_000), new MapPoint(1_010, 0), 5, out reason), Is.Null, "the same two ends again");
            Assert.That(reason, Is.EqualTo("A pipeline already runs there."));
            Assert.That(p.Build("oil.crude_300", new MapPoint(5, 5), new MapPoint(8, 8), 5, out reason), Is.Null);
            Assert.That(reason, Is.EqualTo("A pipeline needs its ends at least 10 m apart."));
            Assert.That(p.Build("oil.lemonade", new MapPoint(0, 0), new MapPoint(500, 0), 5, out reason), Is.Null);
            Assert.That(reason, Is.EqualTo("There is no such kind of pipeline."));

            int version = p.Version;
            Assert.That(p.At(new MapPoint(500, 20)), Is.SameAs(a), "picked within 30 m");
            Assert.That(p.At(new MapPoint(500, 200)), Is.Null);
            Assert.That(p.Remove(a.Id), Is.True);
            Assert.That(p.Remove(a.Id), Is.False);
            Assert.That(p.Version, Is.GreaterThan(version));
            Assert.That(p.Networks[0].Id, Is.EqualTo(b.Id), "the rest of the network keeps going");
        }

        [Test]
        public void PremisesNearAJointAreOnItsNetworkForItsProductOnly()
        {
            OilPipelines p = Pipes();
            p.Build("oil.crude_300", new MapPoint(0, 0), new MapPoint(2_000, 0), 1, out _);
            GoodDef crude = CrudeGood;
            var fuel = new GoodDef { Id = "fuel", Cargo = CargoClass.Liquid, Pipeline = "products" };
            var milk = new GoodDef { Id = "milk", Cargo = CargoClass.Liquid };
            Assert.That(p.NetworkFor(new MapPoint(2_200, 100), crude), Is.EqualTo(1), "within 250 m of its end");
            Assert.That(p.NetworkFor(new MapPoint(1_000, 0), crude), Is.EqualTo(-1), "a pipeline is reached at its ends and joints, not along it");
            Assert.That(p.NetworkFor(new MapPoint(0, 0), fuel), Is.EqualTo(-1), "a crude line carries no fuel");
            Assert.That(p.NetworkFor(new MapPoint(0, 0), milk), Is.EqualTo(-1));
        }

        [Test]
        public void ANetworksDayIsAsMuchAsItCarries()
        {
            OilPipelines p = Pipes();
            p.Build("oil.crude_300", new MapPoint(0, 0), new MapPoint(2_000, 0), 1, out _);
            Assert.That(p.RoomKg(1, 10), Is.EqualTo(8_000_000));
            p.Carry(1, 3_000_000, 10);
            Assert.That(p.RoomKg(1, 10), Is.EqualTo(5_000_000));
            p.Carry(1, 6_000_000, 10);
            Assert.That(p.RoomKg(1, 10), Is.EqualTo(0));
            Assert.That(p.RoomKg(1, 11), Is.EqualTo(8_000_000), "a new day");
            Assert.That(p.RoomKg(99, 10), Is.EqualTo(0), "no such network");
            Assert.That(p.CarriedKg, Is.EqualTo(9_000_000));
        }

        [Test]
        public void AnEndAtTheMapEdgeIsAnOutsideConnectionForItsNetwork()
        {
            OilPipelines p = Pipes();
            PipelineSegment s = p.Build("oil.crude_300", new MapPoint(2_000, 0), new MapPoint(3_980, 0), 1, out _);
            var links = new List<ExternalLinkView>();
            p.GetLinks(links);
            Assert.That(links.Count, Is.EqualTo(1));
            ExternalLinkView l = links[0];
            Assert.That(l.Mode, Is.EqualTo(TransportMode.Pipeline));
            Assert.That(l.Position, Is.EqualTo(new MapPoint(3_980, 0)));
            Assert.That(l.Id, Is.EqualTo(OilPipelines.LinkIdBase + s.Id * 2 + 1));
            Assert.That(l.CapacityKgPerDay, Is.EqualTo(8_000_000));
            Assert.That(l.CommutersPerDay, Is.LessThan(0), "nobody comes in by it");
            Assert.That(p.OwnsLink(l.Id, out int network, out string product), Is.True);
            Assert.That(network, Is.EqualTo(1));
            Assert.That(product, Is.EqualTo("crude"));
            Assert.That(p.OwnsLink(5, out _, out _), Is.False, "a road link");
        }

        [Test]
        public void PipelinesSurviveWritingAndReading()
        {
            OilPipelines p = Pipes();
            p.Build("oil.crude_300", new MapPoint(0, 0), new MapPoint(2_000, 0), 1, out _);
            p.Build("oil.products_250", new MapPoint(0, 0), new MapPoint(0, 3_990), 2, out _);
            p.Build("oil.crude_600", new MapPoint(2_000, 0), new MapPoint(2_000, 1_000), 2, out _);
            p.Remove(1);
            p.Carry(2, 1_234, 7);

            byte[] bytes = Bytes(p);
            OilPipelines read;
            using (var r = new BinaryReader(new MemoryStream(bytes))) read = OilPipelines.Read(r);
            read.SetBounds(Min, Max);
            Assert.That(Bytes(read), Is.EqualTo(bytes));
            Assert.That(read.Version, Is.EqualTo(p.Version), "the economy does not read its links again after a load");
            Assert.That(read.Segments.Count, Is.EqualTo(2));
            Assert.That(read.RoomKg(2, 7), Is.EqualTo(5_000_000 - 1_234), "the day's use");
            Assert.That(read.CarriedKg, Is.EqualTo(1_234));
            Assert.That(read.Build("oil.crude_300", new MapPoint(-100, 0), new MapPoint(-900, 0), 3, out _).Id, Is.EqualTo(4), "ids carry on");
        }

        static byte[] Bytes(OilPipelines p)
        {
            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) p.Write(w);
            return stream.ToArray();
        }

        // ---------------- In the economy ----------------

        static GoodsCatalog Catalog()
        {
            var c = new GoodsCatalog();
            c.Add(CrudeGood);
            c.Add(new GoodDef { Id = "fuel", Cargo = CargoClass.Liquid, WorldPriceCents = 1000_00, Pipeline = "products" });
            var field = new IndustryDef { Id = "oil_field", LandUse = "industrial", SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 2 };
            field.Outputs.Add(new GoodRate(Crude, 2000));
            c.Add(field);
            var refinery = new IndustryDef { Id = "refinery", LandUse = "industrial", SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 4 };
            refinery.Inputs.Add(new GoodRate(Crude, 2200));
            refinery.Outputs.Add(new GoodRate(Fuel, 2000));
            c.Add(refinery);
            return c;
        }

        static EconomyWorld World(OilPipelines pipes, IEnumerable<ExternalLinkView> links)
        {
            var services = new EconomyServices { Households = new NoHouseholds(), Sites = new VirtualSites(), Pipelines = pipes };
            var connections = new FixedConnections();
            connections.Set(links);
            services.Connections = connections;
            return new EconomyWorld(Catalog(), new FixedFiscalRules(), services, 5, Start);
        }

        static Firm Open(EconomyWorld w, string industry, MapPoint near, int workers)
        {
            var sites = (VirtualSites)w.Services.Sites;
            sites.TryFindSite("industrial", 1, 200, null, near, out FirmSite site);
            Firm f = w.Found(w.Catalog.Industry(industry), site);
            for (int i = 0; i < workers; i++) f.Employees.Add(new Employee { PersonId = -1000 - f.Id * 100 - i, HouseholdId = -1, Skill = SkillLevel.Basic, RegionId = -1 });
            return f;
        }

        static void RunHours(EconomyWorld w, long hours)
        {
            long now = w.NowMs;
            for (long h = 0; h < hours; h++) w.Step(now += Hour);
        }

        static readonly ExternalLinkView FarRoad = new ExternalLinkView { Id = 1, Mode = TransportMode.Road, Position = new MapPoint(-3_990, 0), RegionId = 0 };

        /// <summary>A field full of crude (nobody working it, so what it sells is what it had) and a refinery 3 km away, joined by a crude line or not.</summary>
        static (EconomyWorld w, OilPipelines pipes, Firm field, Firm refinery) Oilfield(bool joined)
        {
            OilPipelines pipes = Pipes();
            EconomyWorld w = World(pipes, new[] { FarRoad });
            Firm field = Open(w, "oil_field", new MapPoint(0, 0), 0);
            field.Stock[Crude] = 200_000;
            Firm refinery = Open(w, "refinery", new MapPoint(3_000, 0), 4);
            if (joined) pipes.Build("oil.crude_300", field.Position, refinery.Position, 0, out _);
            return (w, pipes, field, refinery);
        }

        [Test]
        public void TheRefineryGetsItsCrudeThroughThePipelineForLessFreight()
        {
            (EconomyWorld w, OilPipelines pipes, Firm field, Firm refinery) = Oilfield(joined: true);
            RunHours(w, 48);
            long sold = 200_000 - field.Stock[Crude];
            Assert.That(sold, Is.GreaterThan(0), "the field sold its crude");
            Assert.That(pipes.CarriedKg, Is.EqualTo(sold), "all of it went through the pipeline (a tonne a unit)");

            (EconomyWorld road, OilPipelines none, Firm roadField, Firm roadRefinery) = Oilfield(joined: false);
            RunHours(road, 48);
            long roadSold = 200_000 - roadField.Stock[Crude];
            Assert.That(roadSold, Is.GreaterThan(0));
            Assert.That(none.CarriedKg, Is.EqualTo(0), "no pipeline, no pipeline freight");
            Assert.That(refinery.ThisMonth.Freight * roadSold, Is.LessThan(roadRefinery.ThisMonth.Freight * sold),
                "less freight a tonne by pipeline than by lorry");
        }

        [Test]
        public void AFullPipelineLeavesTheRestToTheRoads()
        {
            (EconomyWorld w, OilPipelines pipes, Firm field, _) = Oilfield(joined: true);
            pipes.Carry(1, 8_000_000, GameCalendar.DayNumber(Start));
            RunHours(w, 2);
            Assert.That(pipes.CarriedKg, Is.EqualTo(8_000_000), "nothing more through it today");
            Assert.That(field.Stock[Crude], Is.LessThan(200_000), "the field still sold, by road");
        }

        [Test]
        public void APipelineToTheMapEdgeImportsCrudeForPremisesOnItsNetworkOnly()
        {
            OilPipelines pipes = Pipes();
            EconomyWorld w = World(pipes, new ExternalLinkView[0]);
            Firm joined = Open(w, "refinery", new MapPoint(3_000, 0), 4);
            Firm apart = Open(w, "refinery", new MapPoint(-3_000, 0), 4);
            pipes.Build("oil.crude_300", joined.Position, new MapPoint(3_990, joined.Position.Z), 0, out _);
            RunHours(w, 48);
            Assert.That(pipes.CarriedKg, Is.GreaterThan(0), "crude came in from outside through the pipeline");
            Assert.That(joined.Stock[Crude] + joined.InTransit[Crude], Is.GreaterThan(0));
            Assert.That(w.GoodsThisMonth[Crude].ImportedMu, Is.GreaterThan(0));
            Assert.That(apart.Stock[Crude] + apart.InTransit[Crude], Is.EqualTo(0), "a refinery off the network has no way in for crude");
        }

        [Test]
        public void TradeThroughPipelinesGoesOnTheSameAfterASave()
        {
            (EconomyWorld original, OilPipelines pipes, _, _) = Oilfield(joined: true);
            RunHours(original, 30);
            byte[] savedPipes = Bytes(pipes);
            byte[] saved = Save(original);

            OilPipelines readPipes;
            using (var r = new BinaryReader(new MemoryStream(savedPipes))) readPipes = OilPipelines.Read(r);
            readPipes.SetBounds(Min, Max);
            var loaded = new EconomyWorld(original.Catalog, new FixedFiscalRules(), new EconomyServices { Pipelines = readPipes }, original.Seed, 0);
            using (var r = new BinaryReader(new MemoryStream(saved))) loaded.Read(r);

            RunHours(original, 48);
            RunHours(loaded, 48);
            Assert.That(Save(loaded), Is.EqualTo(Save(original)), "the loaded game goes on exactly like the original");
            Assert.That(Bytes(readPipes), Is.EqualTo(Bytes(pipes)));
        }

        static byte[] Save(EconomyWorld world)
        {
            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) world.Write(w);
            return stream.ToArray();
        }

        [Test]
        public void ContentSaysWhichPipelinesCarryAGood()
        {
            static Dictionary<string, object> Root(string cargo) => new Dictionary<string, object>
            {
                ["goods"] = new List<object>
                {
                    new Dictionary<string, object> { ["id"] = "crude_oil", ["sector"] = "primary", ["cargo"] = cargo, ["price"] = 550.0, ["pipeline"] = "crude" },
                },
            };

            var c = new GoodsCatalog();
            GoodsContentReader.Read(c, Root("liquid"), "test");
            Assert.That(c.Good("crude_oil").Pipeline, Is.EqualTo("crude"));
            Assert.Throws<GoodsContentReader.ContentException>(() => GoodsContentReader.Read(new GoodsCatalog(), Root("bulk"), "test"), "gravel does not flow");
        }
    }
}
