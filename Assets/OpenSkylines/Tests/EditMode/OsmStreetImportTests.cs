using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Roads.Osm;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;
using NVector2 = System.Numerics.Vector2;

namespace OpenSkylines.Tests
{
    /// <summary>Imported OpenStreetMap streets built through the road editor (issue #149). The tags and the graph are tested in OsmStreetsTests.</summary>
    public class OsmStreetImportTests
    {
        World m_World;
        EntityManager Em => m_World.EntityManager;

        [SetUp]
        public void SetUp() => m_World = new World("OSM Street Test World");

        [TearDown]
        public void TearDown() => m_World.Dispose();

        static OsmStreetProfile Street(params string[] tags)
        {
            var dictionary = new Dictionary<string, string>();
            for (int i = 0; i < tags.Length; i += 2) dictionary[tags[i]] = tags[i + 1];
            // Railway tags make a railway's profile, as the file reader does (OsmStreetTags reads only streets).
            return OsmStreetTags.Read(dictionary) ?? OsmStreetNetwork.RailProfile(dictionary);
        }

        int Count<T>()
        {
            using var query = Em.CreateEntityQuery(typeof(T));
            return query.CalculateEntityCount();
        }

        [Test]
        public void AMapsLinkFromAMetroToTheMainLineImportsWhicheverComesFirst()
        {
            // A metro depot's connection onto the main line at node 2 (#433): the track tool refuses
            // such a junction, an import keeps it as mapped, metro first or main line first.
            foreach (bool metroFirst in new[] { true, false })
            {
                TearDown();
                SetUp();
                var positions = new Dictionary<long, NVector2>
                {
                    [1] = new NVector2(-300, 0), [2] = new NVector2(0, 0), [3] = new NVector2(300, 0), [4] = new NVector2(300, 200),
                };
                var main = (10L, Street("railway", "rail"), new long[] { 1, 2, 3 });
                var link = (11L, Street("railway", "subway"), new long[] { 2, 4 });
                OsmStreetNetwork network = OsmStreetNetwork.FromWays(metroFirst ? new[] { link, main } : new[] { main, link },
                    positions, new NVector2(-1000, -1000), new NVector2(1000, 1000));

                var command = new ImportStreetsCommand(network);
                command.Apply(Em, 0);
                Assert.That(command.Refused, Is.Zero, metroFirst ? "metro first" : "main line first");
                Assert.That(command.SystemLinks, Is.GreaterThan(0), "counted for the summary");
                Entity junction = RoadNetworkEditor.FindNode(Em, float3.zero, 0.5f);
                Assert.That(Em.GetBuffer<NodeSegment>(junction).Length, Is.EqualTo(3));
            }

            // Outside an import the rule stands.
            CrossSection metro = RoadPresets.Get(Core.Rail.RailPresets.DefaultId(Core.Rail.RailKind.Metro, 2, Core.Rail.Electrification.ThirdRail, Core.Rail.RailRules.Current));
            RoadPlan plan = RoadNetworkEditor.Plan(Em, Bezier3.Line(new float3(-300, 0, 0), new float3(-300, 0, -300)), metro,
                RoadVerticalMode.FollowTerrain, Core.Terrain.TerraformContext.ScenarioEditor);
            Assert.That(plan.Issue, Is.EqualTo(RoadPlan.Problem.SystemsApart));
        }

        [Test]
        public void StreetsMeetAtTheirSharedNodesWithTheirOwnLanes()
        {
            var positions = new Dictionary<long, NVector2>
            {
                [1] = new NVector2(-150, 0), [2] = new NVector2(0, 0), [3] = new NVector2(150, 0),
                [4] = new NVector2(0, -150), [5] = new NVector2(0, 150),
            };
            OsmStreetNetwork network = OsmStreetNetwork.FromWays(new[]
            {
                (10L, Street("highway", "primary", "oneway", "yes", "lanes", "2", "turn:lanes", "left|through"), new long[] { 1, 2, 3 }),
                (11L, Street("highway", "residential"), new long[] { 4, 2, 5 }),
            }, positions, new NVector2(-1000, -1000), new NVector2(1000, 1000));

            var command = new ImportStreetsCommand(network);
            command.Apply(Em, 0);
            Assert.That(command.Refused, Is.Zero);
            Assert.That(command.Segments, Is.EqualTo(4));
            Assert.That(Count<RoadNode>(), Is.EqualTo(5));

            Entity junction = RoadNetworkEditor.FindNode(Em, float3.zero, 0.5f);
            Assert.That(Em.GetBuffer<NodeSegment>(junction).Length, Is.EqualTo(4));

            Entity avenue = RoadNetworkEditor.FindSegment(Em, new float3(-75, 0, 0), 1f, out _);
            CrossSection section = SegmentCrossSection.Read(Em, avenue);
            Assert.That(section.Id, Is.EqualTo(OsmStreetSections.Id));
            Assert.That(section.IsOneWay, Is.True);
            Assert.That(section.Count(LaneType.Driving, LaneDirection.Forward) + section.Count(LaneType.Driving, LaneDirection.Backward), Is.EqualTo(2));
            Assert.That(section.Lanes.Exists(l => l.Turns == TurnMask.Left), Is.True, "turn lanes are kept");

            Entity street = RoadNetworkEditor.FindSegment(Em, new float3(0, 0, 75), 1f, out _);
            Assert.That(SegmentCrossSection.Read(Em, street).Has(LaneType.Sidewalk), Is.True);
        }

        /// <summary>
        /// A grid of streets <paramref name="side"/> corners a side, 120 m apart, a
        /// dual carriageway along one row, and avenues across that meet no corner
        /// (the editor's crossing search joins them).
        /// </summary>
        static OsmStreetNetwork Town(int side)
        {
            const float spacing = 120f;
            float half = side * spacing * 0.5f;
            var positions = new Dictionary<long, NVector2>();
            var ways = new List<(long, OsmStreetProfile, long[])>();
            long Node(int x, int z) => 1 + x * side + z;
            for (int x = 0; x < side; x++)
                for (int z = 0; z < side; z++)
                    positions[Node(x, z)] = new NVector2(x * spacing - half, z * spacing - half);

            OsmStreetProfile residential = Street("highway", "residential");
            for (int r = 0; r < side; r++)
            {
                var row = new long[side];
                var column = new long[side];
                for (int c = 0; c < side; c++)
                {
                    row[c] = Node(c, r);
                    column[c] = Node(r, c);
                }

                ways.Add((100_000 + r, residential, row));
                ways.Add((200_000 + r, residential, column));
            }

            long next = 1_000_000;
            for (int k = 0; k < 2; k++)
            {
                var line = new long[12];
                for (int s = 0; s < line.Length; s++)
                {
                    positions[next] = new NVector2(-half + 40f + s * (side - 1) * spacing / 12f, (k * 4 + 1.5f) * spacing - half + s * 5f);
                    line[s] = next++;
                }

                ways.Add((300_000 + k, Street("highway", "primary", "lanes", "4"), line));
            }

            // A dual carriageway 40 m north of the last row, its side streets meeting the far carriageway only.
            var east = new List<long>();
            var west = new List<long>();
            float north = (side - 1) * spacing - half + 40f;
            for (int c = 0; c < side; c++)
            {
                positions[next] = new NVector2(c * spacing - half, north - 7f);
                east.Add(next++);
            }

            for (int c = side - 1; c >= 0; c--)
            {
                positions[next] = new NVector2(c * spacing - half + 60f * (c < side - 1 ? 1 : 0), north + 7f);
                west.Add(next++);
            }

            ways.Add((400_000, Street("highway", "primary", "oneway", "yes", "lanes", "2"), east.ToArray()));
            ways.Add((400_001, Street("highway", "primary", "oneway", "yes", "lanes", "2"), west.ToArray()));
            positions[next] = new NVector2(-half + 60f, north + 200f);
            ways.Add((400_002, residential, new[] { next++, west[west.Count - 2] }));
            return OsmStreetNetwork.FromWays(ways, positions, new NVector2(-half - 600f), new NVector2(half + 600f));
        }

        static string Describe(EntityManager em)
        {
            var lines = new List<string>();
            using (var query = em.CreateEntityQuery(typeof(RoadSegment)))
            using (Unity.Collections.NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Unity.Collections.Allocator.Temp))
            {
                foreach (RoadSegment s in segments)
                {
                    lines.Add($"S {s.Curve.A.x:0.00} {s.Curve.A.z:0.00} {s.Curve.B.x:0.00} {s.Curve.B.z:0.00} {s.Curve.C.x:0.00} {s.Curve.C.z:0.00} {s.Curve.D.x:0.00} {s.Curve.D.z:0.00}" +
                              $" {em.GetComponentData<RoadNode>(s.Start).Position.x:0.00} {em.GetComponentData<RoadNode>(s.End).Position.z:0.00}");
                }
            }

            using (var query = em.CreateEntityQuery(typeof(RoadNode)))
            using (Unity.Collections.NativeArray<Entity> nodes = query.ToEntityArray(Unity.Collections.Allocator.Temp))
            {
                foreach (Entity n in nodes)
                {
                    float3 p = em.GetComponentData<RoadNode>(n).Position;
                    lines.Add($"N {p.x:0.00} {p.z:0.00} {em.GetBuffer<NodeSegment>(n).Length}");
                }
            }

            lines.Sort(System.StringComparer.Ordinal);
            return string.Join("\n", lines);
        }

        [Test]
        public void TheSpatialIndexBuildsWhatThePlainScanBuilds()
        {
            OsmStreetNetwork town = Town(10);
            var plainWorld = new World("OSM plain scan");
            try
            {
                ImportStreetsCommand.SpatialIndex = false;
                var plain = new ImportStreetsCommand(town);
                plain.Apply(plainWorld.EntityManager, 0);
                ImportStreetsCommand.SpatialIndex = true;
                var indexed = new ImportStreetsCommand(town);
                indexed.Apply(Em, 0);

                Assert.That(indexed.Built, Is.GreaterThan(150), "the town is built");
                Assert.That(indexed.Built, Is.EqualTo(plain.Built));
                Assert.That(indexed.Refused, Is.EqualTo(plain.Refused));
                Assert.That(indexed.Segments, Is.EqualTo(plain.Segments));
                Assert.That(Count<RoadSegment>(), Is.GreaterThan(indexed.Built), "the avenues were split where they cross streets");
                Assert.That(Describe(Em), Is.EqualTo(Describe(plainWorld.EntityManager)));

                // The index is only for the import: the editor's queries scan again afterwards.
                Assert.That(RoadNetworkEditor.FindNode(Em, new float3(-600f, 0f, -600f), 0.5f), Is.Not.EqualTo(Entity.Null));
            }
            finally
            {
                ImportStreetsCommand.SpatialIndex = true;
                plainWorld.Dispose();
            }
        }

        [Test, Category(Benchmark.Category)]
        public void StreetImportOfATown()
        {
            OsmStreetNetwork town = Town(24);
            int built = 0;
            Benchmark.Measure("street import through the road editor, 24 x 24 corners", 20000.0, 0, 1, () =>
            {
                using var world = new World("OSM import benchmark");
                var command = new ImportStreetsCommand(town);
                command.Apply(world.EntityManager, 0);
                built = command.Built;
            });
            Assert.That(built, Is.GreaterThan(1000));
        }

        [Test]
        public void ImportingTwiceAddsNothing()
        {
            var positions = new Dictionary<long, NVector2> { [1] = new NVector2(-100, 0), [2] = new NVector2(100, 0) };
            OsmStreetNetwork network = OsmStreetNetwork.FromWays(new[] { (10L, Street("highway", "residential"), new long[] { 1, 2 }) },
                positions, new NVector2(-1000, -1000), new NVector2(1000, 1000));
            new ImportStreetsCommand(network).Apply(Em, 0);
            new ImportStreetsCommand(network).Apply(Em, 1);
            Assert.That(Count<RoadSegment>(), Is.EqualTo(1));
        }
    }
}
