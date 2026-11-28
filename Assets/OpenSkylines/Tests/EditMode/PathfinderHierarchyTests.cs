using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using TravelMode = OpenSkylines.Core.Traffic.TravelMode;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The pathfinder's hierarchical layer (issue #165): on a town forced to use it,
    /// long routes cost what the plain lane search finds, are made of lanes and
    /// turns that join up, follow congestion, water and junction changes, and
    /// settle fewer lanes.
    /// </summary>
    public class PathfinderHierarchyTests
    {
        const float Speed = 16.7f;

        static TrafficNetwork Town() =>
            GridNetwork.Build(new GridNetwork.Options { Columns = 30, Rows = 30, FourWayControl = IntersectionControl.Signal });

        static Pathfinder Layered(TrafficNetwork network) => new(network)
        {
            HierarchyMinLanes = 0,
            HierarchyMinMetres = 0f,
            HierarchyCellMetres = 500f,
        };

        static List<(int, int)> Pairs(TrafficNetwork network, int count, ulong seed)
        {
            var lanes = new List<int>();
            foreach (Lane lane in network.Lanes)
            {
                if (lane.Kind == LaneKind.Driving && lane.Length > 30f)
                {
                    lanes.Add(lane.Id);
                }
            }

            var random = new Benchmark.Seeded(seed);
            var pairs = new List<(int, int)>();
            while (pairs.Count < count)
            {
                int a = lanes[random.Range(lanes.Count)], b = lanes[random.Range(lanes.Count)];
                if (a != b)
                {
                    pairs.Add((a, b));
                }
            }

            return pairs;
        }

        static Route Find(Pathfinder finder, TrafficNetwork network, int a, int b) =>
            finder.Find(TravelMode.Car, Speed, a, network.Lanes[a].Length * 0.5f, b, network.Lanes[b].Length * 0.5f);

        /// <summary>Every step follows the one before: a turn leaves the lane before it and enters the lane after it.</summary>
        static void AssertJoinsUp(TrafficNetwork network, Route route, int from, int to)
        {
            Assert.That(route.Steps[0].Traversable, Is.EqualTo(from));
            Assert.That(route.Steps[route.Steps.Count - 1].Traversable, Is.EqualTo(to));
            for (int i = 1; i < route.Steps.Count - 1; i += 2)
            {
                Assert.That(network.IsTurnTraversable(route.Steps[i].Traversable), $"step {i} is a turn");
                Turn turn = network.Turns[network.TurnOf(route.Steps[i].Traversable)];
                Assert.That(turn.FromLane, Is.EqualTo(route.Steps[i - 1].Traversable), $"turn at step {i} leaves the lane before it");
                Assert.That(turn.ToLane, Is.EqualTo(route.Steps[i + 1].Traversable), $"turn at step {i} enters the lane after it");
            }
        }

        static void AssertSameAsPlain(TrafficNetwork network, Pathfinder layered, Pathfinder plain, List<(int, int)> pairs)
        {
            int crossed = 0;
            foreach ((int a, int b) in pairs)
            {
                Route expected = Find(plain, network, a, b);
                Route found = Find(layered, network, a, b);
                if (expected == null)
                {
                    Assert.That(found, Is.Null, $"{a} to {b}: no route either way");
                    continue;
                }

                Assert.That(found, Is.Not.Null, $"{a} to {b} has a route");
                Assert.That(found.Seconds, Is.EqualTo(expected.Seconds).Within(expected.Seconds * 1e-4f + 1e-3f), $"{a} to {b} costs what the plain search finds");
                AssertJoinsUp(network, found, a, b);
                if (layered.LastUsedHierarchy)
                {
                    crossed++;
                }
            }

            Assert.That(crossed, Is.GreaterThan(pairs.Count / 2), "most trips crossed cells in one step");
        }

        [Test]
        public void LongRoutesCostWhatThePlainSearchFinds()
        {
            TrafficNetwork network = Town();
            AssertSameAsPlain(network, Layered(network), new Pathfinder(network) { UseHierarchy = false }, Pairs(network, 120, 165));
        }

        [Test]
        public void SettlesFewerLanesAcrossTown()
        {
            TrafficNetwork network = Town();
            Pathfinder layered = Layered(network);
            layered.HierarchyCellMetres = 1000f;
            var plain = new Pathfinder(network) { UseHierarchy = false };
            int layeredSettled = 0, plainSettled = 0;
            foreach ((int from, int to) in Pairs(network, 200, 7))
            {
                if (Unity.Mathematics.math.distance(network.Lanes[from].Path.Start, network.Lanes[to].Path.Start) < 2000f)
                {
                    continue; // across town only
                }

                Find(plain, network, from, to);
                plainSettled += plain.LastSettled;
                Find(layered, network, from, to);
                layeredSettled += layered.LastSettled;
            }

            Assert.That(layeredSettled, Is.LessThan(plainSettled), "crossing cells settles fewer lane states");
        }

        [Test]
        public void FollowsCongestionWaterAndJunctionChanges()
        {
            TrafficNetwork network = Town();
            var congestion = new LaneCongestion(network.Lanes.Count);
            Pathfinder layered = Layered(network);
            var plain = new Pathfinder(network) { UseHierarchy = false };
            layered.Congestion = congestion;
            plain.Congestion = congestion;
            List<(int, int)> pairs = Pairs(network, 60, 11);
            AssertSameAsPlain(network, layered, plain, pairs);

            // Jams all over town, in whole steps of the share crossed cells count congestion in: the same costs.
            var random = new Benchmark.Seeded(3);
            for (int i = 0; i < 400; i++)
            {
                congestion.SetShare(random.Range(network.Lanes.Count), Pathfinder.CongestionSteps[random.Range(Pathfinder.CongestionSteps.Count)]);
            }

            AssertSameAsPlain(network, layered, plain, pairs);

            // Shares between the steps: crossed cells round them, so routes cost a little more or less, never far off.
            for (int i = 0; i < 400; i++)
            {
                congestion.SetShare(random.Range(network.Lanes.Count), 0.2f + random.Range(80) * 0.01f);
            }

            foreach ((int a, int b) in pairs)
            {
                Route expected = Find(plain, network, a, b);
                Route found = Find(layered, network, a, b);
                Assert.That(found != null, Is.EqualTo(expected != null));
                if (expected != null)
                {
                    Assert.That(found.Seconds, Is.EqualTo(expected.Seconds).Within(expected.Seconds * 0.07f), $"{a} to {b} is near the plain search's cost");
                    AssertJoinsUp(network, found, a, b);
                }
            }

            // Back to free flow for the checks below.
            for (int l = 0; l < network.Lanes.Count; l++)
            {
                congestion.SetShare(l, 1f);
            }

            // Deep water on some streets and junctions, and signals taken down.
            for (int i = 0; i < 60; i++)
            {
                network.SetWater(random.Range(network.Lanes.Count), 400);
                network.SetJunctionWater(random.Range(network.Intersections.Count), 150);
            }

            for (int j = 0; j < network.Intersections.Count; j += 7)
            {
                network.SetUncontrolled(j);
            }

            AssertSameAsPlain(network, layered, plain, pairs);
        }

        /// <summary>
        /// #446: a pathfinder that has run a long time (its cells worked out under earlier snow,
        /// wear, congestion and water) finds the very routes a fresh one does, as a joiner's
        /// does after loading the game. Snow and wear slow vehicles but are not in route costs
        /// (only speed limits, water, congestion and junction control are, and those mark the
        /// cells they touch stale), so the layer needs nothing from them.
        /// </summary>
        [Test]
        public void ALongRunningLayerFindsTheRoutesAFreshOneFinds()
        {
            TrafficNetwork network = Town();
            var congestion = new LaneCongestion(network.Lanes.Count);
            Pathfinder host = Layered(network);
            host.Congestion = congestion;
            List<(int, int)> pairs = Pairs(network, 60, 446);
            var random = new Benchmark.Seeded(446);
            for (int round = 0; round < 3; round++)
            {
                foreach ((int a, int b) in pairs)
                {
                    Find(host, network, a, b);
                }

                // Winter and wear move on, and so do the jams and the water.
                for (int i = 0; i < 300; i++)
                {
                    network.SetSnowLoss(random.Range(network.Lanes.Count), random.Range(600));
                    network.SetWearLoss(random.Range(network.Lanes.Count), random.Range(400));
                    congestion.SetShare(random.Range(network.Lanes.Count), Pathfinder.CongestionSteps[random.Range(Pathfinder.CongestionSteps.Count)]);
                }

                network.SetWater(random.Range(network.Lanes.Count), round == 1 ? 400 : 0);
            }

            Pathfinder joiner = Layered(network);
            joiner.Congestion = congestion;
            int crossed = 0;
            foreach ((int a, int b) in pairs)
            {
                Route expected = Find(joiner, network, a, b);
                bool layered = joiner.LastUsedHierarchy;
                Route found = Find(host, network, a, b);
                Assert.That(found != null, Is.EqualTo(expected != null), $"{a} to {b}");
                if (expected == null)
                {
                    continue;
                }

                crossed += layered ? 1 : 0;
                Assert.That(found.Seconds, Is.EqualTo(expected.Seconds), $"{a} to {b} costs the same on both");
                Assert.That(found.Steps.Count, Is.EqualTo(expected.Steps.Count), $"{a} to {b}");
                for (int i = 0; i < expected.Steps.Count; i++)
                {
                    Assert.That(found.Steps[i].Traversable, Is.EqualTo(expected.Steps[i].Traversable), $"{a} to {b}, step {i}");
                }
            }

            Assert.That(crossed, Is.GreaterThan(pairs.Count / 2), "most trips crossed cells in one step");
        }

        [Test]
        public void ShortTripsAndFilteredTripsKeepThePlainSearch()
        {
            TrafficNetwork network = Town();
            var finder = new Pathfinder(network) { HierarchyMinLanes = 0, HierarchyMinMetres = 5000f };
            (int a, int b) = Pairs(network, 1, 5)[0];
            Find(finder, network, a, b);
            Assert.That(finder.LastUsedHierarchy, Is.False, "a town is under 5 km across");

            finder.HierarchyMinMetres = 0f;
            finder.Find(TravelMode.Car, Speed, a, 10f, b, 10f, null, _ => true);
            Assert.That(finder.LastUsedHierarchy, Is.False, "a lane filter keeps the plain search");
            finder.Find(TravelMode.Car, Speed, a, 10f, b, 10f, new HashSet<int>());
            Assert.That(finder.LastUsedHierarchy, Is.False, "banned turns keep the plain search");
        }
    }

    /// <summary>
    /// Benchmark of the pathfinder's hierarchical layer (issue #165): car routes
    /// more than 3 km long across a 6 km city of signalled blocks (a plain grid,
    /// the layer's worst case), with the layer and without.
    /// </summary>
    [Category(Benchmark.Category)]
    public class PathfinderHierarchyBenchmarks
    {
        [Test]
        public void PathfindingAcrossACity()
        {
            TrafficNetwork network = GridNetwork.Build(new GridNetwork.Options { Columns = 60, Rows = 60, FourWayControl = IntersectionControl.Signal });
            var lanes = new List<int>();
            foreach (Lane lane in network.Lanes)
            {
                if (lane.Kind == LaneKind.Driving && lane.Length > 30f)
                {
                    lanes.Add(lane.Id);
                }
            }

            var random = new Benchmark.Seeded(165);
            var pairs = new List<(int, int)>();
            while (pairs.Count < 40)
            {
                int a = lanes[random.Range(lanes.Count)], b = lanes[random.Range(lanes.Count)];
                if (Unity.Mathematics.math.distance(network.Lanes[a].Path.Start, network.Lanes[b].Path.Start) > 3000f)
                {
                    pairs.Add((a, b));
                }
            }

            var layered = new Pathfinder(network);
            var plain = new Pathfinder(network) { UseHierarchy = false };
            Assert.That(network.Lanes.Count, Is.GreaterThan(layered.HierarchyMinLanes), "a city big enough for the layer");
            int next = 0, layeredSettled = 0, plainSettled = 0;
            float layeredSeconds = 0f, plainSeconds = 0f;
            // The warm-up works out the cells the routes cross; the timed runs then cross them again.
            Benchmark.Measure($"pathfinding, car, 60 x 60 grid ({network.Lanes.Count} lanes), over 3 km, hierarchical", 12.0, pairs.Count, pairs.Count, () =>
            {
                (int a, int b) = pairs[next++ % pairs.Count];
                Route route = layered.Find(TravelMode.Car, 16.7f, a, 10f, b, 10f);
                if (next > pairs.Count)
                {
                    layeredSeconds += route.Seconds;
                    layeredSettled += layered.LastSettled;
                }
            });

            next = 0;
            Benchmark.Measure($"pathfinding, car, 60 x 60 grid ({network.Lanes.Count} lanes), over 3 km, plain", 40.0, 0, pairs.Count, () =>
            {
                (int a, int b) = pairs[next++];
                Route route = plain.Find(TravelMode.Car, 16.7f, a, 10f, b, 10f);
                plainSeconds += route.Seconds;
                plainSettled += plain.LastSettled;
            });

            TestContext.Out.WriteLine($"[benchmark] lane states settled per route: hierarchical {layeredSettled / pairs.Count}, plain {plainSettled / pairs.Count}");
            Assert.That(layeredSeconds, Is.EqualTo(plainSeconds).Within(plainSeconds * 1e-4f), "the same route costs");
            Assert.That(layeredSettled, Is.LessThan(plainSettled / 2), "the layer settles less than half the lane states");
        }
    }
}