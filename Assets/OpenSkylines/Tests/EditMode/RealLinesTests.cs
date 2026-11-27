using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>Real lines and stops from GTFS and OpenStreetMap route relations, fitted to a map (issue #186). Small fixtures, no network.</summary>
    public class RealLinesTests
    {
        // A small feed: bus 28 there and back (one trip of three skips a stop), a loop, a metro whose platforms share a station, and a funicular.
        static Dictionary<string, string> Feed() => new Dictionary<string, string>
        {
            ["stops.txt"] =
                "﻿stop_id,stop_name,stop_lat,stop_lon,location_type,parent_station\r\n" +
                "A,\"Praça, A\",38.7000,-9.1400,0,\r\n" +
                "B,B,38.7010,-9.1400,0,\r\n" +
                "C,C,38.7020,-9.1400,0,\r\n" +
                "D,D,38.7030,-9.1400,0,\r\n" +
                "S1,Station one,38.7100,-9.1300,1,\r\n" +
                "S1a,Platform 1,38.7101,-9.1301,0,S1\r\n" +
                "S1b,Platform 2,38.7099,-9.1299,0,S1\r\n" +
                "S2,Station two,38.7200,-9.1300,1,\r\n" +
                "S2a,Platform 1,38.7201,-9.1301,0,S2\r\n",
            ["routes.txt"] =
                "route_id,route_short_name,route_long_name,route_type,route_color\n" +
                "r28,28,Praça - D,3,ff8800\n" +
                "loop,L,Round the block,3,\n" +
                "m1,,Blue line,1,0000FF\n" +
                "fun,F,Funicular,7,\n",
            ["trips.txt"] =
                "route_id,service_id,trip_id,direction_id,shape_id\n" +
                "r28,WD,t1,0,sh28\n" +
                "r28,WD,t2,0,sh28\n" +
                "r28,WD,t3,0,sh28\n" +
                "r28,WD,t4,1,\n" +
                "r28,SAT,t5,0,\n" +
                "loop,WD,l1,0,\n" +
                "m1,WD,m1a,0,\n" +
                "fun,WD,f1,0,\n",
            ["stop_times.txt"] =
                "trip_id,arrival_time,departure_time,stop_id,stop_sequence\n" +
                // Out of order on purpose: the sequence decides.
                "t1,07:10:00,07:10:00,B,2\n" +
                "t1,07:00:00,07:00:00,A,1\n" +
                "t1,07:20:00,07:20:00,C,3\n" +
                "t1,07:30:00,07:30:00,D,4\n" +
                "t2,08:00:00,08:00:00,A,1\n" +
                "t2,08:10:00,08:10:00,B,2\n" +
                "t2,08:20:00,08:20:00,C,3\n" +
                "t2,08:30:00,08:30:00,D,4\n" +
                "t3,12:00:00,12:00:00,A,1\n" +
                "t3,12:20:00,12:20:00,C,3\n" +
                "t3,12:30:00,12:30:00,D,4\n" +
                "t4,09:00:00,09:00:00,D,1\n" +
                "t4,09:30:00,09:30:00,A,2\n" +
                "t5,25:00:00,25:00:00,A,1\n" +
                "t5,25:30:00,25:30:00,D,2\n" +
                "l1,10:00:00,10:00:00,A,1\n" +
                "l1,10:05:00,10:05:00,B,2\n" +
                "l1,10:10:00,10:10:00,C,3\n" +
                "l1,10:15:00,10:15:00,A,4\n" +
                "m1a,07:30:00,07:30:00,S1a,1\n" +
                "m1a,07:35:00,07:35:00,S1b,2\n" +
                "m1a,07:40:00,07:40:00,S2a,3\n" +
                "f1,10:00:00,10:00:00,A,1\n" +
                "f1,10:05:00,10:05:00,B,2\n",
            ["shapes.txt"] =
                "shape_id,shape_pt_lat,shape_pt_lon,shape_pt_sequence\n" +
                "sh28,38.7000,-9.1400,1\n" +
                "sh28,38.7030,-9.1400,2\n",
        };

        static byte[] Zip(Dictionary<string, string> files, string folder = "")
        {
            using var memory = new MemoryStream();
            using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
            {
                foreach (KeyValuePair<string, string> f in files)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(folder + f.Key).Open(), new UTF8Encoding(false));
                    writer.Write(f.Value);
                }
            }

            return memory.ToArray();
        }

        // ---------------------------------------------------------------- GTFS

        [Test]
        public void GtfsRoutesBecomeLinesWithTheirMostCommonTrip()
        {
            List<RealLine> lines = GtfsFeed.Read(Feed());
            Assert.That(lines.Select(l => l.Label), Is.EqualTo(new[] { "28", "L", "Blue line" }), "the funicular has no mode in the game");

            RealLine bus = lines[0];
            Assert.That(bus.Mode, Is.EqualTo(TransitMode.Bus));
            Assert.That(bus.Source, Is.EqualTo("gtfs"));
            Assert.That(bus.Colour, Is.EqualTo(0xFF8800));
            Assert.That(bus.Stops.Select(s => s.Id), Is.EqualTo(new[] { "A", "B", "C", "D" }), "two trips of three call at B");
            Assert.That(bus.Stops[0].Name, Is.EqualTo("Praça, A"), "quoted fields keep their commas");
            Assert.That(bus.Shape, Is.EqualTo(LineShape.TwoWay));
            Assert.That(bus.PathMetres, Is.EqualTo(334f).Within(2f), "the shape's length");
        }

        [Test]
        public void GtfsHeadwaysComeFromTheBusiestService()
        {
            RealLine bus = GtfsFeed.Read(Feed())[0];
            Assert.That(bus.PeakMinutes, Is.EqualTo(60), "two departures between 7:00 and 9:00 on weekdays");
            Assert.That(bus.OffPeakMinutes, Is.EqualTo(240), "one between 10:00 and 16:00: six hours, kept to the game's longest headway");
        }

        [Test]
        public void AGtfsTripThatEndsWhereItBeganIsALoop()
        {
            RealLine loop = GtfsFeed.Read(Feed())[1];
            Assert.That(loop.Shape, Is.EqualTo(LineShape.Loop));
            Assert.That(loop.Stops.Select(s => s.Id), Is.EqualTo(new[] { "A", "B", "C" }));
            Assert.That(loop.Colour, Is.EqualTo(-1));
        }

        [Test]
        public void GtfsTrainsCallAtTheStationNotThePlatform()
        {
            RealLine metro = GtfsFeed.Read(Feed())[2];
            Assert.That(metro.Mode, Is.EqualTo(TransitMode.Metro));
            Assert.That(metro.Stops.Select(s => s.Id), Is.EqualTo(new[] { "S1", "S2" }), "two platforms of one station are one call");
            Assert.That(metro.Stops[0].Latitude, Is.EqualTo(38.71).Within(1e-9));
        }

        [Test]
        public void AZippedFeedReadsTheSameEvenInAFolder()
        {
            List<RealLine> plain = GtfsFeed.Read(Feed());
            using var stream = new MemoryStream(Zip(Feed(), "feed/"));
            List<RealLine> zipped = GtfsFeed.Read(stream);
            Assert.That(zipped.Select(l => l.ToString()), Is.EqualTo(plain.Select(l => l.ToString())));
        }

        [Test]
        public void GtfsRouteTypesMapToModes()
        {
            Assert.That(RealLines.ModeOfGtfs(0), Is.EqualTo(TransitMode.Tram));
            Assert.That(RealLines.ModeOfGtfs(2), Is.EqualTo(TransitMode.CommuterRail));
            Assert.That(RealLines.ModeOfGtfs(11), Is.EqualTo(TransitMode.Trolleybus));
            Assert.That(RealLines.ModeOfGtfs(101), Is.EqualTo(TransitMode.HighSpeedRail));
            Assert.That(RealLines.ModeOfGtfs(109), Is.EqualTo(TransitMode.CommuterRail));
            Assert.That(RealLines.ModeOfGtfs(202), Is.EqualTo(TransitMode.Coach));
            Assert.That(RealLines.ModeOfGtfs(401), Is.EqualTo(TransitMode.Metro));
            Assert.That(RealLines.ModeOfGtfs(702), Is.EqualTo(TransitMode.Bus));
            Assert.That(RealLines.ModeOfGtfs(900), Is.EqualTo(TransitMode.Tram));
            Assert.That(RealLines.ModeOfGtfs(7), Is.Null, "funicular");
            Assert.That(RealLines.ModeOfGtfs(12), Is.Null, "monorail");
        }

        [Test]
        public void GtfsTimesMayRunPastMidnight()
        {
            Assert.That(GtfsFeed.ParseTime("07:05:30"), Is.EqualTo(7 * 3600 + 5 * 60 + 30));
            Assert.That(GtfsFeed.ParseTime("25:00:00"), Is.EqualTo(25 * 3600));
            Assert.That(GtfsFeed.ParseTime(""), Is.EqualTo(-1));
            Assert.That(GtfsFeed.ParseTime("7h"), Is.EqualTo(-1));
        }

        // ---------------------------------------------------------------- OSM

        const string Osm = @"<?xml version='1.0' encoding='UTF-8'?>
<osm version='0.6'>
  <relation id='10'>
    <member type='node' ref='1' role='stop'/>
    <member type='way' ref='100' role=''/>
    <member type='node' ref='2' role='stop_exit_only'/>
    <member type='node' ref='11' role='platform'/>
    <member type='node' ref='3' role='stop'/>
    <tag k='type' v='route'/><tag k='route' v='tram'/><tag k='ref' v='28'/><tag k='name' v='Tram 28: Martim Moniz =&gt; Campo Ourique'/>
  </relation>
  <relation id='11'>
    <member type='node' ref='3' role='stop'/>
    <member type='node' ref='1' role='stop'/>
    <tag k='type' v='route'/><tag k='route' v='tram'/><tag k='ref' v='28'/>
  </relation>
  <relation id='20'>
    <member type='node' ref='11' role='platform'/>
    <member type='node' ref='12' role='platform_entry_only'/>
    <tag k='type' v='route'/><tag k='route' v='train'/><tag k='service' v='high_speed'/><tag k='ref' v='AP'/>
  </relation>
  <relation id='30'>
    <member type='node' ref='1' role='forward'/>
    <member type='node' ref='4' role=''/>
    <member type='node' ref='2' role=''/>
    <member type='node' ref='1' role=''/>
    <tag k='type' v='route'/><tag k='route' v='bus'/><tag k='ref' v='9'/>
  </relation>
  <relation id='40'>
    <member type='node' ref='1' role='stop' lat='38.7' lon='-9.14'/>
    <member type='node' ref='99' role='stop' lat='38.71' lon='-9.14'/>
    <tag k='type' v='route'/><tag k='route' v='hiking'/>
  </relation>
  <relation id='50'>
    <member type='relation' ref='10'/>
    <member type='relation' ref='11'/>
    <tag k='type' v='route_master'/><tag k='route_master' v='tram'/><tag k='colour' v='#ffcc00'/><tag k='interval' v='00:12'/>
  </relation>
  <node id='1' lat='38.7000' lon='-9.1400'><tag k='name' v='Martim Moniz'/><tag k='railway' v='tram_stop'/></node>
  <node id='2' lat='38.7010' lon='-9.1400'><tag k='highway' v='bus_stop'/></node>
  <node id='3' lat='38.7020' lon='-9.1400'/>
  <node id='4' lat='38.7030' lon='-9.1400'><tag k='crossing' v='zebra'/></node>
  <node id='11' lat='38.7100' lon='-9.1300'/>
  <node id='12' lat='38.7200' lon='-9.1300'/>
</osm>";

        static List<RealLine> ReadOsm(string text = Osm) => OsmTransitRoutes.Read(new MemoryStream(Encoding.UTF8.GetBytes(text)));

        [Test]
        public void OsmRoutesBecomeLinesWithTheirStopsInOrder()
        {
            List<RealLine> lines = ReadOsm();
            RealLine tram = lines.First(l => l.Id == "10");
            Assert.That(tram.Mode, Is.EqualTo(TransitMode.Tram));
            Assert.That(tram.Label, Is.EqualTo("28"));
            Assert.That(tram.Source, Is.EqualTo("osm"));
            Assert.That(tram.Stops.Select(s => s.Id), Is.EqualTo(new[] { "1", "2", "3" }), "stops only, not platforms or ways");
            Assert.That(tram.Stops[0].Name, Is.EqualTo("Martim Moniz"));
            Assert.That(tram.Colour, Is.EqualTo(0xFFCC00), "from its route master");
            Assert.That(tram.PeakMinutes, Is.EqualTo(12));
            Assert.That(tram.OffPeakMinutes, Is.EqualTo(12));
        }

        [Test]
        public void OsmKeepsTheDirectionWithMoreStopsFirst()
        {
            List<RealLine> lines = ReadOsm();
            List<RealLine> trams = lines.Where(l => l.Label == "28").ToList();
            Assert.That(trams.Select(l => l.Id), Is.EqualTo(new[] { "10", "11" }));
            Assert.That(RealLines.Distinct(lines).Count(l => l.Label == "28"), Is.EqualTo(1));
        }

        [Test]
        public void OsmRoutesWithoutStopsUsePlatformsThenTaggedNodes()
        {
            List<RealLine> lines = ReadOsm();
            RealLine train = lines.First(l => l.Id == "20");
            Assert.That(train.Mode, Is.EqualTo(TransitMode.HighSpeedRail));
            Assert.That(train.Stops.Select(s => s.Id), Is.EqualTo(new[] { "11", "12" }));

            RealLine bus = lines.First(l => l.Id == "30");
            Assert.That(bus.Stops.Select(s => s.Id), Is.EqualTo(new[] { "1", "2" }), "an old-style route: its nodes tagged as stops, the crossing left out");
            Assert.That(lines.Any(l => l.Id == "40"), Is.False, "hiking routes are not lines");
        }

        [Test]
        public void OsmOutGeomGivesPositionsOnTheMembers()
        {
            const string geom = @"<osm><relation id='7'>
<member type='node' ref='1' role='stop' lat='38.70' lon='-9.14'/>
<member type='way' ref='5' role=''><nd lat='38.70' lon='-9.14'/><nd lat='38.71' lon='-9.14'/></member>
<member type='node' ref='2' role='stop' lat='38.71' lon='-9.14'/>
<member type='node' ref='1' role='stop' lat='38.70' lon='-9.14'/>
<member type='node' ref='3' role='stop' lat='38.72' lon='-9.14'/>
<member type='node' ref='1' role='stop' lat='38.70' lon='-9.14'/>
<tag k='type' v='route'/><tag k='route' v='bus'/><tag k='ref' v='3'/></relation></osm>";
            RealLine line = ReadOsm(geom).Single();
            Assert.That(line.Stops.Count, Is.EqualTo(4), "a figure of eight passes its first stop again; the end repeat makes it a loop");
            Assert.That(line.Shape, Is.EqualTo(LineShape.Loop));
            Assert.That(line.Stops[1].Latitude, Is.EqualTo(38.71).Within(1e-9));
        }

        [Test]
        public void OsmTagsReadAsTheGameNeeds()
        {
            Assert.That(RealLines.ModeOfOsm("subway"), Is.EqualTo(TransitMode.Metro));
            Assert.That(RealLines.ModeOfOsm("light_rail"), Is.EqualTo(TransitMode.LightRail));
            Assert.That(RealLines.ModeOfOsm("train", "long_distance"), Is.EqualTo(TransitMode.HeavyRail));
            Assert.That(RealLines.ModeOfOsm("train", "regional"), Is.EqualTo(TransitMode.CommuterRail));
            Assert.That(RealLines.ModeOfOsm("bicycle"), Is.Null);
            Assert.That(RealLines.ParseColour("#f80"), Is.EqualTo(0xFF8800));
            Assert.That(RealLines.ParseColour("00A0E0"), Is.EqualTo(0x00A0E0));
            Assert.That(RealLines.ParseColour("blue"), Is.EqualTo(-1));
            Assert.That(RealLines.ParseInterval("10"), Is.EqualTo(10));
            Assert.That(RealLines.ParseInterval("01:30"), Is.EqualTo(90));
            Assert.That(RealLines.ParseInterval("00:07:30"), Is.EqualTo(8));
            Assert.That(RealLines.ParseInterval("often"), Is.Zero);
        }

        [Test]
        public void TheOverpassQueryAsksForRoutesTheirMastersAndStops()
        {
            string q = OsmTransitRoutes.OverpassQuery(-9.2, 38.7, -9.1, 38.8);
            StringAssert.Contains("(38.7,-9.2,38.8,-9.1)", q);
            StringAssert.Contains("route_master", q);
            StringAssert.Contains("node(r.r)", q);
        }

        // ---------------------------------------------------------------- planning

        static RealLine Line(TransitMode mode, string label, params (float x, float y)[] stops)
        {
            var line = new RealLine { Mode = mode, Label = label };
            for (int i = 0; i < stops.Length; i++) line.Stops.Add(new RealStop { Id = label + i, Position = new Vector2(stops[i].x, stops[i].y) });
            return line;
        }

        static readonly Vector2 Min = new Vector2(-1000, -1000), Max = new Vector2(1000, 1000);

        [Test]
        public void PlanningClipsToTheMapAndKeepsTheLongestRun()
        {
            RealLine line = Line(TransitMode.Bus, "1", (-1500, 0), (-500, 0), (0, 0), (1500, 0), (500, 0), (600, 0), (700, 0), (800, 0));
            RealLinePlan plan = RealLines.Plan(new[] { line }, Min, Max, null);
            Assert.That(plan.Lines.Single().Stops, Is.EqualTo(new[] { new Vector2(500, 0), new Vector2(600, 0), new Vector2(700, 0), new Vector2(800, 0) }));
            Assert.That(plan.Lines[0].DroppedStops, Is.EqualTo(4));
        }

        [Test]
        public void PlanningDropsStopsWithNoRoadAndLinesLeftWithOne()
        {
            RealLine a = Line(TransitMode.Bus, "1", (0, 0), (300, 0), (600, 0));
            RealLine b = Line(TransitMode.Bus, "2", (0, 500), (300, 500));
            // Roads only along y = 0: a stop more than 50 m away has none.
            Vector2? Snap(Vector2 p, TransitMode m) => System.Math.Abs(p.Y) <= 50 ? new Vector2(p.X, 5) : (Vector2?)null;
            RealLinePlan plan = RealLines.Plan(new[] { a, b }, Min, Max, Snap);
            Assert.That(plan.Lines.Single().Line, Is.SameAs(a));
            Assert.That(plan.Lines[0].Stops[1], Is.EqualTo(new Vector2(300, 5)), "where the road is");
            Assert.That(plan.OffMap, Is.EqualTo(1));
        }

        [Test]
        public void LinesShareStopsCloseTogether()
        {
            RealLine a = Line(TransitMode.Bus, "1", (0, 0), (300, 0));
            RealLine b = Line(TransitMode.Bus, "2", (10, 15), (0, 400));
            RealLine metro = Line(TransitMode.Metro, "M", (100, 0), (300, 300));
            RealLine metro2 = Line(TransitMode.Metro, "N", (280, 150), (600, 600));
            RealLinePlan plan = RealLines.Plan(new[] { a, b, metro, metro2 }, Min, Max, null);
            Assert.That(plan.Lines[1].Stops[0], Is.EqualTo(new Vector2(0, 0)), "the bus stop of line 1, 18 m off");
            Assert.That(plan.Lines[2].Stops[0], Is.EqualTo(new Vector2(100, 0)), "a station is not a bus stop");
            Assert.That(plan.Lines[3].Stops[0], Is.EqualTo(new Vector2(300, 300)), "stations take in platforms 151 m apart");
        }

        [Test]
        public void PlanningLeavesOutUnsupportedModesAndRepeats()
        {
            RealLine ferry = Line(TransitMode.Ferry, "F", (0, 0), (500, 0));
            RealLine a = Line(TransitMode.Tram, "15", (0, 0), (300, 0), (600, 0));
            RealLine back = Line(TransitMode.Tram, "15", (600, 0), (300, 0), (0, 0));
            RealLine unnamed = Line(TransitMode.Tram, null, (600, 0), (300, 0), (0, 0));
            RealLinePlan plan = RealLines.Plan(new[] { ferry, a, back, unnamed }, Min, Max, null);
            Assert.That(plan.Lines.Single().Line, Is.SameAs(a));
            Assert.That(plan.Unsupported, Is.EqualTo(1));
            Assert.That(plan.Duplicates, Is.EqualTo(2), "the same label, and the same stops backwards");
        }

        [Test]
        public void StopsTooCloseAreOneAndAClosedLineIsALoop()
        {
            RealLine line = Line(TransitMode.Bus, "1", (0, 0), (20, 0), (300, 0), (300, 300), (10, 5));
            PlannedLine planned = RealLines.Plan(new[] { line }, Min, Max, null).Lines.Single();
            Assert.That(planned.Stops.Count, Is.EqualTo(3));
            Assert.That(line.Shape, Is.EqualTo(LineShape.Loop));
        }

        [Test]
        public void VehiclesCoverTheHeadway()
        {
            RealLine line = Line(TransitMode.Bus, "1", (0, 0), (5000, 0));
            line.PeakMinutes = 10;
            // 5 km out at 1.3 detour, back: 13 km at 4.5 m/s is 2889 s, plus 2 rests of 180 s: 3249 s, every 600 s.
            Assert.That(RealLines.Vehicles(line, new[] { new Vector2(0, 0), new Vector2(5000, 0) }), Is.EqualTo(6));
            line.PeakMinutes = 0;
            Assert.That(RealLines.Vehicles(line, new[] { new Vector2(0, 0), new Vector2(5000, 0) }), Is.EqualTo(4), "every 15 minutes when not known");
            line.PeakMinutes = 1;
            Assert.That(RealLines.Vehicles(line, new[] { new Vector2(0, 0), new Vector2(5000, 0) }), Is.EqualTo(RealLines.MaxVehicles));
        }

        [Test]
        public void LoadingAFolderPrefersGtfsAndProjects()
        {
            string folder = Path.Combine(Path.GetTempPath(), "os-real-lines-" + System.Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(folder, RealLines.GtfsFolder));
                File.WriteAllBytes(Path.Combine(folder, RealLines.GtfsFolder, "carris.zip"), Zip(Feed()));
                File.WriteAllText(Path.Combine(folder, OsmTransitRoutes.FileName), Osm);
                List<RealLine> lines = RealLines.LoadFolder(folder, 38.70, -9.14);
                Assert.That(lines.Count(l => l.Label == "28" && l.Mode == TransitMode.Bus), Is.EqualTo(1));
                Assert.That(lines.Count(l => l.Label == "28" && l.Mode == TransitMode.Tram), Is.EqualTo(1), "a tram 28 is another line");
                RealLine bus = lines.First(l => l.Source == "gtfs");
                Assert.That(bus.Stops[0].Position.X, Is.EqualTo(0f).Within(0.01f));
                Assert.That(bus.Stops[1].Position.Y, Is.EqualTo(111.32f).Within(0.1f));
                Assert.That(RealLines.LoadFolder(Path.Combine(folder, "none"), 0, 0), Is.Empty);
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }
    }
}
