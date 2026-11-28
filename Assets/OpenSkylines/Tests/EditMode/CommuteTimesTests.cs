using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Routing;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>Commute times with congestion and public transport (issue #179): the congestion commuters expect, peak headways, the cached transit table.</summary>
    public class CommuteTimesTests
    {
        static void Measure(LaneCongestion live, ulong tick, params (int lane, float speed, int vehicles)[] lanes)
        {
            live.Begin();
            foreach ((int lane, float speed, int vehicles) in lanes)
            {
                for (int v = 0; v < vehicles; v++)
                {
                    live.Add(lane, speed, 10f);
                }
            }

            live.End(tick);
        }

        [Test]
        public void FoldsOnlyLanesWithTrafficWeightedByVehicles()
        {
            var live = new LaneCongestion(3);
            var typical = new LaneCongestion(3);
            Measure(live, TypicalCongestion.FoldTicks, (0, 2f, 5), (1, 2f, 50));
            Assert.That(live.MeasuredVehicles(0), Is.EqualTo(5));
            Assert.That(live.MeasuredVehicles(2), Is.EqualTo(0));
            Assert.That(live.MeasuredVehicles(-1), Is.EqualTo(0));

            uint before = typical.Revision;
            Assert.That(TypicalCongestion.Fold(typical, live), Is.EqualTo(2));
            Assert.That(typical.Revision, Is.Not.EqualTo(before));
            float liveShare = live.ShareOf(0);
            Assert.That(typical.ShareOf(0), Is.EqualTo(1f + (liveShare - 1f) * 5 * TypicalCongestion.WeightPerVehicle).Within(1e-5f), "a few vehicles move it a little");
            Assert.That(typical.ShareOf(1), Is.EqualTo(1f + (live.ShareOf(1) - 1f) * TypicalCongestion.MaxWeight).Within(1e-5f), "many vehicles move it at most the cap");
            Assert.That(typical.ShareOf(2), Is.EqualTo(1f), "an empty lane keeps its share");

            // At night nobody is on the road: the day's queue is remembered.
            float queued = typical.ShareOf(1);
            Measure(live, TypicalCongestion.FoldTicks * 2);
            before = typical.Revision;
            Assert.That(TypicalCongestion.Fold(typical, live), Is.EqualTo(0));
            Assert.That(typical.ShareOf(1), Is.EqualTo(queued));
            Assert.That(typical.Revision, Is.EqualTo(before), "nothing changed: cached commute times stay");

            // Free-flowing traffic brings it back to free, snapping the last hair.
            for (int i = 0; i < 200; i++)
            {
                Measure(live, TypicalCongestion.FoldTicks * (ulong)(3 + i), (1, 10f, 50));
                TypicalCongestion.Fold(typical, live);
            }

            Assert.That(typical.ShareOf(1), Is.EqualTo(1f));
            Assert.That(typical.SlowedLanes, Is.EqualTo(1), "lane 0 still remembers its queue");
        }

        [Test]
        public void FoldsEveryFewMeasuresAndIsDeterministic()
        {
            Assert.That(TypicalCongestion.FoldTicks % LaneCongestion.IntervalTicks, Is.EqualTo(0), "a fold always comes with a measure");
            Assert.That(TypicalCongestion.IsDue(0), Is.True);
            Assert.That(TypicalCongestion.IsDue((ulong)LaneCongestion.IntervalTicks), Is.False);
            Assert.That(TypicalCongestion.IsDue((ulong)TypicalCongestion.FoldTicks), Is.True);

            LaneCongestion Run()
            {
                var live = new LaneCongestion(4);
                var typical = new LaneCongestion(4);
                for (int i = 1; i <= 40; i++)
                {
                    Measure(live, (ulong)(i * TypicalCongestion.FoldTicks), (i % 4, 1f + i % 7, 1 + i % 5), ((i + 1) % 4, 9f, 3));
                    TypicalCongestion.Fold(typical, live);
                }

                return typical;
            }

            LaneCongestion a = Run(), b = Run();
            for (int l = 0; l < 4; l++)
            {
                Assert.That(a.ShareOf(l), Is.EqualTo(b.ShareOf(l)));
            }

            Assert.That(TypicalCongestion.Fold(null, a), Is.EqualTo(0));
        }

        static TransitGraph.Line TwoWay(int id, int headway, params long[] stops)
        {
            var def = new TransitLine { Id = id, Mode = TransitMode.Bus, Shape = LineShape.TwoWay };
            def.Outbound.AddRange(stops);
            int n = def.RoundStops().Count;
            return TransitGraph.Line.Of(def, Enumerable.Repeat(90f, n).ToList(), Enumerable.Repeat(500f, n).ToList(), headway);
        }

        /// <summary>One bus line along z = 0 from x = 0 to 3000, a stop every 500 m.</summary>
        static TransitGraph Line(int headway)
        {
            var g = new TransitGraph();
            for (int s = 0; s <= 6; s++)
            {
                g.AddStop(s + 1, s * 500f, 0f);
            }

            g.AddLine(TwoWay(7, headway, 1, 2, 3, 4, 5, 6, 7));
            return g;
        }

        [Test]
        public void ACommuteWaitsAtThePeakHeadwayEvenWhenTheLineSleeps()
        {
            var routes = new RouteNetwork();
            routes.Update(null, null, null, Line(0)); // not running now (night)
            var query = new RouteQuery(0f, 0f, 3000f, 0f, RouteModes.Walk | RouteModes.Transit);

            RouteResult now = routes.Find(query, new RouteCosts());
            Assert.That(now == null || !now.UsesTransit, "nobody boards a line that is not running");

            var peak = CommuteRouteCosts.From(new ModeChoiceParams(), line => line.Id == 7 ? 600 : 0);
            RouteResult commute = routes.Find(query, peak);
            Assert.That(commute, Is.Not.Null);
            Assert.That(commute.UsesTransit, Is.True);
            Assert.That(commute.SecondsOf(RouteEdgeKind.Board), Is.EqualTo(300f).Within(1e-3f), "half the peak headway");

            // A line it knows no peak for waits as now.
            var none = CommuteRouteCosts.From(new ModeChoiceParams(), line => 0);
            RouteResult asNow = routes.Find(query, none);
            Assert.That(asNow == null || !asNow.UsesTransit);
            Assert.That(none.HeadwayOf(routes.Graph.Lines[0]), Is.EqualTo(0));
            Assert.That(peak.HeadwayOf(routes.Graph.Lines[0]), Is.EqualTo(600));
        }

        [Test]
        public void TheTransitTableCachesBySquaresAndStartsAgainOnChanges()
        {
            var routes = new RouteNetwork();
            var table = new TransitCommuteTable();
            int headway = 600;
            var costs = CommuteRouteCosts.From(new ModeChoiceParams(), line => headway);
            Assert.That(table.Seconds(routes, costs, 0f, 0f, 3000f, 0f), Is.EqualTo(-1), "no graph yet");

            routes.Update(null, null, null, Line(0));
            int t = table.Seconds(routes, costs, 10f, 20f, 2950f, 30f);
            Assert.That(t, Is.GreaterThan(300), "at least the wait");
            Assert.That(table.Searches, Is.EqualTo(1));

            // Other doors in the same squares: the same time, no new search.
            Assert.That(table.Seconds(routes, costs, 150f, 190f, 2810f, 5f), Is.EqualTo(t));
            Assert.That(table.Searches, Is.EqualTo(1));
            Assert.That(table.Cached, Is.EqualTo(1));

            // A fresh table answers the same (nothing depends on which query came first).
            var fresh = new TransitCommuteTable();
            Assert.That(fresh.Seconds(routes, costs, 150f, 190f, 2810f, 5f), Is.EqualTo(t));

            // A more frequent service at the peak: the cache starts again and the trip is quicker.
            headway = 120;
            int quicker = table.Seconds(routes, costs, 10f, 20f, 2950f, 30f);
            Assert.That(table.Searches, Is.EqualTo(2));
            Assert.That(quicker, Is.EqualTo(t - 240).Within(1));

            Assert.That(TransitCommuteTable.CellOf(-1f), Is.EqualTo(-1));
            Assert.That(TransitCommuteTable.CentreOf(0), Is.EqualTo(TransitCommuteTable.CellMetres / 2f));
        }

        /// <summary>
        /// Issue #551: an owner asking many times in one tick refreshes the
        /// network once (a walk over every line's headway) and then only looks up:
        /// the same times as asking afresh each time, and a change counts from the
        /// next refresh. A rebuilt graph is never answered from the old one's times.
        /// </summary>
        [Test]
        public void TheTransitTableRefreshesOnceAndThenOnlyLooksUp()
        {
            var routes = new RouteNetwork();
            var table = new TransitCommuteTable();
            int headway = 600;
            var costs = CommuteRouteCosts.From(new ModeChoiceParams(), line => headway);
            routes.Update(null, null, null, Line(0));
            int t = table.Seconds(routes, costs, 10f, 20f, 2950f, 30f);

            var once = new TransitCommuteTable();
            once.Refresh(routes, costs);
            for (int k = 0; k < 50; k++)
            {
                Assert.That(once.Lookup(10f + k, 20f, 2950f, 30f), Is.EqualTo(t), "the same time as asking afresh");
            }

            Assert.That(once.Refreshes, Is.EqualTo(1), "one check of the lines for fifty questions");
            Assert.That(once.Searches, Is.EqualTo(1));

            // A peak headway change: seen at the next refresh, not before.
            headway = 120;
            Assert.That(once.Lookup(10f, 20f, 2950f, 30f), Is.EqualTo(t), "within the tick nothing is checked again");
            once.Refresh(routes, costs);
            Assert.That(once.Lookup(10f, 20f, 2950f, 30f), Is.EqualTo(t - 240).Within(1), "the next tick's refresh sees it");

            // A rebuilt graph (the line's stops moved) is a new object: a lookup refreshes itself rather than answer from the old graph.
            var moved = new TransitGraph();
            for (int s = 0; s <= 6; s++)
            {
                moved.AddStop(s + 1, s * 500f, 300f);
            }

            moved.AddLine(TwoWay(7, 0, 1, 2, 3, 4, 5, 6, 7));
            Assert.That(routes.Update(null, null, null, moved), "rebuilt");
            int rebuilt = new TransitCommuteTable().Seconds(routes, costs, 10f, 20f, 2950f, 30f);
            Assert.That(rebuilt, Is.Not.EqualTo(t - 240), "the moved line takes longer to reach");
            Assert.That(once.Lookup(10f, 20f, 2950f, 30f), Is.EqualTo(rebuilt));
        }
    }
}
