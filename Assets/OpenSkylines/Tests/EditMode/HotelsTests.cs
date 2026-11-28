using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>Hotels as firms with guests (issue #307): plain C#, a small catalogue with a hotel, stand-in services.</summary>
    public class HotelsTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 3, 2);
        const long Hour = EconomyMath.MsPerHour;

        static GoodsCatalog Catalog()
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
            return c;
        }

        static EconomyWorld World(GoodsCatalog catalog, bool links = true, uint seed = 5, int touristBp = 300)
        {
            var rules = new FixedFiscalRules();
            rules.TaxList.Add(new TaxRate
            {
                Id = "tourist", Name = "Tourist tax", Base = TaxBase.RoomPrice, RateBp = touristBp, MinRateBp = 0, MaxRateBp = 1250, MunicipalShareBp = 10_000,
            });
            var services = new EconomyServices
            {
                Households = new SyntheticHouseholds(3000, new MapPoint(0, 0), 1500, seed),
                Sites = new VirtualSites(),
            };
            if (links)
            {
                var c = new FixedConnections();
                c.Set(new[] { new ExternalLinkView { Id = 1, Mode = TransportMode.Road, Position = new MapPoint(-5000, 0), RegionId = 0 } });
                services.Connections = c;
            }

            var w = new EconomyWorld(catalog, rules, services, seed, Start);
            Assert.That(w.Services.Sites.TryFindSite("commercial", 0, 2000, null, new MapPoint(300, 0), out FirmSite site));
            w.Found(catalog.Industry("hotel"), site);
            return w;
        }

        static void RunDays(EconomyWorld w, int days)
        {
            long now = w.NowMs;
            for (long h = 0; h < days * 24L; h++) w.Step(now += Hour);
        }

        static Firm Hotel(EconomyWorld w) => w.Firms.First(f => w.IsHotel(f.Industry));

        static byte[] Save(EconomyWorld world)
        {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) world.Write(writer);
            return stream.ToArray();
        }

        [Test]
        public void DemandFollowsJobsResidentsAndTheWeek()
        {
            // 10 000 jobs at 30 a ten thousand: 30 parties; a fraction is one more on its chance.
            Assert.That(HotelDemand.Parties(10_000, 30, 0, 1000, 0), Is.EqualTo(30));
            Assert.That(HotelDemand.Parties(5_000, 3, 0, 1000, 0), Is.EqualTo(2), "1.5 parties, the draw under the half");
            Assert.That(HotelDemand.Parties(5_000, 3, 0, 1000, 9_999), Is.EqualTo(1));
            Assert.That(HotelDemand.Parties(10_000, 10, 1000, 1000, 0), Is.EqualTo(20), "attractions doubling it (#308)");
            Assert.That(HotelDemand.Parties(10_000, 10, 0, 500, 0), Is.EqualTo(5), "a low season halving it (#309)");
            Assert.That(HotelDemand.Parties(0, 30, 0, 1000, 0), Is.Zero);
            Assert.That(HotelDemand.Parties(long.MaxValue / 1000, 30, 0, 1000, 0), Is.EqualTo(HotelDemand.MaxPartiesPerDay));

            Assert.That(HotelDemand.BusinessPer10kJobs(0), Is.GreaterThan(HotelDemand.BusinessPer10kJobs(5)), "more on business on Monday than Saturday");
            Assert.That(HotelDemand.LeisurePer10kResidents(4), Is.GreaterThan(HotelDemand.LeisurePer10kResidents(1)), "weekends away start on Friday");
            Assert.That(HotelDemand.DayOfWeek(0), Is.EqualTo(3), "1 January 1970 was a Thursday");
            Assert.That(HotelDemand.Rooms(2400, 25, 1000), Is.EqualTo(60), "25 staff keep 60 rooms");
            Assert.That(HotelDemand.Rooms(2400, 25, 500), Is.EqualTo(30), "an outage halves it");
        }

        [Test]
        public void PartiesAreDrawnInRange()
        {
            for (ulong d = 0; d < 5000; d++)
            {
                ulong draw = d * 0x9E3779B97F4A7C15UL;
                GuestParty b = HotelDemand.DrawParty(StayPurpose.Business, draw);
                Assert.That(b.Guests == 1 && b.Rooms == 1 && b.Nights >= 1 && b.Nights <= 3 && b.BudgetPermille >= 1300 && b.BudgetPermille < 1900);
                GuestParty l = HotelDemand.DrawParty(StayPurpose.Leisure, draw);
                Assert.That(l.Guests, Is.InRange(1, 4));
                Assert.That(l.Rooms, Is.EqualTo((l.Guests + 1) / 2));
                Assert.That(l.Nights, Is.InRange(1, 5));
                Assert.That(l.BudgetPermille, Is.InRange(700, 1599));
            }
        }

        [Test]
        public void GuestsBookPayAndLeave()
        {
            EconomyWorld w = World(Catalog());
            RunDays(w, 20);
            Firm hotel = Hotel(w);
            int today = (int)GameCalendar.DayNumber(w.NowMs);
            int rooms = w.HotelRooms(hotel);
            Assert.That(rooms, Is.GreaterThan(0), "the hotel has staff and rooms");
            Assert.That(w.HotelStays.Count, Is.GreaterThan(0), "guests have booked");
            Assert.That(w.HotelRoomsTaken(hotel.Id, today + 1), Is.LessThanOrEqualTo(rooms), "no more booked than there are rooms");
            Assert.That(w.HotelStays.All(s => s.DepartureDay >= today && s.FirmId == hotel.Id && s.Rooms >= 1 && s.Nights >= 1), "past guests are gone");
            Assert.That(w.HotelStays.Select(s => s.PartyId).Distinct().Count(), Is.EqualTo(w.HotelStays.Count));

            HotelNight night = w.LastHotelNight;
            Assert.That(night.Day, Is.EqualTo(today));
            Assert.That(night.Hotels, Is.EqualTo(1));
            Assert.That(night.OccupiedRooms, Is.GreaterThan(0));
            Assert.That(night.OccupiedRooms, Is.EqualTo(w.HotelRoomsTaken(hotel.Id, today)));
            Assert.That(night.Guests, Is.EqualTo(w.HotelGuests(hotel.Id, today)));
            Assert.That(night.RoomRevenueCents, Is.GreaterThan(0));
            Assert.That(night.TouristTaxCents, Is.EqualTo(EconomyMath.ApplyBp(night.RoomRevenueCents, 300)), "3 % of the rooms' price");
            Assert.That(hotel.ThisMonth.Exports, Is.GreaterThan(0), "the guests' money comes from outside");
            Assert.That(hotel.SoldToday[w.LodgingGood], Is.EqualTo(night.OccupiedRooms * EconomyMath.MilliPerUnit), "occupancy is what the hotel sold");
            Assert.That(w.GoodsThisMonth[w.LodgingGood].ExportedMu, Is.GreaterThan(0));
            Assert.That(w.Budget.Current.Income.TryGetValue("tax:tourist", out long tax) && tax > 0, "the tourist tax reaches the budget");
        }

        [Test]
        public void ArrivalsAndDeparturesAreKnownForTheirDay()
        {
            EconomyWorld w = World(Catalog());
            RunDays(w, 15);
            int today = (int)GameCalendar.DayNumber(w.NowMs);
            var moves = new List<GuestMove>();
            w.HotelGuestMoves(today, moves);
            Assert.That(moves.Count(m => m.Arriving), Is.EqualTo(w.HotelStays.Count(s => s.ArrivalDay == today)));
            Assert.That(moves.Count(m => !m.Arriving), Is.EqualTo(w.HotelStays.Count(s => s.DepartureDay == today)));
            Assert.That(moves.Any(m => m.Arriving) && moves.Any(m => !m.Arriving));
            var tomorrow = new List<GuestMove>();
            w.HotelGuestMoves(today + 1, tomorrow);
            Assert.That(tomorrow.Any(m => m.Arriving), "tomorrow's guests booked today");

            var gateways = new List<Gateway>
            {
                new Gateway { Kind = GatewayKind.Road, Id = 1, Position = new MapPoint(-5000, 0) },
                new Gateway { Kind = GatewayKind.Rail, Id = 7, Position = new MapPoint(400, 200) },
            };
            var trips = new List<VisitorTrip>();
            int planned = OutsideVisitors.PlanHotelGuests(today, 9, 1, moves, gateways, trips);
            Assert.That(planned, Is.EqualTo(moves.Count));
            Assert.That(trips.Count, Is.EqualTo(moves.Count), "one trip a party, all sampled at full pace");
            foreach (VisitorTrip t in trips)
            {
                Assert.That(OutsideVisitors.IsOutsidePerson(t.PersonId) && OutsideVisitors.IsHotelGuest(t.PersonId));
                Assert.That(t.Car, Is.EqualTo(t.Gateway.Kind == GatewayKind.Road));
                Assert.That(t.Purpose, Is.EqualTo(t.Inbound ? VisitPurpose.Leisure : VisitPurpose.Home));
                Assert.That(t.DepartMinute, Is.InRange(0, 24 * 60 - 1));
            }

            // A party comes in and leaves the same way: the draw is keyed by the party, not the day.
            HotelStay stay = w.HotelStays.First(s => s.ArrivalDay == today + 1);
            var arrive = new List<VisitorTrip>();
            var leave = new List<VisitorTrip>();
            OutsideVisitors.PlanHotelGuests(stay.ArrivalDay, 9, 1, new[] { new GuestMove { PartyId = stay.PartyId, Arriving = true, Hotel = new MapPoint(300, 0) } }, gateways, arrive);
            OutsideVisitors.PlanHotelGuests(stay.DepartureDay, 9, 1, new[] { new GuestMove { PartyId = stay.PartyId, Arriving = false, Hotel = new MapPoint(300, 0) } }, gateways, leave);
            Assert.That(leave.Single().Gateway.Kind, Is.EqualTo(arrive.Single().Gateway.Kind));
            Assert.That(leave.Single().PersonId, Is.EqualTo(arrive.Single().PersonId));
        }

        [Test]
        public void NoWayInNoGuests()
        {
            EconomyWorld w = World(Catalog(), links: false);
            RunDays(w, 10);
            Assert.That(w.HotelStays, Is.Empty);
            Assert.That(w.LastHotelNight.Rooms, Is.GreaterThan(0), "the rooms are there, empty");
        }

        [Test]
        public void GuestsWithNoRoomShowRoomForAHotel()
        {
            EconomyWorld w = World(Catalog());
            RunDays(w, 3);
            Firm hotel = Hotel(w);
            // Price the hotel out of every budget: everyone stays in another town.
            hotel.Price[w.LodgingGood] = 1_000_00;
            long before = w.GoodsThisMonth[w.LodgingGood].ImportValueCents;
            RunDays(w, 1);
            Assert.That(w.LastHotelNight.Booked, Is.Zero);
            Assert.That(w.LastHotelNight.TurnedAway, Is.GreaterThan(0));
            Assert.That(w.GoodsThisMonth[w.LodgingGood].ImportValueCents, Is.GreaterThan(before), "a founding signal for a new hotel");
        }

        [Test]
        public void SameSeedSameGuestsAndASaveGoesOnTheSame()
        {
            string Run(uint seed)
            {
                EconomyWorld w = World(Catalog(), seed: seed);
                RunDays(w, 12);
                return string.Join(";", w.HotelStays.Select(s => $"{s.PartyId}:{s.ArrivalDay}:{s.Nights}:{s.Guests}:{s.RoomPriceCents}"));
            }

            string first = Run(5);
            Assert.That(first.Length, Is.GreaterThan(10));
            Assert.That(Run(5), Is.EqualTo(first));
            Assert.That(Run(6), Is.Not.EqualTo(first));

            GoodsCatalog catalog = Catalog();
            EconomyWorld original = World(catalog);
            RunDays(original, 9);
            byte[] saved = Save(original);
            var rules = new FixedFiscalRules();
            rules.TaxList.Add(new TaxRate { Id = "tourist", Name = "Tourist tax", Base = TaxBase.RoomPrice, RateBp = 300, MaxRateBp = 1250, MunicipalShareBp = 10_000 });
            var loaded = new EconomyWorld(catalog, rules, new EconomyServices(), original.Seed, 0);
            using (var r = new BinaryReader(new MemoryStream(saved))) loaded.Read(r);
            Assert.That(Save(loaded), Is.EqualTo(saved), "reading and writing again gives the same bytes");
            Assert.That(loaded.HotelStays.Count, Is.EqualTo(original.HotelStays.Count));
            Assert.That(loaded.LastHotelNight.OccupiedRooms, Is.EqualTo(original.LastHotelNight.OccupiedRooms));

            RunDays(original, 10);
            RunDays(loaded, 10);
            Assert.That(Save(loaded), Is.EqualTo(Save(original)), "the loaded game goes on exactly like the original");
        }
    }
}
