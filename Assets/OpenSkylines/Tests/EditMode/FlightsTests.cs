using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Air;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Flight paths and planes as agents (issue #220): paths and the flying
    /// agent, the planes of core.europe-vehicles, approaches and climbs, whole
    /// visits from landing to take-off with the runway taken one plane at a
    /// time, the runway turned into the wind, saving, and the noise of the
    /// flight paths.
    /// </summary>
    public class FlightsTests
    {
        static readonly FlightBounds Bounds = new FlightBounds(-2000, -2000, 2000, 2000);

        static AircraftType Jet(uint key = 1) => new AircraftType { Key = key, FullId = "test/jet" };

        static AircraftType Turboprop(uint key = 2) => new AircraftType
        {
            Key = key, FullId = "test/turboprop", Wingspan = 27, Length = 27, TopSpeed = 510 / 3.6, Acceleration = 2.2, NoiseDb = 115, TurnaroundSeconds = 1200,
        };

        /// <summary>A 3 km runway along X at 10 m, four stands north of it facing north, a taxiway between.</summary>
        static Airfield Field(long id = 7)
        {
            var f = new Airfield(id);
            f.Runways.Add(new Runway(-1500, 0, 1500, 0, 10));
            foreach (double x in new[] { -150.0, -50.0, 50.0, 150.0 }) f.Stands.Add(new Stand(x, 10, 300, 0));
            f.Taxiway.Add(new FlightPoint(-1400, 10, 150));
            f.Taxiway.Add(new FlightPoint(1400, 10, 150));
            f.MovementsPerHour = 12;
            return f;
        }

        /// <summary><see cref="Field"/> with air routes every way, so approaches differ in length.</summary>
        static Airfield RoutedField()
        {
            Airfield f = Field();
            f.RouteBearings.AddRange(new[] { 0.0, 90.0, 180.0, 270.0 });
            return f;
        }

        [Test]
        public void APathIsSampledByDistanceWithItsHeadingAndClimb()
        {
            var path = new FlightPath(new[] { new FlightPoint(0, 0, 0), new FlightPoint(100, 0, 0), new FlightPoint(100, 100, 100) });
            Assert.That(path.Length, Is.EqualTo(100 + Math.Sqrt(2) * 100).Within(1e-9));
            FlightPose east = path.Sample(50);
            Assert.That(east.X, Is.EqualTo(50).Within(1e-9));
            Assert.That(east.Yaw, Is.EqualTo(Math.PI / 2).Within(1e-9), "heading east is 90° clockwise from north");
            Assert.That(east.Pitch, Is.EqualTo(0).Within(1e-9));
            FlightPose up = path.Sample(150);
            Assert.That(up.Yaw, Is.EqualTo(0).Within(1e-9), "heading north");
            Assert.That(up.Pitch, Is.EqualTo(Math.PI / 4).Within(1e-9));
            Assert.That(path.PointAt(-5), Is.EqualTo(path.Start));
            Assert.That(path.PointAt(1e9), Is.EqualTo(path.End));
        }

        [Test]
        public void RoundedCornersKeepTheEndsAndCutTheCorner()
        {
            var corners = new[] { new FlightPoint(0, 0, 0), new FlightPoint(1000, 0, 0), new FlightPoint(1000, 0, 1000) };
            FlightPath sharp = new FlightPath(corners), round = FlightPath.Rounded(corners, 300, 20);
            Assert.That(round.Start, Is.EqualTo(corners[0]));
            Assert.That(round.End, Is.EqualTo(corners[2]));
            Assert.That(round.Length, Is.LessThan(sharp.Length - 50));
            Assert.That(round.Count, Is.GreaterThan(10));
            // The heading turns a little at a time.
            double last = round.Sample(0).Yaw;
            for (double s = 10; s < round.Length; s += 10)
            {
                double yaw = round.Sample(s).Yaw;
                Assert.That(Math.Abs(yaw - last), Is.LessThan(0.35), $"at {s} m");
                last = yaw;
            }
        }

        [Test]
        public void TheFlyingAgentSpeedsUpAndSlowsInTimeForTheEnd()
        {
            var path = new FlightPath(new[] { new FlightPoint(0, 0, 0), new FlightPoint(2000, 0, 0) });
            var agent = new FlyingAgent();
            double top = 0;
            int steps = 0;
            while (!agent.Step(path, 0.1, 50, 5, 2, 2))
            {
                top = Math.Max(top, agent.Speed);
                Assert.That(++steps, Is.LessThan(100_000));
            }

            Assert.That(top, Is.EqualTo(50).Within(1e-6), "reaches its cruising speed");
            Assert.That(agent.Speed, Is.LessThanOrEqualTo(5.3), "and has slowed down for the end");
            Assert.That(agent.Distance, Is.EqualTo(path.Length));
        }

        [Test]
        public void TheAirlinersOfTheVehiclePackArePlanesButNotTheHelicopterOrTheBalloon()
        {
            string folder = PackageFolder("core.europe-vehicles");
            using ModPackage package = ModPackage.Open(folder);
            AssetCatalog catalog = AssetCatalog.Build(new[] { package }, new List<string>());
            List<AircraftType> planes = AircraftType.FromCatalog(catalog, new DateTime(2020, 6, 1).Subtract(new DateTime(1970, 1, 1)).Ticks / TimeSpan.TicksPerMillisecond);
            List<string> ids = planes.Select(p => p.FullId).ToList();
            Assert.That(ids, Has.Member("core.europe-vehicles/narrow-body-airliner"));
            Assert.That(ids, Has.Member("core.europe-vehicles/regional-turboprop"));
            Assert.That(ids, Has.No.Member("core.europe-vehicles/helicopter"));
            Assert.That(ids, Has.No.Member("core.europe-vehicles/hot-air-balloon"));

            AircraftType jet = planes.First(p => p.FullId.EndsWith("narrow-body-airliner", StringComparison.Ordinal));
            AircraftType prop = planes.First(p => p.FullId.EndsWith("regional-turboprop", StringComparison.Ordinal));
            Assert.That(jet.RotationSpeed, Is.InRange(70, 80), "about 145 knots");
            Assert.That(jet.TakeOffRun, Is.InRange(1200, 1600));
            Assert.That(jet.RunwayNeeded, Is.InRange(1500, 2200));
            Assert.That(prop.RunwayNeeded, Is.LessThan(jet.RunwayNeeded));
            Assert.That(jet.TurnaroundSeconds, Is.EqualTo(1800));
            Assert.That(jet.SoundPowerDb, Is.GreaterThan(prop.SoundPowerDb));
            Assert.That(jet.Suits(new Runway(0, 0, 0, 1200, 0)), Is.False, "a short airfield takes no jets");
            Assert.That(prop.Suits(new Runway(0, 0, 0, 1200, 0)), Is.True);

            // Before they were built, there are none.
            Assert.That(AircraftType.FromCatalog(catalog, 0), Is.Empty);
        }

        [Test]
        public void TheApproachComesInFromTheEdgeDownTheGlideSlope()
        {
            Airfield f = Field();
            Runway r = f.Runways[0];
            foreach (double bearing in new[] { 270.0, 90.0, 0.0, 180.0 })
            {
                FlightPath approach = FlightPlans.Approach(f, r, true, bearing, Bounds);
                FlightPoint start = approach.Start;
                Assert.That(Math.Max(Math.Abs(start.X), Math.Abs(start.Z)), Is.GreaterThan(2000), $"from {bearing}°: appears beyond the edge");
                Assert.That(start.Y, Is.LessThanOrEqualTo(10 + FlightPlans.RouteHeightM + 1e-6));
                Assert.That(approach.End.X, Is.EqualTo(-1500 + FlightPlans.AimPointM).Within(1e-6), "touches down on the aiming point");
                Assert.That(approach.End.Y, Is.EqualTo(10).Within(1e-6));
                // The last 4 km are straight down the 3° slope, along the runway.
                FlightPose final = approach.Sample(approach.Length - 2000);
                Assert.That(final.Pitch, Is.EqualTo(-3 * Math.PI / 180).Within(1e-3));
                Assert.That(final.Yaw, Is.EqualTo(Math.PI / 2).Within(1e-3));
                Assert.That(final.Z, Is.EqualTo(0).Within(1e-3));
                // It never climbs on the way in.
                for (double s = 100; s < approach.Length; s += 100)
                {
                    Assert.That(approach.PointAt(s).Y, Is.LessThanOrEqualTo(approach.PointAt(s - 100).Y + 1e-6), $"from {bearing}° at {s} m");
                }
            }
        }

        [Test]
        public void TheClimbLeavesStraightThenTurnsOntoTheRouteAndLeavesTheMap()
        {
            Airfield f = Field();
            Runway r = f.Runways[0];
            AircraftType jet = Jet();
            foreach (double bearing in new[] { 90.0, 0.0, 270.0 })
            {
                FlightPath climb = FlightPlans.Climb(r, true, jet, bearing, Bounds);
                Assert.That(climb.Start.Y, Is.EqualTo(10).Within(1e-6), "lifts off from the runway");
                Assert.That(climb.Start.X, Is.EqualTo(-1500 + 60 + jet.TakeOffRun).Within(1e-6));
                FlightPoint end = climb.End;
                Assert.That(Math.Max(Math.Abs(end.X), Math.Abs(end.Z)), Is.GreaterThan(2000 + FlightPlans.EdgeMarginM - 1));
                Assert.That(FlightPlans.BearingOf(end.X - r.Middle.X, end.Z - r.Middle.Z), Is.EqualTo(bearing).Within(25), $"leaves towards {bearing}°");
                for (double s = 100; s < climb.Length; s += 100)
                {
                    Assert.That(climb.PointAt(s).Y, Is.GreaterThanOrEqualTo(climb.PointAt(s - 100).Y - 1e-6), $"towards {bearing}° at {s} m");
                }

                Assert.That(climb.PointAt(1000).Y - 10, Is.InRange(60, 100), "climbs at about 8 %");
            }
        }

        [Test]
        public void TaxiingKeepsToTheTaxiwayAndEndsLinedUpOnTheStand()
        {
            Airfield f = Field();
            AircraftType jet = Jet();
            FlightPath taxi = FlightPlans.TaxiIn(f, f.Runways[0], true, jet, 2);
            Assert.That(taxi.End, Is.EqualTo(f.Stands[2].ParkedAt(jet)), "parked with its nose at the stop bar");
            Assert.That(f.Stands[2].ParkedAt(jet).Z, Is.EqualTo(300 - jet.Length / 2).Within(1e-9));
            Assert.That(taxi.Sample(taxi.Length - 1).Yaw, Is.EqualTo(0).Within(1e-6), "nose to the terminal");
            Assert.That(Enumerable.Range(0, taxi.Count).Any(i => Math.Abs(taxi[i].Z - 150) < 1), "along the taxiway");

            FlightPath push = FlightPlans.Pushback(f, f.Runways[0], true, jet, 2);
            Assert.That(push.Start, Is.EqualTo(f.Stands[2].ParkedAt(jet)));
            Assert.That(push.End.Z, Is.LessThan(300 - jet.Length), "pushed back off the stand");
            FlightPath outPath = FlightPlans.TaxiOut(f, f.Runways[0], true, jet, 2);
            Assert.That(outPath.Start, Is.EqualTo(push.End));
            Assert.That(outPath.End, Is.EqualTo(FlightPlans.HoldingPoint(f, f.Runways[0], true)));
            FlightPoint hold = outPath.End;
            Assert.That(hold.Z, Is.EqualTo(22.5 + FlightPlans.HoldingOffsetM).Within(1e-6), "holds beside the runway on the apron's side");
        }

        static void Run(AirTraffic traffic, IReadOnlyList<Airfield> fields, IReadOnlyList<AircraftType> types, double seconds, double dt = 0.5,
            Action<AirTraffic> check = null, double upX = 0, double upZ = 0, double wind = 0)
        {
            for (double t = 0; t < seconds; t += dt)
            {
                traffic.Step(dt, fields, types, Bounds, upX, upZ, wind);
                check?.Invoke(traffic);
            }
        }

        [Test]
        public void PlanesLandTurnRoundAndTakeOffOneAtATimeOnTheRunway()
        {
            var fields = new[] { RoutedField() };
            var types = new[] { Jet(), Turboprop() };
            var traffic = new AirTraffic { Seed = 42 };
            var seenPhases = new HashSet<FlightPhase>();
            int most = 0;
            long landings = 0;
            double lastTouchdown = double.NegativeInfinity, closest = double.PositiveInfinity;
            Run(traffic, fields, types, 3 * 3600, 0.5, t =>
            {
                if (t.Landings != landings)
                {
                    landings = t.Landings;
                    closest = Math.Min(closest, t.Clock - lastTouchdown);
                    lastTouchdown = t.Clock;
                }

                Assert.That(t.Aircraft.Count(a => a.OnRunway), Is.LessThanOrEqualTo(1), $"at {t.Clock} s: one plane on the runway at a time");
                var stands = t.Aircraft.Where(a => a.HoldsStand).Select(a => a.Stand).ToList();
                Assert.That(stands.Distinct().Count(), Is.EqualTo(stands.Count), $"at {t.Clock} s: one plane to a stand");
                foreach (Aircraft a in t.Aircraft) seenPhases.Add(a.Phase);
                most = Math.Max(most, t.Aircraft.Count);
            });

            Assert.That(traffic.Landings, Is.GreaterThanOrEqualTo(8), "about six landings an hour");
            Assert.That(traffic.TakeOffs, Is.GreaterThanOrEqualTo(6));
            Assert.That(closest, Is.GreaterThan(90), "arrivals by routes of different lengths still touch down well apart");
            Assert.That(most, Is.LessThanOrEqualTo(4 + 6), "no more planes than stands and a few on their way");
            foreach (FlightPhase phase in Enum.GetValues(typeof(FlightPhase)).Cast<FlightPhase>())
            {
                Assert.That(seenPhases, Has.Member(phase));
            }

            // Every plane is somewhere sensible: on the airport or flying.
            Airfield f = fields[0];
            foreach (Aircraft a in traffic.Aircraft)
            {
                FlightPose p = a.PoseOn(f);
                if (!a.Airborne) Assert.That(p.Y, Is.EqualTo(10).Within(1e-6), a.ToString());
                if (!a.Airborne) Assert.That(Math.Abs(p.X), Is.LessThanOrEqualTo(1500 + 1e-6), a.ToString());
            }
        }

        [Test]
        public void TheRunwayIsTurnedIntoTheWind()
        {
            var fields = new[] { Field() };
            var types = new[] { Jet() };
            var traffic = new AirTraffic();
            traffic.Step(0.5, fields, types, Bounds);
            Assert.That(traffic.StateOf(7).Runways[0].FromA, Is.True);
            // Wind from the west (towards -X): rolling west to east (from A) has it behind.
            Run(traffic, fields, types, 4 * 3600, 1, null, -1, 0, 8);
            Assert.That(traffic.StateOf(7).Runways[0].FromA, Is.False, "turned round: from B, heading west into the westerly");
            int before = (int)traffic.TakeOffs;
            var westbound = new List<double>();
            Run(traffic, fields, types, 3600, 1, t =>
            {
                foreach (Aircraft a in t.Aircraft)
                {
                    if (a.Phase == FlightPhase.TakeOffRoll) westbound.Add(a.PoseOn(fields[0]).Yaw);
                }
            }, -1, 0, 8);
            Assert.That(traffic.TakeOffs, Is.GreaterThan(before));
            Assert.That(westbound, Is.Not.Empty);
            foreach (double yaw in westbound) Assert.That(Math.Abs(Math.Abs(yaw) - Math.PI / 2), Is.LessThan(1e-3));
            Assert.That(westbound.All(y => y < 0), Is.True, "they take off heading west, into the wind");
        }

        static byte[] Bytes(AirTraffic t)
        {
            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream)) t.Write(w);
            return stream.ToArray();
        }

        [Test]
        public void ALoadedGameFliesOnExactlyAsTheSavedOne()
        {
            var fields = new[] { Field() };
            var types = new[] { Jet(), Turboprop() };
            var a = new AirTraffic { Seed = 3 };
            Run(a, fields, types, 2400);
            byte[] saved = Bytes(a);
            var b = new AirTraffic();
            using (var r = new BinaryReader(new MemoryStream(saved))) b.Read(r, AirTraffic.FormatVersion);
            Assert.That(Bytes(b), Is.EqualTo(saved));
            Assert.That(b.Aircraft.Count, Is.EqualTo(a.Aircraft.Count));
            Run(a, fields, types, 1800);
            Run(b, fields, types, 1800);
            Assert.That(Bytes(b), Is.EqualTo(Bytes(a)));
            Assert.That(a.Landings + a.TakeOffs, Is.GreaterThan(0));
        }

        [Test]
        public void TheSameCityFliesTheSameAndAnotherSeedDifferently()
        {
            var fields = new[] { Field() };
            var types = new[] { Jet(), Turboprop() };
            var a = new AirTraffic { Seed = 9 };
            var b = new AirTraffic { Seed = 9 };
            var c = new AirTraffic { Seed = 10 };
            Run(a, fields, types, 1800);
            Run(b, fields, types, 1800);
            Run(c, fields, types, 1800);
            Assert.That(Bytes(b), Is.EqualTo(Bytes(a)));
            Assert.That(Bytes(c), Is.Not.EqualTo(Bytes(a)));
        }

        [Test]
        public void PlanesGoWithTheirAirportAndNoneUseARunwayTooShort()
        {
            var fields = new List<Airfield> { Field() };
            var types = new[] { Jet() };
            var traffic = new AirTraffic();
            Run(traffic, fields, types, 600);
            Assert.That(traffic.Aircraft, Is.Not.Empty);
            fields.Clear();
            traffic.Step(0.5, fields, types, Bounds);
            Assert.That(traffic.Aircraft, Is.Empty);
            Assert.That(traffic.States, Is.Empty);

            Airfield strip = Field(8);
            strip.Runways[0] = new Runway(-600, 0, 600, 0, 10);
            fields.Add(strip);
            Run(traffic, fields, types, 1800);
            Assert.That(traffic.Aircraft, Is.Empty, "a 1.2 km strip takes no jets");
        }

        [Test]
        public void AnAirportTakesOnlyThePlanesItIsBuiltFor()
        {
            Airfield f = Field();
            f.Aircraft.Add("test/turboprop");
            var traffic = new AirTraffic { Seed = 1 };
            var seen = new HashSet<string>();
            Run(traffic, new[] { f }, new[] { Jet(), Turboprop() }, 2 * 3600, 1, t =>
            {
                foreach (Aircraft a in t.Aircraft) seen.Add(a.Type.FullId);
            });
            Assert.That(seen, Is.EquivalentTo(new[] { "test/turboprop" }));
            Assert.That(f.Takes(Jet()), Is.False);
            Assert.That(new Airfield(1).Takes(Jet()), Is.True, "no list: any plane whose runs fit");
        }

        [Test]
        public void TakeOffsAndLandingsAreHeardAlongTheFlightPaths()
        {
            var fields = new[] { Field() };
            var types = new[] { Jet() };
            var traffic = new AirTraffic { Seed = 5 };
            Run(traffic, fields, types, 2 * 3600, 1);
            Assert.That(traffic.TakeOffs, Is.GreaterThan(0));
            var lines = new List<NoiseLine>();
            traffic.NoiseLines(lines);
            Assert.That(lines, Is.Empty, "nothing heard before the noise is folded in");

            traffic.FoldNoise();
            traffic.NoiseLines(lines);
            Assert.That(lines, Is.Not.Empty);
            Assert.That(lines.All(l => l.HasHeights && l.Y0 <= 10 + AirTraffic.NoiseCeilingM + 1 && !float.IsNaN(l.PowerDb)), Is.True);

            var layers = new NumberLayerSet(-2000f, -2000f, 4000f, 4000f, 8f);
            TrafficNoise.Build(lines, TrafficNoise.Field(layers), null);
            float beside = TrafficNoise.LevelAt(layers, 0f, 100f);
            float far = TrafficNoise.LevelAt(layers, 0f, 1500f);
            Assert.That(beside, Is.GreaterThan(TrafficNoise.QuietDb), "loud beside the runway");
            Assert.That(far, Is.LessThan(beside));
        }

        static string PackageFolder(string id)
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    string candidate = Path.Combine(d, "Assets", "StreamingAssets", "Packages", id);
                    if (Directory.Exists(candidate)) return candidate;
                }
            }

            Assert.Fail($"{id} not found");
            return null;
        }
    }
}
