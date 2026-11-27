using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;

namespace OpenSkylines.Tests
{
    /// <summary>In-commuters, day visitors and fans from outside come in at the map edge, stations and coach stops (issue #212). Plain C#.</summary>
    public class OutsideVisitorsTests
    {
        // Day 20 454 (1 January 2026) was a Thursday; 20 455 a Friday, 20 456 a Saturday.
        const int Thursday = 20454, Saturday = 20456;

        static Gateway Road(int id, int x, int z) => new Gateway { Kind = GatewayKind.Road, Id = id, Position = new MapPoint(x, z) };
        static Gateway Rail(int id, int x, int z) => new Gateway { Kind = GatewayKind.Rail, Id = id, Position = new MapPoint(x, z) };
        static Gateway Coach(int id, int x, int z) => new Gateway { Kind = GatewayKind.Coach, Id = id, Position = new MapPoint(x, z) };

        static InCommuterPlace Commuter(long id, int x, TransportMode by = TransportMode.Road, int link = 1) => new InCommuterPlace
        {
            PersonId = -id, FirmId = (int)id, Work = new MapPoint(x, 0), ShiftStartMinute = 9 * 60,
            LinkId = link, LinkMode = by, LinkPosition = new MapPoint(-4000, 0),
        };

        static List<InCommuterPlace> Commuters(int n)
        {
            var list = new List<InCommuterPlace>();
            for (int i = 1; i <= n; i++) list.Add(Commuter(i, 500 + i));
            return list;
        }

        static VisitorVenue Venue(VenueKind kind, int firm, int x, OpeningHours hours, int capacity = 400) =>
            new VisitorVenue { Kind = kind, FirmId = firm, Position = new MapPoint(x, 0), Hours = hours, CapacityPerDay = capacity };

        static readonly OpeningHours Shop = new OpeningHours(9 * 60, 20 * 60, OpeningHours.MondayToSaturday);
        static readonly OpeningHours Bar = new OpeningHours(18 * 60, 2 * 60, OpeningHours.EveryDay);

        [Test]
        public void CommutersDriveInByTheirRoadAndLeaveAfterTheShift()
        {
            var gates = new List<Gateway> { Road(1, -4000, 0) };
            var trips = new List<VisitorTrip>();
            int planned = OutsideVisitors.PlanCommuters(Thursday, 7, 1, Commuters(200), gates, trips);
            Assert.That(planned, Is.EqualTo(trips.Count), "every trip driven at the default pace");
            Assert.That(trips.Count, Is.GreaterThan(2 * 180).And.LessThanOrEqualTo(400), "about 96 % work on a weekday");
            for (int i = 0; i < trips.Count; i += 2)
            {
                VisitorTrip go = trips[i], back = trips[i + 1];
                Assert.That(OutsideVisitors.IsOutsidePerson(go.PersonId));
                Assert.That(go.Inbound && !back.Inbound);
                Assert.That(go.Purpose, Is.EqualTo(VisitPurpose.Work));
                Assert.That(back.Purpose, Is.EqualTo(VisitPurpose.Home));
                Assert.That(go.Gateway.Kind, Is.EqualTo(GatewayKind.Road));
                Assert.That(go.Gateway.Id, Is.EqualTo(1));
                Assert.That(go.Car, "they came by road");
                Assert.That(go.DepartMinute, Is.LessThan(9 * 60), "in before the shift");
                Assert.That(back.DepartMinute, Is.GreaterThanOrEqualTo(17 * 60 + 30));
                Assert.That(back.PersonId, Is.EqualTo(go.PersonId));
            }
        }

        [Test]
        public void FewerCommuteAtWeekends()
        {
            var gates = new List<Gateway> { Road(1, -4000, 0) };
            var weekday = new List<VisitorTrip>();
            var weekend = new List<VisitorTrip>();
            OutsideVisitors.PlanCommuters(Thursday, 7, 1, Commuters(500), gates, weekday);
            OutsideVisitors.PlanCommuters(Saturday, 7, 1, Commuters(500), gates, weekend);
            Assert.That(weekend.Count, Is.LessThan(weekday.Count / 4));
        }

        [Test]
        public void RailCommutersGetOffAtTheStationNearestWork()
        {
            var gates = new List<Gateway> { Road(1, -4000, 0), Rail(10, 0, 0), Rail(11, 3000, 0) };
            var trips = new List<VisitorTrip>();
            var list = new List<InCommuterPlace> { Commuter(1, 2800, TransportMode.Rail), Commuter(2, 2800, TransportMode.Rail), Commuter(3, 2800, TransportMode.Rail) };
            OutsideVisitors.PlanCommuters(Thursday, 3, 1, list, gates, trips);
            Assert.That(trips, Is.Not.Empty);
            foreach (VisitorTrip t in trips)
            {
                Assert.That(t.Gateway.Id, Is.EqualTo(11));
                Assert.That(t.Car, Is.False, "on foot from the train");
            }

            // No station: they drive in by the nearest road instead.
            Assert.That(OutsideVisitors.TryCommuterGateway(list[0], new List<Gateway> { Road(5, 100, 0) }, out Gateway g));
            Assert.That(g.Kind, Is.EqualTo(GatewayKind.Road));
            Assert.That(OutsideVisitors.TryCommuterGateway(Commuter(9, 0, TransportMode.Road, -1), new List<Gateway>(), out _), Is.False, "no way in at all");
        }

        [Test]
        public void SamplingKeepsTheFullCountAndWeighsTheDriven()
        {
            var gates = new List<Gateway> { Road(1, -4000, 0) };
            var full = new List<VisitorTrip>();
            var sampled = new List<VisitorTrip>();
            int all = OutsideVisitors.PlanCommuters(Thursday, 7, 1, Commuters(700), gates, full);
            int counted = OutsideVisitors.PlanCommuters(Thursday, 7, 7, Commuters(700), gates, sampled);
            Assert.That(counted, Is.EqualTo(all), "counted in full whatever the pace");
            Assert.That(sampled.Count, Is.LessThan(full.Count / 3).And.GreaterThan(0));
            foreach (VisitorTrip t in sampled) Assert.That(t.Weight, Is.EqualTo(7));
        }

        [Test]
        public void TheSameInputsGiveTheSameTrips()
        {
            var gates = new List<Gateway> { Road(1, -4000, 0), Road(2, 4000, 0), Rail(10, 0, 0), Coach(20, 100, 100) };
            var venues = new List<VisitorVenue> { Venue(VenueKind.Shop, 1, 200, Shop), Venue(VenueKind.Eatery, 2, 300, OpeningHours.Always), Venue(VenueKind.Nightlife, 3, 400, Bar) };
            var a = new List<VisitorTrip>();
            var b = new List<VisitorTrip>();
            OutsideVisitors.PlanDayVisitors(Saturday, 42, 1, 300, venues, gates, a);
            OutsideVisitors.PlanDayVisitors(Saturday, 42, 1, 300, venues, gates, b);
            Assert.That(a.Count, Is.EqualTo(b.Count));
            for (int i = 0; i < a.Count; i++)
            {
                Assert.That(a[i].PersonId, Is.EqualTo(b[i].PersonId));
                Assert.That(a[i].PlaceId, Is.EqualTo(b[i].PlaceId));
                Assert.That(a[i].Gateway.Id, Is.EqualTo(b[i].Gateway.Id));
                Assert.That(a[i].DepartMinute, Is.EqualTo(b[i].DepartMinute));
            }
        }

        [Test]
        public void VisitorsGoToOpenVenuesAndComeByEveryKindOfGateway()
        {
            var gates = new List<Gateway> { Road(1, -4000, 0), Rail(10, 0, 0), Coach(20, 2000, 0) };
            var venues = new List<VisitorVenue> { Venue(VenueKind.Shop, 1, 200, Shop), Venue(VenueKind.Eatery, 2, 1900, OpeningHours.Always), Venue(VenueKind.Nightlife, 3, 400, Bar) };
            var trips = new List<VisitorTrip>();
            OutsideVisitors.PlanDayVisitors(Saturday, 5, 1, 1000, venues, gates, trips);
            Assert.That(trips.Count, Is.EqualTo(2000), "every visitor finds somewhere");
            var kinds = new HashSet<GatewayKind>();
            for (int i = 0; i < trips.Count; i += 2)
            {
                VisitorTrip go = trips[i];
                kinds.Add(go.Gateway.Kind);
                Assert.That(go.Car, Is.EqualTo(go.Gateway.Kind == GatewayKind.Road));
                if (go.PlaceId == 1) Assert.That(go.Purpose, Is.EqualTo(VisitPurpose.Shopping));
                if (go.PlaceId == 3) Assert.That(go.DepartMinute, Is.GreaterThanOrEqualTo(18 * 60), "bars in the evening");
                if (go.Gateway.Kind == GatewayKind.Coach) Assert.That(go.Gateway.Id, Is.EqualTo(20));
                Assert.That(trips[i + 1].DepartMinute, Is.GreaterThan(go.DepartMinute));
            }

            Assert.That(kinds, Has.Member(GatewayKind.Road));
            Assert.That(kinds, Has.Member(GatewayKind.Rail));
            Assert.That(kinds, Has.Member(GatewayKind.Coach));

            // On a Sunday the shop is shut: nobody goes there.
            var sunday = new List<VisitorTrip>();
            OutsideVisitors.PlanDayVisitors(Saturday + 1, 5, 1, 500, venues, gates, sunday);
            foreach (VisitorTrip t in sunday) Assert.That(t.PlaceId, Is.Not.EqualTo(1));
        }

        [Test]
        public void HowManyVisitorsComeFollowsTheRegionAndTheVenues()
        {
            Assert.That(OutsideVisitors.DayVisitors(100_000, 5, 1_000_000), Is.EqualTo(800), "Saturday: 8 a thousand");
            Assert.That(OutsideVisitors.DayVisitors(100_000, 0, 1_000_000), Is.EqualTo(300), "Monday: 3 a thousand");
            Assert.That(OutsideVisitors.DayVisitors(100_000, 5, 400), Is.EqualTo(100), "a quarter of what the venues take");
            Assert.That(OutsideVisitors.DayVisitors(100_000, 5, 0), Is.EqualTo(0), "nothing to visit");
        }

        [Test]
        public void FansFromOutsideArriveBeforeTheStartAndLeaveAfterTheEnd()
        {
            var gates = new List<Gateway> { Road(1, -3000, 0), Rail(10, 500, 0) };
            var crowds = new List<OutsideCrowd> { new OutsideCrowd { VenueId = 77, Position = new MapPoint(600, 0), StartMinute = 20 * 60, DurationMinutes = 120, People = 400 } };
            var trips = new List<VisitorTrip>();
            int planned = OutsideVisitors.PlanCrowds(Saturday, 9, 1, crowds, gates, trips);
            Assert.That(planned, Is.EqualTo(800));
            Assert.That(trips.Count, Is.EqualTo(800));
            for (int i = 0; i < trips.Count; i += 2)
            {
                Assert.That(trips[i].PlaceId, Is.EqualTo(77));
                Assert.That(trips[i].DepartMinute, Is.LessThan(20 * 60 - 30));
                Assert.That(trips[i + 1].DepartMinute, Is.GreaterThanOrEqualTo(22 * 60));
                Assert.That(trips[i].PersonId & OutsideVisitors.CrowdBit, Is.Not.EqualTo(0UL));
            }
        }

        [Test]
        public void IdsNeverMeetResidentsOrEachOther()
        {
            Assert.That(OutsideVisitors.IsOutsideTrip(OutsideVisitors.HouseholdId, OutsideVisitors.CommuterId(-5)));
            Assert.That(OutsideVisitors.IsOutsideTrip(3, OutsideVisitors.CommuterId(-5)), Is.False, "a real household");
            Assert.That(OutsideVisitors.IsOutsidePerson(12345UL), Is.False, "a resident");
            var ids = new HashSet<ulong>
            {
                OutsideVisitors.CommuterId(-1), OutsideVisitors.VisitorId(Thursday, 1, false), OutsideVisitors.VisitorId(Thursday, 1, true),
                OutsideVisitors.VisitorId(Thursday + 1, 1, false),
            };
            Assert.That(ids.Count, Is.EqualTo(4));
        }

        [Test]
        public void NoGatewaysNoVisitors()
        {
            var venues = new List<VisitorVenue> { Venue(VenueKind.Shop, 1, 200, Shop) };
            var trips = new List<VisitorTrip>();
            Assert.That(OutsideVisitors.PlanDayVisitors(Saturday, 1, 1, 100, venues, new List<Gateway>(), trips), Is.EqualTo(0));
            Assert.That(trips, Is.Empty);
        }
    }
}
