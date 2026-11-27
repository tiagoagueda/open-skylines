using NUnit.Framework;
using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.Routing;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>Mode choice's cycling over the network (issue #177): hills, cycle lanes preferred, bikes owned by household.</summary>
    public class BikeRoutingTests
    {
        [Test]
        public void HillsSlowTheClimbAndSpeedTheDescentWithinLimits()
        {
            Assert.That(BikeTimes.HillFactor(100f, 0f), Is.EqualTo(1f));
            Assert.That(BikeTimes.HillFactor(0f, 5f), Is.EqualTo(1f));
            Assert.That(BikeTimes.HillFactor(100f, 5f), Is.EqualTo(1.6f).Within(1e-5f));
            Assert.That(BikeTimes.HillFactor(100f, -5f), Is.EqualTo(0.8f).Within(1e-5f));
            Assert.That(BikeTimes.HillFactor(100f, 50f), Is.EqualTo(BikeTimes.MaxHillFactor));
            Assert.That(BikeTimes.HillFactor(100f, -50f), Is.EqualTo(BikeTimes.MinHillFactor));

            // Up and back down takes longer than the flat both ways.
            float flat = 2f * BikeTimes.RideSeconds(500f, 0f, 0f);
            float hill = BikeTimes.RideSeconds(500f, 25f, 0f) + BikeTimes.RideSeconds(500f, -25f, 0f);
            Assert.That(hill, Is.GreaterThan(flat));
        }

        [Test]
        public void RideSecondsKeepToASlowLanesLimit()
        {
            Assert.That(BikeTimes.RideSeconds(420f, 0f, 0f), Is.EqualTo(100f).Within(1e-3f));
            Assert.That(BikeTimes.RideSeconds(420f, 0f, 13.9f), Is.EqualTo(100f).Within(1e-3f));
            Assert.That(BikeTimes.RideSeconds(420f, 0f, 2.1f), Is.EqualTo(200f).Within(1e-3f));
        }

        /// <summary>
        /// From (0, 0) to (1000, 0): straight along a 50 km/h street (mixed traffic), or a
        /// cycle track by way of (500, 200), 1077 m. Returns the cycling layer and its comfort.
        /// </summary>
        static (TravelGraph walk, TravelGraph bike, BikeComfort comfort) StreetAndTrack()
        {
            var walk = new TravelGraph();
            int w0 = walk.AddNode(0f, 0f), w1 = walk.AddNode(1000f, 0f);
            walk.AddBothWays(w0, w1, 1000f / TravelSearch.WalkSpeed);

            var bike = new TravelGraph();
            var comfort = new BikeComfort();
            float mixed = BikeRules.MixedTrafficFactor(false, 50f / 3.6f);
            int previous = bike.AddNode(0f, 0f);
            int start = previous;
            for (int i = 1; i <= 10; i++)
            {
                int n = bike.AddNode(i * 100f, 0f);
                bike.AddEdge(previous, n, BikeTimes.RideSeconds(100f, 0f, 0f));
                comfort.Set(previous, n, mixed);
                previous = n;
            }

            int end = previous;
            int detour = bike.AddNode(500f, 200f);
            float leg = (float)System.Math.Sqrt(500.0 * 500.0 + 200.0 * 200.0);
            bike.AddEdge(start, detour, BikeTimes.RideSeconds(leg, 0f, 0f));
            bike.AddEdge(detour, end, BikeTimes.RideSeconds(leg, 0f, 0f));
            return (walk, bike, comfort);
        }

        [Test]
        public void ACycleTrackWinsOverABusyStreetWhenTheDetourIsModest()
        {
            (TravelGraph walk, TravelGraph bike, BikeComfort comfort) = StreetAndTrack();
            RouteGraph g = RouteGraphBuilder.Build(walk, bike, null, null);
            var q = new RouteQuery(0f, 0f, 1000f, 0f, RouteModes.Walk | RouteModes.Bike);

            RouteResult plain = new RouteSearch(g).Find(q, new RouteCosts());
            Assert.That(plain, Is.Not.Null);
            Assert.That(plain.UsesBike, Is.True);
            Assert.That(plain.MetresOf(RouteEdgeKind.Bike), Is.EqualTo(1000f).Within(1f));

            RouteResult felt = new RouteSearch(g).Find(q, BikeRouteCosts.From(new ModeChoiceParams(), comfort));
            Assert.That(felt, Is.Not.Null);
            Assert.That(felt.MetresOf(RouteEdgeKind.Bike), Is.EqualTo(1077f).Within(1f));
            Assert.That(felt.Seconds, Is.GreaterThan(plain.Seconds), "the track is longer...");
            Assert.That(felt.GeneralisedSeconds, Is.LessThan(plain.Seconds * BikeRules.MixedTrafficFactor(false, 50f / 3.6f)), "...but feels shorter than the street");
        }

        [Test]
        public void StretchesAmongCarsFeelLongerThanTheyTake()
        {
            (TravelGraph walk, TravelGraph bike, BikeComfort comfort) = StreetAndTrack();
            // Without the track, the street it is.
            var only = new TravelGraph();
            for (int i = 0; i <= 10; i++) only.AddNode(bike.X(i), bike.Z(i));
            for (int i = 0; i < 10; i++) only.AddEdge(i, i + 1, BikeTimes.RideSeconds(100f, 0f, 0f));
            RouteGraph g = RouteGraphBuilder.Build(walk, only, null, null);
            RouteResult r = new RouteSearch(g).Find(new RouteQuery(0f, 0f, 1000f, 0f, RouteModes.Walk | RouteModes.Bike), BikeRouteCosts.From(null, comfort));
            Assert.That(r, Is.Not.Null);
            Assert.That(r.UsesBike, Is.True);
            float ride = r.SecondsOf(RouteEdgeKind.Bike);
            Assert.That(r.GeneralisedSeconds - r.Seconds, Is.GreaterThanOrEqualTo(ride * 0.44f), "1.45 times the ride among 50 km/h cars");
        }

        [Test]
        public void BikesAreOwnedByHouseholdsAndRiddenAtCyclingAge()
        {
            var p = new ModeChoiceParams { OwnBikeShare = 0.5f };
            int owners = 0;
            for (uint h = 1; h <= 10_000; h++)
            {
                bool owns = BikeOwnership.HouseholdOwnsBikes(h, 0.5f);
                Assert.That(BikeOwnership.HouseholdOwnsBikes(h, 0.5f), Is.EqualTo(owns));
                if (owns) owners++;
            }

            Assert.That(owners, Is.InRange(4_700, 5_300));
            Assert.That(BikeOwnership.HouseholdOwnsBikes(3, 1f), Is.True);
            Assert.That(BikeOwnership.HouseholdOwnsBikes(3, 0f), Is.False);

            uint household = 1;
            while (!BikeOwnership.HouseholdOwnsBikes(household, 0.5f)) household++;
            Assert.That(BikeOwnership.HasOwnBike(household, 35, p), Is.True);
            Assert.That(BikeOwnership.HasOwnBike(household, 12, p), Is.True, "everyone of cycling age in the household");
            Assert.That(BikeOwnership.HasOwnBike(household, 5, p), Is.False, "too young");
            Assert.That(BikeOwnership.HasOwnBike(household, 85, p), Is.False, "too old");
            Assert.That(BikeOwnership.CyclingAge(5, p), Is.False);

            uint none = 1;
            while (BikeOwnership.HouseholdOwnsBikes(none, 0.5f)) none++;
            Assert.That(BikeOwnership.HasOwnBike(none, 35, p), Is.False);
        }

        [Test]
        public void ModeChoiceUsesTheRouteWhenThereIsOne()
        {
            var p = new ModeChoiceParams();
            var straight = new TripOptions { Metres = 3000f };
            float estimate = ModeChoice.BikeMinutes(3000f, p);
            Assert.That(ModeChoice.BikeFeltMinutes(straight, p), Is.EqualTo(estimate));

            // A quick route (cycle lanes all the way) makes cycling likelier than the estimate; a slow one (hills, busy streets) less.
            var quick = new TripOptions { Metres = 3000f, BikeSeconds = 600f, BikeGeneralisedSeconds = 600f };
            var slow = new TripOptions { Metres = 3000f, BikeSeconds = 1500f, BikeGeneralisedSeconds = 2000f };
            float pStraight = ModeChoice.Choose(straight, p, 0.5).PBike;
            Assert.That(ModeChoice.Choose(quick, p, 0.5).PBike, Is.GreaterThan(pStraight));
            Assert.That(ModeChoice.Choose(slow, p, 0.5).PBike, Is.LessThan(pStraight));

            var cut = new TripOptions { Metres = 3000f, NoBikeRoute = true };
            Assert.That(ModeChoice.Choose(cut, p, 0.5).PBike, Is.EqualTo(0f));
        }
    }
}
