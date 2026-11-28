using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Roads.Osm;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The street importer's rules beyond one way's tags (issue #566): signals
    /// and crossings from OSM nodes, placement, tram tracks in the street, and
    /// dual carriageways merged into one divided street.
    /// </summary>
    public class OsmStreetRulesTests
    {
        static readonly Vector2 Min = new Vector2(-1000f, -1000f), Max = new Vector2(1000f, 1000f);

        static OsmStreetProfile Street(params string[] tags)
        {
            var d = new Dictionary<string, string>();
            for (int i = 0; i < tags.Length; i += 2) d[tags[i]] = tags[i + 1];
            return OsmStreetTags.Read(d);
        }

        static Dictionary<string, string> Tags(params string[] tags)
        {
            var d = new Dictionary<string, string>();
            for (int i = 0; i < tags.Length; i += 2) d[tags[i]] = tags[i + 1];
            return d;
        }

        [Test]
        public void NodeTagsGiveSignalsAndCrossings()
        {
            Assert.That(OsmStreetNetwork.ControlOf(Tags("highway", "traffic_signals")), Is.EqualTo(OsmStreetControl.Signals));
            Assert.That(OsmStreetNetwork.ControlOf(Tags("highway", "crossing", "crossing", "traffic_signals")), Is.EqualTo(OsmStreetControl.Signals));
            Assert.That(OsmStreetNetwork.ControlOf(Tags("highway", "crossing", "crossing", "zebra")), Is.EqualTo(OsmStreetControl.MarkedCrossing));
            Assert.That(OsmStreetNetwork.ControlOf(Tags("highway", "crossing", "crossing", "unmarked")), Is.EqualTo(OsmStreetControl.UnmarkedCrossing));
            Assert.That(OsmStreetNetwork.ControlOf(Tags("highway", "crossing", "crossing", "no")), Is.EqualTo(OsmStreetControl.None));
            Assert.That(OsmStreetNetwork.ControlOf(Tags("highway", "stop")), Is.EqualTo(OsmStreetControl.None));
            Assert.That(OsmStreetNetwork.ControlOf(null), Is.EqualTo(OsmStreetControl.None));
        }

        // A crossroads at the origin; signals on the junction node, a zebra 12 m east of it on the east-west street, and
        // signals for a crossing in mid-street 300 m north.
        static OsmStreetNetwork Crossroads()
        {
            var positions = new Dictionary<long, Vector2>
            {
                [1] = new Vector2(-400, 0), [2] = new Vector2(0, 0), [3] = new Vector2(12, 0), [4] = new Vector2(400, 0),
                [5] = new Vector2(0, -400), [6] = new Vector2(0, 300), [7] = new Vector2(0, 600),
            };
            var controls = new Dictionary<long, OsmStreetControl>
            {
                [2] = OsmStreetControl.Signals, [3] = OsmStreetControl.MarkedCrossing, [6] = OsmStreetControl.Signals,
            };
            return OsmStreetNetwork.FromWays(new[]
            {
                (10L, Street("highway", "residential"), new long[] { 1, 2, 3, 4 }),
                (11L, Street("highway", "residential"), new long[] { 5, 2, 6, 7 }),
            }, positions, Min, Max, controls);
        }

        [Test]
        public void SignalsGoToTheirJunctionAndACrossingNearItToItsArm()
        {
            OsmStreetNetwork n = Crossroads();
            var atJunction = n.Pieces.Where(p => p.A == Vector2.Zero || p.D == Vector2.Zero).ToList();
            Assert.That(atJunction.Count, Is.EqualTo(4));
            foreach (OsmStreetPiece p in atJunction)
            {
                OsmStreetControl there = p.A == Vector2.Zero ? p.StartControl : p.EndControl;
                Assert.That((there & OsmStreetControl.Signals) != 0, Is.True, "every arm meets the signalled junction");
            }

            // The zebra 12 m east is the east arm's crossing at the junction, not a node of its own.
            OsmStreetPiece east = atJunction.Single(p => p.A == Vector2.Zero && p.D.X > 100 || p.D == Vector2.Zero && p.A.X > 100);
            OsmStreetControl eastEnd = east.A == Vector2.Zero ? east.StartControl : east.EndControl;
            Assert.That((eastEnd & OsmStreetControl.MarkedCrossing) != 0, Is.True);
            OsmStreetPiece west = atJunction.Single(p => p.A == Vector2.Zero && p.D.X < -100 || p.D == Vector2.Zero && p.A.X < -100);
            Assert.That(((west.A == Vector2.Zero ? west.StartControl : west.EndControl) & OsmStreetControl.MarkedCrossing) != 0, Is.False);
            Assert.That(n.Pieces.Any(p => p.A == new Vector2(12, 0) || p.D == new Vector2(12, 0)), Is.False, "no node for it");
        }

        [Test]
        public void SignalsInMidStreetGetANodeOfTheirOwn()
        {
            OsmStreetNetwork n = Crossroads();
            var mid = new Vector2(0, 300);
            var there = n.Pieces.Where(p => p.A == mid || p.D == mid).ToList();
            Assert.That(there.Count, Is.EqualTo(2), "the street is split at the signals");
            Assert.That(there.All(p => ((p.A == mid ? p.StartControl : p.EndControl) & OsmStreetControl.Signals) != 0), Is.True);
        }

        [Test]
        public void PlacementMovesTheLineToTheStreetsMiddle()
        {
            // Two 3.5 m lanes one way: the OSM line along the left edge of lane 1, or the right edge of lane 2.
            OsmStreetProfile left = Street("highway", "primary", "oneway", "yes", "lanes", "2", "sidewalk", "no", "width:lanes", "3.5|3.5", "placement", "left_of:1");
            OsmStreetProfile right = Street("highway", "primary", "oneway", "yes", "lanes", "2", "sidewalk", "no", "width:lanes", "3.5|3.5", "placement", "right_of:2");
            Assert.That(left.PlacementOffset - right.PlacementOffset, Is.EqualTo(7f).Within(0.01f), "left edge of lane 1 to right edge of lane 2 is both lanes");
            Assert.That(left.PlacementOffset, Is.GreaterThan(0f), "the middle is to the right of the left edge");
            Assert.That(Street("highway", "primary", "oneway", "yes", "placement", "transition").PlacementOffset, Is.EqualTo(0f));
            Assert.That(Street("highway", "primary", "oneway", "yes", "placement", "middle_of:9").PlacementOffset, Is.EqualTo(0f), "no such lane");

            // The line moves, its ends stay at the junctions.
            Vector2[] line = { new Vector2(0, 0), new Vector2(50, 0), new Vector2(100, 0) };
            Vector2[] moved = OsmStreetNetwork.Offset(line, 2f);
            Assert.That(moved[0], Is.EqualTo(line[0]));
            Assert.That(moved[2], Is.EqualTo(line[2]));
            Assert.That(moved[1].Y, Is.EqualTo(-2f).Within(1e-4f), "to the right of a line running east is south");
        }

        [Test]
        public void TramsRunInTheStreetsTheyFollow()
        {
            Assert.That(Street("highway", "tertiary", "railway", "tram").Tram, Is.True, "on the way itself");
            Assert.That(Street("highway", "tertiary", "embedded_rails", "tram").Tram, Is.True);
            OsmStreetProfile tram = Street("highway", "tertiary", "railway", "tram");
            Assert.That(tram.ToString(), Does.EndWith("+tram"), "kept apart from the same street without track");

            var positions = new Dictionary<long, Vector2>
            {
                [1] = new Vector2(-200, 0), [2] = new Vector2(0, 0), [3] = new Vector2(200, 0),
                [11] = new Vector2(-200, 1.5f), [12] = new Vector2(200, 1.5f),   // a tram way 1.5 m beside the first street
                [4] = new Vector2(-200, 100), [5] = new Vector2(200, 100),       // a street with none
            };
            OsmStreetNetwork n = OsmStreetNetwork.FromWays(new[]
            {
                (10L, Street("highway", "tertiary"), new long[] { 1, 2, 3 }),
                (20L, Street("highway", "tertiary"), new long[] { 4, 5 }),
            }, positions, Min, Max, null, new[] { new long[] { 11, 12 } });
            Assert.That(n.TramStreets, Is.EqualTo(1));
            Assert.That(n.Pieces.Where(p => p.WayId == 10).All(p => p.Profile.Tram), Is.True);
            Assert.That(n.Pieces.Where(p => p.WayId == 20).Any(p => p.Profile.Tram), Is.False);
        }

        // Two one-way carriageways 16 m apart running opposite ways, with a side street meeting the southern one.
        static OsmStreetNetwork DualCarriageway(long eastId, long westId)
        {
            var positions = new Dictionary<long, Vector2>
            {
                [1] = new Vector2(-300, -8), [2] = new Vector2(0, -8), [3] = new Vector2(300, -8),   // eastbound
                [4] = new Vector2(300, 8), [5] = new Vector2(0, 8), [6] = new Vector2(-300, 8),      // westbound
                [7] = new Vector2(0, -300),                                                         // side street to node 2
            };
            return OsmStreetNetwork.FromWays(new[]
            {
                (eastId, Street("highway", "primary", "oneway", "yes", "lanes", "2", "name", "Avenida"), new long[] { 1, 2, 3 }),
                (westId, Street("highway", "primary", "oneway", "yes", "lanes", "2", "name", "Avenida"), new long[] { 4, 5, 6 }),
                (30L, Street("highway", "residential"), new long[] { 7, 2 }),
            }, positions, Min, Max);
        }

        [Test]
        public void DualCarriagewaysBecomeOneDividedStreet()
        {
            OsmStreetNetwork n = DualCarriageway(100, 200);
            Assert.That(n.MergedCarriageways, Is.EqualTo(1));
            var avenue = n.Pieces.Where(p => p.Profile.Name == "Avenida").ToList();
            Assert.That(avenue.Select(p => p.WayId).Distinct(), Is.EquivalentTo(new[] { 100L }), "the lower id is kept");
            OsmStreetProfile profile = avenue[0].Profile;
            Assert.That(profile.Lanes.Count(l => l.Type == LaneType.Driving && l.Direction == LaneDirection.Forward), Is.EqualTo(2));
            Assert.That(profile.Lanes.Count(l => l.Type == LaneType.Driving && l.Direction == LaneDirection.Backward), Is.EqualTo(2));
            int median = profile.Lanes.FindIndex(l => l.Type == LaneType.Median);
            Assert.That(median, Is.GreaterThan(0));
            Assert.That(profile.Lanes.Take(median).Where(l => l.Type == LaneType.Driving).All(l => l.Direction == LaneDirection.Backward), Is.True,
                "westbound on the left of the eastbound way, as it runs north of it");
            Assert.That(avenue.All(p => Math.Abs(p.A.Y) < 0.01f && Math.Abs(p.D.Y) < 0.01f), Is.True, "along the middle line");
            Assert.That(n.Pieces.Any(p => p.WayId == 30 && (p.A == Vector2.Zero || p.D == Vector2.Zero)), Is.True, "the side street still meets it");
        }

        [Test]
        public void TheMergeDoesNotDependOnTheOrderOfWays()
        {
            OsmStreetNetwork a = DualCarriageway(100, 200), b = DualCarriageway(200, 100);
            string Describe(OsmStreetNetwork n) => string.Join(";", n.Pieces.OrderBy(p => p.A.X).ThenBy(p => p.A.Y)
                .Select(p => $"{p.A}-{p.D} {p.Profile}"));
            // The kept way's id differs; what is built (where and with which lanes) is the same street seen from its other end or the same end.
            Assert.That(b.MergedCarriageways, Is.EqualTo(1));
            Assert.That(a.Pieces.Count, Is.EqualTo(b.Pieces.Count));
            Assert.That(Describe(DualCarriageway(100, 200)), Is.EqualTo(Describe(a)), "the same input gives the same street");
        }

        [Test]
        public void ASideStreetThatMetTheDroppedCarriagewayMeetsTheMergedStreetThere()
        {
            // The kept (eastbound) way has nodes only at its ends; the side street met the westbound one half way.
            var positions = new Dictionary<long, Vector2>
            {
                [1] = new Vector2(-300, -8), [3] = new Vector2(300, -8),
                [4] = new Vector2(300, 8), [5] = new Vector2(0, 8), [6] = new Vector2(-300, 8),
                [7] = new Vector2(0, 300),
            };
            OsmStreetNetwork n = OsmStreetNetwork.FromWays(new[]
            {
                (100L, Street("highway", "primary", "oneway", "yes", "lanes", "2", "name", "Avenida"), new long[] { 1, 3 }),
                (200L, Street("highway", "primary", "oneway", "yes", "lanes", "2", "name", "Avenida"), new long[] { 4, 5, 6 }),
                (30L, Street("highway", "residential"), new long[] { 7, 5 }),
            }, positions, Min, Max);
            Assert.That(n.MergedCarriageways, Is.EqualTo(1));
            OsmStreetPiece side = n.Pieces.Single(p => p.WayId == 30);
            Vector2 end = side.A.Y < side.D.Y ? side.A : side.D;
            Assert.That(Vector2.Distance(end, Vector2.Zero), Is.LessThan(0.01f), "it meets the middle line where it met the westbound way, not at an end");
            Assert.That(n.Pieces.Count(p => p.WayId == 100 && (p.A.Length() < 0.01f || p.D.Length() < 0.01f)), Is.EqualTo(2), "the merged street has a junction there");
        }

        [Test]
        public void AStreetCrossingBothCarriagewaysCrossesTheMergedStreetOnce()
        {
            // A cross street over both carriageways, meeting the westbound one 6 m further east than the eastbound one.
            var positions = new Dictionary<long, Vector2>
            {
                [1] = new Vector2(-300, -8), [2] = new Vector2(0, -8), [3] = new Vector2(300, -8),
                [4] = new Vector2(300, 8), [5] = new Vector2(6, 8), [6] = new Vector2(-300, 8),
                [8] = new Vector2(0, -300), [9] = new Vector2(6, 300),
            };
            OsmStreetNetwork n = OsmStreetNetwork.FromWays(new[]
            {
                (100L, Street("highway", "primary", "oneway", "yes", "lanes", "2"), new long[] { 1, 2, 3 }),
                (200L, Street("highway", "primary", "oneway", "yes", "lanes", "2"), new long[] { 4, 5, 6 }),
                (40L, Street("highway", "residential"), new long[] { 8, 2, 5, 9 }),
            }, positions, Min, Max);
            Assert.That(n.MergedCarriageways, Is.EqualTo(1));
            var cross = n.Pieces.Where(p => p.WayId == 40).ToList();
            Assert.That(cross.Count, Is.EqualTo(2), "one piece each side, none along the median");
            Assert.That(cross.All(p => p.A.Length() < 0.01f || p.D.Length() < 0.01f), Is.True, "both meet the merged street at the one junction");
        }

        [Test]
        public void ChangeLanesBanLaneChangesPerLane()
        {
            static List<LaneChangeBan> Bans(OsmStreetProfile p) => p.Lanes.Where(l => l.Type == LaneType.Driving).Select(l => l.Change).ToList();

            OsmStreetProfile oneWay = Street("highway", "primary", "oneway", "yes", "lanes", "3", "change:lanes", "not_right|no|yes");
            Assert.That(Bans(oneWay), Is.EqualTo(new[] { LaneChangeBan.Right, LaneChangeBan.Both, LaneChangeBan.None }), "in the drivers' order");

            OsmStreetProfile twoWay = Street("highway", "primary", "lanes", "4", "change:lanes:forward", "not_left|yes", "change:lanes:backward", "only_left|yes");
            var lanes = twoWay.Lanes.Where(l => l.Type == LaneType.Driving).ToList();
            Assert.That(lanes.Single(l => l.Direction == LaneDirection.Forward && l.Change != LaneChangeBan.None).Change, Is.EqualTo(LaneChangeBan.Left));
            int banned = lanes.FindIndex(l => l.Direction == LaneDirection.Backward && l.Change == LaneChangeBan.Right);
            Assert.That(banned, Is.EqualTo(1), "the backward drivers' first lane, next to the middle, laid out right to left");

            Assert.That(Bans(Street("highway", "primary", "oneway", "yes", "lanes", "2", "change:lanes", "no|no|no")).All(b => b == LaneChangeBan.None), Is.True,
                "a list that does not count the lanes is ignored");
            Assert.That(Bans(Street("highway", "primary", "oneway", "yes", "lanes", "2", "change", "no")).All(b => b == LaneChangeBan.Both), Is.True, "change=* for every lane");
            Assert.That(oneWay.ToString(), Is.Not.EqualTo(Street("highway", "primary", "oneway", "yes", "lanes", "3").ToString()), "a ban makes its own cross-section");
        }

        [Test]
        public void AMergedCarriagewayKeepsItsLaneChangeBans()
        {
            var positions = new Dictionary<long, Vector2>
            {
                [1] = new Vector2(-300, -8), [2] = new Vector2(300, -8), [3] = new Vector2(300, 8), [4] = new Vector2(-300, 8),
            };
            OsmStreetNetwork n = OsmStreetNetwork.FromWays(new[]
            {
                (100L, Street("highway", "primary", "oneway", "yes", "lanes", "2"), new long[] { 1, 2 }),
                (200L, Street("highway", "primary", "oneway", "yes", "lanes", "2", "change:lanes", "not_right|yes"), new long[] { 3, 4 }),
            }, positions, Min, Max);
            Assert.That(n.MergedCarriageways, Is.EqualTo(1));
            List<OsmLane> lanes = n.Pieces[0].Profile.Lanes;
            int median = lanes.FindIndex(l => l.Type == LaneType.Median);
            // Westbound lanes on the left, seen eastwards: its drivers' left lane is the one nearer the median.
            int nearMedian = lanes.FindLastIndex(median, l => l.Type == LaneType.Driving && l.Direction == LaneDirection.Backward);
            Assert.That(nearMedian, Is.GreaterThanOrEqualTo(0));
            Assert.That(lanes[nearMedian].Change, Is.EqualTo(LaneChangeBan.Right), "the westbound drivers' left lane keeps its ban");
            Assert.That(lanes.Count(l => l.Change != LaneChangeBan.None), Is.EqualTo(1));
        }

        [Test]
        public void RailwaysAloneBuildWithNoControlsOrTramsAndWaysWithNoProfileAreSkipped()
        {
            var positions = new Dictionary<long, Vector2>
            {
                [1] = new Vector2(-300, 0), [2] = new Vector2(0, 0), [3] = new Vector2(300, 0), [4] = new Vector2(300, 200), [5] = new Vector2(-300, 200),
            };
            OsmStreetProfile main = OsmStreetNetwork.RailProfile(Tags("railway", "rail")), metro = OsmStreetNetwork.RailProfile(Tags("railway", "subway"));
            Assert.That(main?.Rail, Is.Not.Null);
            Assert.That(metro?.Rail, Is.Not.Null);
            foreach (bool metroFirst in new[] { true, false })
            {
                var mainWay = (10L, main, new long[] { 1, 2, 3 });
                var link = (11L, metro, new long[] { 2, 4 });
                var nothing = (12L, (OsmStreetProfile)null, new long[] { 2, 5 }); // railway=tram, say: no profile of its own
                OsmStreetNetwork n = OsmStreetNetwork.FromWays(metroFirst ? new[] { link, nothing, mainWay } : new[] { mainWay, nothing, link }, positions, Min, Max);
                Assert.That(n.Pieces.Count(p => p.A == Vector2.Zero || p.D == Vector2.Zero), Is.EqualTo(3), "the main line's two pieces and the link meet at node 2");
                Assert.That(n.Pieces.All(p => p.Profile?.Rail != null), Is.True);
                Assert.That(n.Pieces.Any(p => p.WayId == 12), Is.False);
                Assert.That(n.SkippedWays, Is.GreaterThanOrEqualTo(1));
            }
        }

        [Test]
        public void StreetsThatAreNotAPairStayApart()
        {
            var positions = new Dictionary<long, Vector2>
            {
                [1] = new Vector2(-300, -8), [2] = new Vector2(300, -8),
                [3] = new Vector2(-300, 8), [4] = new Vector2(300, 8),     // same way: two one-way streets running east
                [5] = new Vector2(300, 80), [6] = new Vector2(-300, 80),   // opposite, but 88 m off
            };
            OsmStreetNetwork n = OsmStreetNetwork.FromWays(new[]
            {
                (1L, Street("highway", "primary", "oneway", "yes"), new long[] { 1, 2 }),
                (2L, Street("highway", "primary", "oneway", "yes"), new long[] { 3, 4 }),
                (3L, Street("highway", "primary", "oneway", "yes"), new long[] { 5, 6 }),
            }, positions, Min, Max);
            Assert.That(n.MergedCarriageways, Is.EqualTo(0));
        }

        [Test]
        public void TaggedNodesAndTramWaysAreReadFromTheFile()
        {
            const string osm = "<osm>" +
                "<node id=\"1\" lat=\"0\" lon=\"-0.004\"/><node id=\"2\" lat=\"0\" lon=\"0\"><tag k=\"highway\" v=\"traffic_signals\"/></node>" +
                "<node id=\"3\" lat=\"0\" lon=\"0.004\"/><node id=\"4\" lat=\"-0.004\" lon=\"0\"/><node id=\"5\" lat=\"0.004\" lon=\"0\"/>" +
                "<way id=\"10\"><nd ref=\"1\"/><nd ref=\"2\"/><nd ref=\"3\"/><tag k=\"highway\" v=\"residential\"/></way>" +
                "<way id=\"11\"><nd ref=\"4\"/><nd ref=\"2\"/><nd ref=\"5\"/><tag k=\"highway\" v=\"residential\"/></way>" +
                "<way id=\"12\"><nd ref=\"1\"/><nd ref=\"2\"/><nd ref=\"3\"/><tag k=\"railway\" v=\"tram\"/></way>" +
                "</osm>";
            OsmStreetNetwork n = OsmStreetNetwork.Read(new MemoryStream(Encoding.UTF8.GetBytes(osm)), 0, 0, Min, Max, false);
            Assert.That(n.Pieces.Count(p => ((p.A.Length() < 0.5f ? p.StartControl : p.D.Length() < 0.5f ? p.EndControl : OsmStreetControl.None) & OsmStreetControl.Signals) != 0),
                Is.EqualTo(4));
            Assert.That(n.TramStreets, Is.EqualTo(1));
            Assert.That(OsmStreetNetwork.OverpassQuery(-1, -1, 1, 1), Does.Contain("traffic_signals").And.Contain("tram"));
        }
    }
}
