using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.Routing;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>The multi-modal route graph (issue #181): walking, cycling, driving with parking, public transport and the changes between them, in one search.</summary>
    public class RouteGraphTests
    {
        const float Walk100 = 100f / TravelSearch.WalkSpeed;
        const float Bike100 = 100f / 4.2f;
        const float Drive100 = 10f;

        /// <summary>A street along z = 0 from x0 to x1 with a node every 100 m, each 100 m taking <paramref name="per100"/> seconds.</summary>
        static TravelGraph Street(float x0, float x1, float per100, bool bothWays = true, TravelGraph g = null)
        {
            g ??= new TravelGraph();
            int previous = -1;
            for (float x = x0; x <= x1 + 0.5f; x += 100f)
            {
                int n = g.AddNode(x, 0f);
                if (previous >= 0)
                {
                    if (bothWays) g.AddBothWays(previous, n, per100);
                    else g.AddEdge(previous, n, per100);
                }

                previous = n;
            }

            return g;
        }

        static TransitGraph.Line TwoWay(int id, int headway, float legSeconds, float legMetres, params long[] stops)
        {
            var def = new TransitLine { Id = id, Mode = TransitMode.Bus, Shape = LineShape.TwoWay };
            def.Outbound.AddRange(stops);
            int n = def.RoundStops().Count;
            return TransitGraph.Line.Of(def, Enumerable.Repeat(legSeconds, n).ToList(), Enumerable.Repeat(legMetres, n).ToList(), headway);
        }

        // As TransitModelTests: line 1 along z = 0 (stops 1 2 3 6), line 2 north from stop 3 (3 4 5).
        static TransitGraph CrossGraph(int headway1 = 600, int headway2 = 600)
        {
            var g = new TransitGraph();
            g.AddStop(1, 0, 0);
            g.AddStop(2, 500, 0);
            g.AddStop(3, 1000, 0);
            g.AddStop(4, 1000, 500);
            g.AddStop(5, 1000, 1000);
            g.AddStop(6, 1500, 0);
            g.AddLine(TwoWay(1, headway1, 90f, 500f, 1, 2, 3, 6));
            g.AddLine(TwoWay(2, headway2, 90f, 500f, 3, 4, 5));
            return g;
        }

        static RouteResult Find(RouteGraph g, float fx, float fz, float tx, float tz, RouteModes modes, RouteCosts costs = null) =>
            new RouteSearch(g).Find(new RouteQuery(fx, fz, tx, tz, modes), costs ?? new RouteCosts());

        [Test]
        public void PublicTransportMatchesTheJourneyPlanner()
        {
            TransitGraph lines = CrossGraph();
            RouteGraph g = RouteGraphBuilder.Build(null, null, null, lines);
            var planner = new JourneyPlanner(lines);
            foreach ((float fx, float fz, float tx, float tz) in new[] { (0f, 0f, 1500f, 0f), (1500f, 0f, 0f, 0f), (0f, 0f, 1000f, 1000f) })
            {
                Journey expected = planner.Plan(fx, fz, tx, tz);
                RouteResult route = Find(g, fx, fz, tx, tz, RouteModes.Walk | RouteModes.Transit);
                Assert.That(route, Is.Not.Null);
                Journey got = route.ToJourney();
                Assert.That(got.Legs.Select(l => (l.Line, l.BoardAt, l.AlightAt)), Is.EqualTo(expected.Legs.Select(l => (l.Line, l.BoardAt, l.AlightAt))));
                Assert.That(got.BoardStops, Is.EqualTo(expected.BoardStops));
                Assert.That(got.AlightStops, Is.EqualTo(expected.AlightStops));
                Assert.That(got.WaitSeconds, Is.EqualTo(expected.WaitSeconds).Within(1e-2f));
                Assert.That(got.InVehicleSeconds, Is.EqualTo(expected.InVehicleSeconds).Within(1e-2f));
                Assert.That(got.InVehicleMetres, Is.EqualTo(expected.InVehicleMetres).Within(1e-2f));
                Assert.That(got.GeneralisedSeconds, Is.EqualTo(expected.GeneralisedSeconds).Within(1e-2f), "the same weights and change penalty");
                Assert.That(route.Seconds, Is.EqualTo(expected.TotalSeconds).Within(1e-2f));
                Assert.That(route.MainMode, Is.EqualTo(TripMode.PublicTransport));
            }

            Journey change = Find(g, 0, 0, 1000, 1000, RouteModes.Walk | RouteModes.Transit).ToJourney();
            Assert.That(change.Transfers, Is.EqualTo(1));

            // A line that does not run carries nobody; walking alone boards nothing.
            RouteGraph idle = RouteGraphBuilder.Build(null, null, null, CrossGraph(headway2: 0));
            Assert.That(Find(idle, 0, 0, 1000, 1000, RouteModes.Walk | RouteModes.Transit)?.Rides ?? 0, Is.LessThan(2));
            Assert.That(Find(g, 0, 0, 1500, 0, RouteModes.Walk), Is.Null, "no streets and no riding: no way");
        }

        [Test]
        public void RidersGetOffWhereTheirDirectionEnds()
        {
            var lines = new TransitGraph();
            lines.AddStop(1, 0, 0);
            lines.AddStop(2, 1000, 0);
            lines.AddStop(3, 2000, 0);
            lines.AddLine(TwoWay(7, 600, 100f, 1000f, 1, 2, 3));
            RouteGraph g = RouteGraphBuilder.Build(null, null, null, lines);

            // Round 1 2 3 2: a node per place, and a second one at each terminus to set off from.
            Assert.That(g.CountIn(RouteLayer.Line), Is.EqualTo(6));
            Assert.That(g.CountIn(RouteLayer.Stop), Is.EqualTo(3));

            Journey out1 = Find(g, 0, 0, 2000, 0, RouteModes.Walk | RouteModes.Transit).ToJourney();
            Assert.That(out1.Legs.Single().BoardAt, Is.EqualTo(0));
            Assert.That(out1.Legs.Single().AlightAt, Is.EqualTo(2));
            Journey back = Find(g, 2000, 0, 0, 0, RouteModes.Walk | RouteModes.Transit).ToJourney();
            Assert.That(back.Legs.Single().BoardAt, Is.EqualTo(2));
            Assert.That(back.Legs.Single().AlightAt, Is.EqualTo(0), "round again to the first place");
            Assert.That(back.InVehicleSeconds, Is.EqualTo(200f).Within(1e-3f));
        }

        [Test]
        public void CarsDriveAndParkAtTheEnd()
        {
            TravelGraph walk = Street(-1000f, 1000f, Walk100);
            TravelGraph car = Street(-1000f, 1000f, Drive100, bothWays: false);
            TravelGraph bike = Street(-1000f, 1000f, Bike100, bothWays: false);
            RouteGraph g = RouteGraphBuilder.Build(walk, bike, car, null);

            RouteResult drive = Find(g, -1000, 0, 1000, 0, RouteModes.Walk | RouteModes.Car);
            Assert.That(drive.MainMode, Is.EqualTo(TripMode.Car));
            Assert.That(drive.Legs.First().Kind, Is.EqualTo(RouteEdgeKind.Unpark));
            Assert.That(drive.Legs.Any(l => l.Kind == RouteEdgeKind.Park), "cars park at the end");
            var costs = new RouteCosts();
            Assert.That(drive.Seconds, Is.EqualTo(costs.UnparkSeconds + 20 * Drive100 + costs.ParkSeconds).Within(1e-2f));
            Assert.That(drive.Cents, Is.EqualTo(costs.CarCentsPerKm * 2f).Within(1e-2f), "two kilometres of running costs");
            Assert.That(drive.MetresOf(RouteEdgeKind.Drive), Is.EqualTo(2000f).Within(1e-2f));

            RouteResult onFoot = Find(g, -1000, 0, 1000, 0, RouteModes.Walk);
            Assert.That(onFoot.MainMode, Is.EqualTo(TripMode.Walk));
            Assert.That(onFoot.Seconds, Is.EqualTo(20 * Walk100).Within(1e-2f));

            RouteResult cycle = Find(g, -1000, 0, 1000, 0, RouteModes.Walk | RouteModes.Bike);
            Assert.That(cycle.MainMode, Is.EqualTo(TripMode.Bike));
            Assert.That(cycle.Legs.Select(l => l.Kind).Where(k => k != RouteEdgeKind.Walk), Is.EqualTo(new[] { RouteEdgeKind.UnlockBike, RouteEdgeKind.Bike, RouteEdgeKind.LockBike }));

            // Against the one-way lanes, the car and bike cannot go: walking wins.
            Assert.That(Find(g, 1000, 0, -1000, 0, RouteModes.Walk | RouteModes.Car | RouteModes.Bike).MainMode, Is.EqualTo(TripMode.Walk));
        }

        /// <summary>Parking costs 20 € a time east of x = 500 (a hook as issue #176 will use).</summary>
        sealed class DearCentre : RouteCosts
        {
            public override float Cents(in RouteEdge e, RouteGraph graph) =>
                base.Cents(e, graph) + (e.Kind == RouteEdgeKind.Park && graph.X(e.From) > 500.5f ? 2000f : 0f);
        }

        [Test]
        public void ParkingPricesMoveWhereCarsPark()
        {
            TravelGraph walk = Street(-1000f, 1000f, Walk100);
            TravelGraph car = Street(-1000f, 1000f, Drive100, bothWays: false);
            RouteGraph g = RouteGraphBuilder.Build(walk, null, car, null);
            RouteResult r = Find(g, -1000, 0, 1000, 0, RouteModes.Walk | RouteModes.Car, new DearCentre());
            Assert.That(r.MainMode, Is.EqualTo(TripMode.Car));
            Assert.That(r.MetresOf(RouteEdgeKind.Drive), Is.EqualTo(1500f).Within(1e-2f), "parks at the last free place");
            Assert.That(r.MetresOf(RouteEdgeKind.Walk), Is.EqualTo(500f).Within(1e-2f), "and walks the rest");
            Assert.That(r.Cents, Is.EqualTo(18f).Within(1e-2f));
        }

        [Test]
        public void ParkAndRideJoinsTheCarToTheLines()
        {
            // A suburb with a road to the station at x = 0 but no footpath, a line on to the centre at x = 5000.
            TravelGraph car = Street(-3000f, 0f, Drive100, bothWays: false);
            TravelGraph walk = Street(-100f, 100f, Walk100);
            Street(4900f, 5100f, Walk100, g: walk);
            var lines = new TransitGraph();
            lines.AddStop(1, 0f, 50f);
            lines.AddStop(2, 5000f, 50f);
            lines.AddLine(TwoWay(3, 600, 300f, 5000f, 1, 2));
            RouteGraph g = RouteGraphBuilder.Build(walk, null, car, lines);

            Assert.That(Find(g, -3000, 0, 5000, 0, RouteModes.Walk | RouteModes.Transit), Is.Null, "no stop within walking reach");
            Assert.That(Find(g, -3000, 0, 5000, 0, RouteModes.Walk | RouteModes.Car), Is.Null, "no road to the centre");

            RouteResult r = Find(g, -3000, 0, 5000, 0, RouteModes.All);
            Assert.That(r, Is.Not.Null);
            Assert.That(r.UsesCar && r.UsesTransit);
            Assert.That(r.MainMode, Is.EqualTo(TripMode.Car));
            Assert.That(r.Legs.Select(l => l.Kind).Where(k => k != RouteEdgeKind.Walk),
                Is.EqualTo(new[] { RouteEdgeKind.Unpark, RouteEdgeKind.Drive, RouteEdgeKind.Park, RouteEdgeKind.Board, RouteEdgeKind.Ride }));
            Journey j = r.ToJourney();
            Assert.That(j.Legs.Single().Line, Is.EqualTo(3));
            Assert.That(j.AccessSeconds, Is.GreaterThan(30 * Drive100), "the drive and the park are the way to the stop");
            Assert.That(j.WaitSeconds, Is.EqualTo(300f).Within(1e-3f));
        }

        [Test]
        public void SearchesAreDeterministicAndHeadwaysUpdateWithoutARebuild()
        {
            TravelGraph walk = Street(-1000f, 2000f, Walk100);
            TransitGraph lines = CrossGraph();
            Assert.That(RouteGraphBuilder.Build(walk, null, null, lines).Fingerprint(), Is.EqualTo(RouteGraphBuilder.Build(walk, null, null, lines).Fingerprint()));

            var network = new RouteNetwork();
            Assert.That(network.Update(walk, null, null, lines), Is.True);
            var q = new RouteQuery(-200, 0, 1500, 0, RouteModes.Walk | RouteModes.Transit);
            RouteResult a = network.Find(q, new RouteCosts());
            RouteResult b = network.Find(q, new RouteCosts());
            Assert.That(b.GeneralisedSeconds, Is.EqualTo(a.GeneralisedSeconds));
            Assert.That(b.Legs.Select(l => (l.Kind, l.FromNode, l.ToNode)), Is.EqualTo(a.Legs.Select(l => (l.Kind, l.FromNode, l.ToNode))));
            Assert.That(a.UsesTransit, "1.7 km: the bus beats walking");

            // The timetable thins the line out: no rebuild, and the wait is longer.
            lines.Lines[0].HeadwaySeconds = 3600;
            Assert.That(network.Update(walk, null, null, lines), Is.False);
            Assert.That(network.Builds, Is.EqualTo(1));
            RouteResult thin = network.Find(q, new RouteCosts());
            Assert.That(thin.GeneralisedSeconds, Is.GreaterThan(a.GeneralisedSeconds));
            Assert.That(thin.UsesTransit, Is.False, "an hour's wait: walking wins");

            // A new street network rebuilds it.
            Assert.That(network.Update(Street(-1000f, 2000f, Walk100), null, null, lines), Is.True);
            Assert.That(network.Builds, Is.EqualTo(2));
        }
    }
}
