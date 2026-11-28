using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Osm;
using Vector2 = System.Numerics.Vector2;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The road editor's spatial index (issue #566): every query gives what a
    /// plain scan of every box gives, in the same order, through adds, moves
    /// and removals; and a nearest search through it picks what the scan picks.
    /// </summary>
    public class RoadSpatialGridTests
    {
        readonly struct Item
        {
            public readonly int Key;
            public readonly float MinX, MinZ, MaxX, MaxZ;

            public Item(int key, float minX, float minZ, float maxX, float maxZ)
            {
                Key = key;
                MinX = minX;
                MinZ = minZ;
                MaxX = maxX;
                MaxZ = maxZ;
            }

            public bool Meets(float minX, float minZ, float maxX, float maxZ) => MinX <= maxX && minX <= MaxX && MinZ <= maxZ && minZ <= MaxZ;
        }

        /// <summary>The plain scan: every box, in key order.</summary>
        static List<int> Scan(Dictionary<int, Item> items, float minX, float minZ, float maxX, float maxZ) =>
            items.Values.Where(i => i.Meets(minX, minZ, maxX, maxZ)).Select(i => i.Key).OrderBy(k => k).ToList();

        static Item RandomBox(Benchmark.Seeded random, int key)
        {
            float x = random.Range(-3000, 3000) + random.Range(100) / 100f, z = random.Range(-3000, 3000) + random.Range(100) / 100f;
            // Mostly street pieces (up to 400 m), some points (nodes), a few roads kilometres long.
            int kind = random.Range(20);
            float w = kind < 6 ? 0f : kind < 19 ? random.Range(1, 400) : random.Range(2000, 9000);
            float h = kind < 6 ? 0f : kind < 19 ? random.Range(1, 400) : random.Range(10, 400);
            return new Item(key, x, z, x + w, z + h);
        }

        [Test]
        public void QueriesGiveWhatTheScanGives()
        {
            var random = new Benchmark.Seeded(566);
            var grid = new RoadSpatialGrid();
            var items = new Dictionary<int, Item>();
            var got = new List<int>();
            for (int step = 0; step < 6000; step++)
            {
                int what = random.Range(10);
                if (what < 5 || items.Count < 20)
                {
                    Item item = RandomBox(random, random.Range(4000));
                    items[item.Key] = item; // a key added again is moved
                    grid.Add(item.Key, item.MinX, item.MinZ, item.MaxX, item.MaxZ);
                }
                else if (what < 7)
                {
                    int key = items.Keys.OrderBy(k => k).ElementAt(random.Range(items.Count));
                    Assert.That(grid.Remove(key), Is.True);
                    items.Remove(key);
                }
                else
                {
                    float x = random.Range(-3500, 3500), z = random.Range(-3500, 3500), r = random.Range(8) == 0 ? random.Range(500, 4000) : random.Range(0, 30);
                    grid.Query(x - r, z - r, x + r, z + r, got);
                    Assert.That(got, Is.EqualTo(Scan(items, x - r, z - r, x + r, z + r)), $"step {step}");
                }
            }

            Assert.That(grid.Count, Is.EqualTo(items.Count));
            Assert.That(grid.Remove(-1), Is.False);
        }

        [Test]
        public void EdgesCountAndBadBoxesAreAlwaysCandidates()
        {
            var grid = new RoadSpatialGrid(10f);
            var got = new List<int>();
            grid.Add(1, 10f, 10f);                       // a point on a cell's corner
            grid.Add(2, 0f, 0f, 10f, 10f);               // a box ending there
            grid.Add(3, float.NaN, 0f, 5f, 5f);          // not finite: given to every query
            grid.Add(4, -1e7f, -5f, 1e7f, 5f);           // kilometres long: kept apart
            grid.Query(10f, 10f, 10f, 10f, got);
            Assert.That(got, Is.EqualTo(new[] { 1, 2, 3 }));
            grid.Query(500f, 0f, 501f, 1f, got);
            Assert.That(got, Is.EqualTo(new[] { 3, 4 }));
            grid.Query(float.NegativeInfinity, float.NegativeInfinity, float.PositiveInfinity, float.PositiveInfinity, got);
            Assert.That(got, Is.EqualTo(new[] { 1, 2, 3, 4 }));
            grid.Clear();
            grid.Query(0f, 0f, 1f, 1f, got);
            Assert.That(got, Is.Empty);
        }

        /// <summary>The nearest point within a radius, as the road editor's FindNode does it: by a scan of all, or of the grid's candidates.</summary>
        static int Nearest(IEnumerable<int> keys, Dictionary<int, Vector2> points, Vector2 p, float radius)
        {
            int best = -1;
            float bestSq = radius * radius;
            foreach (int key in keys)
            {
                float d = Vector2.DistanceSquared(points[key], p);
                if (d <= radius * radius && RoadSpatialGrid.Nearer(d, key, bestSq, best, best >= 0))
                {
                    bestSq = d;
                    best = key;
                }
            }

            return best;
        }

        [Test]
        public void TheNearestNodeIsTheScansWhateverTheOrder()
        {
            var random = new Benchmark.Seeded(149);
            var grid = new RoadSpatialGrid();
            var points = new Dictionary<int, Vector2>();
            for (int i = 0; i < 3000; i++)
            {
                // On a 0.5 m lattice, so many are exactly as near as another: ties go to the lower key either way.
                var p = new Vector2(random.Range(-800, 800) * 0.5f, random.Range(-800, 800) * 0.5f);
                points[i] = p;
                grid.Add(i, p.X, p.Y);
            }

            var shuffled = points.Keys.OrderBy(_ => random.Range(1 << 30)).ToList(); // the scan's order is not the keys'
            var near = new List<int>();
            for (int q = 0; q < 2000; q++)
            {
                var p = new Vector2(random.Range(-800, 800) * 0.25f, random.Range(-800, 800) * 0.25f);
                float radius = random.Range(4) == 0 ? 0.5f : random.Range(1, 20);
                grid.Query(p.X - radius - 0.05f, p.Y - radius - 0.05f, p.X + radius + 0.05f, p.Y + radius + 0.05f, near);
                Assert.That(Nearest(near, points, p, radius), Is.EqualTo(Nearest(shuffled, points, p, radius)), $"query {q}");
            }
        }

        // ------------------------------------------------------------ benchmark

        /// <summary>
        /// A city of <paramref name="side"/> by <paramref name="side"/> blocks 120 m
        /// apart, streets both ways through every corner, and avenues across it
        /// that meet no corner (they cross the streets).
        /// </summary>
        static OsmStreetNetwork City(int side)
        {
            static OsmStreetProfile Street(params string[] tags)
            {
                var d = new Dictionary<string, string>();
                for (int i = 0; i < tags.Length; i += 2) d[tags[i]] = tags[i + 1];
                return OsmStreetTags.Read(d);
            }

            const float spacing = 120f;
            float half = side * spacing * 0.5f;
            var positions = new Dictionary<long, Vector2>();
            var ways = new List<(long, OsmStreetProfile, long[])>();
            long Node(int x, int z) => 1 + x * side + z;
            for (int x = 0; x < side; x++)
                for (int z = 0; z < side; z++)
                    positions[Node(x, z)] = new Vector2(x * spacing - half, z * spacing - half);

            OsmStreetProfile residential = Street("highway", "residential");
            for (int r = 0; r < side; r++)
            {
                ways.Add((100_000 + r, residential, Enumerable.Range(0, side).Select(c => Node(c, r)).ToArray()));
                ways.Add((200_000 + r, residential, Enumerable.Range(0, side).Select(c => Node(r, c)).ToArray()));
            }

            OsmStreetProfile avenue = Street("highway", "primary", "lanes", "4");
            long next = 1_000_000;
            for (int k = 0; k < side / 6; k++)
            {
                var line = new List<long>();
                float z0 = (k * 6 + 0.5f) * spacing - half;
                for (int s = 0; s <= 20; s++)
                {
                    positions[next] = new Vector2(-half + 30f + s * (side - 1) * spacing / 21f, z0 + s * 7.3f);
                    line.Add(next++);
                }

                ways.Add((300_000 + k, avenue, line.ToArray()));
            }

            return OsmStreetNetwork.FromWays(ways, positions, new Vector2(-half - 500f), new Vector2(half + 500f));
        }

        /// <summary>
        /// What the import asks of the road editor, piece by piece: the node at each
        /// end (within the join radius), the segments near it, and the segments its
        /// box meets (the crossing search), adding each piece as it goes. Through the
        /// grid, or scanning every road. Returns a checksum of the answers.
        /// </summary>
        static long Lookups(OsmStreetNetwork city, bool indexed)
        {
            var nodes = new RoadSpatialGrid();
            var segments = new RoadSpatialGrid();
            var nodeAt = new Dictionary<int, Vector2>();
            var boxes = new Dictionary<int, (float, float, float, float)>();
            var found = new List<int>();
            long sum = 0;
            int nextNode = 0, nextSegment = 0;

            int FindOrAddNode(Vector2 p)
            {
                const float join = 0.5f;
                IEnumerable<int> keys = nodeAt.Keys;
                if (indexed)
                {
                    nodes.Query(p.X - join - 0.05f, p.Y - join - 0.05f, p.X + join + 0.05f, p.Y + join + 0.05f, found);
                    keys = found;
                }

                int best = Nearest(keys, nodeAt, p, join);
                if (best >= 0) return best;
                nodeAt[nextNode] = p;
                nodes.Add(nextNode, p.X, p.Y);
                return nextNode++;
            }

            foreach (OsmStreetPiece piece in city.Pieces)
            {
                sum = sum * 31 + FindOrAddNode(piece.A);
                sum = sum * 31 + FindOrAddNode(piece.D);
                float minX = Math.Min(Math.Min(piece.A.X, piece.B.X), Math.Min(piece.C.X, piece.D.X)), maxX = Math.Max(Math.Max(piece.A.X, piece.B.X), Math.Max(piece.C.X, piece.D.X));
                float minZ = Math.Min(Math.Min(piece.A.Y, piece.B.Y), Math.Min(piece.C.Y, piece.D.Y)), maxZ = Math.Max(Math.Max(piece.A.Y, piece.B.Y), Math.Max(piece.C.Y, piece.D.Y));
                int crossed = 0;
                if (indexed)
                {
                    segments.Query(minX, minZ, maxX, maxZ, found);
                    crossed = found.Count;
                }
                else
                {
                    foreach ((float x0, float z0, float x1, float z1) in boxes.Values)
                    {
                        if (x0 <= maxX && minX <= x1 && z0 <= maxZ && minZ <= z1) crossed++;
                    }
                }

                sum = sum * 31 + crossed;
                boxes[nextSegment] = (minX, minZ, maxX, maxZ);
                segments.Add(nextSegment++, minX, minZ, maxX, maxZ);
            }

            return sum;
        }

        [Test]
        public void TheGridAnswersTheImportsLookupsAsTheScanDoes()
        {
            OsmStreetNetwork city = City(24);
            Assert.That(city.Pieces.Count, Is.GreaterThan(1000), "a town's worth of pieces");
            Assert.That(Lookups(city, indexed: true), Is.EqualTo(Lookups(city, indexed: false)));
        }

        [Test, Category(Benchmark.Category)]
        public void StreetImportOfACity()
        {
            // About 10 000 pieces: a district of Lisbon. Before the index each piece scanned every road built before it.
            OsmStreetNetwork city = null;
            Benchmark.Measure("street import, 70 x 70 blocks: OSM to pieces", 3000.0, 0, 3, () => city = City(70));
            Assert.That(city.Pieces.Count, Is.GreaterThan(9000));
            long sum = 0, scanned = 0;
            Benchmark.Measure("street import, 70 x 70 blocks: the editor's lookups through the index", 400.0, 1, 5, () => sum = Lookups(city, indexed: true));
            // The same lookups as the scan made them, for comparison (once: it is the slow way).
            Benchmark.Measure("street import, 70 x 70 blocks: the same lookups by plain scan", 20000.0, 0, 1, () => scanned = Lookups(city, indexed: false));
            Assert.That(sum, Is.EqualTo(scanned));
        }
    }
}
