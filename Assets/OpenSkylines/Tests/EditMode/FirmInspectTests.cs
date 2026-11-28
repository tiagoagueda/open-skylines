using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.UI;

namespace OpenSkylines.Tests
{
    /// <summary>What the firm inspect panel says (issue #91), and the economy's read-only lookups behind it.</summary>
    public class FirmInspectTests
    {
        static readonly long Monday = GameCalendar.ToMilliseconds(2026, 11, 23);

        static IndustryDef Industry(IndustryKind kind, string landUse = "industrial")
        {
            var i = new IndustryDef { Id = "x", Kind = kind, LandUse = landUse, SkillMixMilli = new[] { 1000, 0, 0, 0 } };
            i.Outputs.Add(new GoodRate(0, 1000));
            return i;
        }

        [Test]
        public void EveryOutageIsListedWorstFirstWithWhatItLeaves()
        {
            IndustryDef factory = Industry(IndustryKind.Producer);
            var s = new SiteServices { Power = true, Water = false, Broadband = false };
            List<FirmHoldback> list = FirmFacts.Holdbacks(factory, s);
            Assert.That(list.Count, Is.EqualTo(2));
            Assert.That(list[0].English, Is.EqualTo("No water at its premises"));
            Assert.That(list[0].WorkPermille, Is.EqualTo(500), "a factory runs at half without water");
            Assert.That(list[1].WorkPermille, Is.EqualTo(950), "and slows a little with slow broadband");

            s.Power = false;
            s.FloodDamagePermille = 100;
            list = FirmFacts.Holdbacks(factory, s);
            Assert.That(list[0].English, Is.EqualTo("No power at its premises"));
            Assert.That(list[0].WorkPermille, Is.EqualTo(0));
            Assert.That(list.Count, Is.EqualTo(4));

            Assert.That(FirmFacts.Holdbacks(factory, SiteServices.All), Is.Empty);
        }

        [Test]
        public void OpenNowFollowsTheHoursOutagesAndClosing()
        {
            OpeningHours shop = OpeningHours.For(IndustryKind.Retail);
            long tenAm = Monday + 10 * GameCalendar.MsPerHour;
            long ninePm = Monday + 21 * GameCalendar.MsPerHour;
            Assert.That(FirmFacts.OpenNow(FirmState.Active, 1000, shop, tenAm).Tone, Is.EqualTo(FactTone.Good));
            Assert.That(FirmFacts.OpenNow(FirmState.Active, 1000, shop, ninePm).English, Is.EqualTo("Closed now: outside its hours"));
            Assert.That(FirmFacts.OpenNow(FirmState.Active, 0, shop, tenAm).English, Is.EqualTo("Shut today by an outage"));
            Assert.That(FirmFacts.OpenNow(FirmState.Closed, 1000, shop, tenAm).Tone, Is.EqualTo(FactTone.Bad));
        }

        [Test]
        public void HoursAreToldInWords()
        {
            Assert.That(FirmFacts.HoursText(OpeningHours.For(IndustryKind.Retail)), Is.EqualTo("Open 09:00–20:00, Monday to Saturday"));
            Assert.That(FirmFacts.HoursText(OpeningHours.Always), Is.EqualTo("Open around the clock"));
            Assert.That(FirmFacts.HoursText(new OpeningHours(21 * 60, 4 * 60, 0x70)), Is.EqualTo("Open 21:00–04:00 (past midnight), Fri, Sat, Sun"));
            Assert.That(FirmFacts.Clock(OpeningHours.MinutesPerDay), Is.EqualTo("24:00"));
        }

        [Test]
        public void StaffingStockAndOutlookTones()
        {
            Assert.That(FirmFacts.Staffing(0, 4).Tone, Is.EqualTo(FactTone.Bad));
            Assert.That(FirmFacts.Staffing(3, 4).Tone, Is.EqualTo(FactTone.Warning));
            Assert.That(FirmFacts.Staffing(4, 4).Tone, Is.EqualTo(FactTone.Good));

            Assert.That(FirmFacts.StockTenthsOfDays(2500, 1000), Is.EqualTo(25));
            Assert.That(FirmFacts.StockTenthsOfDays(2500, 0), Is.EqualTo(-1));
            Assert.That(FirmFacts.StockTone(5), Is.EqualTo(FactTone.Bad));
            Assert.That(FirmFacts.StockTone(15), Is.EqualTo(FactTone.Warning));
            Assert.That(FirmFacts.StockTone(-1), Is.EqualTo(FactTone.Normal));

            Assert.That(FirmFacts.Outlook(FirmState.Active, 0, 0, 1000_00, 500_00).Tone, Is.EqualTo(FactTone.Good));
            Assert.That(FirmFacts.Outlook(FirmState.Active, 1, 0, 1000_00, 500_00).English, Is.EqualTo("Losing money"));
            Assert.That(FirmFacts.Outlook(FirmState.Active, 2, 0, -1, 500_00).Tone, Is.EqualTo(FactTone.Bad));
            Assert.That(FirmFacts.Outlook(FirmState.Active, 0, 2, 1000_00, 500_00).Tone, Is.EqualTo(FactTone.Bad));
            Assert.That(FirmFacts.Outlook(FirmState.Closed, 0, 0, 0, 0).English, Is.EqualTo("Closed"));
        }

        [Test]
        public void EveryKindHasAName()
        {
            foreach (IndustryKind k in System.Enum.GetValues(typeof(IndustryKind)))
            {
                Assert.That(FirmFacts.Kind(k), Is.Not.Empty);
            }

            for (int d = 0; d < 7; d++) Assert.That(FirmFacts.DayName(d), Is.Not.Empty);
        }

        [Test]
        public void TheEconomyFindsFirmsAndTheirDeliveries()
        {
            var c = new GoodsCatalog();
            c.Add(new GoodDef { Id = "grain", Sector = GoodSector.Primary, Cargo = CargoClass.Bulk, WorldPriceCents = 230_00 });
            c.Add(new GoodDef { Id = "bread", WorldPriceCents = 3000_00, HouseholdMicroPerPersonDay = 1000 });
            var farmDef = new IndustryDef { Id = "farm", LandUse = "agricultural", SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 2 };
            farmDef.Outputs.Add(new GoodRate(0, 1000));
            c.Add(farmDef);
            var bakeryDef = new IndustryDef { Id = "bakery", SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 4 };
            bakeryDef.Inputs.Add(new GoodRate(0, 400));
            bakeryDef.Outputs.Add(new GoodRate(1, 250));
            c.Add(bakeryDef);

            var services = new EconomyServices { Sites = new VirtualSites() };
            var w = new EconomyWorld(c, new FixedFiscalRules(), services, 3, Monday);
            var sites = (VirtualSites)services.Sites;
            sites.TryFindSite("agricultural", 0, 100, null, new MapPoint(100, 0), out FirmSite farmSite);
            Firm farm = w.Found(farmDef, farmSite);
            farm.Stock[0] = 50_000;
            sites.TryFindSite("industrial", 0, 100, null, new MapPoint(30_000, 0), out FirmSite bakerySite);
            Firm bakery = w.Found(bakeryDef, bakerySite);
            for (int i = 0; i < 4; i++) bakery.Employees.Add(new Employee { PersonId = -100 - i, HouseholdId = -1, Skill = SkillLevel.Basic, RegionId = -1 });

            Assert.That(w.FirmById(bakery.Id), Is.SameAs(bakery));
            Assert.That(w.FirmById(99), Is.Null);
            Assert.That(w.FirmById(-1), Is.Null);

            // Step until the bakery orders grain from the farm and it is on its way.
            var inbound = new List<Shipment>();
            var outbound = new List<Shipment>();
            long now = w.NowMs;
            for (int h = 0; h < 48 && inbound.Count == 0; h++)
            {
                w.Step(now += EconomyMath.MsPerHour);
                inbound.Clear();
                w.ShipmentsOf(bakery.Id, inbound, null);
            }

            Assert.That(inbound, Is.Not.Empty, "the grain is on its way");
            Assert.That(inbound[0].FromFirm, Is.EqualTo(farm.Id));
            w.ShipmentsOf(farm.Id, null, outbound);
            Assert.That(outbound.Count, Is.EqualTo(inbound.Count), "the farm sees the same loads going out");
            for (int i = 1; i < inbound.Count; i++) Assert.That(inbound[i].Id, Is.GreaterThan(inbound[i - 1].Id));
        }
    }
}
