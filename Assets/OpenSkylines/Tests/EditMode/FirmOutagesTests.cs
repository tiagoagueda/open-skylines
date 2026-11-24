using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Tests
{
    /// <summary>Firms work less, or shut, when the utilities fail at their premises.</summary>
    public class FirmOutagesTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);

        static readonly SiteServices NoPower = new SiteServices { Power = false, Water = true, Broadband = true };
        static readonly SiteServices NoWater = new SiteServices { Power = true, Water = false, Broadband = true };
        static readonly SiteServices SlowBroadband = new SiteServices { Power = true, Water = true, Broadband = false };

        static IndustryDef Industry(IndustryKind kind, string landUse) => new IndustryDef { Id = "x", Kind = kind, LandUse = landUse };

        [Test]
        public void EachKindOfFirmNeedsItsServices()
        {
            IndustryDef factory = Industry(IndustryKind.Producer, "industrial");
            IndustryDef farm = Industry(IndustryKind.Producer, "agricultural");
            IndustryDef office = Industry(IndustryKind.Office, "commercial");
            IndustryDef restaurant = Industry(IndustryKind.Service, "commercial");
            IndustryDef shop = Industry(IndustryKind.Retail, "commercial");

            Assert.That(FirmOutages.WorkPermille(factory, SiteServices.All), Is.EqualTo(1000));
            Assert.That(FirmOutages.WorkPermille(factory, NoPower), Is.Zero, "machines stop");
            Assert.That(FirmOutages.WorkPermille(farm, NoPower), Is.EqualTo(700), "the fields go on");
            Assert.That(FirmOutages.WorkPermille(shop, NoPower), Is.Zero, "no lights, no tills");
            Assert.That(FirmOutages.WorkPermille(restaurant, NoWater), Is.Zero);
            Assert.That(FirmOutages.WorkPermille(factory, NoWater), Is.EqualTo(500));
            Assert.That(FirmOutages.WorkPermille(office, SlowBroadband), Is.EqualTo(500));
            Assert.That(FirmOutages.WorkPermille(shop, SlowBroadband), Is.EqualTo(900));

            var both = new SiteServices { Power = true, Water = false, Broadband = false };
            Assert.That(FirmOutages.WorkPermille(factory, both), Is.EqualTo(500 * 950 / 1000), "failures multiply");
            Assert.That(FirmOutages.Reason(factory, both), Is.EqualTo("no water"), "the worse of the two");
            Assert.That(FirmOutages.Reason(office, SiteServices.All), Is.Null);
        }

        /// <summary>Every site without power.</summary>
        sealed class Blackout : ISiteServices
        {
            public bool TryGetServices(int siteId, out SiteServices services)
            {
                services = NoPower;
                return true;
            }
        }

        [Test]
        public void ABlackoutShutsTheBakeriesAndTellsThePlayer()
        {
            GoodsCatalog catalog = new GoodsCatalog();
            catalog.Add(new GoodDef { Id = "grain", Sector = GoodSector.Primary, Cargo = CargoClass.Bulk, WorldPriceCents = 230_00 });
            catalog.Add(new GoodDef { Id = "bread", Cargo = CargoClass.General, WorldPriceCents = 3000_00, HouseholdMicroPerPersonDay = 1000, IncomeElasticityMilli = 300, Necessity = 5 });
            var bakery = new IndustryDef { Id = "bakery", SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 4 };
            bakery.Inputs.Add(new GoodRate(0, 400));
            bakery.Outputs.Add(new GoodRate(1, 250));
            catalog.Add(bakery);

            EconomyWorld Run(ISiteServices utilities)
            {
                var services = new EconomyServices
                {
                    Households = new SyntheticHouseholds(400, new MapPoint(0, 0), 1500, 11),
                    Sites = new VirtualSites(),
                    Utilities = utilities,
                };
                var connections = new FixedConnections();
                connections.Set(new[] { new ExternalLinkView { Id = 1, Mode = TransportMode.Road, Position = new MapPoint(-5000, 0), RegionId = 0 } });
                services.Connections = connections;
                var w = new EconomyWorld(catalog, new FixedFiscalRules(), services, 11, Start);
                long now = w.NowMs;
                for (int h = 0; h < 24 * 31 * 6; h++) w.Step(now += EconomyMath.MsPerHour);
                return w;
            }

            EconomyWorld normal = Run(new AllServices());
            EconomyWorld dark = Run(new Blackout());
            Assert.That(normal.ActiveFirms.Any(f => f.Industry.Id == "bakery"), "the test needs a bakery to open");
            Assert.That(normal.GoodsLastMonth[1].ProducedMu, Is.GreaterThan(0), "with power, bread is baked");

            Assert.That(dark.GoodsLastMonth[1].ProducedMu, Is.Zero, "without power, no bread is baked");
            Assert.That(dark.FirmsShut, Is.EqualTo(dark.ActiveFirms.Count()));
            Assert.That(dark.ActiveFirms.All(f => f.WorkPermille == 0 && f.Hindered == "no power"), Is.True);
            Assert.That(normal.FirmsShut, Is.Zero);
        }
    }
}
