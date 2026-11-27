using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Tests
{
    /// <summary>The Unity-free parts of underground stations (issue #203): the box, its stair heads, the walk down and the price.</summary>
    public class UndergroundStationTests
    {
        static TransportFacilityType Station => TransportCatalog.Type("rail.station.underground");

        [Test]
        public void TheCatalogueHasAnUndergroundRailStation()
        {
            TransportFacilityType t = Station;
            Assert.That(t, Is.Not.Null);
            Assert.That(t.IsUndergroundStation, Is.True);
            Assert.That(t.IsStop && t.IsRail, Is.True, "trains call there like at any rail station");
            Assert.That(t.IsUnderground, Is.False, "not an underground car park");
            Assert.That(t.PlatformMetres, Is.GreaterThan(0f));
            Assert.That(TransportRules.Default().Cost(t.CostKey).FixedCents, Is.GreaterThan(0), "the ruleset prices its fit-out");
            Assert.That(TransportCatalog.Type("rail.station").IsUndergroundStation, Is.False);
        }

        [Test]
        public void TheTrackMustLieDeepEnoughButNotTooDeep()
        {
            Assert.That(UndergroundStations.MinRailDepth, Is.EqualTo(9f).Within(1e-4f), "platform level 6 m, roof 1 m, 2 m of cover");
            Assert.That(UndergroundStations.DepthProblem(8.9f), Is.Not.Null);
            Assert.That(UndergroundStations.DepthProblem(9f), Is.Null);
            Assert.That(UndergroundStations.DepthProblem(30f), Is.Null);
            Assert.That(UndergroundStations.DepthProblem(61f), Is.Not.Null);
            Assert.That(UndergroundStations.HasConcourse(13.9f), Is.False, "too shallow for a ticket hall over the platforms");
            Assert.That(UndergroundStations.HasConcourse(14f), Is.True);
        }

        [Test]
        public void TheBoxIsDugRoundTheTrack()
        {
            const float ground = 50f;
            // Shallow: platforms only. Deep: a concourse over them.
            Assert.That(UndergroundStations.BoxTop(40f, ground), Is.EqualTo(47f).Within(1e-4f));
            Assert.That(UndergroundStations.BoxTop(30f, ground), Is.EqualTo(42f).Within(1e-4f));
            Assert.That(UndergroundStations.BoxBottom(30f), Is.EqualTo(27.5f).Within(1e-4f));
            Assert.That(UndergroundStations.BoxTop(30f, ground), Is.LessThanOrEqualTo(ground - UndergroundStations.RoofCover));

            Assert.That(UndergroundStations.BoxLength(120f), Is.EqualTo(150f).Within(1e-4f));
            Assert.That(UndergroundStations.BoxWidth(4f), Is.EqualTo(23f).Within(1e-4f), "two tracks, a platform each side and the walls");

            UndergroundVolume v = UndergroundStations.Volume(7, 100f, 200f, new Vector2(1f, 0f), 150f, 23f, 30f, ground);
            Assert.That(v.Owner, Is.EqualTo(new UndergroundOwner(UndergroundKind.Station, 7, UndergroundStations.BoxDetail)));
            Assert.That(v.Top, Is.EqualTo(42f).Within(1e-3f));
            Assert.That(v.Bottom, Is.EqualTo(27.5f).Within(1e-3f));
            Assert.That(v.Length, Is.EqualTo(150f).Within(1e-3f), "along the track");
            Assert.That(v.HalfWidth, Is.EqualTo(11.5f).Within(1e-3f));

            UndergroundVolume shaft = UndergroundStations.EntranceVolume(7, 0f, 0f, 0f, ground, 42f);
            Assert.That(shaft.Top, Is.EqualTo(ground).Within(1e-3f));
            Assert.That(shaft.Bottom, Is.EqualTo(42f).Within(1e-3f), "down to the box's roof, deeper than the stairs");
            Assert.That(UndergroundStations.EntranceVolume(7, 0f, 0f, 0f, ground, 47f).Bottom, Is.EqualTo(ground - UndergroundStations.EntranceDepth).Within(1e-3f));
        }

        [Test]
        public void TheBoxBlocksOtherWorksAndMovesTheLinesInItsWay()
        {
            var box = new List<UndergroundVolume> { UndergroundStations.Volume(-1, 0f, 0f, new Vector2(1f, 0f), 150f, 23f, 30f, 50f) };
            var carPark = UndergroundVolume.Box(new UndergroundOwner(UndergroundKind.CarPark, 3), 40f, 0f, Vector2.UnitY, 20f, 20f, 50f, 40f);
            var pipe = UndergroundVolume.Line(new UndergroundOwner(UndergroundKind.UtilityLine, 4, 1), new Vector3(0f, 41.5f, -40f), new Vector3(0f, 41.5f, 40f), 0.5f);

            ClashVerdict blocked = ClashCheck.Judge(box, new[] { carPark }, UndergroundKind.Station);
            Assert.That(blocked.Blocked, Is.True);
            Assert.That(blocked.BlockedBy.Kind, Is.EqualTo(UndergroundKind.CarPark));

            ClashVerdict moved = ClashCheck.Judge(box, new[] { pipe }, UndergroundKind.Station);
            Assert.That(moved.Blocked, Is.False);
            Assert.That(moved.Relocated, Is.GreaterThanOrEqualTo(1));
            Assert.That(moved.RelocateCents, Is.GreaterThan(0));
        }

        [Test]
        public void StairHeadsGoNearEachEndBesideTheBoxPreferredSideFirst()
        {
            (List<StationEntranceSpot> minus, List<StationEntranceSpot> plus) =
                UndergroundStations.EntranceCandidates(0f, 0f, new Vector2(1f, 0f), 150f, 23f, 1);
            Assert.That(minus.Count, Is.EqualTo(UndergroundStations.EntranceSetOuts.Length * 2));
            Assert.That(plus.Count, Is.EqualTo(minus.Count));

            StationEntranceSpot first = plus[0];
            Assert.That(first.End, Is.EqualTo(1));
            Assert.That(first.Side, Is.EqualTo(1), "the side asked for first");
            Assert.That(first.X, Is.EqualTo(75f - UndergroundStations.EntranceInset).Within(1e-3f));
            // Along +X, the left (+1 side) is +Z.
            Assert.That(first.Z, Is.EqualTo(11.5f + UndergroundStations.EntranceSetOuts[0]).Within(1e-3f));
            Assert.That(plus[1].Side, Is.EqualTo(-1));
            Assert.That(plus[1].Z, Is.LessThan(0f));
            // Each faces out along the track: people come in from the street end.
            Assert.That(System.Math.Sin(first.Yaw), Is.EqualTo(1.0).Within(1e-4));
            Assert.That(System.Math.Sin(minus[0].Yaw), Is.EqualTo(-1.0).Within(1e-4));
            Assert.That(minus[0].X, Is.EqualTo(-(75f - UndergroundStations.EntranceInset)).Within(1e-3f));

            (List<StationEntranceSpot> otherSide, _) = UndergroundStations.EntranceCandidates(0f, 0f, new Vector2(1f, 0f), 150f, 23f, -1);
            Assert.That(otherSide[0].Side, Is.EqualTo(-1));
        }

        [Test]
        public void TheWalkDownTakesLongerTheDeeperTheTrack()
        {
            (float level, float climb) = UndergroundStations.Route(63f, 14.5f, 120f, 15f);
            Assert.That(level, Is.EqualTo(3f + 30f + 14.5f).Within(1e-3f), "to the platform's end, a quarter along it, and across");
            Assert.That(climb, Is.EqualTo(15f - UndergroundStations.PlatformHeight).Within(1e-3f));

            float shallow = UndergroundStations.InsideSeconds(level, UndergroundStations.Route(63f, 14.5f, 120f, 10f).climb);
            float deep = UndergroundStations.InsideSeconds(level, UndergroundStations.Route(63f, 14.5f, 120f, 30f).climb);
            Assert.That(deep, Is.GreaterThan(shallow));
            Assert.That(shallow, Is.InRange(60f, 120f), "a minute or two from the street to a shallow platform");
            Assert.That(UndergroundStations.InsideSeconds(0f, 0f), Is.EqualTo(UndergroundStations.GateSeconds));
        }

        [Test]
        public void ThePriceIsTheFitOutTheBoxAndTheStairHeads()
        {
            long volume = UndergroundStations.BoxVolumeM3(150f, 23f, 42f, 27.5f);
            Assert.That(volume, Is.EqualTo(50_025));
            long dry = UndergroundStations.BuildCostCents(2_500_000_000, volume, 2, 10_000);
            Assert.That(dry, Is.EqualTo(2_500_000_000 + volume * UndergroundStations.BoxPerM3Cents + 2 * UndergroundStations.EntranceCents));
            Assert.That(UndergroundStations.BuildCostCents(2_500_000_000, volume, 2, 24_000), Is.GreaterThan(dry), "dearer in hard rock");
            Assert.That(UndergroundStations.BuildCostCents(2_500_000_000, volume, 1, 10_000), Is.LessThan(dry));
            // Some 50 to 150 million euros: real cut and cover metro stations.
            Assert.That(dry / 100, Is.InRange(50_000_000L, 150_000_000L));
        }

        static TransitGraph TwoStops()
        {
            var g = new TransitGraph();
            g.AddStop(1, 0f, 0f);
            g.AddStop(2, 3000f, 0f);
            var def = new TransitLine { Id = 1, Mode = TransitMode.Metro, Shape = LineShape.TwoWay };
            def.Outbound.AddRange(new long[] { 1, 2 });
            int n = def.RoundStops().Count;
            g.AddLine(TransitGraph.Line.Of(def, Enumerable.Repeat(180f, n).ToList(), Enumerable.Repeat(3000f, n).ToList(), 300));
            return g;
        }

        [Test]
        public void PassengersWalkToAStairHeadAndDownToThePlatform()
        {
            TransitGraph g = TwoStops();
            const float inside = 90f;
            // The stair heads of stop 1 stand 600 m either side of its middle (a long box, for the test).
            g.SetEntrances(1, new[] { new TransitGraph.StopEntrance(-600f, 0f, inside), new TransitGraph.StopEntrance(600f, 0f, inside) });
            TransitGraph.Stop stop = g.StopOf(1);
            Assert.That(stop.InsideSeconds, Is.EqualTo(inside));

            float seconds = stop.AccessSeconds(-650f, 0f, out float metres);
            Assert.That(metres, Is.EqualTo(50f).Within(1e-3f), "measured to the nearer stair head, not the platform's middle");
            Assert.That(seconds, Is.EqualTo(JourneyPlanner.WalkSeconds(50f) + inside).Within(1e-3f));

            var planner = new JourneyPlanner(g);
            // 1 250 m from the middle: beyond a metro stop's 900 m reach, but 650 m from a stair head.
            Journey journey = planner.Plan(-1250f, 0f, 3000f, 100f);
            Assert.That(journey, Is.Not.Null);
            Assert.That(journey.AccessSeconds, Is.EqualTo(JourneyPlanner.WalkSeconds(650f) + inside).Within(1e-2f));

            // Without stair heads the same trip is out of reach.
            Assert.That(new JourneyPlanner(TwoStops()).Plan(-1250f, 0f, 3000f, 100f), Is.Null);
        }

        [Test]
        public void GettingOffUndergroundTakesTheWalkUpToo()
        {
            TransitGraph g = TwoStops();
            g.SetEntrances(2, new[] { new TransitGraph.StopEntrance(3000f, 50f, 120f) });
            Journey journey = new JourneyPlanner(g).Plan(0f, 0f, 3000f, 100f);
            Assert.That(journey, Is.Not.Null);
            Assert.That(journey.EgressSeconds, Is.EqualTo(JourneyPlanner.WalkSeconds(50f) + 120f).Within(1e-2f));
        }

        [Test]
        public void MergedGraphsKeepTheStairHeads()
        {
            TransitGraph g = TwoStops();
            g.SetEntrances(1, new[] { new TransitGraph.StopEntrance(10f, 0f, 60f) });
            TransitGraph merged = PeopleMovers.Merge(g, new TransitGraph[0]);
            Assert.That(merged.StopOf(1).Entrances.Count, Is.EqualTo(1));
            Assert.That(merged.StopOf(2).Entrances.Count, Is.EqualTo(0));
        }

        // A box for two tracks (4 m each side of the middle) with the rails 20 m down, along x.
        static UndergroundVolume ThroughBox => UndergroundStations.Volume(3, 0f, 0f, new Vector2(1f, 0f), 150f, UndergroundStations.BoxWidth(4f), 30f, 50f);

        static List<Vector3> Route(params Vector3[] points) => points.ToList();

        [Test]
        public void ARailwayMayRunThroughAStationAtItsRails()
        {
            UndergroundVolume box = ThroughBox;
            Assert.That(UndergroundStations.RailLevelOf(box), Is.EqualTo(30f).Within(1e-3f));
            Assert.That(UndergroundStations.TrackRoomHalf(box), Is.EqualTo(4f).Within(1e-3f));

            // Straight through along the platforms, at the rails: the station's own track.
            Assert.That(UndergroundStations.RunsThrough(box, Route(new Vector3(-300f, 30f, 0f), new Vector3(300f, 30f, 0f)), 4f), Is.True);
            // Extended from track that ends in the station, and drawn by hand a little off the middle.
            Assert.That(UndergroundStations.RunsThrough(box, Route(new Vector3(0f, 30f, 0f), new Vector3(-400f, 32f, 0f)), 4f), Is.True);
            Assert.That(UndergroundStations.RunsThrough(box, Route(new Vector3(-300f, 30.5f, 0.8f), new Vector3(300f, 30.5f, 0.8f)), 4f), Is.True);
            // Never inside: nothing to say.
            Assert.That(UndergroundStations.RunsThrough(box, Route(new Vector3(-300f, 30f, 60f), new Vector3(300f, 30f, 60f)), 4f), Is.True);
        }

        [Test]
        public void ARailwayMayNotRunIntoAStationsWallsOrPlatforms()
        {
            UndergroundVolume box = ThroughBox;
            // Too high or low: through the roof or the floor.
            Assert.That(UndergroundStations.RunsThrough(box, Route(new Vector3(-300f, 33f, 0f), new Vector3(300f, 33f, 0f)), 4f), Is.False);
            Assert.That(UndergroundStations.RunsThrough(box, Route(new Vector3(-300f, 28f, 0f), new Vector3(300f, 28f, 0f)), 4f), Is.False);
            // Along a platform, or across the box.
            Assert.That(UndergroundStations.RunsThrough(box, Route(new Vector3(-300f, 30f, 8f), new Vector3(300f, 30f, 8f)), 4f), Is.False);
            Assert.That(UndergroundStations.RunsThrough(box, Route(new Vector3(0f, 30f, -100f), new Vector3(0f, 30f, 100f)), 4f), Is.False);
            // Clipping a corner without a sample point inside still counts.
            Assert.That(UndergroundStations.RunsThrough(box, Route(new Vector3(60f, 30f, -20f), new Vector3(90f, 30f, 10f)), 1.5f), Is.False);
            // Four tracks do not fit between the platforms of a two-track station.
            Assert.That(UndergroundStations.RunsThrough(box, Route(new Vector3(-300f, 30f, 0f), new Vector3(300f, 30f, 0f)), 8f), Is.False);
        }

        [Test]
        public void ThePlatformsStandEitherSideOfTheTracks()
        {
            UndergroundVolume[] platforms = UndergroundStations.Platforms(3, 0f, 0f, new Vector2(1f, 0f), 120f, UndergroundStations.BoxWidth(4f), 30f);
            Assert.That(platforms.Length, Is.EqualTo(2));
            UndergroundVolume box = ThroughBox;
            foreach (UndergroundVolume p in platforms)
            {
                Assert.That(p.Owner, Is.EqualTo(new UndergroundOwner(UndergroundKind.Station, 3, UndergroundStations.PlatformDetail)));
                Assert.That(p.Length, Is.EqualTo(120f).Within(1e-3f));
                Assert.That(p.Top, Is.EqualTo(30f + UndergroundStations.PlatformHeight).Within(1e-3f));
                float across = System.Math.Abs((p.A.Z + p.B.Z) * 0.5f);
                Assert.That(across, Is.EqualTo(4f + UndergroundStations.PlatformGap + UndergroundStations.PlatformWidth * 0.5f).Within(1e-3f));
                Assert.That(across + p.HalfWidth, Is.LessThanOrEqualTo(box.HalfWidth - UndergroundStations.Wall + 1e-3f), "inside the walls");
                Assert.That(p.Bottom, Is.GreaterThanOrEqualTo(box.Bottom), "on the box's floor");
            }

            Assert.That((platforms[0].A.Z + platforms[0].B.Z) * (platforms[1].A.Z + platforms[1].B.Z), Is.LessThan(0f), "one each side");
        }
    }
}
