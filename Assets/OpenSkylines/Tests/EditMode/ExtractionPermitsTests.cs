using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Opening a quarry, mine or field needs an environmental permit decided through politics (issue #136, <see cref="ExtractionPermits"/>).</summary>
    public class ExtractionPermitsTests
    {
        const float Size = 8_000f;

        static ResourceDeposits Deposits() =>
            new ResourceDeposits(new GeologyModel(3, 0f, (x, z) => GeologyUnit.Alluvium, (x, z) => 120f), new NumberLayerSet(0f, 0f, Size, Size, 8f));

        static MapPoint Rich(ResourceDeposits deposits, ResourceKind kind)
        {
            NumberLayer grid = deposits.Grid;
            for (int j = 4; j < grid.CellsZ - 4; j += 7)
            {
                for (int i = 4; i < grid.CellsX - 4; i += 7)
                {
                    if (deposits.Original(kind, i, j) > 0f) return new MapPoint((int)grid.CellX(i), (int)grid.CellZ(j));
                }
            }

            Assert.Fail($"no {kind} anywhere");
            return default;
        }

        [Test]
        public void APermitCoversItsResourceInsideItsDisc()
        {
            var permits = new ExtractionPermits();
            var at = new MapPoint(1_000, 2_000);
            Assert.That(permits.Covers("aggregates", at), Is.False, "nothing is permitted on a new map");
            Assert.That(permits.Covers("forest", at), Is.True, "forestry needs no environmental permit");
            Assert.That(ExtractionPermits.Needed("oil_gas"), Is.True);
            Assert.That(ExtractionPermits.Needed("fish"), Is.False);
            Assert.That(permits.Grant("forest", at, 300, 1), Is.Null);

            ExtractionPermit p = permits.Grant("aggregates", at, 300, 12);
            Assert.That(p.Id, Is.EqualTo(1));
            Assert.That(p.GrantedDay, Is.EqualTo(12));
            Assert.That(permits.Covers("aggregates", at), Is.True);
            Assert.That(permits.Covers("aggregates", new MapPoint(1_300, 2_000)), Is.True, "on the edge");
            Assert.That(permits.Covers("aggregates", new MapPoint(1_301, 2_000)), Is.False);
            Assert.That(permits.Covers("clay", at), Is.False, "a quarry's permit is not a clay pit's");
            Assert.That(permits.At(new MapPoint(1_100, 2_100)), Is.SameAs(p));

            Assert.That(permits.Grant("clay", at, 10, 1).RadiusM, Is.EqualTo(ExtractionPermits.MinRadiusM));
            Assert.That(permits.Grant("clay", at, 99_000, 1).RadiusM, Is.EqualTo(ExtractionPermits.MaxRadiusM));

            Assert.That(permits.Revoke(p.Id), Is.True);
            Assert.That(permits.Revoke(p.Id), Is.False);
            Assert.That(permits.Covers("aggregates", at), Is.False, "revoked: no new site opens there");
        }

        [Test]
        public void ASiteOpensOnlyInsideAPermitOverASurveyedDeposit()
        {
            ResourceDeposits deposits = Deposits();
            var permits = new ExtractionPermits();
            var sites = new ExtractionSites(deposits, null, permits);
            MapPoint at = Rich(deposits, ResourceKind.SandGravel);
            const int area = 20_000;
            foreach ((int i, int j) in deposits.CellsAround(at.X, at.Z, ExtractionReach.Radius("aggregates", area)))
            {
                deposits.RecordSurvey(ResourceKind.SandGravel, i, j, 60);
            }

            Assert.That(new ExtractionSites(deposits).Reaches("aggregates", at, area), Is.True, "without permits the survey is enough");
            Assert.That(sites.Reaches("aggregates", at, area), Is.False, "no permit yet");
            permits.Grant("aggregates", new MapPoint(at.X + 2_000, at.Z), 300, 1);
            Assert.That(sites.Reaches("aggregates", at, area), Is.False, "a permit elsewhere");
            permits.Grant("aggregates", new MapPoint(at.X + 100, at.Z), 300, 1);
            Assert.That(sites.Reaches("aggregates", at, area), Is.True);
            Assert.That(sites.Reaches("metal_ore", at, area), Is.False, "nor the deposit nor the permit");
        }

        [Test]
        public void PermitsSurviveWritingAndReading()
        {
            var permits = new ExtractionPermits();
            permits.Grant("aggregates", new MapPoint(10, -20), 300, 5);
            ExtractionPermit gone = permits.Grant("oil_gas", new MapPoint(-500, 700), 2_000, 6);
            permits.Grant("geothermal", new MapPoint(3, 4), 400, 7, grandfathered: true);
            permits.Revoke(gone.Id);

            var bytes = new MemoryStream();
            permits.Write(new BinaryWriter(bytes));
            bytes.Position = 0;
            ExtractionPermits read = ExtractionPermits.Read(new BinaryReader(bytes));

            Assert.That(read.Count, Is.EqualTo(2));
            Assert.That(read.GrandfatherPending, Is.False);
            ExtractionPermit a = read.Get(1), g = read.Get(3);
            Assert.That(a.Resource, Is.EqualTo("aggregates"));
            Assert.That(a.Centre, Is.EqualTo(new MapPoint(10, -20)));
            Assert.That(a.RadiusM, Is.EqualTo(300));
            Assert.That(a.GrantedDay, Is.EqualTo(5));
            Assert.That(g.Grandfathered, Is.True);
            Assert.That(read.Get(2), Is.Null);
            Assert.That(read.Grant("clay", new MapPoint(0, 0), 100, 8).Id, Is.EqualTo(4), "ids are never reused");

            var again = new MemoryStream();
            read.Write(new BinaryWriter(again));
            bytes = new MemoryStream();
            permits.Grant("clay", new MapPoint(0, 0), 100, 8);
            permits.Write(new BinaryWriter(bytes));
            Assert.That(again.ToArray(), Is.EqualTo(bytes.ToArray()), "the same permits write the same bytes");
        }

        [Test]
        public void SitesWorkingInAnOlderSaveKeepTheirPlace()
        {
            ExtractionPermits permits = ExtractionPermits.FromOlderSave();
            Assert.That(permits.GrandfatherPending, Is.True);
            var quarry = new MapPoint(100, 100);
            int given = permits.Grandfather(new[]
            {
                ("aggregates", quarry, 31_415),   // a disc of 100 m
                ("aggregates", new MapPoint(150, 100), 900),   // covered by the first
                ("forest", new MapPoint(4_000, 0), 9_000),     // needs none
                ("metal_ore", new MapPoint(-3_000, 0), 0),
            }, 40);

            Assert.That(given, Is.EqualTo(2));
            Assert.That(permits.GrandfatherPending, Is.False);
            ExtractionPermit p = permits.Get(1);
            Assert.That(p.Grandfathered, Is.True);
            Assert.That(p.RadiusM, Is.EqualTo(100), "over the premises only");
            Assert.That(p.GrantedDay, Is.EqualTo(40));
            Assert.That(permits.Get(2).RadiusM, Is.EqualTo(16));
            Assert.That(permits.Covers("aggregates", new MapPoint(300, 100)), Is.False, "not beyond the premises");
        }

        [Test]
        public void ThePermitIsAContestedProposalTheNeighboursFeel()
        {
            var at = new MapPoint(500, 600);
            ProposalRequest quarry = ExtractionPermits.Request(0, "aggregates", at, 300, "payload");
            Assert.That(quarry.Kind, Is.EqualTo(Decisions.EnvironmentalPermit));
            Assert.That(quarry.Contested, Is.True);
            Assert.That(quarry.HasLocation, Is.True);
            Assert.That(quarry.Location, Is.EqualTo(at));
            Assert.That(quarry.RadiusM, Is.EqualTo(300 + ExtractionPermits.NeighbourhoodM));
            Assert.That(quarry.LocalImpactBp[(int)Topic.Noise], Is.LessThan(0), "blasting and lorries");
            Assert.That(quarry.LocalImpactBp[(int)Topic.Pollution], Is.LessThan(0), "dust");
            Assert.That(quarry.CityImpactBp[(int)Topic.Jobs], Is.GreaterThan(0));
            Assert.That(quarry.Stance.Environment, Is.LessThan(0));
            Assert.That(quarry.Payload, Is.EqualTo("payload"));
            Assert.That(quarry.TitleArgs[1].ToString(), Is.EqualTo(OpenSkylines.Core.Setup.DisplayUnits.Area(283_000)), "the disc's area");

            ProposalRequest oil = ExtractionPermits.Request(0, "oil_gas", at, 300, null);
            ProposalRequest heat = ExtractionPermits.Request(0, "geothermal", at, 300, null);
            Assert.That(oil.Stance.Environment, Is.LessThan(heat.Stance.Environment), "wells for heat are gentler than oil");
            Assert.That(oil.LocalImpactBp[(int)Topic.Safety], Is.LessThan(heat.LocalImpactBp[(int)Topic.Safety]));
        }

        [Test]
        public void TheInterfaceOffersEveryPermitAndSaysWhenOneIsRefused()
        {
            // Issue #614: the resources offered, the deposit kinds behind each, and the notices.
            foreach (string resource in ExtractionPermits.Resources)
            {
                Assert.That(ExtractionPermits.Needed(resource), Is.True, resource);
                foreach (ResourceKind kind in ResourceDeposits.ForIndustryResource(resource))
                {
                    Assert.That(ExtractionPermits.ResourceFor(kind), Is.EqualTo(resource), kind.ToString());
                }
            }

            foreach (ResourceKind kind in ResourceDeposits.Kinds)
            {
                Assert.That(ExtractionPermits.ResourceFor(kind), Is.Not.Null, $"every deposit kind can be asked for: {kind}");
            }

            Assert.That(ExtractionPermits.GrantedNotice("clay").ToString(), Does.Contain("a clay pit"));

            var p = new Proposal { Kind = Decisions.EnvironmentalPermit, Title = new LocalText("An environmental permit"), Stage = ProposalStage.Rejected };
            Assert.That(ExtractionPermits.RefusedNotice(p)?.ToString(), Does.Contain("refused"));
            p.Stage = ProposalStage.StruckDown;
            Assert.That(ExtractionPermits.RefusedNotice(p)?.ToString(), Does.Contain("court"));
            foreach (ProposalStage stage in new[] { ProposalStage.Enacted, ProposalStage.Withdrawn, ProposalStage.AwaitingVote })
            {
                p.Stage = stage;
                Assert.That(ExtractionPermits.RefusedNotice(p).HasValue, Is.False, stage.ToString());
            }

            p.Kind = Decisions.Works;
            p.Stage = ProposalStage.Rejected;
            Assert.That(ExtractionPermits.RefusedNotice(p).HasValue, Is.False, "another decision's refusal is not a permit's");
        }

        [Test]
        public void TheDefaultRulesPutItToConsultationAndTheAssembly()
        {
            long start = GameCalendar.ToMilliseconds(2026, 1, 1);
            var services = new PoliticsServices { Voters = new StubVoters { Count = () => 600, Seed = 3 } };
            var w = new PoliticsWorld(new SimpleRules(), services, 3, start);
            w.StepDay(start);
            Proposal p = w.Submit(ExtractionPermits.Request(w.PlayerPartyId, "metal_ore", new MapPoint(0, 0), 500, "permit"));

            Assert.That(p.Kind, Is.EqualTo(Decisions.EnvironmentalPermit));
            Assert.That(p.Rule.ConsultationDays, Is.EqualTo(30));
            Assert.That(p.Rule.By, Is.EqualTo(Approver.Body));
            Assert.That(p.Stage, Is.EqualTo(ProposalStage.Consultation), "neighbours have their say before any vote");
            Assert.That(p.Contested, Is.True);
        }
    }
}
