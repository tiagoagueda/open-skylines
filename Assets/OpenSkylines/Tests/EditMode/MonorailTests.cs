using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Monorails (issue #199): the beam round its bends and up its piers over
    /// the ground, what a line costs, the trains going out and back, and the
    /// line in the journey planner beside the other people movers.
    /// </summary>
    public class MonorailTests
    {
        static MonorailType Straddle => MonorailCatalog.Type(MonorailCatalog.Straddle);
        static MonorailType Suspended => MonorailCatalog.Type(MonorailCatalog.Suspended);

        static float Flat(float x, float z) => 0f;

        // A hill 25 m high and about 300 m across, in the middle of a line along +Z from 0 to 2000.
        static float Hill(float x, float z) => 25f * (float)Math.Exp(-Math.Pow((z - 1000f) / 150f, 2));

        static MonorailWaypoint S(float x, float z) => new MonorailWaypoint(x, z, true);
        static MonorailWaypoint Via(float x, float z) => new MonorailWaypoint(x, z, false);

        static MonorailLayout Plan(Func<float, float, float> ground, params MonorailWaypoint[] points) =>
            MonorailLayout.Plan(Straddle, points, ground);

        [Test]
        public void ItIsItsOwnModeOnABeam()
        {
            Assert.That(TransitModes.GuidewayOf(TransitMode.Monorail), Is.EqualTo(Guideway.Beam));
            Assert.That(TransitModes.WalkReachMetres(TransitMode.Monorail), Is.EqualTo(900f));
            Assert.That(TrainRoutes.KindOf(TransitMode.Monorail), Is.Null, "no train runs on a monorail's beam");
            Assert.That(LineKinds.Name(TransitMode.Monorail), Is.EqualTo("Monorail line"));
            Assert.That(LineKinds.TryParse("monorail", out TransitMode _), Is.False, "the bus line tool does not draw monorails");
            foreach (MonorailType t in MonorailCatalog.Types)
            {
                Assert.That(MonorailCatalog.Type(t.Id), Is.SameAs(t));
                Assert.That(t.StationLength, Is.GreaterThanOrEqualTo(t.TrainLengthM), t.Id + ": a train fits its platforms");
                Assert.That(t.MinStationSpacing, Is.GreaterThanOrEqualTo(t.StationLength), t.Id);
            }

            Assert.That(Suspended.Suspended, Is.True);
            Assert.That(Straddle.Suspended, Is.False);
            Assert.That(MonorailCatalog.Type("monorail.nothing"), Is.Null);
        }

        [Test]
        public void AStraightLineOnFlatGroundStandsOnEvenPiers()
        {
            MonorailLayout layout = Plan(Flat, S(0f, 0f), S(0f, 1000f));
            Assert.That(layout.Ok, Is.True, layout.Problem);
            Assert.That(layout.Stations, Is.EqualTo(2));
            Assert.That(layout.SectionMetres.Count, Is.EqualTo(1));
            Assert.That(layout.BeamMetres, Is.EqualTo(1000f).Within(0.5f));
            Assert.That(layout.Piers, Is.EqualTo((int)Math.Ceiling(1000f / Straddle.MaxSpanM) - 1));
            Assert.That(layout.Supports[0].Station, Is.True);
            Assert.That(layout.Supports[layout.Supports.Count - 1].Station, Is.True);
            for (int i = 1; i < layout.Supports.Count; i++)
            {
                Assert.That(layout.Supports[i].Z - layout.Supports[i - 1].Z, Is.LessThanOrEqualTo(Straddle.MaxSpanM + 0.01f));
                Assert.That(layout.Supports[i].Y, Is.EqualTo(Straddle.BeamHeightM).Within(0.001f));
            }

            Assert.That(layout.PierMetres, Is.EqualTo(layout.Piers * Straddle.BeamHeightM).Within(0.1f));
        }

        [Test]
        public void BendsAreRoundedOnTheLeastRadius()
        {
            // A right angle at (0, 600): two legs of 600 m, cut by a quarter circle of 100 m radius.
            MonorailLayout layout = Plan(Flat, S(0f, 0f), Via(0f, 600f), S(600f, 600f));
            Assert.That(layout.Ok, Is.True, layout.Problem);
            float r = Straddle.MinCurveRadiusM;
            float expected = 1200f - 2f * r + (float)(Math.PI / 2) * r;
            Assert.That(layout.BeamMetres, Is.EqualTo(expected).Within(1f));
            Assert.That(layout.Stations, Is.EqualTo(2));

            // Every point of the curve is the radius from its centre (100, 500).
            int onCurve = 0;
            foreach (MonorailSupport s in layout.Supports)
            {
                if (s.Z > 500.01f && s.X < 99.99f)
                {
                    float d = (float)Math.Sqrt((s.X - 100f) * (s.X - 100f) + (s.Z - 500f) * (s.Z - 500f));
                    Assert.That(d, Is.EqualTo(r).Within(0.15f), "piers between the curve's points stand on its chords");
                    onCurve++;
                }
            }

            Assert.That(onCurve, Is.GreaterThan(5));
        }

        [Test]
        public void TheBeamClimbsGentlyOverAHillAndKeepsItsHeight()
        {
            MonorailLayout layout = Plan(Hill, S(0f, 0f), S(0f, 2000f));
            Assert.That(layout.Ok, Is.True, layout.Problem);
            List<MonorailSupport> s = layout.Supports;
            for (int i = 1; i < s.Count; i++)
            {
                float run = s[i].Z - s[i - 1].Z;
                Assert.That(Math.Abs(s[i].Y - s[i - 1].Y), Is.LessThanOrEqualTo(run * Straddle.MaxGradient + 0.01f), "gradient at " + i);

                // Between the piers the beam keeps its height over the ground.
                for (int k = 0; k <= 10; k++)
                {
                    float t = k / 10f;
                    float z = s[i - 1].Z + run * t;
                    float beam = s[i - 1].Y + (s[i].Y - s[i - 1].Y) * t;
                    Assert.That(beam - Hill(0f, z), Is.GreaterThanOrEqualTo(Straddle.BeamHeightM - 0.1f), "clearance at z = " + z);
                }

                if (s[i].Pier)
                {
                    Assert.That(s[i].Y - Hill(s[i].X, s[i].Z), Is.LessThanOrEqualTo(Straddle.MaxPierHeightM + 0.01f));
                }
            }

            // The top of the hill is 25 m up, so the beam rises at least that far, and further than the plain height from the stations.
            float highest = float.MinValue;
            foreach (MonorailSupport p in s) highest = Math.Max(highest, p.Y);
            Assert.That(highest, Is.GreaterThanOrEqualTo(25f + Straddle.BeamHeightM - 0.5f));
        }

        [Test]
        public void TheSamePointsOnTheSameGroundGiveTheSameBeam()
        {
            MonorailLayout a = Plan(Hill, S(0f, 0f), Via(0f, 900f), S(400f, 1500f), S(800f, 2100f));
            MonorailLayout b = Plan(Hill, S(0f, 0f), Via(0f, 900f), S(400f, 1500f), S(800f, 2100f));
            Assert.That(a.Ok, Is.True, a.Problem);
            Assert.That(a.Supports.Count, Is.EqualTo(b.Supports.Count));
            for (int i = 0; i < a.Supports.Count; i++)
            {
                Assert.That(a.Supports[i].X, Is.EqualTo(b.Supports[i].X));
                Assert.That(a.Supports[i].Y, Is.EqualTo(b.Supports[i].Y));
                Assert.That(a.Supports[i].Z, Is.EqualTo(b.Supports[i].Z));
                Assert.That(a.Supports[i].Pier, Is.EqualTo(b.Supports[i].Pier));
            }

            Assert.That(a.Stations, Is.EqualTo(3));
            Assert.That(a.SectionMetres.Count, Is.EqualTo(2));
        }

        [Test]
        public void ImpossibleLinesSayWhy()
        {
            Assert.That(Plan(Flat, S(0f, 0f)).Problem, Is.Not.Null, "one station");
            Assert.That(Plan(Flat, S(0f, 0f), Via(0f, 1000f)).Problem, Is.Not.Null, "does not end at a station");
            Assert.That(Plan(Flat, S(0f, 0f), S(0f, 100f)).Problem, Is.Not.Null, "stations too close");
            Assert.That(Plan(Flat, S(0f, 0f), S(0f, 9000f)).Problem, Is.Not.Null, "too far apart");
            Assert.That(Plan(Flat, S(0f, 0f), Via(0f, 1000f), S(0f, 300f)).Problem, Is.Not.Null, "turning back on itself");
            Assert.That(Plan(Flat, S(0f, 0f), S(0f, 600f), S(600f, 600f)).Problem, Is.Not.Null, "a station on a right-angle bend");
            Assert.That(Plan(Flat, S(0f, 0f), Via(0f, 500f), S(80f, 500f)).Problem, Is.Not.Null, "a bend too tight for the legs");

            var many = new List<MonorailWaypoint>();
            for (int i = 0; i <= Straddle.MaxStations; i++) many.Add(S(0f, i * 500f));
            Assert.That(MonorailLayout.Plan(Straddle, many, Flat).Problem, Is.Not.Null, "too many stations");
            Assert.That(MonorailLayout.Plan(null, many, Flat).Problem, Is.Not.Null, "no type");

            // A gorge 120 m deep and 600 m across: no pier is that tall.
            MonorailLayout gorge = Plan((x, z) => z > 300f && z < 900f ? -120f : 0f, S(0f, 0f), S(0f, 1200f));
            Assert.That(gorge.Ok, Is.False);
            Assert.That(gorge.ProblemSection, Is.EqualTo(0));

            // The problem names the section it is in.
            MonorailLayout second = Plan((x, z) => z > 1500f && z < 2100f ? -120f : 0f, S(0f, 0f), S(0f, 1200f), S(0f, 2400f));
            Assert.That(second.Ok, Is.False);
            Assert.That(second.ProblemSection, Is.EqualTo(1));
        }

        [Test]
        public void CostsFollowTheBeamPiersStationsAndTrains()
        {
            MonorailType type = Straddle;
            MonorailLayout layout = Plan(Flat, S(0f, 0f), S(0f, 1000f), S(0f, 2000f));
            long expected = (long)Math.Round(layout.BeamMetres) * type.BeamCentsPerMetre + layout.Piers * type.PierCents
                + (long)Math.Round(layout.PierMetres) * type.PierCentsPerMetre + 3 * type.StationCents + 4 * type.TrainCents;
            Assert.That(layout.BuildCents(type, 4), Is.EqualTo(expected));
            Assert.That(layout.BuildCents(type, 5) - layout.BuildCents(type, 4), Is.EqualTo(type.TrainCents));
            Assert.That(layout.UpkeepYearCents(type), Is.EqualTo((long)Math.Round(layout.BeamMetres) * type.UpkeepPerMetreYearCents + 3 * type.StationUpkeepYearCents));

            // EUR 40 to 120 million a kilometre with its stations, as built monorails cost.
            double perKm = layout.BuildCents(type, 0) / 100.0 / (layout.BeamMetres / 1000.0);
            Assert.That(perKm, Is.InRange(40e6, 120e6));
        }

        [Test]
        public void ALineAsBuiltReadsBackItsSections()
        {
            MonorailLayout planned = Plan(Hill, S(0f, 0f), Via(0f, 900f), S(400f, 1500f), S(800f, 2100f));
            MonorailLayout built = MonorailLayout.Of(planned.Supports);
            Assert.That(built.SectionMetres.Count, Is.EqualTo(2));
            for (int i = 0; i < 2; i++)
            {
                Assert.That(built.SectionMetres[i], Is.EqualTo(planned.SectionMetres[i]).Within(0.05f));
            }

            Assert.That(built.Piers, Is.EqualTo(planned.Piers));
            Assert.That(built.Stations, Is.EqualTo(3));
        }

        [Test]
        public void TripsSpeedUpRunAndSlowDown()
        {
            MonorailType type = Straddle;
            double v = type.TopSpeedMs, a = type.AccelerationMs2;
            Assert.That(Monorails.TripSeconds(type, 2000f), Is.EqualTo(2000.0 / v + v / a).Within(1e-6));
            Assert.That(Monorails.TripSeconds(type, 100f), Is.EqualTo(2 * Math.Sqrt(100.0 / a)).Within(1e-6), "too short to reach top speed");
            Assert.That(Monorails.DistanceAt(type, 2000f, 0), Is.EqualTo(0));
            Assert.That(Monorails.DistanceAt(type, 2000f, Monorails.TripSeconds(type, 2000f)), Is.EqualTo(2000));

            // 3 sections, 2 stations on the way and the turn back at each end.
            var sections = new[] { 800f, 1000f, 1200f };
            double cycle = Monorails.CycleSeconds(type, sections);
            double trips = Monorails.TripSeconds(type, 800f) + Monorails.TripSeconds(type, 1000f) + Monorails.TripSeconds(type, 1200f);
            Assert.That(cycle, Is.EqualTo(2 * trips + 4 * type.DwellSeconds + 2 * type.TurnbackSeconds).Within(1e-6));
        }

        [Test]
        public void TrainsAreSetWithinWhatTheSignallingAllows()
        {
            MonorailType type = Straddle;
            double cycle = 1500;
            Assert.That(Monorails.MaxTrains(type, cycle), Is.EqualTo((int)(cycle / type.MinHeadwaySeconds)));
            Assert.That(Monorails.ClampTrains(type, cycle, 100), Is.EqualTo(Monorails.MaxTrains(type, cycle)));
            Assert.That(Monorails.ClampTrains(type, cycle, 1), Is.EqualTo(1));
            int def = Monorails.DefaultTrains(type, cycle);
            Assert.That(Monorails.ClampTrains(type, cycle, 0), Is.EqualTo(def));
            Assert.That(Monorails.HeadwaySeconds(cycle, def), Is.LessThanOrEqualTo(type.DefaultHeadwaySeconds));
            Assert.That(Monorails.HeadwaySeconds(cycle, 3), Is.EqualTo(500));
            Assert.That(Monorails.CapacityPerHour(type, 300), Is.EqualTo(type.TrainPlaces * 12));
            Assert.That(Monorails.DefaultTrains(type, 0), Is.EqualTo(1), "a line of no length still has a train");
        }

        [Test]
        public void TrainsGoOutAndBackSmoothlyAndEvenlySpaced()
        {
            MonorailType type = Straddle;
            MonorailLayout layout = Plan(Hill, S(0f, 0f), Via(0f, 900f), S(400f, 1500f), S(800f, 2100f));
            Assert.That(layout.Ok, Is.True, layout.Problem);
            var run = new MonorailRun(type, layout.Supports, 4);
            Assert.That(run.Trains, Is.EqualTo(4));
            Assert.That(run.CycleSeconds, Is.EqualTo(Monorails.CycleSeconds(type, layout.SectionMetres)).Within(1.0), "offset beams are nearly as long as the centre line");
            Assert.That(run.HeadwaySeconds, Is.EqualTo((int)Math.Ceiling(run.CycleSeconds / 4)));

            const double dt = 0.5;
            Assert.That(run.TrainAt(0, 0.0, out float px, out float py, out float pz, out float _), Is.True);
            Assert.That(px, Is.EqualTo(type.BeamGaugeM * 0.5f).Within(0.01f), "on the right-hand beam going out");
            for (double t = dt; t < run.CycleSeconds * 1.2; t += dt)
            {
                Assert.That(run.TrainAt(0, t, out float x, out float y, out float z, out float _), Is.True);
                float step = (float)Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py) + (z - pz) * (z - pz));
                Assert.That(step, Is.LessThanOrEqualTo(type.TopSpeedMs * dt + 0.5f), "no jumps at t = " + t);
                px = x;
                py = y;
                pz = z;
            }

            // Train 1 is a quarter of the cycle ahead of train 0.
            run.TrainAt(1, 100.0, out float ax, out float ay, out float az, out float _);
            run.TrainAt(0, 100.0 + run.CycleSeconds / 4, out float bx, out float by, out float bz, out float _);
            Assert.That(ax, Is.EqualTo(bx).Within(0.01f));
            Assert.That(az, Is.EqualTo(bz).Within(0.01f));
            Assert.That(run.TrainAt(4, 0.0, out float _, out float _, out float _, out float _), Is.False, "no fifth train");

            // Too many trains asked: as many as the signalling allows.
            Assert.That(new MonorailRun(type, layout.Supports, 1000).Trains, Is.EqualTo(Monorails.MaxTrains(type, run.CycleSeconds)));
        }

        [Test]
        public void AnHourCostsPowerAndCrews()
        {
            MonorailType straddle = Straddle, suspended = Suspended;
            double cycle = 1200;
            long driverless = Monorails.HourCostCents(straddle, 5000f, cycle, 4);
            double km = 4 * 2 * 5.0 * 3600 / cycle;
            Assert.That(driverless, Is.EqualTo((long)Math.Round(km * straddle.EnergyKwhPerTrainKm * Monorails.EnergyCentsPerKwh)));
            long crewed = Monorails.HourCostCents(suspended, 5000f, cycle, 4);
            Assert.That(crewed, Is.EqualTo(4 * Monorails.CrewCentsPerHour + (long)Math.Round(km * suspended.EnergyKwhPerTrainKm * Monorails.EnergyCentsPerKwh)));
            Assert.That(Monorails.HourCostCents(straddle, 5000f, cycle, 0), Is.EqualTo(0));
        }

        [Test]
        public void TrainsRunInOpeningHoursOnly()
        {
            MonorailType type = Straddle;
            Assert.That(type.OpenAt(type.OpenMinute - 1), Is.False);
            Assert.That(type.OpenAt(type.OpenMinute), Is.True);
            Assert.That(type.OpenAt(type.CloseMinute - 1), Is.True);
            Assert.That(type.OpenAt(3 * 60), Is.False);
        }

        [Test]
        public void MonorailIdsNeverMeetOtherMovers()
        {
            int line = PeopleMovers.LineId(PeopleMoverKind.Monorail, 7);
            Assert.That(PeopleMovers.KindOf(line), Is.EqualTo(PeopleMoverKind.Monorail));
            Assert.That(PeopleMovers.NumberOf(line), Is.EqualTo(7));
            var keys = new HashSet<long>();
            foreach (PeopleMoverKind kind in new[] { PeopleMoverKind.CableCar, PeopleMoverKind.Funicular, PeopleMoverKind.Monorail })
            {
                Assert.That(PeopleMovers.KindOf(PeopleMovers.LineId(kind, 1)), Is.EqualTo(kind));
                for (int n = 1; n < 4; n++)
                {
                    for (int s = 0; s < 20; s++)
                    {
                        long key = PeopleMovers.StationKey(kind, n, s);
                        Assert.That(key, Is.LessThan(0));
                        Assert.That(keys.Add(key), Is.True);
                    }
                }
            }
        }

        sealed class TestMover : IPeopleMover
        {
            public PeopleMoverKind Kind => PeopleMoverKind.Monorail;
            public TransitGraph Graph { get; set; }
            public bool Runs(int lineId) => Graph.LineById(lineId) != null;
            public long Fares;
            public int Riders;
            public void ChargeFare(int lineId, long cents) => Fares += cents;
            public void CountRiders(int lineId, int riders) => Riders += riders;
        }

        [Test]
        public void TheJourneyPlannerRidesTheMonorailAcrossTown()
        {
            MonorailType type = Straddle;
            MonorailLayout layout = Plan(Flat, S(0f, 0f), S(0f, 2000f), S(0f, 4000f));
            var keys = new List<long>();
            var movers = new TransitGraph();
            for (int i = 0; i < 3; i++)
            {
                keys.Add(PeopleMovers.StationKey(PeopleMoverKind.Monorail, 1, i));
                movers.AddStop(keys[i], 0f, i * 2000f);
            }

            int id = PeopleMovers.LineId(PeopleMoverKind.Monorail, 1);
            int headway = Monorails.HeadwaySeconds(Monorails.CycleSeconds(type, layout.SectionMetres), 4);
            TransitGraph.Line line = Monorails.GraphLine(id, type, keys, layout.SectionMetres, headway);
            movers.AddLine(line);
            Assert.That(line.Mode, Is.EqualTo(TransitMode.Monorail));
            Assert.That(line.Round.Count, Is.EqualTo(4), "out through three stations and back");
            Assert.That(line.LegSeconds.Count, Is.EqualTo(4));
            Assert.That(line.LegSeconds[0], Is.EqualTo((float)Monorails.TripSeconds(type, layout.SectionMetres[0]) + type.DwellSeconds).Within(0.01f));
            Assert.That(line.LegSeconds[0], Is.EqualTo(line.LegSeconds[3]).Within(0.01f));

            // A bus line elsewhere, merged with the monorail into one network.
            var buses = new TransitGraph();
            buses.AddStop(1, 9000f, 0f);
            buses.AddStop(2, 9000f, 1000f);
            var busDef = new TransitLine { Id = 1, Mode = TransitMode.Bus, Shape = LineShape.TwoWay };
            busDef.Outbound.AddRange(new long[] { 1, 2 });
            buses.AddLine(TransitGraph.Line.Of(busDef, new[] { 200f, 200f }, new[] { 1000f, 1000f }, 600));
            TransitGraph merged = PeopleMovers.Merge(buses, new[] { movers });
            Assert.That(merged.Lines.Count, Is.EqualTo(2));
            Assert.That(merged.Stops.Count, Is.EqualTo(5));

            Journey journey = new JourneyPlanner(merged).Plan(0f, -300f, 0f, 4300f);
            Assert.That(journey, Is.Not.Null);
            Assert.That(journey.Legs.Count, Is.EqualTo(1));
            Assert.That(journey.Legs[0].Line, Is.EqualTo(id));
            Assert.That(journey.WaitSeconds, Is.EqualTo(headway * 0.5f));

            var mover = new TestMover { Graph = movers };
            var list = new List<IPeopleMover> { mover };
            Assert.That(PeopleMovers.Uses(list, journey), Is.True);
            PeopleMovers.CountRiders(list, journey, 5);
            Assert.That(mover.Riders, Is.EqualTo(5));

            // Closed at night: no journey.
            line.HeadwaySeconds = type.OpenAt(3 * 60) ? headway : 0;
            Assert.That(new JourneyPlanner(merged).Plan(0f, -300f, 0f, 4300f), Is.Null);
        }
    }
}
