using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Networks;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Decks a landmark structure carries by itself (issue #591): asset.toml's
    /// [deck-*] tables read, written back and refused when wrong; placed in the
    /// world with the model's x mirrored; the curves through their points; and
    /// a [clearance] deck that curves (a viaduct).
    /// </summary>
    public class LandmarkDeckTests
    {
        const string Head = @"id = ""ponte""
name = ""A long bridge""
type = ""landmark""
model = ""model.glb""
width_m = 40.0
depth_m = 2000.0
height_m = 190.0

[structure]
road_speed_kmh = 70
road_advisory_speed_kmh = 40
rail_speed_kmh = 60
datum = ""sea""
";

        const string Decks = @"
[deck-motorway]
network = ""road""
preset = ""core.motorway""
lanes = [3, 3]
lane_width_m = 3.4
stopping = false
utilities = [""water:600"", ""power:150""]
line = [[0.0, 70.0, -1000.0], [0.0, 80.0, 0.0], [0.0, 70.0, 1000.0]]

[deck-railway]
network = ""rail""
rail = ""heavy""
tracks = 2
electrification = ""overhead""
power = ""25kV 50Hz""
gauge_mm = 1668
speed_kmh = 50
line = [[0.0, 60.0, -1000.0], [0.0, 60.0, 900.0]]
join = ""start""

[deck-walk]
network = ""path""
preset = ""core.footpath""
line = [[10.0, 75.0, -50.0], [10.0, 75.0, 50.0]]
join = ""none""
";

        static AssetDefinition Parse(string decks) => AssetDefinition.Parse(Head + decks);

        [Test]
        public void TheDecksAreReadInNameOrderAndWrittenBack()
        {
            AssetDefinition a = Parse(Decks);
            Assert.That(a.Decks.Count, Is.EqualTo(3));
            StructureDeck road = a.Decks[0], rail = a.Decks[1], walk = a.Decks[2];
            Assert.That(road.Name, Is.EqualTo("motorway"));
            Assert.That(road.Network, Is.EqualTo(DeckNetwork.Road));
            Assert.That(road.Preset, Is.EqualTo("core.motorway"));
            Assert.That((road.LanesForward, road.LanesBackward), Is.EqualTo((3, 3)));
            Assert.That(road.Stopping, Is.EqualTo(OpenSkylines.Core.Transport.BusStoppingRule.Forbidden));
            Assert.That(road.LaneWidthM, Is.EqualTo(3.4));
            Assert.That(road.Utilities, Is.EqualTo(new List<(UtilityKind, int)> { (UtilityKind.Water, 600), (UtilityKind.Power, 150) }));
            Assert.That(road.Line.Count, Is.EqualTo(3));
            Assert.That(road.JoinStart && road.JoinEnd, Is.True, "both ends join by default");

            Assert.That(rail.Network, Is.EqualTo(DeckNetwork.Rail));
            Assert.That(rail.RailKind, Is.EqualTo("heavy"));
            Assert.That(rail.Tracks, Is.EqualTo(2));
            Assert.That(rail.GaugeMm, Is.EqualTo(1668));
            Assert.That(rail.Power, Is.EqualTo("25kV 50Hz"));
            Assert.That(rail.JoinStart && !rail.JoinEnd, Is.True);
            Assert.That(walk.Network, Is.EqualTo(DeckNetwork.Path));
            Assert.That(!walk.JoinStart && !walk.JoinEnd, Is.True);

            AssetDefinition again = AssetDefinition.Parse(a.ToToml());
            Assert.That(again.Decks.Count, Is.EqualTo(3));
            for (int i = 0; i < 3; i++)
            {
                Assert.That(again.Decks[i].Name, Is.EqualTo(a.Decks[i].Name));
                Assert.That(again.Decks[i].Network, Is.EqualTo(a.Decks[i].Network));
                Assert.That(again.Decks[i].Stopping, Is.EqualTo(a.Decks[i].Stopping));
                Assert.That(again.Decks[i].Preset, Is.EqualTo(a.Decks[i].Preset));
                Assert.That(again.Decks[i].Line, Is.EqualTo(a.Decks[i].Line));
                Assert.That(again.Decks[i].Utilities, Is.EqualTo(a.Decks[i].Utilities));
                Assert.That((again.Decks[i].JoinStart, again.Decks[i].JoinEnd), Is.EqualTo((a.Decks[i].JoinStart, a.Decks[i].JoinEnd)));
                Assert.That((again.Decks[i].LanesForward, again.Decks[i].LanesBackward), Is.EqualTo((a.Decks[i].LanesForward, a.Decks[i].LanesBackward)));
            }

            Assert.That(again.Decks[1].GaugeMm, Is.EqualTo(1668));
            Assert.That(again.Decks[1].SpeedKmh, Is.EqualTo(50));
            Assert.That(Parse(string.Empty).Decks, Is.Empty, "no tables, no decks");
        }

        [Test]
        public void TheStructuresSpeedsAreTheDecksUnlessADeckSetsItsOwn()
        {
            AssetDefinition a = Parse(Decks);
            Assert.That(StructureSpec.SpeedOf(a.Structure, a.Decks[0]), Is.EqualTo(70), "the road's limit is [structure]'s");
            Assert.That(StructureSpec.AdvisoryOf(a.Structure, a.Decks[0]), Is.EqualTo(40), "drivers are asked to keep 40");
            Assert.That(StructureSpec.SpeedOf(a.Structure, a.Decks[1]), Is.EqualTo(50), "this railway sets its own");
            Assert.That(StructureSpec.AdvisoryOf(a.Structure, a.Decks[1]), Is.EqualTo(0), "no advisory speed for trains");
            Assert.That(StructureSpec.SpeedOf(a.Structure, a.Decks[2]), Is.EqualTo(0), "a path keeps its preset's");
            Assert.That(StructureSpec.SpeedOf(null, a.Decks[0]), Is.EqualTo(0), "no [structure]: the preset's");
        }

        [Test]
        public void ADeckThatIsWrongIsRefused()
        {
            const string line = "line = [[0.0, 10.0, 0.0], [0.0, 10.0, 100.0]]\n";
            Assert.Throws<ModException>(() => Parse("[deck-a]\npreset = \"core.motorway\"\n" + line), "no network");
            Assert.Throws<ModException>(() => Parse("[deck-a]\nnetwork = \"canal\"\n" + line), "an unknown network");
            Assert.Throws<ModException>(() => Parse("[deck-a]\nnetwork = \"road\"\n" + line), "a road without its preset");
            Assert.Throws<ModException>(() => Parse("[deck-a]\nnetwork = \"road\"\npreset = \"core.motorway\"\nline = [[0.0, 10.0, 0.0]]\n"), "one point");
            Assert.Throws<ModException>(() => Parse("[deck-a]\nnetwork = \"road\"\npreset = \"core.motorway\"\nline = [[0.0, 10.0, 0.0], [0.0, 10.0, 0.5]]\n"), "points too close");
            Assert.Throws<ModException>(() => Parse("[deck-a]\nnetwork = \"road\"\npreset = \"core.motorway\"\nline = [[0.0, 10.0, 0.0], [0.0, 10.0, 1.0e9]]\n"), "too far");
            Assert.Throws<ModException>(() => Parse("[deck-a]\nnetwork = \"road\"\npreset = \"core.motorway\"\nlanes = [0, 0]\n" + line), "no lanes at all");
            Assert.Throws<ModException>(() => Parse("[deck-a]\nnetwork = \"road\"\npreset = \"core.motorway\"\ngauge_mm = 1668\n" + line), "a gauge on a road");
            Assert.Throws<ModException>(() => Parse("[deck-a]\nnetwork = \"rail\"\nlanes = [1, 1]\n" + line), "lanes on a railway");
            Assert.Throws<ModException>(() => Parse("[deck-a]\nnetwork = \"rail\"\ntracks = 5\n" + line), "five tracks");
            Assert.Throws<ModException>(() => Parse("[deck-a]\nnetwork = \"rail\"\nrail = \"canal\"\n" + line), "an unknown kind of railway");
            Assert.Throws<ModException>(() => Parse("[deck-a]\nnetwork = \"rail\"\nelectrification = \"steam\"\n" + line));
            Assert.Throws<ModException>(() => Parse("[deck-a]\nnetwork = \"rail\"\npower = \"lots\"\n" + line));
            Assert.Throws<ModException>(() => Parse("[deck-a]\nnetwork = \"road\"\npreset = \"core.motorway\"\nutilities = [\"water\"]\n" + line), "a utility without its rating");
            Assert.Throws<ModException>(() => Parse("[deck-a]\nnetwork = \"road\"\npreset = \"core.motorway\"\nutilities = [\"steam:10\"]\n" + line), "an unknown utility");
            Assert.Throws<ModException>(() => Parse("[deck-a]\nnetwork = \"road\"\npreset = \"core.motorway\"\njoin = \"sometimes\"\n" + line));
            Assert.Throws<ModException>(() => Parse("[deck-a]\nnetwork = \"road\"\npreset = \"core.motorway\"\nwidth = 3\n" + line), "an unknown key");
            Assert.Throws<ModException>(() => Parse("[deck-]\nnetwork = \"road\"\npreset = \"core.motorway\"\n" + line), "a deck needs a name");
        }

        [Test]
        public void PlacedTheLineTurnsWithTheAssetAndItsXIsMirrored()
        {
            AssetDefinition a = Parse(Decks);
            // Facing north: the model's +x (glTF) is the game's -x, as the game draws glTF models.
            List<(double X, double Y, double Z)> walk = a.Decks[2].Place(100, 200, 0, 5);
            Assert.That(walk[0].X, Is.EqualTo(90).Within(1e-9));
            Assert.That(walk[0].Y, Is.EqualTo(80).Within(1e-9), "above its base");
            Assert.That(walk[0].Z, Is.EqualTo(150).Within(1e-9));
            // Facing east: +z along the model is east, the model's +x is north.
            walk = a.Decks[2].Place(0, 0, 90, 0);
            Assert.That(walk[1].X, Is.EqualTo(50).Within(1e-9));
            Assert.That(walk[1].Z, Is.EqualTo(10).Within(1e-9));
        }

        [Test]
        public void TheCurveThroughTheLineFollowsAVerticalCurveExactly()
        {
            // A deck on a parabola, highest in the middle: three points give it exactly.
            static double Y(double z) => 80 - 10 * (z / 1000) * (z / 1000);
            var points = new List<(double X, double Y, double Z)> { (0, Y(-1000), -1000), (0, Y(0), 0), (0, Y(1100), 1100) };
            var pieces = StructureDeck.Pieces(points);
            Assert.That(pieces.Count, Is.EqualTo(2));
            foreach (var p in pieces)
            {
                for (int k = 0; k <= 10; k++)
                {
                    double t = k / 10.0, u = 1 - t;
                    double z = u * u * u * p.A.Item3 + 3 * u * u * t * p.B.Item3 + 3 * u * t * t * p.C.Item3 + t * t * t * p.D.Item3;
                    double y = u * u * u * p.A.Item2 + 3 * u * u * t * p.B.Item2 + 3 * u * t * t * p.C.Item2 + t * t * t * p.D.Item2;
                    Assert.That(y, Is.EqualTo(Y(z)).Within(1e-6), $"at z = {z:0.#}");
                }
            }

            Assert.That(pieces[0].A, Is.EqualTo(points[0]));
            Assert.That(pieces[1].D, Is.EqualTo(points[2]), "the pieces run through the points");

            var straight = StructureDeck.Pieces(new List<(double X, double Y, double Z)> { (0, 10, 0), (30, 10, 0) });
            Assert.That(straight.Count, Is.EqualTo(1));
            Assert.That(straight[0].B.Item1, Is.EqualTo(10).Within(1e-9), "two points: a straight line, thirds apart");
            Assert.That(straight[0].C.Item1, Is.EqualTo(20).Within(1e-9));
        }

        [Test]
        public void TowerBridgeCarriesItsRoadAndFootwaysAtTwentyMilesAnHour()
        {
            string folder = null;
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, System.IO.Directory.GetCurrentDirectory() })
            {
                for (string d = System.IO.Path.GetFullPath(start); d != null && folder == null; d = System.IO.Path.GetDirectoryName(d))
                {
                    string candidate = System.IO.Path.Combine(d, "Assets", "StreamingAssets", "Packages", "core.landmarks-uk");
                    if (System.IO.Directory.Exists(candidate)) folder = candidate;
                }
            }

            Assert.That(folder, Is.Not.Null, "core.landmarks-uk; run python3 Tools/assets/landmarks_uk.py");
            using ModPackage package = ModPackage.Open(folder);
            var errors = new List<string>();
            AssetDefinition bridge = AssetDefinition.ReadAll(package, errors).Find(x => x.Id == "tower-bridge");
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Assert.That(bridge.Decks.Count, Is.EqualTo(1));
            StructureDeck road = bridge.Decks[0];
            Assert.That(road.Network, Is.EqualTo(DeckNetwork.Road));
            Assert.That(road.Preset, Is.EqualTo("core.local-street"), "a lane each way and footways");
            Assert.That(StructureSpec.SpeedOf(bridge.Structure, road), Is.EqualTo(32));
            Assert.That(road.Line[0].Z, Is.EqualTo(-122.0));
            Assert.That(road.Line[road.Line.Count - 1].Z, Is.EqualTo(122.0), "abutment to abutment");
            Assert.That(road.Line[0].Y, Is.EqualTo(13.5), "the road's level above the sea");
        }

        [Test]
        public void TramTrolleybusAndPipeBridgeDecksAreReadAndPlaced()
        {
            const string decks = @"
[deck-tram]
network = ""road""
preset = ""core.tram-track""
line = [[0.0, 20.0, -100.0], [0.0, 20.0, 100.0]]

[deck-trolleybus]
network = ""road""
preset = ""core.trolleybus-avenue""
lanes = [2, 2]
line = [[12.0, 20.0, -100.0], [12.0, 20.0, 100.0]]

[deck-water]
network = ""utility""
utilities = [""water:800""]
line = [[-8.0, 18.0, -100.0], [-8.0, 18.0, 100.0]]
";
            AssetDefinition a = Parse(decks);
            Assert.That(a.Decks.ConvertAll(d => d.Name), Is.EqualTo(new List<string> { "tram", "trolleybus", "water" }));
            Assert.That(a.Decks[0].Network, Is.EqualTo(DeckNetwork.Road), "tram track of its own is a road preset");
            Assert.That(a.Decks[1].Preset, Is.EqualTo("core.trolleybus-avenue"), "trolleybus wires come with the preset");
            Assert.That(a.Decks[2].Network, Is.EqualTo(DeckNetwork.Utility));
            Assert.That(a.Decks[2].Utilities, Is.EqualTo(new List<(UtilityKind, int)> { (UtilityKind.Water, 800) }));
            Assert.That(StructureSpec.SpeedOf(a.Structure, a.Decks[0]), Is.EqualTo(70), "the road speed for trams and trolleybuses too");

            AssetDefinition again = AssetDefinition.Parse(a.ToToml());
            Assert.That(again.Decks.ConvertAll(d => d.Network), Is.EqualTo(a.Decks.ConvertAll(d => d.Network)));
            Assert.That(again.Decks[2].Utilities, Is.EqualTo(a.Decks[2].Utilities));

            // Placed facing east, each deck's line lies where the model puts it, x mirrored.
            List<(double X, double Y, double Z)> water = a.Decks[2].Place(0, 0, 90, 0);
            Assert.That(water[0].X, Is.EqualTo(-100).Within(1e-9));
            Assert.That(water[0].Z, Is.EqualTo(-8).Within(1e-9));

            Assert.Throws<ModException>(() => Parse("[deck-a]\nnetwork = \"utility\"\nline = [[0.0, 1.0, 0.0], [0.0, 1.0, 10.0]]\n"), "a pipe bridge without its line");
            Assert.Throws<ModException>(() => Parse("[deck-a]\nnetwork = \"utility\"\nutilities = [\"water:300\", \"power:150\"]\nline = [[0.0, 1.0, 0.0], [0.0, 1.0, 10.0]]\n"), "two lines in one");
            Assert.Throws<ModException>(() => Parse("[deck-a]\nnetwork = \"utility\"\npreset = \"core.motorway\"\nutilities = [\"water:300\"]\nline = [[0.0, 1.0, 0.0], [0.0, 1.0, 10.0]]\n"), "a preset on a pipe");
        }

        [Test]
        public void AnEndUnderTheGroundIsCutBackToWhereTheLineComesOut()
        {
            // A railway falling from 30 m to 0 over 300 m, into a hillside 20 m high from x = 200 on.
            var line = new List<(double X, double Y, double Z)> { (0, 30, 0), (150, 15, 0), (300, 0, 0) };
            static double Hill(double x, double z) => x >= 200 ? 20 : 0;
            List<(double X, double Y, double Z)> cut = StructureDeck.TrimToGround(line, Hill);
            (double X, double Y, double Z) end = cut[cut.Count - 1];
            Assert.That(end.X, Is.InRange(196.5, 200.0), "it ends where it comes out of the hillside's face, 200 m along");
            Assert.That(end.Y, Is.EqualTo(10).Within(0.4), "at its own level there");
            Assert.That(cut[0], Is.EqualTo(line[0]), "the start, in the air, stays");
            Assert.That(StructureDeck.TrimToGround(line, (x, z) => -5), Is.EqualTo(line), "above the ground nothing is cut");
            Assert.That(StructureDeck.TrimToGround(line, (x, z) => 50), Is.EqualTo(line), "all underground: left as it is");
            Assert.That(StructureDeck.TrimToGround(line, Hill, end: false), Is.EqualTo(line), "an end that does not join is not cut");
        }

        [Test]
        public void TowerBridgesRoadRunsOverItsBascules()
        {
            // The movable-bridge machinery bars the lanes over the span while it is open (MovableBridgeSystem.LanesOn:
            // within a metre of its outline and 8 m of its level): the road deck must run there.
            string folder = null;
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, System.IO.Directory.GetCurrentDirectory() })
            {
                for (string d = System.IO.Path.GetFullPath(start); d != null && folder == null; d = System.IO.Path.GetDirectoryName(d))
                {
                    string candidate = System.IO.Path.Combine(d, "Assets", "StreamingAssets", "Packages", "core.landmarks-uk");
                    if (System.IO.Directory.Exists(candidate)) folder = candidate;
                }
            }

            Assert.That(folder, Is.Not.Null);
            using ModPackage package = ModPackage.Open(folder);
            AssetDefinition bridge = AssetDefinition.ReadAll(package, new List<string>()).Find(x => x.Id == "tower-bridge");
            Core.Roads.Bridges.MovableBridgeSite site = bridge.Movable.SiteAt("asset:1", 500f, 0f, 300f, 202.8f);
            List<(double X, double Y, double Z)> road = bridge.Decks[0].Place(500, 300, 202.8, 0);
            (double X, double Y, double Z) a = road[0], b = road[road.Count - 1];
            int over = 0;
            for (int k = 0; k <= 80; k++)
            {
                double t = k / 80.0;
                float x = (float)(a.X + (b.X - a.X) * t), y = (float)(a.Y + (b.Y - a.Y) * t), z = (float)(a.Z + (b.Z - a.Z) * t);
                if (Math.Abs(y - site.Y) <= 8f && site.Covers(x, z, 1f)) over++;
            }

            Assert.That(over, Is.GreaterThan(10), "the road crosses the opening span at its level");
        }

        [Test]
        public void AClearanceDeckMayCurve()
        {
            AssetDefinition a = AssetDefinition.Parse(Head + "\n[clearance]\ndeck = [[0.0, 0.0, 50.0], [0.0, 100.0, 50.0], [100.0, 200.0, 40.0]]\ndeck_half_width_m = 10.0\n");
            ClearanceSpec c = a.Clearance;
            Assert.That(c.Deck.Count, Is.EqualTo(3));
            Assert.That(c.DeckXs, Is.EqualTo(new List<double> { 0, 0, 100 }));
            ClearanceSpec again = AssetDefinition.Parse(a.ToToml()).Clearance;
            Assert.That(again.DeckXs, Is.EqualTo(c.DeckXs));
            Assert.That(again.Deck, Is.EqualTo(c.Deck));

            var pieces = new List<ClearanceDeckPiece>();
            c.Place(0f, 0f, 0f, 0f, null, pieces);
            Assert.That(pieces.Count, Is.EqualTo(13 + 18), "8 m pieces along each leg (100 m, then 141 m)");
            ClearanceDeckPiece last = pieces[pieces.Count - 1];
            Assert.That(last.X1, Is.EqualTo(-100f).Within(0.01f), "the model's x mirrored");
            Assert.That(last.Z1, Is.EqualTo(200f).Within(0.01f));
            Assert.Throws<ModException>(() => AssetDefinition.Parse(Head + "\n[clearance]\ndeck = [[0.0, 0.0, 50.0], [0.0, 0.0, 50.0]]\n"), "a point repeated");
        }
    }
}
