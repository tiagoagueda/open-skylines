using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Tests
{
    /// <summary>Shopping and going out pick real, open shops and bars (issue #297). Plain C#.</summary>
    public class TripVenuesTests
    {
        // 1 January 2026 was a Thursday, so the 2nd is a Friday and the 4th a Sunday.
        static long At(int day, int hour, int minute = 0) => GameCalendar.ToMilliseconds(2026, 1, day, hour, minute, 0);

        static OpeningHours ShopHours => new OpeningHours(9 * 60, 20 * 60, OpeningHours.MondayToSaturday);
        static OpeningHours BarHours => new OpeningHours(21 * 60, 4 * 60, OpeningHours.EveryDay);

        static Venue V(VenueKind kind, int firm, int x, OpeningHours hours, int capacity = 1000) =>
            new Venue { Kind = kind, FirmId = firm, SiteId = 100 + firm, Position = new MapPoint(x, 0), Hours = hours, CapacityPerDay = capacity };

        static readonly MapPoint Home = new MapPoint(0, 0);

        [Test]
        public void PicksTheNearestOpenShop()
        {
            var venues = new TripVenues();
            venues.Add(V(VenueKind.Shop, 1, 3000, ShopHours));
            venues.Add(V(VenueKind.Shop, 2, 800, ShopHours));
            Assert.That(venues.TryPick(VenueKind.Shop, Home, At(2, 11), false, 7, 1, 1, out Venue v));
            Assert.That(v.FirmId, Is.EqualTo(2), "the nearer one");
            Assert.That(venues.VisitsTo(2), Is.EqualTo(1));
            Assert.That(venues.TryPick(VenueKind.Shop, Home, At(4, 11), false, 7, 1, 1, out _), Is.False, "both shut on Sunday");
            Assert.That(venues.TryPick(VenueKind.Shop, Home, At(2, 19, 45), false, 7, 1, 1, out _), Is.False, "too near closing to shop");
            Assert.That(venues.TryPick(VenueKind.Eatery, Home, At(2, 11), false, 7, 1, 1, out _), Is.False, "no restaurants at all");
        }

        [Test]
        public void SkipsShopsOutOfReachOrShutOnArrival()
        {
            var venues = new TripVenues();
            venues.Add(V(VenueKind.Shop, 1, 7000, ShopHours));
            Assert.That(venues.TryPick(VenueKind.Shop, Home, At(2, 11), true, 7, 1, 1, out _), Is.False, "beyond the shopping distance");

            venues = new TripVenues();
            venues.Add(V(VenueKind.Shop, 1, 4000, ShopHours));
            Assert.That(venues.TryPick(VenueKind.Shop, Home, At(2, 8, 40), false, 7, 1, 1, out _), "opens by the time a bus gets there");
            Assert.That(venues.TryPick(VenueKind.Shop, Home, At(2, 8, 0), false, 7, 1, 1, out _), Is.False, "still shut on arrival");
        }

        [Test]
        public void BusyShopsSendPeopleFurther()
        {
            var venues = new TripVenues();
            venues.Add(V(VenueKind.Shop, 1, 500, ShopHours, capacity: 10));
            venues.Add(V(VenueKind.Shop, 2, 2500, ShopHours, capacity: 1000));
            int near = 0, far = 0;
            for (ulong person = 1; person <= 40; person++)
            {
                Assert.That(venues.TryPick(VenueKind.Shop, Home, At(2, 11), true, person, 9, 1, out Venue v));
                if (v.FirmId == 1) near++;
                else far++;
            }

            Assert.That(near, Is.GreaterThan(0));
            Assert.That(near, Is.LessThanOrEqualTo(20), "never past twice its capacity");
            Assert.That(far, Is.GreaterThan(0), "the rest go to the bigger shop further away");
            Assert.That(venues.VisitsTo(1) + venues.VisitsTo(2), Is.EqualTo(40));
        }

        [Test]
        public void WeightCountsSampledTrips()
        {
            var venues = new TripVenues();
            venues.Add(V(VenueKind.Shop, 1, 500, ShopHours, capacity: 10));
            Assert.That(venues.TryPick(VenueKind.Shop, Home, At(2, 11), true, 1, 9, 30, out _));
            Assert.That(venues.VisitsTo(1), Is.EqualTo(30));
            Assert.That(venues.TryPick(VenueKind.Shop, Home, At(2, 11), true, 2, 9, 1, out _), Is.False, "full for the day");
        }

        [Test]
        public void BarsAreOpenPastMidnight()
        {
            var venues = new TripVenues();
            venues.Add(V(VenueKind.Nightlife, 4, 1000, BarHours));
            Assert.That(venues.TryPick(VenueKind.Nightlife, Home, At(2, 22, 30), false, 3, 1, 1, out Venue v));
            Assert.That(v.FirmId, Is.EqualTo(4));
            Assert.That(venues.TryPick(VenueKind.Nightlife, Home, At(3, 1, 0), false, 3, 1, 1, out _), "still open at one");
            Assert.That(venues.TryPick(VenueKind.Nightlife, Home, At(2, 18, 0), false, 3, 1, 1, out _), Is.False, "not open yet");
        }

        [Test]
        public void BarsAreNotRestaurants()
        {
            Assert.That(TripVenues.IsNightVenue(BarHours));
            Assert.That(TripVenues.IsNightVenue(new OpeningHours(18 * 60, 24 * 60, OpeningHours.EveryDay)), "opens in the evening");
            Assert.That(TripVenues.IsNightVenue(OpeningHours.For(IndustryKind.Service)), Is.False, "restaurants open 10:00 to 23:00");
            Assert.That(TripVenues.IsNightVenue(OpeningHours.Always), Is.False);
            Assert.That(TripVenues.IsNightVenue(default), Is.False);
        }

        [Test]
        public void SamePicksEveryTime()
        {
            TripVenues Make()
            {
                var venues = new TripVenues();
                for (int i = 0; i < 6; i++) venues.Add(V(VenueKind.Shop, i, 300 + 150 * i, ShopHours, capacity: 15));
                return venues;
            }

            TripVenues a = Make(), b = Make();
            for (ulong person = 1; person <= 60; person++)
            {
                Assert.That(a.TryPick(VenueKind.Shop, Home, At(2, 11), true, person, 5, 1, out Venue va), Is.EqualTo(b.TryPick(VenueKind.Shop, Home, At(2, 11), true, person, 5, 1, out Venue vb)));
                Assert.That(va.FirmId, Is.EqualTo(vb.FirmId));
            }
        }

        [Test]
        public void TakesTheEconomysShopsAndBars()
        {
            var c = new GoodsCatalog();
            c.Add(new GoodDef { Id = "food", Sector = GoodSector.Manufactured, Cargo = CargoClass.None, Unit = "t", WorldPriceCents = 10_00, HouseholdMicroPerPersonDay = 1000 });
            c.Add(new GoodDef { Id = "fun", Sector = GoodSector.Service, Cargo = CargoClass.None, Unit = "h", WorldPriceCents = 10_00, HouseholdMicroPerPersonDay = 1000 });
            var shop = new IndustryDef { Id = "shop", Kind = IndustryKind.Retail, LandUse = "commercial", SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 1, Hours = ShopHours, SalesCentsPerWorkerDay = 500_00 };
            shop.Sells.Add(0);
            var bar = new IndustryDef { Id = "bar", Kind = IndustryKind.Service, LandUse = "commercial", SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 1, Hours = BarHours };
            bar.Outputs.Add(new GoodRate(1, 4000));
            var cafe = new IndustryDef { Id = "cafe", Kind = IndustryKind.Service, LandUse = "commercial", SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 1, Hours = new OpeningHours(8 * 60, 20 * 60, OpeningHours.EveryDay) };
            cafe.Outputs.Add(new GoodRate(1, 4000));
            c.Add(shop);
            c.Add(bar);
            c.Add(cafe);
            var w = new EconomyWorld(c, new FixedFiscalRules(), new EconomyServices(), 3, At(1, 0));
            var sites = (VirtualSites)w.Services.Sites;
            sites.TryFindSite("commercial", 0, 100, null, new MapPoint(100, 0), out FirmSite s1);
            Firm emptyShop = w.Found(shop, s1);
            sites.TryFindSite("commercial", 0, 100, null, new MapPoint(200, 0), out FirmSite s2);
            Firm stockedShop = w.Found(shop, s2);
            stockedShop.Stock[0] = 5000;
            sites.TryFindSite("commercial", 0, 100, null, new MapPoint(300, 0), out FirmSite s3);
            Firm barFirm = w.Found(bar, s3);
            sites.TryFindSite("commercial", 0, 100, null, new MapPoint(400, 0), out FirmSite s4);
            Firm cafeFirm = w.Found(cafe, s4);

            TripVenues venues = TripVenues.From(w);
            Assert.That(venues.Count(VenueKind.Shop), Is.EqualTo(1), "a shop with nothing to sell is not a destination");
            Assert.That(venues.Of(VenueKind.Shop)[0].FirmId, Is.EqualTo(stockedShop.Id));
            Assert.That(venues.Of(VenueKind.Shop)[0].Position, Is.EqualTo(stockedShop.Position));
            Assert.That(venues.Of(VenueKind.Shop)[0].SiteId, Is.EqualTo(s2.Id));
            Assert.That(venues.Count(VenueKind.Nightlife), Is.EqualTo(1));
            Assert.That(venues.Of(VenueKind.Nightlife)[0].FirmId, Is.EqualTo(barFirm.Id));
            Assert.That(venues.Count(VenueKind.Eatery), Is.EqualTo(1));
            Assert.That(venues.Of(VenueKind.Eatery)[0].FirmId, Is.EqualTo(cafeFirm.Id));
            Assert.That(venues.Of(VenueKind.Eatery)[0].CapacityPerDay, Is.GreaterThanOrEqualTo(TripVenues.MinCapacity));
            Assert.That(emptyShop.Stock[0], Is.EqualTo(0));

            Assert.That(TripVenues.From(null).Count(VenueKind.Shop), Is.EqualTo(0));
        }
    }
}
