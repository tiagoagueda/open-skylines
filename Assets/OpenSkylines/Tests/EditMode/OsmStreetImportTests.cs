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
            return OsmStreetTags.Read(dictionary);
        }

        int Count<T>()
        {
            using var query = Em.CreateEntityQuery(typeof(T));
            return query.CalculateEntityCount();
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
