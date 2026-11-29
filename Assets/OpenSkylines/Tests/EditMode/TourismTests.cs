using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>Tourists as agents and attractions (issue #308): plain C#.</summary>
    public class TourismTests
    {
        const int Day = 20_000; // a Friday
        static readonly MapPoint HotelAt = new MapPoint(0, 0);

        static TouristParty Party(long id, StayPurpose purpose = StayPurpose.Leisure, int guests = 2, bool arrives = false, bool leaves = false) =>
            new TouristParty { PartyId = id, HotelId = 3, Hotel = HotelAt, Guests = guests, Purpose = purpose, ArrivesToday = arrives, LeavesToday = leaves };

        static Attraction Sight(int id, int x, int points = 80, int capacity = 10_000, long ticket = 0, bool outdoor = false, OpeningHours? hours = null) =>
            new Attraction
            {
                Source = AttractionSource.Service, Id = id, Position = new MapPoint(x, 0),
                Spec = new AttractionSpec
                {
                    Kind = AttractionKind.Museum, Points = points, CapacityPerDay = capacity, TicketCents = ticket, Outdoor = outdoor, StayMinutes = 90,
                    Hours = hours ?? new OpeningHours(9 * 60, 18 * 60, OpeningHours.EveryDay),
                },
            };

        [Test]
        public void ThePanelListsTheMostVisitedAttractionsFirst()
        {
            var sights = new List<Attraction> { Sight(1, 100, points: 20), Sight(2, 200, points: 80), Sight(3, 300, points: 40) };
            var log = new TourismLog();
            var plan = new TourismPlan();
            plan.VisitorsByAttraction[sights[0].Key] = 12;
            plan.TicketsByAttraction[sights[0].Key] = 600;
            log.Add(Day, plan);

            List<AttractionRow> rows = TourismReport.Attractions(sights, log);
            Assert.That(rows.Select(r => r.Attraction.Id), Is.EqualTo(new[] { 1, 2, 3 }), "visited first, then by what they draw");
            Assert.That(rows[0].Totals.Visitors, Is.EqualTo(12));
            Assert.That(rows[0].Totals.TicketCents, Is.EqualTo(600));
            Assert.That(TourismReport.Attractions(null, log), Is.Empty);
            Assert.That(TourismReport.Hotels(null, Day), Is.Empty);
        }

        [Test]
        public void ThePanelsYearFollowsTheSeasons()
        {
            SeasonMonth[] north = TourismReport.Year(2026, null, false, null, 1000);
            SeasonMonth[] south = TourismReport.Year(2026, null, true, null, 1000);
            Assert.That(north.Length, Is.EqualTo(12));
            Assert.That(north[6].LeisurePermille, Is.GreaterThan(north[1].LeisurePermille), "July draws more than February north of the equator");
            Assert.That(south[1].LeisurePermille, Is.GreaterThan(south[6].LeisurePermille), "and less south of it");
            Assert.That(north[7].BusinessPermille, Is.LessThan(north[9].BusinessPermille), "August is quiet for business");
            SeasonMonth[] holidays = TourismReport.Year(2026, null, false, _ => true, 1000);
            Assert.That(holidays[4].LeisurePermille, Is.GreaterThan(north[4].LeisurePermille));
        }

        static List<VisitorVenue> Venues() => new List<VisitorVenue>
        {
            new VisitorVenue { Kind = VenueKind.Eatery, FirmId = 10, Position = new MapPoint(500, 0), Hours = new OpeningHours(10 * 60, 23 * 60, OpeningHours.EveryDay), CapacityPerDay = 200 },
            new VisitorVenue { Kind = VenueKind.Shop, FirmId = 11, Position = new MapPoint(300, 200), Hours = new OpeningHours(9 * 60, 20 * 60, OpeningHours.EveryDay), CapacityPerDay = 400 },
            new VisitorVenue { Kind = VenueKind.Nightlife, FirmId = 12, Position = new MapPoint(600, 100), Hours = new OpeningHours(21 * 60, 4 * 60, OpeningHours.EveryDay), CapacityPerDay = 150 },
        };

        static TourismPlan Plan(IReadOnlyList<TouristParty> parties, IReadOnlyList<Attraction> sights, int sampleEvery = 1, IReadOnlyList<OutsideCrowd> events = null, int weather = 100, uint seed = 7)
        {
            var plan = new TourismPlan();
            Tourism.PlanDays(Day, seed, sampleEvery, parties, sights, Venues(), events, weather, plan);
            return plan;
        }

        static void AssertChains(TourismPlan plan)
        {
            foreach (IGrouping<ulong, TouristTrip> person in plan.Trips.GroupBy(t => t.PersonId))
            {
                List<TouristTrip> trips = person.ToList();
                Assert.That(trips[0].From.Kind, Is.EqualTo(TouristStopKind.Hotel), "the day starts at the hotel");
                Assert.That(trips[trips.Count - 1].To.Kind, Is.EqualTo(TouristStopKind.Hotel), "and ends there");
                for (int i = 1; i < trips.Count; i++)
                {
                    Assert.That(trips[i].From.Position, Is.EqualTo(trips[i - 1].To.Position), "each trip leaves from where the last went");
                    Assert.That(trips[i].DepartMinute, Is.GreaterThan(trips[i - 1].DepartMinute), "in time order");
                }

                Assert.That(OutsideVisitors.IsHotelGuest(person.Key));
            }
        }

        [Test]
        public void LandmarksAttractBySizeAndAttractionsBringGuests()
        {
            AttractionSpec small = AttractionSpec.ForLandmark(10, 10, 10, false);
            AttractionSpec cathedral = AttractionSpec.ForLandmark(100, 60, 30, false);
            AttractionSpec real = AttractionSpec.ForLandmark(100, 60, 30, true);
            Assert.That(small.Points, Is.EqualTo(10 + 5 + 5));
            Assert.That(cathedral.Points, Is.EqualTo(10 + 50 + 21));
            Assert.That(real.Points, Is.EqualTo(cathedral.Points * 3 / 2), "a real building draws half as much again");
            Assert.That(AttractionSpec.ForLandmark(2000, 2000, 100, true).Points, Is.EqualTo(250), "capped");
            Assert.That(cathedral.Kind, Is.EqualTo(AttractionKind.Landmark));
            Assert.That(cathedral.TicketCents, Is.Zero);
            Assert.That(cathedral.CapacityPerDay, Is.EqualTo(900));
            Assert.That(small.CapacityPerDay, Is.EqualTo(300));
            Assert.That(cathedral.Check("x"), Is.Null);

            Assert.That(AttractionSpec.DrawPermille(0), Is.Zero);
            Assert.That(AttractionSpec.DrawPermille(80), Is.EqualTo(101), "one cathedral: some 10 % more leisure guests");
            Assert.That(AttractionSpec.DrawPermille(1500), Is.EqualTo(1000), "twice as many");
            Assert.That(AttractionSpec.DrawPermille(10_000_000), Is.LessThan(AttractionSpec.MaxDrawPermille));
            Assert.That(Tourism.DrawPermille(new[] { Sight(1, 100, 50), Sight(2, 200, 30) }), Is.EqualTo(AttractionSpec.DrawPermille(80)));
        }

        [Test]
        public void ContentDeclaresAttractions()
        {
            var registry = new ServiceRegistry();
            var root = new Dictionary<string, object>
            {
                ["categories"] = new List<object> { new Dictionary<string, object> { ["id"] = "culture", ["name"] = "Culture" } },
                ["services"] = new List<object>
                {
                    new Dictionary<string, object>
                    {
                        ["id"] = "culture.museum", ["name"] = "Museum", ["category"] = "culture",
                        ["attraction"] = new Dictionary<string, object>
                        {
                            ["kind"] = "museum", ["points"] = 60.0, ["capacity"] = 1500.0, ["ticket"] = 8.0, ["stay"] = 120.0,
                            ["hours"] = new Dictionary<string, object> { ["open"] = 10.0, ["close"] = 18.0, ["days"] = "tue-sun" },
                        },
                    },
                    new Dictionary<string, object> { ["id"] = "culture.beach", ["name"] = "Beach", ["category"] = "culture",
                        ["attraction"] = new Dictionary<string, object> { ["kind"] = "beach", ["points"] = 40.0 } },
                },
            };
            ServiceContentReader.Read(registry, root, "test.lua");
            AttractionSpec museum = registry.Find("culture.museum").Attraction;
            Assert.That(museum.Kind, Is.EqualTo(AttractionKind.Museum));
            Assert.That(museum.Points, Is.EqualTo(60));
            Assert.That(museum.CapacityPerDay, Is.EqualTo(1500));
            Assert.That(museum.TicketCents, Is.EqualTo(800));
            Assert.That(museum.StayMinutes, Is.EqualTo(120));
            Assert.That(museum.Outdoor, Is.False);
            Assert.That(museum.Hours.OpensOn(0), Is.False, "closed on Mondays");
            Assert.That(museum.Hours.IsOpen(1, 10 * 60), Is.True);
            Assert.That(registry.Find("culture.beach").Attraction.Outdoor, Is.True, "a beach is open air");
            Assert.That(registry.Find("culture.beach").Check(registry), Is.Null);

            root["services"] = new List<object>
            {
                new Dictionary<string, object> { ["id"] = "culture.bad", ["category"] = "culture", ["attraction"] = new Dictionary<string, object> { ["kind"] = "zoo", ["points"] = 5.0 } },
            };
            Assert.Throws<ServiceContentReader.ContentException>(() => ServiceContentReader.Read(new ServiceRegistry(), root, "bad.lua"));
        }

        [Test]
        public void HolidayGuestsSpendTheDayInTown()
        {
            var sights = new[] { Sight(1, 1000, ticket: 1200), Sight(2, -1500, ticket: 0) };
            TourismPlan plan = Plan(new[] { Party(5) }, sights);
            Assert.That(plan.Parties, Is.EqualTo(1));
            Assert.That(plan.PartiesOut, Is.EqualTo(1));
            Assert.That(plan.Trips.Count, Is.EqualTo(plan.PlannedTrips), "all sampled at full pace");
            AssertChains(plan);
            Assert.That(plan.Trips.Count(t => t.To.Kind == TouristStopKind.Attraction), Is.InRange(1, 2), "a sight in the morning, maybe one after lunch");
            Assert.That(plan.Trips.Any(t => t.To.Kind == TouristStopKind.Venue && t.To.Venue == VenueKind.Eatery && t.DepartMinute < 17 * 60), "lunch out");
            Assert.That(plan.Trips.Any(t => t.To.Kind == TouristStopKind.Venue && t.To.Venue == VenueKind.Eatery && t.DepartMinute >= 19 * 60), "dinner out");
            Assert.That(plan.Meals, Is.GreaterThanOrEqualTo(2 * 2));
            Assert.That(plan.AttractionVisits, Is.EqualTo(plan.VisitorsByAttraction.Values.Sum()));
            long tickets = plan.VisitorsByAttraction.TryGetValue(1, out int at1) ? at1 * 1200L : 0;
            Assert.That(plan.TicketCents, Is.EqualTo(tickets), "tickets for the guests at the paying sight");
        }

        [Test]
        public void ArrivalsDineAndBusinessGuestsOnlyDineOnWeekdays()
        {
            var sights = new[] { Sight(1, 1000) };
            TourismPlan arriving = Plan(new[] { Party(6, StayPurpose.Leisure, arrives: true) }, sights);
            int arrive = OutsideVisitors.HotelArrivalMinute(7, Day, OutsideVisitors.GuestId(6), false);
            Assert.That(arriving.Trips.All(t => t.DepartMinute >= arrive), "nothing before they get to the hotel");
            Assert.That(arriving.Trips.Any(t => t.To.Kind == TouristStopKind.Attraction), Is.False);
            Assert.That(arriving.Trips.Count, Is.EqualTo(2), "out to dinner and back");
            AssertChains(arriving);

            TourismPlan business = Plan(new[] { Party(7, StayPurpose.Business, guests: 1) }, sights);
            Assert.That(business.Trips.Count, Is.EqualTo(2), "a working day: dinner only");
            Assert.That(business.AttractionVisits, Is.Zero);

            TourismPlan leaving = Plan(new[] { Party(8, leaves: true) }, sights);
            Assert.That(leaving.Trips, Is.Empty, "they leave in the morning");
            Assert.That(leaving.Parties, Is.EqualTo(1));
        }

        [Test]
        public void AttractionsKeepToCapacityAndHours()
        {
            var parties = Enumerable.Range(1, 40).Select(i => Party(i)).ToList();
            TourismPlan plan = Plan(parties, new[] { Sight(1, 800, capacity: 10) });
            Assert.That(plan.VisitorsByAttraction[1], Is.LessThanOrEqualTo(10), "no more than it takes a day");
            Assert.That(plan.Trips.Any(t => t.To.Kind == TouristStopKind.Venue && t.To.Venue == VenueKind.Shop), "the others go shopping");
            AssertChains(plan);

            TourismPlan closed = Plan(parties, new[] { Sight(1, 800, hours: new OpeningHours(9 * 60, 18 * 60, (byte)(OpeningHours.Weekdays & ~(1 << 4)))) });
            Assert.That(closed.AttractionVisits, Is.Zero, "closed on Fridays");

            TourismPlan rain = Plan(parties, new[] { Sight(1, 800, outdoor: true) }, weather: 0);
            Assert.That(rain.AttractionVisits, Is.Zero, "no open-air sights in a storm");
            TourismPlan dry = Plan(parties, new[] { Sight(1, 800, outdoor: true) }, weather: 100);
            Assert.That(dry.AttractionVisits, Is.GreaterThan(0));
        }

        [Test]
        public void TheSameInputsPlanTheSameDayAtAnyPace()
        {
            var parties = Enumerable.Range(1, 60).Select(i => Party(i, i % 5 == 0 ? StayPurpose.Business : StayPurpose.Leisure, 1 + i % 4)).ToList();
            var sights = new[] { Sight(1, 800, capacity: 40, ticket: 500), Sight(2, -2000, points: 30), Sight(3, 3000, points: 200, outdoor: true) };
            TourismPlan a = Plan(parties, sights);
            TourismPlan b = Plan(parties, sights);
            Assert.That(b.Trips.Select(t => (t.PersonId, t.To.Id, t.DepartMinute)), Is.EqualTo(a.Trips.Select(t => (t.PersonId, t.To.Id, t.DepartMinute))));

            TourismPlan sampled = Plan(parties, sights, sampleEvery: 4);
            Assert.That(sampled.VisitorsByAttraction, Is.EqualTo(a.VisitorsByAttraction), "the picks do not depend on the pace");
            Assert.That(sampled.TicketCents, Is.EqualTo(a.TicketCents));
            Assert.That(sampled.PlannedTrips, Is.EqualTo(a.PlannedTrips));
            Assert.That(sampled.Trips.Count, Is.LessThan(a.Trips.Count));
            Assert.That(sampled.Trips.All(t => t.Weight == 4));

            TourismPlan other = Plan(parties, sights, seed: 8);
            Assert.That(other.Trips.Select(t => t.DepartMinute), Is.Not.EqualTo(a.Trips.Select(t => t.DepartMinute)), "another seed, another day");
        }

        [Test]
        public void GuestsGoToEventsAsTheirFansFromOutside()
        {
            var parties = Enumerable.Range(1, 200).Select(i => Party(i)).ToList();
            var events = new[] { new OutsideCrowd { VenueId = 50, Position = new MapPoint(2000, 0), StartMinute = 17 * 60, DurationMinutes = 115, People = 30 } };
            TourismPlan plan = Plan(parties, new[] { Sight(1, 800) }, events: events);
            Assert.That(plan.EventGuests.Length, Is.EqualTo(1));
            Assert.That(plan.EventGuests[0], Is.InRange(1, 30), "some go, no more than the fans from outside");
            List<TouristTrip> toEvent = plan.Trips.Where(t => t.To.Kind == TouristStopKind.Event).ToList();
            Assert.That(toEvent, Is.Not.Empty);
            Assert.That(toEvent.All(t => t.To.Id == 50 && t.DepartMinute < 17 * 60));
            AssertChains(plan);
        }

        [Test]
        public void PartiesInTownComeFromTheHotels()
        {
            EconomyWorld w = HotelWorld();
            long now = w.NowMs;
            for (int h = 0; h < 15 * 24; h++) w.Step(now += EconomyMath.MsPerHour);
            int today = (int)GameCalendar.DayNumber(w.NowMs);
            var parties = new List<TouristParty>();
            Tourism.InTown(w, today, parties);
            Assert.That(parties.Count, Is.EqualTo(w.HotelStays.Count(s => s.ArrivalDay <= today && s.DepartureDay >= today)));
            Assert.That(parties.Count, Is.GreaterThan(0));
            Assert.That(parties.Count(p => p.ArrivesToday), Is.EqualTo(w.HotelStays.Count(s => s.ArrivalDay == today)));
            Assert.That(parties.Count(p => p.LeavesToday), Is.EqualTo(w.HotelStays.Count(s => s.DepartureDay == today)));
            Assert.That(parties.All(p => p.Hotel.Equals(w.Firms[p.HotelId].Position)));

            // Attractions bring more leisure guests (#307's hook).
            Assert.That(w.TourismAttractionPermille, Is.Zero);
            w.TourismAttractionPermille = Tourism.DrawPermille(new[] { Sight(1, 500, points: 1500) });
            Assert.That(w.TourismAttractionPermille, Is.EqualTo(1000));
        }

        [Test]
        public void TheLogAddsUpAndIsSaved()
        {
            var parties = Enumerable.Range(1, 30).Select(i => Party(i)).ToList();
            TourismPlan plan = Plan(parties, new[] { Sight(1, 800, ticket: 900), Sight(2, -900) });
            var log = new TourismLog { AttractionPermille = 101, PermilleDay = Day };
            log.Add(Day, plan);
            log.Add(Day + 1, plan);
            Assert.That(log.LastDay, Is.EqualTo(Day + 1));
            Assert.That(log.AttractionVisits, Is.EqualTo(2L * plan.AttractionVisits));
            Assert.That(log.TicketCents, Is.EqualTo(2L * plan.TicketCents));
            Assert.That(log.Of(1).Visitors, Is.EqualTo(2L * plan.VisitorsByAttraction[1]));

            var stream = new MemoryStream();
            using (var o = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) log.Write(o);
            stream.Position = 0;
            TourismLog back;
            using (var i = new BinaryReader(stream)) back = TourismLog.Read(i);
            Assert.That(back.LastDay, Is.EqualTo(log.LastDay));
            Assert.That(back.AttractionPermille, Is.EqualTo(101));
            Assert.That(back.PermilleDay, Is.EqualTo(Day));
            Assert.That(back.PartyDays, Is.EqualTo(log.PartyDays));
            Assert.That(back.TodayVisits, Is.EqualTo(plan.AttractionVisits));
            Assert.That(back.Attractions.ToList(), Is.EqualTo(log.Attractions.ToList()));
        }

        static EconomyWorld HotelWorld()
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
            return w;
        }
    }
}
