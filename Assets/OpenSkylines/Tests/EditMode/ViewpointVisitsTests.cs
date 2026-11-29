using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.People;
using Unity.Collections;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Residents' outings to viewpoints (issue #790). Unity only (the trips are the planner's).</summary>
    public class ViewpointVisitsTests
    {
        const int People = 500;
        static readonly long Day = GameCalendar.ToMilliseconds(2027, 6, 1);

        static readonly PlaceRef Home = new PlaceRef(PlaceKind.Home, 1, new float3(0, 0, 0));
        static readonly PlaceRef Park = new PlaceRef(PlaceKind.Leisure, 7, new float3(100, 0, 0));

        // Each person's outing at the given hour and the trip home two hours later.
        static NativeArray<TripRequest> Outings(int hour)
        {
            var trips = new NativeArray<TripRequest>(People * 2, Allocator.Temp);
            for (int i = 0; i < People; i++)
            {
                trips[i] = new TripRequest
                {
                    PersonId = (ulong)(i + 1), HouseholdId = 1, From = Home, To = Park, Purpose = TripPurpose.Leisure,
                    DepartCalendarMs = Day + hour * (long)GameCalendar.MsPerHour,
                };
                trips[People + i] = new TripRequest
                {
                    PersonId = (ulong)(i + 1), HouseholdId = 1, From = Park, To = Home, Purpose = TripPurpose.Home,
                    DepartCalendarMs = Day + (hour + 2) * (long)GameCalendar.MsPerHour,
                };
            }

            return trips;
        }

        static readonly List<Viewpoint> Near = new List<Viewpoint> { new Viewpoint { Id = 1, X = 0, Z = 800 } };

        [Test]
        public void SomeDaytimeOutingsGoToTheViewAndComeHomeFromIt()
        {
            NativeArray<TripRequest> trips = Outings(10);
            int moved = ViewpointVisits.Resolve(trips, Near, 42);
            Assert.That(moved, Is.InRange(People * Viewpoints.VisitPercent / 200, People * Viewpoints.VisitPercent * 2 / 100));
            int there = 0;
            for (int i = 0; i < People; i++)
            {
                bool went = trips[i].To.Position.z == 800f;
                if (went) there++;
                Assert.That(trips[People + i].From.Position.z, Is.EqualTo(trips[i].To.Position.z), "home from where they went");
                if (went) Assert.That(trips[i].To.Id, Is.EqualTo(0));
            }

            Assert.That(there, Is.EqualTo(moved));

            NativeArray<TripRequest> again = Outings(10);
            ViewpointVisits.Resolve(again, Near, 42);
            for (int i = 0; i < trips.Length; i++) Assert.That(again[i].To.Position, Is.EqualTo(trips[i].To.Position), "the same every time");
        }

        [Test]
        public void EveningsAndFarViewsAreLeftAlone()
        {
            Assert.That(ViewpointVisits.Resolve(Outings(20), Near, 42), Is.EqualTo(0));
            var far = new List<Viewpoint> { new Viewpoint { Id = 1, X = 0, Z = Viewpoints.CarReachMetres + 1 } };
            Assert.That(ViewpointVisits.Resolve(Outings(10), far, 42), Is.EqualTo(0));
            Assert.That(ViewpointVisits.Resolve(Outings(10), null, 42), Is.EqualTo(0));
        }
    }
}
