using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.Routing;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>Comfort in mode and route choice (issue #178): crowding aboard, hills, the weather on walks and at open stops.</summary>
    public class TripComfortTests
    {
        static TransitGraph.Line Line(int id, int headway, float seconds, float metres, params long[] stops)
        {
            var def = new TransitLine { Id = id, Mode = TransitMode.Bus, Shape = LineShape.TwoWay };
            def.Outbound.AddRange(stops);
            int n = def.RoundStops().Count;
            return TransitGraph.Line.Of(def, Enumerable.Repeat(seconds, n).ToList(), Enumerable.Repeat(metres, n).ToList(), headway);
        }

        // Two lines side by side, 20 m apart, from x = 0 to x = 2000: the same ride on either.
        static RouteGraph TwinLines()
        {
            var lines = new TransitGraph();
            lines.AddStop(1, 0f, 0f);
            lines.AddStop(2, 2000f, 0f);
            lines.AddStop(3, 0f, 20f);
            lines.AddStop(4, 2000f, 20f);
            lines.AddLine(Line(1, 600, 300f, 2000f, 1, 2));
            lines.AddLine(Line(2, 600, 300f, 2000f, 3, 4));
            return RouteGraphBuilder.Build(null, null, null, lines);
        }

        static RouteResult Ride(RouteGraph g, RouteCosts costs) =>
            new RouteSearch(g).Find(new RouteQuery(0f, 10f, 2000f, 10f, RouteModes.Walk | RouteModes.Transit), costs);

        [Test]
        public void CrowdingRisesFromSeatsToCrushLoad()
        {
            // A bus: 40 seats, 70 at comfort, 90 packed.
            Assert.That(TripComfort.CrowdingMultiplier(0f, 40, 70, 90), Is.EqualTo(1f));
            Assert.That(TripComfort.CrowdingMultiplier(30f, 40, 70, 90), Is.EqualTo(1f), "plenty of seats");
            Assert.That(TripComfort.CrowdingMultiplier(40f, 40, 70, 90), Is.EqualTo(1.1f).Within(1e-5f), "every seat taken");
            Assert.That(TripComfort.CrowdingMultiplier(70f, 40, 70, 90), Is.EqualTo(1.4f).Within(1e-5f), "standing, at comfort capacity");
            Assert.That(TripComfort.CrowdingMultiplier(90f, 40, 70, 90), Is.EqualTo(2f).Within(1e-5f), "packed");
            Assert.That(TripComfort.CrowdingMultiplier(200f, 40, 70, 90), Is.EqualTo(2f).Within(1e-5f), "no further");
            float last = 1f;
            for (int load = 0; load <= 100; load += 5)
            {
                float m = TripComfort.CrowdingMultiplier(load, 40, 70, 90);
                Assert.That(m, Is.GreaterThanOrEqualTo(last));
                last = m;
            }

            Assert.That(TripComfort.CrowdingMultiplier(50f, 0, 0, 0), Is.EqualTo(1f), "a vehicle without places is not crowded");
            Assert.That(TripComfort.CrowdingMultiplier(float.NaN, 40, 70, 90), Is.EqualTo(1f));
        }

        [Test]
        public void RidersAvoidTheCrowdedLine()
        {
            RouteGraph g = TwinLines();
            var plain = new RouteCosts();
            float neutral = Ride(g, plain).GeneralisedSeconds;
            Assert.That(Ride(g, new RouteCosts { TravelComfort = new RouteComfort() }).GeneralisedSeconds, Is.EqualTo(neutral).Within(1e-3f), "no crowding, fair weather, flat: no comfort cost");

            var comfort = new RouteComfort();
            comfort.SetLineLoad(1, 90f, 40, 70, 90);
            var costs = new RouteCosts { TravelComfort = comfort };
            Journey j = Ride(g, costs).ToJourney();
            Assert.That(j.Legs.Single().Line, Is.EqualTo(2), "the packed line 1 is passed over");

            comfort.ClearCrowding();
            comfort.SetLineLoad(2, 90f, 40, 70, 90);
            Assert.That(Ride(g, costs).ToJourney().Legs.Single().Line, Is.EqualTo(1));

            // Both packed: the ride feels twice as long, and mode choice sees it in the journey.
            comfort.SetLineLoad(1, 90f, 40, 70, 90);
            Journey packed = Ride(g, costs).ToJourney();
            Assert.That(packed.GeneralisedSeconds, Is.EqualTo(neutral + 300f).Within(0.5f));
            var p = new ModeChoiceParams();
            Journey calm = Ride(g, plain).ToJourney();
            float pCalm = ModeChoice.Choose(new TripOptions { Metres = 2000f, CarAvailable = true, Transit = calm }, p, 0.5).PTransit;
            float pPacked = ModeChoice.Choose(new TripOptions { Metres = 2000f, CarAvailable = true, Transit = packed }, p, 0.5).PTransit;
            Assert.That(pPacked, Is.LessThan(pCalm), "crowded buses lose riders");
        }

        [Test]
        public void RainWeighsOnWalksAndOpenWaits()
        {
            RouteGraph g = TwinLines();
            float dry = Ride(g, new RouteCosts()).GeneralisedSeconds;
            var wet = new RouteCosts { TravelComfort = new RouteComfort { WalkWeather = 1.4f } };
            RouteResult r = Ride(g, wet);
            // Half the 300 s wait is in the open (×2 for waiting, ×0.4 for the rain), plus the walks.
            Assert.That(r.GeneralisedSeconds, Is.GreaterThan(dry + 300f * 0.5f * 2f * 0.4f - 0.5f));
            Assert.That(r.Seconds, Is.EqualTo(Ride(g, new RouteCosts()).Seconds).Within(1e-3f), "the weather changes how the trip feels, not how long it takes");
        }

        [Test]
        public void HillsSlowWalkersOnTheWayUp()
        {
            var walk = new TravelGraph();
            int previous = -1;
            for (float x = -1000f; x <= 1000.5f; x += 100f)
            {
                int n = walk.AddNode(x, 0f);
                if (previous >= 0) walk.AddBothWays(previous, n, 100f / TravelSearch.WalkSpeed);
                previous = n;
            }

            RouteGraph g = RouteGraphBuilder.Build(walk, null, null, null);
            var costs = new RouteCosts { TravelComfort = new RouteComfort { HeightAt = (x, z) => x * 0.05f } };
            RouteResult flat = new RouteSearch(g).Find(new RouteQuery(-1000f, 0f, 1000f, 0f, RouteModes.Walk), new RouteCosts());
            RouteResult up = new RouteSearch(g).Find(new RouteQuery(-1000f, 0f, 1000f, 0f, RouteModes.Walk), costs);
            RouteResult down = new RouteSearch(g).Find(new RouteQuery(1000f, 0f, -1000f, 0f, RouteModes.Walk), costs);
            // 100 m up at 8 s a metre, weighed as walking (×2); the last stretch to the door, off the
            // streets' nodes, carries no climb, so a little less.
            float climb = 100f * 8f * costs.WalkWeight;
            Assert.That(up.GeneralisedSeconds, Is.InRange(flat.GeneralisedSeconds + 0.8f * climb, flat.GeneralisedSeconds + climb + 0.5f));
            Assert.That(down.GeneralisedSeconds, Is.EqualTo(flat.GeneralisedSeconds).Within(0.5f), "going down costs nothing extra");
        }

        [Test]
        public void ClimbsPutPeopleOffWalkingAndCycling()
        {
            var p = new ModeChoiceParams();
            var level = new TripOptions { Metres = 1500f, CarAvailable = true };
            TripOptions uphill = level;
            uphill.ClimbMetres = 60f;
            ModeChoiceResult flat = ModeChoice.Choose(level, p, 0.5);
            ModeChoiceResult hill = ModeChoice.Choose(uphill, p, 0.5);
            Assert.That(hill.PWalk, Is.LessThan(flat.PWalk));
            Assert.That(hill.PBike, Is.LessThan(flat.PBike));
            Assert.That(hill.PCar, Is.GreaterThan(flat.PCar), "the car does not mind the hill");

            // In the rain the climb weighs more still.
            TripOptions wetHill = uphill;
            wetHill.WalkWeatherFactor = 1.4f;
            Assert.That(ModeChoice.WalkComfortMinutes(wetHill, p), Is.GreaterThan(ModeChoice.WalkComfortMinutes(uphill, p)));
            Assert.That(ModeChoice.WalkComfortMinutes(uphill, p), Is.EqualTo(60f * 8f / 60f).Within(1e-4f));

            // A cycling route over the streets has its hills in its seconds already (issue #177).
            TripOptions routed = uphill;
            routed.BikeGeneralisedSeconds = 600f;
            Assert.That(ModeChoice.BikeComfortMinutes(routed, p), Is.EqualTo(0f));
            Assert.That(ModeChoice.BikeComfortMinutes(uphill, p), Is.GreaterThan(0f));

            Assert.That(ModeChoice.Choose(uphill, p, 0.37).Mode, Is.EqualTo(ModeChoice.Choose(uphill, p, 0.37).Mode), "deterministic");
            Assert.That(TripComfort.Climb(10f, 4f), Is.EqualTo(0f), "going down is no climb");
            Assert.That(TripComfort.Climb(4f, 10f), Is.EqualTo(6f));
        }
    }
}
