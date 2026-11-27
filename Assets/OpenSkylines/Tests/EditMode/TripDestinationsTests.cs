using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using Unity.Collections;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>The day's shopping and nights out go to real, open shops and bars, and home from there (issue #297).</summary>
    public class TripDestinationsTests
    {
        // 2 January 2026 was a Friday.
        static long At(int hour, int minute = 0) => GameCalendar.ToMilliseconds(2026, 1, 2, 0, 0, 0) + hour * GameCalendar.MsPerHour + minute * GameCalendar.MsPerMinute;

        static readonly PlaceRef Home = new PlaceRef(PlaceKind.Home, 3, new float3(0f, 0f, 0f));
        static readonly PlaceRef Shops = new PlaceRef(PlaceKind.Shops, 0, new float3(100f, 0f, 150f));
        static readonly PlaceRef Park = new PlaceRef(PlaceKind.Leisure, 9, new float3(-400f, 0f, 250f));

        static TripRequest Trip(ulong person, PlaceRef from, PlaceRef to, TripPurpose purpose, long departMs) => new TripRequest
        {
            HouseholdId = 1,
            PersonId = person,
            DepartCalendarMs = departMs,
            From = from,
            To = to,
            Purpose = purpose,
            Weight = 1,
        };

        static TripVenues Venues()
        {
            var venues = new TripVenues();
            venues.Add(new Venue { Kind = VenueKind.Shop, FirmId = 4, SiteId = 40, Position = new MapPoint(800, 0), Hours = new OpeningHours(9 * 60, 20 * 60, OpeningHours.MondayToSaturday), CapacityPerDay = 100 });
            venues.Add(new Venue { Kind = VenueKind.Nightlife, FirmId = 5, SiteId = 50, Position = new MapPoint(0, 900), Hours = new OpeningHours(21 * 60, 4 * 60, OpeningHours.EveryDay), CapacityPerDay = 100 });
            return venues;
        }

        [Test]
        public void ShoppingAndNightsOutGoToOpenFirms()
        {
            var trips = new NativeArray<TripRequest>(6, Allocator.Temp);
            trips[0] = Trip(1, Home, Park, TripPurpose.Leisure, At(10));
            trips[1] = Trip(2, Home, Shops, TripPurpose.Shopping, At(11));
            trips[2] = Trip(1, Park, Home, TripPurpose.Home, At(12));
            trips[3] = Trip(2, Shops, Home, TripPurpose.Home, At(12));
            trips[4] = Trip(1, Home, Park, TripPurpose.Leisure, At(22, 30));
            trips[5] = Trip(1, Park, Home, TripPurpose.Home, At(26));

            int moved = TripDestinations.Resolve(trips, Venues(), 7);
            Assert.That(moved, Is.EqualTo(2));
            Assert.That(trips[0].To.Id, Is.EqualTo(9), "a daytime outing keeps the park");
            Assert.That(trips[2].From.Id, Is.EqualTo(9));
            Assert.That(trips[1].To.Kind, Is.EqualTo(PlaceKind.Shops));
            Assert.That(trips[1].To.Id, Is.EqualTo(4), "the shop that is open");
            Assert.That(trips[1].To.Position.x, Is.EqualTo(800f));
            Assert.That(trips[3].From.Id, Is.EqualTo(4), "home from the shop");
            Assert.That(trips[3].From.Position.x, Is.EqualTo(800f));
            Assert.That(trips[4].To.Kind, Is.EqualTo(PlaceKind.Leisure));
            Assert.That(trips[4].To.Id, Is.EqualTo(5), "the bar");
            Assert.That(trips[5].From.Id, Is.EqualTo(5), "home from the bar after midnight");
            Assert.That(trips[5].From.Position.z, Is.EqualTo(900f));
            trips.Dispose();
        }

        [Test]
        public void WithoutOpenFirmsTripsKeepTheHouseholdsPlaces()
        {
            var trips = new NativeArray<TripRequest>(2, Allocator.Temp);
            // Sunday: the shop is shut.
            trips[0] = Trip(2, Home, Shops, TripPurpose.Shopping, At(11) + 2 * GameCalendar.MsPerDay);
            trips[1] = Trip(2, Shops, Home, TripPurpose.Home, At(12) + 2 * GameCalendar.MsPerDay);
            Assert.That(TripDestinations.Resolve(trips, Venues(), 7), Is.EqualTo(0));
            Assert.That(trips[0].To.Id, Is.EqualTo(0));
            Assert.That(trips[1].From.Id, Is.EqualTo(0));
            Assert.That(TripDestinations.Resolve(trips, new TripVenues(), 7), Is.EqualTo(0), "no firms at all");
            Assert.That(TripDestinations.Resolve(trips, null, 7), Is.EqualTo(0));
            trips.Dispose();
        }
    }
}
