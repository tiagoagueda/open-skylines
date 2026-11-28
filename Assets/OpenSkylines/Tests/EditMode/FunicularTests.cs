using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>The Unity-free arithmetic of funiculars (<see cref="Funiculars"/>, issue #197).</summary>
    public class FunicularTests
    {
        static FunicularType Street => Funiculars.Type("funicular.street");
        static FunicularType Hill => Funiculars.Type("funicular.hill");

        /// <summary>Ground surveyed every 10 m, rising evenly by <paramref name="rise"/> over <paramref name="horizontal"/> metres.</summary>
        static float[] Even(float horizontal, float rise)
        {
            int steps = (int)Math.Ceiling(horizontal / Funiculars.SampleStepM);
            var g = new float[steps + 1];
            for (int i = 0; i <= steps; i++) g[i] = 50f + rise * i / steps;
            return g;
        }

        [Test]
        public void TheTypesAreThere()
        {
            Assert.That(Street, Is.Not.Null);
            Assert.That(Hill, Is.Not.Null);
            Assert.That(Funiculars.Type("funicular.nowhere"), Is.Null);
            Assert.That(Street.Street, Is.True);
            Assert.That(Hill.Street, Is.False);
            Assert.That(TransitModes.WalkReachMetres(TransitMode.Funicular), Is.EqualTo(500f));
            Assert.That(TransitModes.GuidewayOf(TransitMode.Funicular), Is.EqualTo(Guideway.Rail));
            Assert.That(TrainRoutes.KindOf(TransitMode.Funicular), Is.Null, "no train runs on a funicular's track");
        }

        [Test]
        public void TheTypesNameTheirModels()
        {
            Assert.That(Street.CarAsset, Is.EqualTo("core.europe-transit/funicular-car-street"));
            Assert.That(Hill.CarAsset, Is.EqualTo("core.europe-transit/funicular-car-hill"));
            Assert.That(Street.StationAsset, Is.EqualTo("core.europe-transit/funicular-station-street"), "a stop sized for the small car");
            Assert.That(Hill.StationAsset, Is.EqualTo("core.europe-transit/funicular-station"));
        }

        [Test]
        public void ALisbonAscensorFitsTheStreetType()
        {
            // Glória: about 265 m from Restauradores up to São Pedro de Alcântara, 17.7 %.
            FunicularProfile p = Funiculars.Profile(Street, Even(260f, 46f), 260f);
            Assert.That(p.RiseM, Is.EqualTo(46f).Within(0.01f));
            Assert.That(p.AverageGradientPct, Is.EqualTo(17.7f).Within(0.1f));
            Assert.That(p.LengthM, Is.EqualTo((float)Math.Sqrt(260.0 * 260 + 46 * 46)).Within(0.05f));
            Assert.That(p.SteepestGradientPct, Is.EqualTo(17.7f).Within(0.1f));
            Assert.That(Funiculars.Check(Street, p), Is.Null);

            // Lavra, the steepest, at 22.9 %, still fits; 30 % does not.
            Assert.That(Funiculars.Check(Street, Funiculars.Profile(Street, Even(190f, 43.5f), 190f)), Is.Null);
            Assert.That(Funiculars.Check(Street, Funiculars.Profile(Street, Even(200f, 60f), 200f)), Is.Not.Null);
        }

        [Test]
        public void TheGroundMustSuitTheType()
        {
            // Gentle: a tram would do.
            Assert.That(Funiculars.Check(Street, Funiculars.Profile(Street, Even(300f, 9f), 300f)), Does.Contain("tram"));
            // Too short and too long.
            Assert.That(Funiculars.Check(Street, Funiculars.Profile(Street, Even(40f, 6f), 40f)), Does.Contain("short"));
            Assert.That(Funiculars.Check(Street, Funiculars.Profile(Street, Even(900f, 120f), 900f)), Does.Contain("long"));
            Assert.That(Funiculars.Check(Hill, Funiculars.Profile(Hill, Even(900f, 120f), 900f)), Is.Null, "the hill type goes further");

            // A street that dips on the way up.
            float[] dip = Even(200f, 30f);
            dip[10] = dip[9] - 2f;
            FunicularProfile dipping = Funiculars.Profile(Street, dip, 200f);
            Assert.That(dipping.DipPct, Is.GreaterThan(0f));
            Assert.That(Funiculars.Check(Street, dipping), Does.Contain("climb"));

            // A steep pitch in an otherwise fitting street.
            float[] pitch = Even(200f, 30f);
            for (int i = 11; i < pitch.Length; i++) pitch[i] += 4f;
            Assert.That(Funiculars.Profile(Street, pitch, 200f).SteepestGradientPct, Is.GreaterThan(Street.MaxGradientPct));
            Assert.That(Funiculars.Check(Street, Funiculars.Profile(Street, pitch, 200f)), Does.Contain("steep"));
        }

        [Test]
        public void AnOwnFormationLineRunsOnOneGrade()
        {
            // 40 % over 400 m, with a hump of 10 m in the middle: the grade cuts through it.
            float[] hump = Even(400f, 160f);
            hump[20] += 10f;
            FunicularProfile p = Funiculars.Profile(Hill, hump, 400f);
            Assert.That(p.SteepestGradientPct, Is.EqualTo(40f).Within(0.01f), "one grade end to end");
            Assert.That(p.DipPct, Is.EqualTo(0f), "the grade never falls");
            Assert.That(p.MaxEarthworksM, Is.EqualTo(10f).Within(0.01f));
            Assert.That(Funiculars.Check(Hill, p), Is.Null);
            hump[20] += 15f;
            Assert.That(Funiculars.Check(Hill, Funiculars.Profile(Hill, hump, 400f)), Does.Contain("uneven"));

            // The cutting makes the track dearer.
            long flat = Funiculars.BuildCostCents(Hill, Funiculars.Profile(Hill, Even(400f, 160f), 400f));
            long cut = Funiculars.BuildCostCents(Hill, p);
            Assert.That(cut, Is.GreaterThan(flat));
            Assert.That(flat, Is.GreaterThan(2 * Hill.StationCents + 2 * Hill.CarCents));
        }

        [Test]
        public void TheCarsBalanceAndMeetHalfWay()
        {
            const float length = 270f;
            double trip = Funiculars.TripSeconds(Street, length);
            // At 3 m/s, speeding up at 0.4 m/s²: 90 s at speed plus 7.5 s lost to speeding up and slowing down.
            Assert.That(trip, Is.EqualTo(length / 3.0 + 3.0 / 0.4).Within(1e-6));
            double half = Funiculars.HalfCycleSeconds(Street, length);
            Assert.That(half, Is.EqualTo(Street.DwellSeconds + trip).Within(1e-6));

            for (double t = 0; t < 4 * half; t += 7.3)
            {
                FunicularState s = Funiculars.StateAt(Street, length, t);
                Assert.That(s.CarA + s.CarB, Is.EqualTo(length).Within(0.01f), "one cable: what one climbs the other comes down");
                Assert.That(s.CarA, Is.InRange(0f, length));
            }

            // Standing at the stations before the first trip, car A at the bottom.
            FunicularState start = Funiculars.StateAt(Street, length, 10);
            Assert.That(start.Moving, Is.False);
            Assert.That(start.CarA, Is.EqualTo(0f));
            Assert.That(start.CarB, Is.EqualTo(length));

            // Half way through the trip both are at the passing loop.
            FunicularState meet = Funiculars.StateAt(Street, length, Street.DwellSeconds + trip / 2);
            Assert.That(meet.Moving, Is.True);
            Assert.That(meet.CarA, Is.EqualTo(length / 2).Within(0.01f));
            Assert.That(meet.CarB, Is.EqualTo(length / 2).Within(0.01f));

            // After the trip they have swapped ends, and the next trip runs the other way.
            FunicularState after = Funiculars.StateAt(Street, length, half + 1);
            Assert.That(after.CarA, Is.EqualTo(length).Within(0.01f));
            Assert.That(after.CarAUp, Is.False);
            Assert.That(after.Trips, Is.EqualTo(1));
            Assert.That(Funiculars.StateAt(Street, length, 2 * half + 1).CarA, Is.EqualTo(0f).Within(0.01f));

            // Short lines never reach full speed: the trip is a triangle, and still symmetric.
            double shortTrip = Funiculars.TripSeconds(Street, 20f);
            Assert.That(shortTrip, Is.EqualTo(2 * Math.Sqrt(20 / 0.4)).Within(1e-6));
            Assert.That(Funiculars.DistanceAt(Street, 20f, shortTrip / 2), Is.EqualTo(10).Within(1e-6));
        }

        [Test]
        public void CapacityComesFromTheCarsAndTheRound()
        {
            const float length = 270f;
            double half = Funiculars.HalfCycleSeconds(Street, length);
            int capacity = Funiculars.CapacityPerHour(Street, length);
            Assert.That(capacity, Is.EqualTo((int)Math.Floor(2 * 42 * 3600 / half)));
            Assert.That(capacity, Is.InRange(1_000, 2_000), "a Lisbon ascensor carries some hundreds an hour each way");
            Assert.That(Funiculars.CapacityPerHour(Hill, 800f), Is.GreaterThan(capacity), "bigger cars, faster");
        }

        [Test]
        public void ACarLeavesEachEndEveryTripInServiceHours()
        {
            int headway = Funiculars.HeadwaySeconds(Street, 270f, 12);
            Assert.That(headway, Is.EqualTo((int)Math.Ceiling(Funiculars.HalfCycleSeconds(Street, 270f))));
            Assert.That(Funiculars.HeadwaySeconds(Street, 270f, 3), Is.EqualTo(0), "closed at night");
            Assert.That(Funiculars.HeadwaySeconds(Street, 270f, Funiculars.FirstHour), Is.GreaterThan(0));
            Assert.That(Funiculars.HeadwaySeconds(Street, 270f, Funiculars.LastHour), Is.EqualTo(0));
        }

        sealed class TestMover : IPeopleMover
        {
            public PeopleMoverKind Kind => PeopleMoverKind.Funicular;
            public TransitGraph Graph { get; set; }
            public bool Runs(int lineId) => Graph.LineById(lineId) != null;
            public long Fares;
            public int Riders;
            public void ChargeFare(int lineId, long cents) => Fares += cents;
            public void CountRiders(int lineId, int riders) => Riders += riders;
        }

        [Test]
        public void TheJourneyPlannerTakesTheFunicularUpTheHill()
        {
            // An ascensor 270 m up the hill, and a bus line that goes the long way round.
            const float length = 270f;
            long bottom = PeopleMovers.StationKey(PeopleMoverKind.Funicular, 1, 0);
            long top = PeopleMovers.StationKey(PeopleMoverKind.Funicular, 1, 1);
            int id = PeopleMovers.LineId(PeopleMoverKind.Funicular, 1);
            Assert.That(PeopleMovers.KindOf(id), Is.EqualTo(PeopleMoverKind.Funicular));
            var movers = new TransitGraph();
            movers.AddStop(bottom, 0f, 0f);
            movers.AddStop(top, 0f, 265f);
            int headway = Funiculars.HeadwaySeconds(Street, length, 9);
            TransitGraph.Line line = Funiculars.GraphLine(id, Street, length, bottom, top, headway);
            movers.AddLine(line);
            Assert.That(line.Mode, Is.EqualTo(TransitMode.Funicular));
            Assert.That(line.Round.Count, Is.EqualTo(2));
            Assert.That(line.LegSeconds[0], Is.EqualTo((float)Funiculars.TripSeconds(Street, length)).Within(0.01f));
            Assert.That(line.LegSeconds[1], Is.EqualTo(line.LegSeconds[0]), "as long down as up");

            var buses = new TransitGraph();
            buses.AddStop(1, 0f, -20f);
            buses.AddStop(2, 0f, 285f);
            var busDef = new TransitLine { Id = 1, Mode = TransitMode.Bus, Shape = LineShape.TwoWay };
            busDef.Outbound.AddRange(new long[] { 1, 2 });
            buses.AddLine(TransitGraph.Line.Of(busDef, new[] { 900f, 900f }, new[] { 1800f, 1800f }, 600));
            TransitGraph merged = PeopleMovers.Merge(buses, new[] { movers });
            Assert.That(merged.Lines.Count, Is.EqualTo(2));

            Journey journey = new JourneyPlanner(merged).Plan(0f, -50f, 0f, 320f);
            Assert.That(journey, Is.Not.Null);
            Assert.That(journey.Legs.Count, Is.EqualTo(1));
            Assert.That(journey.Legs[0].Line, Is.EqualTo(id), "the funicular, not the bus the long way round");

            var mover = new TestMover { Graph = movers };
            var list = new List<IPeopleMover> { mover };
            Assert.That(PeopleMovers.Uses(list, journey), Is.True);
            Assert.That(PeopleMovers.OwnerOf(list, 1), Is.Null, "the bus is not the funicular's");
            PeopleMovers.CountRiders(list, journey, 4);
            Assert.That(mover.Riders, Is.EqualTo(4));

            // Closed at night: only the bus is left.
            line.HeadwaySeconds = Funiculars.HeadwaySeconds(Street, length, 2);
            Journey night = new JourneyPlanner(merged).Plan(0f, -50f, 0f, 320f);
            Assert.That(night == null || night.Legs[0].Line == 1, Is.True);
        }

        [Test]
        public void RunningCosts()
        {
            long built = Funiculars.BuildCostCents(Street, Funiculars.Profile(Street, Even(260f, 46f), 260f));
            long hour = Funiculars.HourCostCents(Street, 265f, built);
            Assert.That(hour, Is.GreaterThan(2 * Funiculars.CrewCentsPerHour), "crew, energy and upkeep");
            Assert.That(Funiculars.HourCostCents(Street, 265f, built * 2), Is.GreaterThan(hour), "dearer lines cost more to keep");
        }
    }
}
