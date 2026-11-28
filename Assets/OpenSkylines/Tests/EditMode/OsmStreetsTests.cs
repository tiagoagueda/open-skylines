using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Roads.Osm;

namespace OpenSkylines.Tests
{
    /// <summary>OpenStreetMap streets: tags to lanes, and ways to pieces the road editor builds (issue #149).</summary>
    public class OsmStreetsTests
    {
        static OsmStreetProfile Street(bool leftHand, params string[] tags)
        {
            var dictionary = new Dictionary<string, string>();
            for (int i = 0; i < tags.Length; i += 2) dictionary[tags[i]] = tags[i + 1];
            return OsmStreetTags.Read(dictionary, leftHand);
        }

        static OsmStreetProfile Street(params string[] tags) => Street(false, tags);

        // ---------------------------------------------------------------- tags

        [Test]
        public void AResidentialStreetHasALaneEachWayAndSidewalks()
        {
            OsmStreetProfile p = Street("highway", "residential");
            Assert.That(p.ToString(), Is.EqualTo("Local 50: S2 D3< D3> S2"));
        }

        [Test]
        public void LanesTakeTheirOwnWidthsAndADividerIsAMedian()
        {
            // Issue #566: width:lanes per direction, in the drivers' order; it wins over width=*.
            OsmStreetProfile p = Street("highway", "primary", "lanes", "4", "width", "20",
                "width:lanes:forward", "3.5|2.75", "width:lanes:backward", "3.25|3.0", "sidewalk", "no");
            var motor = p.Lanes.Where(l => l.Type == LaneType.Driving).ToList();
            Assert.That(motor.Count, Is.EqualTo(4));
            var forward = motor.Where(l => l.Direction == LaneDirection.Forward).Select(l => l.Width).ToList();
            var backward = motor.Where(l => l.Direction == LaneDirection.Backward).Select(l => l.Width).ToList();
            Assert.That(forward, Is.EquivalentTo(new[] { 3.5f, 2.75f }));
            Assert.That(backward, Is.EquivalentTo(new[] { 3.25f, 3.0f }));

            // A count that does not match is ignored; a silly width is kept to 5 m.
            OsmStreetProfile odd = Street("highway", "residential", "oneway", "yes", "lanes", "2", "width:lanes", "2.6|2.6|2.6");
            Assert.That(odd.Lanes.Where(l => l.Type == LaneType.Driving).All(l => Math.Abs(l.Width - 2.6f) > 0.01f), Is.True);
            OsmStreetProfile wide = Street("highway", "residential", "oneway", "yes", "lanes", "1", "width:lanes", "12");
            Assert.That(wide.Lanes.First(l => l.Type == LaneType.Driving).Width, Is.EqualTo(5f));

            // divider=barrier: a narrow median between the two directions; a painted line leaves none.
            OsmStreetProfile barrier = Street("highway", "trunk", "lanes", "4", "divider", "barrier");
            int m = barrier.Lanes.FindIndex(l => l.Type == LaneType.Median);
            Assert.That(m, Is.GreaterThan(0));
            Assert.That(barrier.Lanes[m - 1].Direction, Is.Not.EqualTo(barrier.Lanes[m + 1].Direction), "between the two directions");
            Assert.That(Street("highway", "trunk", "lanes", "4", "divider", "solid_line").Lanes.Any(l => l.Type == LaneType.Median), Is.False);
            Assert.That(Street("highway", "trunk", "oneway", "yes", "lanes", "2", "divider", "barrier").Lanes.Any(l => l.Type == LaneType.Median), Is.False, "one way: nothing to divide");
        }

        [Test]
        public void WaysThatAreNotStreetsAreLeftOut()
        {
            Assert.That(Street("highway", "steps"), Is.Null);
            Assert.That(Street("highway", "footway"), Is.Null, "paths only when asked for");
            Assert.That(Street("highway", "service", "service", "parking_aisle"), Is.Null);
            Assert.That(Street("highway", "pedestrian", "area", "yes"), Is.Null);
            Assert.That(Street("railway", "rail"), Is.Null);
            var tags = new Dictionary<string, string> { ["highway"] = "footway" };
            Assert.That(OsmStreetTags.Read(tags, false, new OsmStreetOptions { Paths = true }).Class, Is.EqualTo(RoadClass.Footway));
        }

        [Test]
        public void MotorwaysAreOneWayWithShoulders()
        {
            OsmStreetProfile p = Street("highway", "motorway");
            Assert.That(p.ToString(), Is.EqualTo("Motorway 120: H1 D3.75> D3.75> H3"));
            Assert.That(Street(true, "highway", "motorway").ToString(), Is.EqualTo("Motorway 120: H3 D3.75> D3.75> H1"),
                "the hard shoulder is on the kerb side, the left in left-hand traffic");
        }

        [Test]
        public void OneWayAgainstTheWayRunsBackward()
        {
            OsmStreetProfile p = Street("highway", "residential", "oneway", "-1", "sidewalk", "no");
            Assert.That(p.Count(LaneType.Driving, LaneDirection.Backward), Is.EqualTo(1));
            Assert.That(p.Count(LaneType.Driving, LaneDirection.Forward), Is.Zero);
        }

        [Test]
        public void LanesSplitBetweenDirections()
        {
            OsmStreetProfile p = Street("highway", "primary", "lanes", "3", "sidewalk", "no");
            Assert.That(p.Count(LaneType.Driving, LaneDirection.Forward), Is.EqualTo(2));
            Assert.That(p.Count(LaneType.Driving, LaneDirection.Backward), Is.EqualTo(1));

            p = Street("highway", "primary", "lanes", "5", "lanes:backward", "3", "sidewalk", "no");
            Assert.That(p.Count(LaneType.Driving, LaneDirection.Forward), Is.EqualTo(2));
            Assert.That(p.Count(LaneType.Driving, LaneDirection.Backward), Is.EqualTo(3));

            p = Street("highway", "secondary", "lanes", "3", "lanes:both_ways", "1", "sidewalk", "no");
            Assert.That(p.ToString(), Is.EqualTo("Arterial 50: D3.25< T3 D3.25>"));
        }

        [Test]
        public void TurnLanesFollowTheDriversOrder()
        {
            OsmStreetProfile p = Street("highway", "primary", "oneway", "yes", "lanes", "3", "turn:lanes", "left|through|through;right", "sidewalk", "no");
            Assert.That(p.Lanes.Select(l => l.Turns), Is.EqualTo(new[] { TurnMask.Left, TurnMask.Straight, TurnMask.Straight | TurnMask.Right }));

            // Backward lanes are listed by their drivers, who look the other way: the left-turn lane ends up beside the middle.
            p = Street("highway", "primary", "lanes:forward", "1", "lanes:backward", "2", "turn:lanes:backward", "left|through", "sidewalk", "no");
            Assert.That(p.Lanes.Select(l => l.Turns), Is.EqualTo(new[] { TurnMask.Straight, TurnMask.Left, TurnMask.None }));

            // A count that does not match is ignored rather than guessed.
            p = Street("highway", "primary", "oneway", "yes", "lanes", "2", "turn:lanes", "left|through|right", "sidewalk", "no");
            Assert.That(p.Lanes.All(l => l.Turns == TurnMask.None), Is.True);
        }

        [Test]
        public void LeftHandTrafficPutsForwardLanesOnTheLeft()
        {
            OsmStreetProfile p = Street(true, "highway", "residential", "turn:lanes:forward", "left;through");
            Assert.That(p.ToString(), Is.EqualTo("Local 50: S2 D3>{3} D3< S2"));
        }

        [Test]
        public void BikeLanesParkingAndSidewalksFromTheCarriagewayOut()
        {
            OsmStreetProfile p = Street("highway", "tertiary", "cycleway", "lane", "parking:both", "lane", "sidewalk", "both");
            Assert.That(p.ToString(), Is.EqualTo("Collector 50: S2 P2.2< B1.5< D3.25< D3.25> B1.5> P2.2> S2"));

            // A track sits behind parking and a kerb.
            p = Street("highway", "tertiary", "cycleway:right", "track", "parking:lane:right", "parallel", "sidewalk", "right");
            Assert.That(p.ToString(), Is.EqualTo("Collector 50: D3.25< D3.25> P2.2> |0.5 B2> S2"));

            // Against a one-way street.
            p = Street("highway", "residential", "oneway", "yes", "cycleway", "opposite_lane", "sidewalk", "no");
            Assert.That(p.ToString(), Is.EqualTo("Local 50: B1.5< D3>"));
        }

        [Test]
        public void BusLanesTakeTheKerbLane()
        {
            OsmStreetProfile p = Street("highway", "primary", "oneway", "yes", "lanes", "2", "busway:right", "lane", "sidewalk", "no");
            Assert.That(p.ToString(), Is.EqualTo("Arterial 50: D3.25> U3.25>"));

            // One lane each way: the bus lanes are added beside them.
            p = Street("highway", "secondary", "busway", "lane", "sidewalk", "no");
            Assert.That(p.ToString(), Is.EqualTo("Arterial 50: U3.25< D3.25< D3.25> U3.25>"));

            // One-way against the way: its kerb is on the way's left.
            p = Street("highway", "primary", "oneway", "-1", "lanes", "2", "busway", "lane", "sidewalk", "no");
            Assert.That(p.ToString(), Is.EqualTo("Arterial 50: U3.25< D3.25<"));

            p = Street("highway", "secondary", "oneway", "yes", "lanes", "2", "bus:lanes", "|designated", "sidewalk", "no");
            Assert.That(p.Lanes[1].Type, Is.EqualTo(LaneType.Bus));
        }

        [Test]
        public void SpeedLimitsFromNumbersAndZones()
        {
            Assert.That(Street("highway", "residential", "maxspeed", "30").SpeedLimit * 3.6f, Is.EqualTo(30f).Within(0.01f));
            Assert.That(Street("highway", "residential", "maxspeed", "20 mph").SpeedLimit * 3.6f, Is.EqualTo(32.19f).Within(0.05f));
            Assert.That(Street("highway", "primary", "maxspeed", "PT:rural").SpeedLimit * 3.6f, Is.EqualTo(90f).Within(0.01f));
            Assert.That(Street("highway", "residential", "maxspeed", "DE:zone30").SpeedLimit * 3.6f, Is.EqualTo(30f).Within(0.01f));
            Assert.That(Street("highway", "residential", "maxspeed:type", "PT:urban").SpeedLimit * 3.6f, Is.EqualTo(50f).Within(0.01f));
            Assert.That(Street("highway", "living_street").SpeedLimit * 3.6f, Is.EqualTo(20f).Within(0.01f));
        }

        [Test]
        public void WidthAndSurfaceShapeTheLanes()
        {
            OsmStreetProfile p = Street("highway", "residential", "width", "8", "surface", "sett", "sidewalk", "no");
            Assert.That(p.Lanes.Select(l => l.Width), Is.EqualTo(new[] { 4f, 4f }));
            Assert.That(p.Lanes.All(l => l.Surface == Surface.Setts), Is.True);

            // Never under a lane's least width.
            p = Street("highway", "residential", "width", "3", "sidewalk", "no");
            Assert.That(p.Lanes.All(l => l.Width >= LaneType.Driving.MinWidth()), Is.True);
            Assert.That(Street("highway", "track").Lanes.All(l => l.Surface == Surface.Gravel), Is.True);
        }

        [Test]
        public void BridgesAndTunnelsHaveLevels()
        {
            Assert.That(Street("highway", "primary", "bridge", "yes").Level, Is.EqualTo(1));
            Assert.That(Street("highway", "primary", "bridge", "viaduct", "layer", "2").Level, Is.EqualTo(2));
            Assert.That(Street("highway", "primary", "tunnel", "yes").Level, Is.EqualTo(-1));
            Assert.That(Street("highway", "primary", "tunnel", "building_passage").Level, Is.Zero);
            Assert.That(Street("highway", "primary", "bridge", "no").Level, Is.Zero);
        }

        [Test]
        public void EveryLaneIsWideEnoughAndDirected()
        {
            string[][] cases =
            {
                new[] { "highway", "service" },
                new[] { "highway", "track" },
                new[] { "highway", "residential", "lanes", "1" },
                new[] { "highway", "trunk_link" },
                new[] { "highway", "busway" },
                new[] { "highway", "pedestrian", "width", "1" },
                new[] { "highway", "primary", "sidewalk:both:width", "0.5", "cycleway:both", "lane", "cycleway:both:width", "0.4" },
            };
            foreach (string[] tags in cases)
            {
                OsmStreetProfile p = Street(tags);
                Assert.That(p.Lanes.Count, Is.GreaterThan(0), string.Join(" ", tags));
                foreach (OsmLane lane in p.Lanes)
                {
                    Assert.That(lane.Width, Is.GreaterThanOrEqualTo(lane.Type.MinWidth() - 1e-4f), string.Join(" ", tags));
                    if (lane.Type.IsForMovingVehicles() || lane.Type == LaneType.Parking)
                        Assert.That(lane.Direction, Is.Not.EqualTo(LaneDirection.Both), string.Join(" ", tags));
                }
            }
        }

        // ---------------------------------------------------------------- the network

        static readonly Vector2 Min = new Vector2(-1000f, -1000f), Max = new Vector2(1000f, 1000f);

        static OsmStreetNetwork Network(Dictionary<long, Vector2> positions, params (long id, OsmStreetProfile profile, long[] nodes)[] ways) =>
            OsmStreetNetwork.FromWays(ways, positions, Min, Max);

        [Test]
        public void WaysAreSplitWhereTheyShareANode()
        {
            var positions = new Dictionary<long, Vector2>
            {
                [1] = new Vector2(-100, 0), [2] = new Vector2(0, 0), [3] = new Vector2(100, 0),
                [4] = new Vector2(0, -100), [5] = new Vector2(0, 100),
            };
            OsmStreetNetwork n = Network(positions,
                (10, Street("highway", "residential"), new long[] { 1, 2, 3 }),
                (11, Street("highway", "primary"), new long[] { 4, 2, 5 }));
            Assert.That(n.Pieces.Count, Is.EqualTo(4));
            Assert.That(n.Pieces.Count(p => p.A == Vector2.Zero || p.D == Vector2.Zero), Is.EqualTo(4), "all four meet at the junction");
            Assert.That(n.Pieces[0].Profile.Class, Is.EqualTo(RoadClass.Arterial), "main roads are built first");
            Assert.That(n.Ways, Is.EqualTo(2));
        }

        [Test]
        public void JunctionsCloserThanASegmentAreMerged()
        {
            var positions = new Dictionary<long, Vector2>
            {
                [1] = new Vector2(-100, 0), [2] = new Vector2(0, 0), [3] = new Vector2(4, 0), [4] = new Vector2(100, 0),
                [5] = new Vector2(0, 100), [6] = new Vector2(4, -100),
            };
            OsmStreetNetwork n = Network(positions,
                (10, Street("highway", "residential"), new long[] { 1, 2, 3, 4 }),
                (11, Street("highway", "residential"), new long[] { 5, 2 }),
                (12, Street("highway", "residential"), new long[] { 3, 6 }));
            Assert.That(n.MergedJunctions, Is.EqualTo(1));
            Assert.That(n.Pieces.All(p => p.ChordLength >= OsmStreetNetwork.MinPiece), Is.True);
            var junction = new Vector2(2, 0);
            Assert.That(n.Pieces.Count(p => p.A == junction || p.D == junction), Is.EqualTo(4), "a crossroads where the two T junctions were");
        }

        [Test]
        public void StreetsAreCutAtTheEdgeOfTheMap()
        {
            var positions = new Dictionary<long, Vector2> { [1] = new Vector2(0, 0), [2] = new Vector2(3000, 0) };
            OsmStreetNetwork n = Network(positions, (10, Street("highway", "residential"), new long[] { 1, 2 }));
            Assert.That(n.Pieces.Count, Is.EqualTo(1));
            Assert.That(n.Pieces[0].D.X, Is.EqualTo(999f).Within(0.01f), "a metre inside the map");

            positions = new Dictionary<long, Vector2> { [1] = new Vector2(-3000, 50), [2] = new Vector2(3000, 50) };
            n = Network(positions, (10, Street("highway", "residential"), new long[] { 1, 2 }));
            Assert.That(n.Pieces.Count, Is.EqualTo(1), "crossing the map without a node inside it");
            Assert.That(n.Pieces[0].ChordLength, Is.EqualTo(1998f).Within(0.1f).Or.LessThan(1998f));
        }

        [Test]
        public void GentleCurvesBecomeFewSmoothPieces()
        {
            var positions = new Dictionary<long, Vector2>();
            var nodes = new List<long>();
            for (int i = 0; i <= 30; i++)
            {
                double a = i / 30.0 * Math.PI / 3; // 60 degrees of a 300 m radius
                positions[i + 1] = new Vector2((float)(300 * Math.Sin(a)), (float)(300 - 300 * Math.Cos(a)));
                nodes.Add(i + 1);
            }

            OsmStreetNetwork n = Network(positions, (10, Street("highway", "residential"), nodes.ToArray()));
            Assert.That(n.Pieces.Count, Is.LessThanOrEqualTo(3));
            foreach (OsmStreetPiece p in n.Pieces)
            {
                for (int k = 0; k <= 10; k++)
                {
                    Vector2 q = OsmStreetNetwork.Bezier(p.A, p.B, p.C, p.D, k / 10f);
                    float r = Vector2.Distance(q, new Vector2(0, 300));
                    Assert.That(r, Is.EqualTo(300f).Within(OsmStreetNetwork.Tolerance + 0.2f));
                }
            }

            for (int i = 1; i < n.Pieces.Count; i++)
            {
                Assert.That(n.Pieces[i].A, Is.EqualTo(n.Pieces[i - 1].D), "pieces follow on");
                Vector2 before = Vector2.Normalize(n.Pieces[i - 1].D - n.Pieces[i - 1].C), after = Vector2.Normalize(n.Pieces[i].B - n.Pieces[i].A);
                Assert.That(Vector2.Dot(before, after), Is.GreaterThan(0.999f), "and run on smoothly");
            }
        }

        [Test]
        public void ABridgeOverAStreetIsLiftedAndBuiltFirst()
        {
            var positions = new Dictionary<long, Vector2>
            {
                [1] = new Vector2(-200, 0), [2] = new Vector2(-60, 0), [3] = new Vector2(60, 0), [4] = new Vector2(200, 0),
                [5] = new Vector2(0, -100), [6] = new Vector2(0, 100),
            };
            OsmStreetNetwork n = Network(positions,
                (10, Street("highway", "primary"), new long[] { 1, 2 }),
                (11, Street("highway", "primary", "bridge", "yes", "layer", "1"), new long[] { 2, 3 }),
                (12, Street("highway", "primary"), new long[] { 3, 4 }),
                (13, Street("highway", "residential"), new long[] { 5, 6 }));
            OsmStreetPiece bridge = n.Pieces[0];
            Assert.That(bridge.WayId, Is.EqualTo(11));
            Assert.That(bridge.Lifted && bridge.Bridge, Is.True);
            Assert.That(bridge.StartLevel, Is.EqualTo(1));
            Assert.That(bridge.EndLevel, Is.EqualTo(1));
            OsmStreetPiece ramp = n.Pieces.First(p => p.WayId == 10);
            Assert.That(ramp.EndLevel, Is.EqualTo(1), "the approach climbs to the bridge");
            Assert.That(ramp.StartLevel, Is.Zero);
            Assert.That(n.Pieces.First(p => p.WayId == 13).StartLevel, Is.Zero, "the street below stays on the ground");

            // Over nothing (a river), a bridge is left to the road editor.
            positions.Remove(5);
            positions.Remove(6);
            n = Network(positions, (11, Street("highway", "primary", "bridge", "yes"), new long[] { 2, 3 }));
            Assert.That(n.Pieces[0].Lifted, Is.False);
            Assert.That(n.Pieces[0].Bridge, Is.True);
        }

        [Test]
        public void ATunnelUnderAStreetIsSunk()
        {
            var positions = new Dictionary<long, Vector2>
            {
                [1] = new Vector2(-100, 0), [2] = new Vector2(100, 0), [3] = new Vector2(0, -100), [4] = new Vector2(0, 100),
            };
            OsmStreetNetwork n = Network(positions,
                (10, Street("highway", "trunk", "tunnel", "yes", "layer", "-1"), new long[] { 1, 2 }),
                (11, Street("highway", "residential"), new long[] { 3, 4 }));
            OsmStreetPiece tunnel = n.Pieces.First(p => p.WayId == 10);
            Assert.That(tunnel.Lifted && tunnel.Tunnel, Is.True);
            Assert.That(tunnel.StartLevel, Is.EqualTo(-1));
        }

        // ---------------------------------------------------------------- files

        const string OutGeom = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<osm version=""0.6"" generator=""Overpass API"">
  <way id=""100"">
    <bounds minlat=""38.7"" minlon=""-9.15"" maxlat=""38.7"" maxlon=""-9.14""/>
    <nd ref=""1"" lat=""38.7000"" lon=""-9.1500""/>
    <nd ref=""2"" lat=""38.7000"" lon=""-9.1450""/>
    <nd ref=""3"" lat=""38.7000"" lon=""-9.1400""/>
    <tag k=""highway"" v=""secondary""/>
    <tag k=""name"" v=""Avenida""/>
  </way>
  <way id=""101"">
    <nd ref=""2"" lat=""38.7000"" lon=""-9.1450""/>
    <nd ref=""4"" lat=""38.7030"" lon=""-9.1450""/>
    <tag k=""highway"" v=""residential""/>
  </way>
  <way id=""102"">
    <nd ref=""5"" lat=""38.7010"" lon=""-9.1460""/>
    <nd ref=""6"" lat=""38.7020"" lon=""-9.1460""/>
    <tag k=""highway"" v=""footway""/>
  </way>
</osm>";

        static Stream Text(string s) => new MemoryStream(Encoding.UTF8.GetBytes(s));

        [Test]
        public void ReadsOverpassOutput()
        {
            OsmStreetNetwork n = OsmStreetNetwork.Read(Text(OutGeom), 38.7, -9.145, new Vector2(-5000, -5000), new Vector2(5000, 5000), false);
            Assert.That(n.Ways, Is.EqualTo(2));
            Assert.That(n.SkippedWays, Is.EqualTo(1), "the footway");
            Assert.That(n.Pieces.Count, Is.EqualTo(3));
            Assert.That(n.Pieces.Count(p => p.A.Length() < 0.01f || p.D.Length() < 0.01f), Is.EqualTo(3), "node 2 is the map's centre and the junction");
            OsmStreetPiece north = n.Pieces.First(p => p.WayId == 101);
            Assert.That(Math.Max(north.A.Y, north.D.Y), Is.EqualTo(0.003f * OsmStreetNetwork.MetresPerDegree).Within(0.5f));
            Assert.That(n.Pieces.First(p => p.WayId == 100).Profile.Name, Is.EqualTo("Avenida"));
        }

        [Test]
        public void ReadsAPlainExtractWithItsNodes()
        {
            const string extract = @"<osm version=""0.6"">
  <node id=""1"" lat=""0.0"" lon=""0.0""/>
  <node id=""2"" lat=""0.0"" lon=""0.001""/>
  <way id=""7""><nd ref=""1""/><nd ref=""2""/><tag k=""highway"" v=""tertiary""/></way>
</osm>";
            OsmStreetNetwork n = OsmStreetNetwork.Read(Text(extract), 0, 0, new Vector2(-5000, -5000), new Vector2(5000, 5000), false);
            Assert.That(n.Pieces.Count, Is.EqualTo(1));
            Assert.That(n.Pieces[0].ChordLength, Is.EqualTo(111.32f).Within(0.1f));
        }

        [Test]
        public void MergedDownloadsKeepEachWayOnce()
        {
            string folder = Path.Combine(Path.GetTempPath(), "os-osm-streets-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string a = Path.Combine(folder, "a.osm"), b = Path.Combine(folder, "b.osm"), merged = Path.Combine(folder, OsmStreetNetwork.FileName);
                File.WriteAllText(a, OutGeom);
                File.WriteAllText(b, OutGeom);
                Assert.That(OsmStreetNetwork.Merge(new[] { a, b }, merged), Is.EqualTo(3));
                OsmStreetNetwork n = OsmStreetNetwork.Load(merged, 38.7, -9.145, new Vector2(-5000, -5000), new Vector2(5000, 5000), false);
                Assert.That(n.Pieces.Count, Is.EqualTo(3));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Test]
        public void TilesCoverTheArea()
        {
            var tiles = OsmStreetNetwork.Tiles(-9.23, 38.69, -9.09, 38.79);
            Assert.That(tiles.Count, Is.EqualTo(4 * 3));
            Assert.That(tiles.Min(t => t.west), Is.LessThanOrEqualTo(-9.23));
            Assert.That(tiles.Max(t => t.north), Is.GreaterThanOrEqualTo(38.79));
            Assert.That(OsmStreetNetwork.TileFileName(-9.25, 38.65), Is.EqualTo("streets_-9.250_38.650_0.05.osm"));
            StringAssert.Contains("highway", OsmStreetNetwork.OverpassQuery(-9.2, 38.7, -9.1, 38.8));
        }

        // ---------------------------------------------------------------- railways (issue #206)

        static OsmStreetProfile Railway(params string[] tags)
        {
            var dictionary = new Dictionary<string, string>();
            for (int i = 0; i < tags.Length; i += 2) dictionary[tags[i]] = tags[i + 1];
            return OsmStreetNetwork.RailProfile(dictionary, new OsmStreetOptions { RailRules = RailRules.Default() });
        }

        [Test]
        public void RailwayWaysCarryTheirFormation()
        {
            OsmStreetProfile line = Railway("railway", "rail", "electrified", "contact_line", "gauge", "1435", "bridge", "yes", "name", "Linha");
            Assert.That(line.Rail, Is.Not.Null);
            Assert.That(line.Rail.Kind, Is.EqualTo(RailKind.Heavy));
            Assert.That(line.Rail.Electrification, Is.EqualTo(Electrification.Overhead));
            Assert.That(line.Rail.GaugeMm, Is.EqualTo(1435));
            Assert.That(line.Level, Is.EqualTo(1), "a railway bridge has a level, like a street's");
            Assert.That(line.Name, Is.EqualTo("Linha"));
            Assert.That(Railway("railway", "subway", "tunnel", "yes").Level, Is.EqualTo(-1));

            Assert.That(Railway("railway", "rail", "service", "crossover"), Is.Null, "the tracks of a line are one formation");
            Assert.That(Railway("railway", "rail", "service", "yard"), Is.Null);
            Assert.That(Railway("railway", "tram"), Is.Null, "trams are street track");
            Assert.That(Railway("railway", "abandoned"), Is.Null);
            var tags = new Dictionary<string, string> { ["railway"] = "rail" };
            Assert.That(OsmStreetNetwork.RailProfile(tags, new OsmStreetOptions { Railways = false }), Is.Null);
            Assert.That(OsmStreetTags.Read(tags), Is.Null, "a railway is not a street");
        }

        [Test]
        public void TwoTracksSideBySideAreLaidAsADoubleTrackLine()
        {
            // OSM draws each track as a way, 4.5 m apart; one is split in two.
            var positions = new Dictionary<long, Vector2>
            {
                [1] = new Vector2(-400, 2.25f), [2] = new Vector2(0, 2.25f), [3] = new Vector2(400, 2.25f),
                [4] = new Vector2(-400, -2.25f), [5] = new Vector2(50, -2.25f), [6] = new Vector2(400, -2.25f),
            };
            OsmStreetProfile track = Railway("railway", "rail", "electrified", "contact_line");
            OsmStreetNetwork n = Network(positions,
                (20, track, new long[] { 1, 2, 3 }),
                (21, track, new long[] { 4, 5 }),
                (22, track, new long[] { 5, 6 }));
            Assert.That(n.RailWays, Is.EqualTo(3));
            Assert.That(n.MergedTracks, Is.EqualTo(2));
            Assert.That(n.Pieces.Count, Is.GreaterThan(0));
            Assert.That(n.Pieces.All(p => p.WayId == 20), Is.True, "the other track is part of the first way's line");
            Assert.That(n.Pieces.All(p => p.Profile.Rail.TrackCount == 2), Is.True);
            Assert.That(n.Pieces.All(p => Math.Abs(p.A.Y) < 0.01f && Math.Abs(p.D.Y) < 0.01f), Is.True, "laid down the middle of the two");
            Assert.That(n.Pieces[0].Profile.Rail.Electrification, Is.EqualTo(Electrification.Overhead), "keeps its power");
        }

        [Test]
        public void ALoopBesideTheLineIsFoldedIntoIt()
        {
            var positions = new Dictionary<long, Vector2>
            {
                [1] = new Vector2(-500, 0), [2] = new Vector2(-100, 0), [3] = new Vector2(100, 0), [4] = new Vector2(500, 0),
                [5] = new Vector2(-80, 4.5f), [6] = new Vector2(80, 4.5f),
                [7] = new Vector2(0, 300),
            };
            OsmStreetProfile track = Railway("railway", "rail");
            OsmStreetNetwork n = Network(positions,
                (30, track, new long[] { 1, 2, 3, 4 }),
                (31, track, new long[] { 2, 5, 6, 3 }),     // a passing loop
                (32, Street("highway", "residential"), new long[] { 6, 7 }));   // a road to the loop's far end
            Assert.That(n.MergedTracks, Is.EqualTo(1));
            Assert.That(n.Pieces.Where(p => p.Profile.Rail != null).All(p => p.WayId == 30 && p.Profile.Rail.TrackCount == 1), Is.True,
                "a loop along a small part of the line does not double it");
            OsmStreetPiece road = n.Pieces.First(p => p.WayId == 32);
            Vector2 end = road.A.Y < road.D.Y ? road.A : road.D;
            Assert.That(Math.Abs(end.Y), Is.LessThan(0.01f), "the road still meets the railway, now at the line");
            Assert.That(n.Pieces.Count(p => p.Profile.Rail != null && (p.A == end || p.D == end)), Is.EqualTo(2), "a level crossing joins them");
        }

        [Test]
        public void ARailwayBridgeOverAStreetIsLifted()
        {
            var positions = new Dictionary<long, Vector2>
            {
                [1] = new Vector2(-300, 0), [2] = new Vector2(-60, 0), [3] = new Vector2(60, 0), [4] = new Vector2(300, 0),
                [5] = new Vector2(0, -100), [6] = new Vector2(0, 100),
            };
            OsmStreetNetwork n = Network(positions,
                (40, Railway("railway", "rail"), new long[] { 1, 2 }),
                (41, Railway("railway", "rail", "bridge", "yes", "layer", "1"), new long[] { 2, 3 }),
                (42, Railway("railway", "rail"), new long[] { 3, 4 }),
                (43, Street("highway", "secondary"), new long[] { 5, 6 }));
            OsmStreetPiece bridge = n.Pieces[0];
            Assert.That(bridge.WayId, Is.EqualTo(41));
            Assert.That(bridge.Lifted && bridge.Bridge, Is.True);
            Assert.That(n.MergedTracks, Is.Zero, "one line split into ways end to end is not side by side");
            int street = n.Pieces.FindIndex(p => p.WayId == 43);
            int rail = n.Pieces.FindIndex(p => p.WayId == 40);
            Assert.That(rail, Is.LessThan(street), "railways are laid before the streets that cross them");
        }

        [Test]
        public void ReadsRailwaysWithTheStreets()
        {
            const string osm = @"<osm version=""0.6"">
  <node id=""1"" lat=""0.0"" lon=""-0.002""/>
  <node id=""2"" lat=""0.0"" lon=""0.0""/>
  <node id=""3"" lat=""0.0"" lon=""0.002""/>
  <node id=""4"" lat=""-0.002"" lon=""0.0""/>
  <node id=""5"" lat=""0.002"" lon=""0.0""/>
  <way id=""1""><nd ref=""1""/><nd ref=""2""/><nd ref=""3""/><tag k=""highway"" v=""tertiary""/></way>
  <way id=""2""><nd ref=""4""/><nd ref=""2""/><nd ref=""5""/><tag k=""railway"" v=""rail""/><tag k=""gauge"" v=""1668""/>
    <tag k=""electrified"" v=""contact_line""/><tag k=""voltage"" v=""25000""/><tag k=""frequency"" v=""50""/><tag k=""tracks"" v=""2""/></way>
  <way id=""3""><nd ref=""1""/><nd ref=""4""/><tag k=""railway"" v=""tram""/></way>
</osm>";
            var bounds = (min: new Vector2(-5000, -5000), max: new Vector2(5000, 5000));
            OsmStreetNetwork n = OsmStreetNetwork.Read(Text(osm), 0, 0, bounds.min, bounds.max, false,
                new OsmStreetOptions { RailRules = RailRules.Default() });
            Assert.That(n.Ways, Is.EqualTo(2));
            Assert.That(n.SkippedWays, Is.EqualTo(1), "the tram line on its own");
            OsmStreetPiece[] rails = n.Pieces.Where(p => p.Profile.Rail != null).ToArray();
            Assert.That(rails.Length, Is.EqualTo(2), "split at the level crossing");
            Assert.That(rails[0].Profile.Rail.GaugeMm, Is.EqualTo(1668));
            Assert.That(rails[0].Profile.Rail.TrackCount, Is.EqualTo(2));
            Assert.That(rails[0].Profile.Rail.Power, Is.EqualTo(PowerSystem.Ac25kV50Hz));
            Assert.That(n.Pieces.Count(p => p.A.Length() < 0.01f || p.D.Length() < 0.01f), Is.EqualTo(4), "street and railway meet at node 2");

            n = OsmStreetNetwork.Read(Text(osm), 0, 0, bounds.min, bounds.max, false, new OsmStreetOptions { Railways = false });
            Assert.That(n.Pieces.All(p => p.Profile.Rail == null), Is.True);
            StringAssert.Contains("railway", OsmStreetNetwork.RailOverpassQuery(-9.2, 38.7, -9.1, 38.8));
            Assert.That(OsmStreetNetwork.RailTileFileName(-9.25, 38.65), Is.EqualTo("railways_-9.250_38.650_0.05.osm"));
        }
    }
}
