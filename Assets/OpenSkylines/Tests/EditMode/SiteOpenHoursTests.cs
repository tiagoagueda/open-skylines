using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Tests
{
    /// <summary>Buildings' shutters and doors follow the hours of the firm inside (issue #384). Plain C#.</summary>
    public class SiteOpenHoursTests
    {
        // 1 January 2026 was a Thursday, so the 2nd is a Friday and the 4th a Sunday.
        static long At(int day, int hour, int minute = 0, int second = 0) => GameCalendar.ToMilliseconds(2026, 1, day, hour, minute, second);

        static OpeningHours Shop => new OpeningHours(9 * 60, 20 * 60, OpeningHours.MondayToSaturday);

        [Test]
        public void EasesAtOpeningAndClosing()
        {
            OpeningHours shop = Shop;
            Assert.That(SiteOpenHours.Eased(shop, At(2, 8, 59)), Is.EqualTo(0f), "shut before opening");
            Assert.That(SiteOpenHours.Eased(shop, At(2, 9)), Is.EqualTo(0f), "starts rolling up at opening");
            Assert.That(SiteOpenHours.Eased(shop, At(2, 9, 1)), Is.EqualTo(0.5f).Within(1e-4f), "half way after a minute");
            Assert.That(SiteOpenHours.Eased(shop, At(2, 9, 1, 30)), Is.EqualTo(0.75f).Within(1e-4f));
            Assert.That(SiteOpenHours.Eased(shop, At(2, 9, 2)), Is.EqualTo(1f), "up after two minutes");
            Assert.That(SiteOpenHours.Eased(shop, At(2, 12)), Is.EqualTo(1f));
            Assert.That(SiteOpenHours.Eased(shop, At(2, 20)), Is.EqualTo(1f), "starts coming down at closing");
            Assert.That(SiteOpenHours.Eased(shop, At(2, 20, 0, 30)), Is.EqualTo(0.75f).Within(1e-4f));
            Assert.That(SiteOpenHours.Eased(shop, At(2, 20, 2)), Is.EqualTo(0f), "down two minutes after closing");
            Assert.That(SiteOpenHours.Eased(shop, At(4, 12)), Is.EqualTo(0f), "shut on Sunday");
            Assert.That(SiteOpenHours.Eased(shop, At(2, 9, 1), 0), Is.EqualTo(1f), "no ease: at once");
            Assert.That(SiteOpenHours.Eased(OpeningHours.Always, At(2, 0)), Is.EqualTo(1f), "round the clock never shuts at midnight");
            Assert.That(SiteOpenHours.Eased(default, At(2, 12)), Is.EqualTo(0f), "a firm shut by an outage");
            Assert.That(SiteOpenHours.Eased(shop, GameCalendar.ToMilliseconds(1969, 12, 26, 9, 1)), Is.EqualTo(0.5f).Within(1e-4f), "before the epoch too (a Friday)");
        }

        [Test]
        public void NightVenuesEasePastMidnight()
        {
            var bar = new OpeningHours(21 * 60, 2 * 60, OpeningHours.EveryDay);
            Assert.That(SiteOpenHours.Eased(bar, At(2, 0)), Is.EqualTo(1f), "midnight changes nothing");
            Assert.That(SiteOpenHours.Eased(bar, At(2, 2, 1)), Is.EqualTo(0.5f).Within(1e-4f), "coming down after two");
        }

        [Test]
        public void SitesTakeTheMostOpenFirmElseTheFallback()
        {
            var sites = new SiteOpenHours();
            sites.Add(5, Shop);
            sites.Add(5, new OpeningHours(18 * 60, 23 * 60, OpeningHours.EveryDay));
            Assert.That(sites.Count, Is.EqualTo(1));
            Assert.That(sites.OpenAmount(5, At(4, 19), 0.3f), Is.EqualTo(1f), "the bar is open on Sunday evening");
            Assert.That(sites.OpenAmount(5, At(4, 12), 0.3f), Is.EqualTo(0f), "both shut on Sunday noon");
            Assert.That(sites.OpenAmount(6, At(4, 12), 0.3f), Is.EqualTo(0.3f), "no firm: the generic table");
            Assert.That(sites.TryOpenAmount(6, At(4, 12), out _), Is.False);
        }

        [Test]
        public void FollowsTheEconomysFirms()
        {
            var c = new GoodsCatalog();
            c.Add(new GoodDef { Id = "things", Sector = GoodSector.Service, Cargo = CargoClass.None, Unit = "h", WorldPriceCents = 10_00, HouseholdMicroPerPersonDay = 1000 });
            var shop = new IndustryDef { Id = "shop", Kind = IndustryKind.Service, LandUse = "commercial", SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 1, Hours = Shop };
            shop.Outputs.Add(new GoodRate(0, 4000));
            c.Add(shop);
            var w = new EconomyWorld(c, new FixedFiscalRules(), new EconomyServices(), 3, At(1, 0));
            ((VirtualSites)w.Services.Sites).TryFindSite("commercial", 0, 100, null, new MapPoint(100, 0), out FirmSite site);

            var sites = new SiteOpenHours();
            Assert.That(sites.RefreshIfStale(w, At(2, 12)), "first look");
            Assert.That(sites.Count, Is.EqualTo(0));
            Firm f = w.Found(shop, site);
            Assert.That(sites.RefreshIfStale(w, At(2, 12)), "a firm was founded");
            Assert.That(sites.RefreshIfStale(w, At(2, 13)), Is.False, "nothing changed the same day");

            OpeningHours hours = f.Hours;
            long noon = At(2, 12), sunday = At(4, 12);
            Assert.That(sites.OpenAmount(site.Id, noon, 0f), Is.EqualTo(f.IsOpenAt(noon) ? 1f : 0f));
            Assert.That(sites.OpenAmount(site.Id, noon, 0f), Is.EqualTo(1f), "open at noon on Friday");
            Assert.That(sites.RefreshIfStale(w, sunday), "a new day");
            Assert.That(sites.OpenAmount(site.Id, sunday, 1f), Is.EqualTo(0f), "shut on Sunday, whatever the generic table says");
            Assert.That(sites.OpenAmount(site.Id, At(2, hours.OpenMinute / 60, hours.OpenMinute % 60 + 1), 0f), Is.EqualTo(0.5f).Within(1e-4f), "rolling up a minute after it opens");

            Assert.That(sites.RefreshIfStale(null, sunday), "the economy went away");
            Assert.That(sites.Count, Is.EqualTo(0));
        }

        [Test]
        public void BuildingsCanDriveHoursFromTheirFirm()
        {
            AnimationInputs i = AnimationInputs.At(At(2, 23), 10).WithHours(0.4f);
            Assert.That(i.Value(AnimationDriver.Hours), Is.EqualTo(0.4f));
            Assert.That(i.Seconds, Is.EqualTo(10));
            Assert.That(AnimationInputs.At(At(2, 23), 0).WithHours(3f).Hours, Is.EqualTo(1f), "clamped");
        }
    }
}
