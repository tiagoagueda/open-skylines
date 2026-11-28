using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>Seasons of tourism (issue #309): plain C#.</summary>
    public class TourismSeasonTests
    {
        static int D(int year, int month, int day) => (int)GameCalendar.DaysFromCivil(year, month, day);

        [Test]
        public void SummerDrawsMoreThanWinterAndBeachesMore()
        {
            Climate lisbon = ClimateCatalog.Lisbon;
            int july = TourismSeason.ClimatePermille(D(2027, 7, 15), lisbon, false, 0);
            int january = TourismSeason.ClimatePermille(D(2027, 1, 15), lisbon, false, 0);
            Assert.That(july, Is.GreaterThan(1000));
            Assert.That(january, Is.LessThan(1000));
            int beachJuly = TourismSeason.ClimatePermille(D(2027, 7, 15), lisbon, false, 1000);
            int beachJanuary = TourismSeason.ClimatePermille(D(2027, 1, 15), lisbon, false, 1000);
            Assert.That(beachJuly - beachJanuary, Is.GreaterThan(july - january), "a beach town's season swings more");
        }

        [Test]
        public void TheClimateAveragesOutOverTheYear()
        {
            foreach (Climate climate in new[] { ClimateCatalog.Lisbon, null })
            {
                long sum = 0;
                int from = D(2027, 1, 1), to = D(2028, 1, 1);
                for (int day = from; day < to; day++) sum += TourismSeason.ClimatePermille(day, climate, false, 500);
                Assert.That(sum / (to - from), Is.InRange(950, 1050));
            }
        }

        [Test]
        public void TheSouthHasItsSummerInJanuary()
        {
            Assert.That(TourismSeason.ClimatePermille(D(2027, 1, 15), null, true, 0),
                Is.GreaterThan(TourismSeason.ClimatePermille(D(2027, 7, 15), null, true, 0)));
            Assert.That(TourismSeason.ClimatePermille(D(2027, 7, 15), null, false, 0),
                Is.GreaterThan(TourismSeason.ClimatePermille(D(2027, 1, 15), null, false, 0)));
            Assert.That(TourismSeason.Southern(-33.9), Is.True);
            Assert.That(TourismSeason.Southern(38.7), Is.False);
        }

        [Test]
        public void HolidaysAndFestivalsMoveLeisure()
        {
            int day = D(2027, 5, 12);
            int plain = TourismSeason.LeisurePermille(day, null, false, false, 0);
            Assert.That(TourismSeason.LeisurePermille(day, null, false, true, 0), Is.EqualTo(plain * TourismSeason.SchoolHolidayPermille / 1000));
            Assert.That(GameCalendar.EasterSunday(2027), Is.EqualTo(D(2027, 3, 28)));
            Assert.That(TourismSeason.FestivalPermille(D(2027, 3, 26)), Is.EqualTo(TourismSeason.EasterPermille), "Good Friday");
            Assert.That(TourismSeason.FestivalPermille(D(2027, 12, 25)), Is.EqualTo(TourismSeason.ChristmasPermille));
            Assert.That(TourismSeason.FestivalPermille(D(2027, 12, 31)), Is.EqualTo(TourismSeason.NewYearPermille));
            Assert.That(TourismSeason.FestivalPermille(day), Is.EqualTo(1000));
            Assert.That(TourismSeason.LeisurePermille(day, null, false, true, 0), Is.InRange(TourismSeason.MinPermille, TourismSeason.MaxPermille));
        }

        [Test]
        public void BusinessDipsInAugustAndAtChristmas()
        {
            Assert.That(TourismSeason.BusinessPermille(D(2027, 5, 12), false), Is.EqualTo(1000));
            Assert.That(TourismSeason.BusinessPermille(D(2027, 8, 10), false), Is.EqualTo(TourismSeason.BusinessHolidayMonthPermille));
            Assert.That(TourismSeason.BusinessPermille(D(2027, 7, 10), false), Is.EqualTo(TourismSeason.BusinessEarlySummerPermille));
            Assert.That(TourismSeason.BusinessPermille(D(2027, 12, 28), false), Is.EqualTo(TourismSeason.BusinessChristmasPermille));
            Assert.That(TourismSeason.BusinessPermille(D(2027, 3, 25), false), Is.EqualTo(TourismSeason.BusinessEasterPermille));
            Assert.That(TourismSeason.BusinessPermille(D(2027, 1, 20), true), Is.EqualTo(TourismSeason.BusinessHolidayMonthPermille), "the south's summer holiday");
            Assert.That(TourismSeason.BusinessPermille(D(2027, 8, 10), true), Is.EqualTo(1000));
        }

        [Test]
        public void BeachShareIsOfThePoints()
        {
            var list = new List<Attraction>
            {
                new Attraction { Spec = new AttractionSpec { Kind = AttractionKind.Beach, Points = 30 } },
                new Attraction { Spec = new AttractionSpec { Kind = AttractionKind.Museum, Points = 90 } },
            };
            Assert.That(TourismSeason.BeachPermille(list), Is.EqualTo(250));
            Assert.That(TourismSeason.BeachPermille(null), Is.Zero);
        }

        [Test]
        public void TheLogKeepsTheSeason()
        {
            var log = new TourismLog { SeasonPermille = 1730, BusinessSeasonPermille = 600, SeasonDay = 21_000 };
            var stream = new MemoryStream();
            using (var o = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) log.Write(o);
            stream.Position = 0;
            TourismLog back;
            using (var i = new BinaryReader(stream)) back = TourismLog.Read(i);
            Assert.That(back.SeasonPermille, Is.EqualTo(1730));
            Assert.That(back.BusinessSeasonPermille, Is.EqualTo(600));
            Assert.That(back.SeasonDay, Is.EqualTo(21_000));
        }

        [Test]
        public void ALowSeasonBringsFewerGuests()
        {
            Assert.That(Arrivals(200, 200), Is.LessThan(Arrivals(1000, 1000)));
            Assert.That(Arrivals(1000, 300), Is.LessThanOrEqualTo(Arrivals(1000, 1000)), "business travel dips too (few jobs in this town)");
        }

        /// <summary>Parties that wanted to come over twenty days, booked or turned away.</summary>
        static long Arrivals(int leisure, int business)
        {
            var c = new GoodsCatalog();
            c.Add(new GoodDef { Id = "bread", Cargo = CargoClass.General, WorldPriceCents = 3000_00, HouseholdMicroPerPersonDay = 1000, Necessity = 5 });
            c.Add(new GoodDef { Id = HotelDemand.LodgingGoodId, Sector = GoodSector.Service, Cargo = CargoClass.None, Unit = "night", WorldPriceCents = 90_00 });
            var bakery = new IndustryDef { Id = "bakery", SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 4 };
            bakery.Outputs.Add(new GoodRate(0, 250));
            c.Add(bakery);
            var hotel = new IndustryDef
            {
                Id = "hotel", Kind = IndustryKind.Service, LandUse = "commercial", FloorAreaPerWorkerM2 = 100,
                SkillMixMilli = new[] { 1000, 0, 0, 0 }, MinWorkers = 3, MaxWorkers = 300, StartWorkers = 20,
                Hours = new OpeningHours(0, OpeningHours.MinutesPerDay, OpeningHours.EveryDay),
            };
            hotel.Outputs.Add(new GoodRate(1, 2400));
            c.Add(hotel);
            var services = new EconomyServices
            {
                Households = new SyntheticHouseholds(3000, new MapPoint(0, 0), 1500, 5),
                Sites = new VirtualSites(),
            };
            var links = new FixedConnections();
            links.Set(new[] { new ExternalLinkView { Id = 1, Mode = TransportMode.Road, Position = new MapPoint(-5000, 0), RegionId = 0 } });
            services.Connections = links;
            var w = new EconomyWorld(c, new FixedFiscalRules(), services, 5, GameCalendar.ToMilliseconds(2026, 3, 2));
            Assert.That(w.Services.Sites.TryFindSite("commercial", 0, 2000, null, new MapPoint(300, 0), out FirmSite site));
            w.Found(c.Industry("hotel"), site);
            w.TourismSeasonPermille = leisure;
            w.TourismBusinessSeasonPermille = business;

            long total = 0;
            long now = w.NowMs;
            for (int d = 0; d < 20; d++)
            {
                for (int h = 0; h < 24; h++) w.Step(now += EconomyMath.MsPerHour);
                total += w.LastHotelNight.Booked + w.LastHotelNight.TurnedAway;
            }

            return total;
        }
    }
}
