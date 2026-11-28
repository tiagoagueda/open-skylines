using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Roads.Osm;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Movable bridges (#39): the bridge designer's bascule, swing and lift
    /// spans over a navigation channel, low and cheap because they open; the
    /// opening cycle, the opening rules, the boat-request hook boats call, the
    /// barriers' timing, saving, OpenStreetMap's tags and the assets' [movable] table.
    /// </summary>
    public class MovableBridgeTests
    {
        const float Width = 12f;
        static readonly BridgeRules Rules = BridgeRules.Default();

        static List<BridgeStation> River(float length, float deck, float centre, float wide)
        {
            var list = new List<BridgeStation>();
            int n = (int)Math.Ceiling(length / 4f);
            for (int k = 0; k <= n; k++)
            {
                float x = length * k / n;
                bool wet = Math.Abs(x - centre) < wide * 0.5f;
                list.Add(new BridgeStation(x, deck, wet ? -6f : 2f, wet ? 0f : float.NaN));
            }

            return list;
        }

        static MovableBridge Bridge(MovableKind kind = MovableKind.Bascule, float closed = 5f, float open = float.PositiveInfinity)
        {
            var bridges = new MovableBridges();
            bridges.Sync(new[] { MovableBridgeSite.Of(kind, "road:1:0", 0f, 7f, 0f, 0f, 50f, 12f, closed, open) });
            MovableBridge b = bridges.All[0];
            b.Site.WarningSeconds = 30;
            b.Site.RaiseSeconds = 60;
            b.Site.LowerSeconds = 60;
            return b;
        }

        static void Run(MovableBridge b, int seconds, int minute = 12 * 60, MovableTraffic? traffic = null)
        {
            for (int i = 0; i < seconds; i++) b.Step(minute, traffic ?? MovableTraffic.None);
        }

        // ------------------------------------------------------------------ design

        [Test]
        public void ABasculeCrossesANavigableRiverLowWhereAFixedBridgeCannot()
        {
            // 100 m of river: barges need 9.1 m; a deck 7 m up is too low for a fixed bridge.
            List<BridgeStation> river = River(300f, 7f, 150f, 100f);
            BridgeDesign fixedBridge = BridgeDesigner.Design(river, null, Width, BridgeStyle.Auto, Rules);
            Assert.That(fixedBridge.Issues.Any(i => i.Kind == BridgeIssueKind.LowClearance && i.Over == ObstacleKind.Channel), Is.True);

            BridgeDesign bascule = BridgeDesigner.Design(river, null, Width, BridgeStyle.Bascule, Rules);
            Assert.That(bascule.Valid, Is.True, string.Join(", ", bascule.Issues.Select(i => i.Kind)));
            List<BridgeSpan> spans = bascule.Structures.SelectMany(s => s.Spans).ToList();
            Assert.That(spans.Count(s => s.Type == BridgeType.Bascule), Is.EqualTo(1), "one movable span");
            BridgeSpan movable = spans.Single(s => s.Type.IsMovable());
            Assert.That(movable.From, Is.LessThan(150f));
            Assert.That(movable.To, Is.GreaterThan(150f), "over the channel in the middle of the river");
            Assert.That(spans.Where(s => !s.Type.IsMovable()).All(s => s.Type == BridgeType.Viaduct), Is.True, "the rest is plain viaduct");
        }

        [Test]
        public void AMovableSpanCostsItsMachinery()
        {
            List<BridgeStation> river = River(300f, 12f, 150f, 100f);
            BridgeDesign bascule = BridgeDesigner.Design(river, null, Width, BridgeStyle.Bascule, Rules);
            BridgeDesign viaduct = BridgeDesigner.Design(River(300f, 12f, 150f, 100f), null, Width, BridgeStyle.Viaduct, Rules);
            Assert.That(bascule.Cost, Is.GreaterThan(viaduct.Cost + Rules.MovableMachineryCost * 0.99));
        }

        [Test]
        public void TooWideAChannelIsTooLongForABascule()
        {
            // An estuary 1.2 km wide keeps a 300 m channel free of piers.
            BridgeDesign d = BridgeDesigner.Design(River(1_600f, 10f, 800f, 1_200f), null, Width, BridgeStyle.Bascule, Rules);
            Assert.That(d.Issues.Any(i => i.Kind == BridgeIssueKind.StyleCannotSpan && i.Type == BridgeType.Bascule), Is.True);
            Assert.That(BridgeDesigner.Design(River(1_600f, 10f, 800f, 1_200f), null, Width, BridgeStyle.VerticalLift, Rules)
                .Issues.Any(i => i.Kind == BridgeIssueKind.StyleCannotSpan), Is.True, "a 170 m lift is too short too");
        }

        [Test]
        public void OpenHeadroomIsTheSkyForBasculesAndSwingsAndTheRiseForALift()
        {
            Assert.That(float.IsPositiveInfinity(Rules.OpenClearance(BridgeType.Bascule, 5f)), Is.True);
            Assert.That(float.IsPositiveInfinity(Rules.OpenClearance(BridgeType.Swing, 5f)), Is.True);
            Assert.That(Rules.OpenClearance(BridgeType.VerticalLift, 5f), Is.EqualTo(5f + Rules.LiftRise));
            Assert.That(Rules.OpenClearance(BridgeType.Girder, 5f), Is.EqualTo(5f));
            Assert.That(Rules.MaxSpan.Length, Is.EqualTo(Enum.GetValues(typeof(BridgeType)).Length), "every type has its rules");
            Assert.That(Rules.CostPerSquareMetre.Length, Is.EqualTo(Rules.MaxSpan.Length));
            Assert.That(Rules.PreferredMain.Length, Is.EqualTo(Rules.MaxSpan.Length));
        }

        // ------------------------------------------------------------------ the cycle

        [Test]
        public void ABoatThatFitsPassesWithoutAnOpening()
        {
            MovableBridge b = Bridge(closed: 5f);
            Assert.That(b.Request(1, 3f), Is.EqualTo(PassageAnswer.Clear));
            Run(b, 600);
            Assert.That(b.Openings, Is.Zero);
            Assert.That(b.TrafficStopped, Is.False);
        }

        [Test]
        public void ATallBoatGetsTheBridgeOpenedAndItShutsAfterItPasses()
        {
            MovableBridge b = Bridge(closed: 5f);
            Assert.That(b.Request(7, 20f), Is.EqualTo(PassageAnswer.Wait));
            Run(b, 1);
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Warning));
            Assert.That(b.TrafficStopped, Is.True, "barriers down while it warns");
            Assert.That(b.Openings, Is.EqualTo(1));

            Run(b, 30);
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Opening));
            Assert.That(b.Request(7, 20f), Is.EqualTo(PassageAnswer.Wait), "not yet: still opening");
            Run(b, 30);
            Assert.That(b.Openness, Is.EqualTo(0.5f).Within(0.02f));
            Run(b, 30);
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Open));
            Assert.That(b.Request(7, 20f), Is.EqualTo(PassageAnswer.Clear));

            Run(b, 120);
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Open), "it stays open while the boat is under it");
            b.Passed(7);
            Assert.That(b.BoatsPassed, Is.EqualTo(1));
            Run(b, 1);
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Closing));
            Run(b, 60);
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Closed));
            Assert.That(b.TrafficStopped, Is.False, "barriers up once it is down");
            Assert.That(b.StoppedSeconds, Is.GreaterThan(240));
            Assert.That(b.BoatWaitSeconds, Is.GreaterThanOrEqualTo(90));
        }

        [Test]
        public void ItWaitsForTheSpanToClearBeforeItMoves()
        {
            MovableBridge b = Bridge();
            b.Request(1, 30f);
            Run(b, 120, traffic: new MovableTraffic { SpanClear = false, Held = 4 });
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Warning));
            Assert.That(b.Openness, Is.Zero);
            Assert.That(b.PeakHeld, Is.EqualTo(4));
            Assert.That(b.VehicleSecondsHeld, Is.EqualTo(4 * 119), "held from the second after the barriers came down");
            Run(b, 1);
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Opening));
        }

        [Test]
        public void ALiftOpensOnlyAsHighAsItsTowers()
        {
            MovableBridge b = Bridge(MovableKind.VerticalLift, closed: 5f, open: 45f);
            Assert.That(b.Request(1, 60f), Is.EqualTo(PassageAnswer.TooTall));
            Assert.That(b.Requests, Is.Empty);
            Assert.That(b.Request(2, 40f), Is.EqualTo(PassageAnswer.Wait));
            Assert.That(b.Site.Motion, Is.EqualTo(40f), "it rises 40 m");
        }

        [Test]
        public void RushHourBansHoldOpeningsAndTheyStartAfter()
        {
            MovableBridge b = Bridge();
            b.Rules = OpeningRules.RushHourBan();
            b.Request(1, 30f);
            Run(b, 60, minute: 8 * 60);
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Closed), "no opening at 8:00");
            Run(b, 1, minute: 9 * 60 + 30);
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Warning), "it opens once the ban is over");

            var rules = new OpeningRules();
            rules.Bans.Add((23 * 60, 6 * 60));
            Assert.That(rules.Banned(2 * 60), Is.True, "a ban over midnight");
            Assert.That(rules.Banned(12 * 60), Is.False);
        }

        [Test]
        public void ATimetableOpensOnlyAtItsTimes()
        {
            MovableBridge b = Bridge();
            b.Rules = new OpeningRules { OnRequest = false, Timetable = { 10 * 60, 14 * 60 } };
            b.Request(1, 30f);
            Run(b, 60, minute: 11 * 60);
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Closed));
            Run(b, 1, minute: 14 * 60 + 5);
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Warning));
            Assert.That(b.Rules.MayOpenAt(14 * 60 + OpeningRules.TimetableWindowMinutes), Is.False, "the slot is over");
        }

        [Test]
        public void TrainsHoldAnOpeningBackButNotForever()
        {
            MovableBridge b = Bridge();
            b.Rules.MaxPriorityHoldSeconds = 100;
            b.Request(1, 30f);
            var train = new MovableTraffic { SpanClear = true, TrainWaiting = true };
            Run(b, 100, traffic: train);
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Closed));
            Run(b, 1, traffic: train);
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Warning));

            MovableBridge c = Bridge();
            c.Rules.TrainPriority = false;
            c.Request(1, 30f);
            Run(c, 1, traffic: train);
            Assert.That(c.Phase, Is.EqualTo(MovablePhase.Warning), "without train priority it opens at once");
        }

        [Test]
        public void ItStaysShutAWhileBetweenOpenings()
        {
            MovableBridge b = Bridge();
            b.Rules.MinClosedSeconds = 300;
            b.Request(1, 30f);
            Run(b, 1 + 30 + 60);
            b.Passed(1);
            Run(b, 1 + 60);
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Closed));
            b.Request(2, 30f);
            Run(b, 299);
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Closed), "traffic gets five minutes");
            Run(b, 2);
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Warning));
            Assert.That(b.Openings, Is.EqualTo(2));
        }

        [Test]
        public void ABoatThatStopsAskingIsForgottenAndItNeverStaysOpenTooLong()
        {
            MovableBridge b = Bridge();
            b.Rules.MaxOpenSeconds = 200;
            b.Request(1, 30f);
            Run(b, 1 + 30 + 60 + 200);
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Closing), "shut after the longest open time");
            Run(b, MovableBridge.RequestExpirySeconds);
            Assert.That(b.Requests, Is.Empty, "the request lapsed");
        }

        [Test]
        public void AManualOpeningOpensOnceAndShuts()
        {
            var bridges = new MovableBridges();
            bridges.Sync(new[] { MovableBridgeSite.Of(MovableKind.Swing, "road:9:0", 0f, 0f, 0f, 0f, 40f, 10f, 3f, float.PositiveInfinity) });
            int id = bridges.All[0].Id;
            Assert.That(bridges.OpenOnce(id), Is.True);
            Assert.That(bridges.OpenOnce(id + 1), Is.False);
            for (int i = 0; i < 2_000; i++) bridges.Step(12 * 60);
            MovableBridge b = bridges.Find(id);
            Assert.That(b.Openings, Is.EqualTo(1));
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Closed));
            Assert.That(b.ManualRequest, Is.False);
        }

        // ------------------------------------------------------------------ the boats' hook and the map

        [Test]
        public void BoatsFindTheBridgesOnTheirCourseNearestFirst()
        {
            var bridges = new MovableBridges();
            // Two bridges carrying roads north-south over a river running east-west.
            bridges.Sync(new[]
            {
                MovableBridgeSite.Of(MovableKind.Bascule, "road:1:0", 0f, 8f, 0f, 0f, 60f, 12f, 5f, float.PositiveInfinity),
                MovableBridgeSite.Of(MovableKind.Bascule, "road:2:0", 500f, 8f, 0f, 0f, 60f, 12f, 5f, float.PositiveInfinity),
            });
            var found = new List<int>();
            bridges.OnPath(800f, 5f, -200f, 5f, found);
            Assert.That(found, Is.EqualTo(new[] { bridges.All[1].Id, bridges.All[0].Id }));

            found.Clear();
            bridges.OnPath(-200f, 100f, 800f, 100f, found);
            Assert.That(found, Is.Empty, "a course north of the spans passes none");

            int first = bridges.All[0].Id;
            Assert.That(bridges.RequestPassage(first, 42, 25f), Is.EqualTo(PassageAnswer.Wait));
            Assert.That(bridges.RequestPassage(999, 42, 25f), Is.EqualTo(PassageAnswer.TooTall), "no such bridge");
            bridges.ForgetBoat(42);
            Assert.That(bridges.Find(first).Requests, Is.Empty);
        }

        [Test]
        public void TheBoatsGateOpensTheBridgeForAWaitingBoatAndShutsItAfter()
        {
            var bridges = new MovableBridges();
            bridges.Sync(new[] { MovableBridgeSite.Of(MovableKind.Bascule, "road:1:0", 0f, 8f, 0f, 0f, 60f, 12f, 5f, float.PositiveInfinity) });
            int id = bridges.All[0].Id;
            var gate = new MovableBridgeGate(bridges, id);
            var traffic = new OpenSkylines.Core.Shipping.BoatTraffic();
            traffic.SetGate(77, gate);
            Assert.That(traffic.Gate(77), Is.SameAs(gate));
            Assert.That(float.IsPositiveInfinity(gate.OpenClearance), Is.True);

            var coaster = new OpenSkylines.Core.Shipping.Boat { Id = 5, Type = new OpenSkylines.Core.Shipping.BoatType { AirDraughtM = 24f } };
            var launch = new OpenSkylines.Core.Shipping.Boat { Id = 6, Type = new OpenSkylines.Core.Shipping.BoatType { AirDraughtM = 3f } };
            Assert.That(gate.RequestPassage(77, launch), Is.True, "it fits under it shut");
            Assert.That(gate.RequestPassage(77, coaster), Is.False);
            int s = 0;
            while (!gate.RequestPassage(77, coaster) && s++ < 1_000) bridges.Step(12 * 60);
            MovableBridge b = bridges.Find(id);
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Open));
            gate.Passed(77, coaster);
            for (int i = 0; i < 200; i++) bridges.Step(12 * 60);
            Assert.That(b.Phase, Is.EqualTo(MovablePhase.Closed));
            Assert.That(b.BoatsPassed, Is.EqualTo(1));
        }

        [Test]
        public void AKnownBridgeKeepsItsNumberRulesAndStateWhenTheMapIsFollowed()
        {
            var bridges = new MovableBridges();
            MovableBridgeSite a = MovableBridgeSite.Of(MovableKind.Bascule, "road:1:0", 0f, 8f, 0f, 0f, 60f, 12f, 5f, float.PositiveInfinity);
            MovableBridgeSite c = MovableBridgeSite.Of(MovableKind.Swing, "asset:3", 300f, 8f, 0f, 90f, 40f, 12f, 5f, float.PositiveInfinity);
            Assert.That(bridges.Sync(new[] { a, c }), Is.True);
            MovableBridge swing = bridges.All.Single(b => b.Site.Kind == MovableKind.Swing);
            swing.Rules = OpeningRules.RushHourBan();
            swing.Request(5, 20f);

            // The road was split: a new key, the same place.
            a.Key = "road:7:0";
            Assert.That(bridges.Sync(new[] { c, a }), Is.False);
            Assert.That(bridges.Count, Is.EqualTo(2));
            Assert.That(bridges.Find(swing.Id).Rules.Bans, Has.Count.EqualTo(2));
            Assert.That(bridges.Find(swing.Id).Requests.ContainsKey(5), Is.True);

            Assert.That(bridges.Sync(new[] { c }), Is.True, "the road bridge was pulled down");
            Assert.That(bridges.Count, Is.EqualTo(1));
            bridges.Sync(new[] { c, a });
            Assert.That(bridges.All.Max(b => b.Id), Is.EqualTo(3), "numbers are not reused");
        }

        [Test]
        public void TheBridgesAreSavedWhole()
        {
            var bridges = new MovableBridges();
            bridges.Sync(new[] { MovableBridgeSite.Of(MovableKind.VerticalLift, "road:1:0", 10f, 8f, -4f, 30f, 60f, 12f, 5f, 45f),
                MovableBridgeSite.Of(MovableKind.Bascule, "asset:2", 300f, 13.5f, 0f, 202.8f, 61f, 18f, 8.6f, 42.5f) });
            MovableBridge b = bridges.All[0];
            b.Rules = new OpeningRules { OnRequest = false, Timetable = { 600 }, TrainPriority = false };
            b.Request(3, 30f);
            for (int i = 0; i < 400; i++) bridges.Step(600);

            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true)) bridges.Write(w);
            stream.Position = 0;
            var read = new MovableBridges();
            using (var r = new BinaryReader(stream)) read.Read(r);

            var again = new MemoryStream();
            using (var w = new BinaryWriter(again)) read.Write(w);
            Assert.That(again.ToArray(), Is.EqualTo(stream.ToArray()), "the same bytes back");
            MovableBridge c = read.Find(b.Id);
            Assert.That(c.Phase, Is.EqualTo(b.Phase));
            Assert.That(c.Openness, Is.EqualTo(b.Openness));
            Assert.That(c.Rules.Timetable, Is.EqualTo(new[] { 600 }));
            Assert.That(float.IsPositiveInfinity(read.All[1].Site.OpenClearance), Is.False);
            Assert.That(read.NextId, Is.EqualTo(bridges.NextId));

            // Stepped on alike, the copy stays in step.
            for (int i = 0; i < 300; i++)
            {
                bridges.Step(600);
                read.Step(600);
            }

            Assert.That(read.Find(b.Id).Phase, Is.EqualTo(b.Phase));
            Assert.That(read.Find(b.Id).Openness, Is.EqualTo(b.Openness));
        }

        [Test]
        public void OpenStreetMapsMovableTagsAreRead()
        {
            Assert.That(OsmStreetTags.MovableOf("movable", "bascule"), Is.EqualTo(MovableKind.Bascule));
            Assert.That(OsmStreetTags.MovableOf("movable", "swing"), Is.EqualTo(MovableKind.Swing));
            Assert.That(OsmStreetTags.MovableOf("movable", "lift"), Is.EqualTo(MovableKind.VerticalLift));
            Assert.That(OsmStreetTags.MovableOf("movable", null), Is.EqualTo(MovableKind.Bascule));
            Assert.That(OsmStreetTags.MovableOf("yes", null), Is.EqualTo(MovableKind.None));
            Assert.That(OsmStreetTags.MovableOf(null, null), Is.EqualTo(MovableKind.None));
        }

        // ------------------------------------------------------------------ assets

        const string Asset = @"
id = ""test-bascule""
name = ""Test bascule""
type = ""landmark""
model = ""model.glb""
width_m = 30.0
depth_m = 120.0
height_m = 40.0

[movable]
kind = ""bascule""
span_m = 61.0
width_m = 18.0
closed_clearance_m = 8.6
open_clearance_m = 42.5
motion = 86.0
warning_s = 90
raise_s = 60
lower_s = 75
centre = [0.0, 13.5, 2.0]

[animation]
parts = [""bascule+z:bridge"", ""bascule-z:bridge""]
";

        [Test]
        public void AnAssetsMovableTableIsReadAndWrittenBack()
        {
            AssetDefinition a = AssetDefinition.Parse(Asset);
            Assert.That(a.Movable, Is.Not.Null);
            Assert.That(a.Movable.Kind, Is.EqualTo(MovableKind.Bascule));
            Assert.That(a.Movable.SpanMetres, Is.EqualTo(61.0));
            Assert.That(a.Movable.OpenClearance, Is.EqualTo(42.5f));
            Assert.That(a.Movable.LowerSeconds, Is.EqualTo(75));
            Assert.That(a.Animation.Parts.All(p => p.Driver == AnimationDriver.Bridge), Is.True, "the bridge driver");

            AssetDefinition again = AssetDefinition.Parse(a.ToToml());
            Assert.That(again.Movable.CentreZ, Is.EqualTo(2.0));
            Assert.That(again.Movable.Motion, Is.EqualTo(86.0));
            Assert.That(again.Movable.WarningSeconds, Is.EqualTo(90));

            // Standing at (100, 5, 200) turned a quarter right, the opening's middle is 2 m east of it.
            MovableBridgeSite s = a.Movable.SiteAt("asset:1", 100f, 5f, 200f, 90f);
            Assert.That(s.X, Is.EqualTo(102f).Within(1e-3f));
            Assert.That(s.Z, Is.EqualTo(200f).Within(1e-3f));
            Assert.That(s.Y, Is.EqualTo(18.5f).Within(1e-3f));
            Assert.That(s.Motion, Is.EqualTo(86f));
            Assert.That(s.Covers(102f + 30f, 200f), Is.True, "along the road (east) to the end of the opening");
            Assert.That(s.Covers(102f, 200f + 12f), Is.False, "beside the deck");
        }

        [Test]
        public void AWrongMovableTableIsRefused()
        {
            Assert.Throws<OpenSkylines.Core.Modding.ModException>(() => AssetDefinition.Parse(Asset.Replace(@"kind = ""bascule""", @"kind = ""drawbridge""")));
            Assert.Throws<OpenSkylines.Core.Modding.ModException>(() => AssetDefinition.Parse(Asset.Replace("open_clearance_m = 42.5", "open_clearance_m = 2.0")));
            Assert.Throws<OpenSkylines.Core.Modding.ModException>(() => AssetDefinition.Parse(Asset.Replace("span_m = 61.0\n", "")));
        }
    }
}
