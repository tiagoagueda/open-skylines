using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Ferry lines (issue #215): the way over the water between piers (deep
    /// enough for the ferry, round land, under bridges high enough), the line
    /// in the transit model and the journey planner, its fleet and costs, car
    /// crossings for drivers, and the vessels' places on the clock.
    /// </summary>
    public class FerryTests
    {
        static FerryType Catamaran => FerryCatalog.Type(FerryCatalog.Passenger);
        static FerryType RoPax => FerryCatalog.Type(FerryCatalog.RoPax);

        // A river 600 m wide along Z, 8 m deep, with land either side.
        static float River(float x, float z) => Math.Abs(x) < 300f ? 8f : -2f;

        // The same river 3 m deep: enough for the catamaran, not for the car ferry.
        static float ShallowRiver(float x, float z) => Math.Abs(x) < 300f ? 3f : -2f;

        // A bay: water south of z = 1000, with a headland of land from the west shore out to x = 600 between z = 300 and 500.
        static float Bay(float x, float z)
        {
            if (z > 1000f || x < -800f || x > 1600f) return -2f;
            if (x < 600f && z > 300f && z < 500f) return -2f;
            return 10f;
        }

        static FerryRoute Plan(FerryType type, Func<float, float, float> depth, params (float x, float z)[] piers) => FerryRoute.Plan(type, piers, depth);

        [Test]
        public void AFerryCrossesTheRiverStraightFromPierToPier()
        {
            FerryRoute route = Plan(Catamaran, River, (-310f, 0f), (310f, 0f));
            Assert.That(route.Ok, Is.True, route.Problem);
            Assert.That(route.Piers, Is.EqualTo(2));
            Assert.That(route.Points[0], Is.EqualTo((-310f, 0f)));
            Assert.That(route.Points[route.Points.Count - 1], Is.EqualTo((310f, 0f)));
            Assert.That(route.SectionMetres.Count, Is.EqualTo(1));
            Assert.That(route.Metres, Is.InRange(620f, 700f), "straight across, pulled tight");
        }

        [Test]
        public void TheWayGoesRoundTheHeadlandOverWaterOnly()
        {
            // From the inner bay (north of the headland) to the outer bay (south of it): round its tip.
            FerryRoute route = Plan(Catamaran, Bay, (0f, 1010f), (0f, -810f));
            Assert.That(route.Ok, Is.False, "the second pier is out in the water, not at the shore");

            route = Plan(Catamaran, Bay, (-810f, 800f), (-810f, 100f));
            Assert.That(route.Ok, Is.True, route.Problem);
            float straight = 700f;
            Assert.That(route.Metres, Is.GreaterThan(straight + 400f), "the headland is in the way");

            // Every stretch between the first and last berths stays over water deep enough.
            for (int i = 2; i < route.Points.Count - 1; i++)
            {
                (float x, float z) a = route.Points[i - 1], b = route.Points[i];
                for (int k = 0; k <= 20; k++)
                {
                    float t = k / 20f;
                    Assert.That(FerryRoute.Navigable(Catamaran, a.x + (b.x - a.x) * t, a.z + (b.z - a.z) * t, Bay, null), Is.True, $"stretch {i} at {t}");
                }
            }

            // And round the tip, not through the land.
            bool pastTip = false;
            foreach ((float x, float z) p in route.Points)
            {
                if (p.x >= 590f) pastTip = true;
            }

            Assert.That(pastTip, Is.True);
        }

        [Test]
        public void TheSameWaterGivesTheSameWay()
        {
            FerryRoute a = Plan(Catamaran, Bay, (-810f, 800f), (-810f, 100f));
            FerryRoute b = Plan(Catamaran, Bay, (-810f, 800f), (-810f, 100f));
            Assert.That(b.Points, Is.EqualTo(a.Points));
            Assert.That(b.SectionMetres, Is.EqualTo(a.SectionMetres));
        }

        [Test]
        public void ShallowWaterTakesTheCatamaranButNotTheCarFerry()
        {
            Assert.That(Plan(Catamaran, ShallowRiver, (-310f, 0f), (310f, 0f)).Ok, Is.True);
            FerryRoute deep = Plan(RoPax, ShallowRiver, (-310f, 0f), (310f, 0f));
            Assert.That(deep.Ok, Is.False);
            Assert.That(deep.Problem, Is.EqualTo("The water by this pier is too shallow for this ferry."));
            Assert.That(deep.ProblemAt, Is.EqualTo(0));
            Assert.That(Plan(RoPax, River, (-310f, 0f), (310f, 0f)).Ok, Is.True);
        }

        [Test]
        public void PiersStandAtTheWatersEdge()
        {
            FerryRoute r = Plan(Catamaran, River, (-310f, 0f), (0f, 400f));
            Assert.That(r.Ok, Is.False);
            Assert.That(r.Problem, Is.EqualTo("A pier must stand at the water's edge, not out in the water."));
            Assert.That(r.ProblemAt, Is.EqualTo(1));

            r = Plan(Catamaran, River, (-310f, 0f), (-900f, 0f));
            Assert.That(r.Ok, Is.False, "inland: no water within reach");
            Assert.That(r.ProblemAt, Is.EqualTo(1));
        }

        [Test]
        public void ALineNeedsTwoPiersFarEnoughApart()
        {
            Assert.That(Plan(Catamaran, River, (-310f, 0f)).Ok, Is.False);
            FerryRoute close = Plan(Catamaran, River, (-310f, 0f), (-310f, 150f));
            Assert.That(close.Problem, Is.EqualTo("Piers of a line must be at least 200 m apart."));
            FerryRoute again = Plan(Catamaran, River, (-310f, 0f), (310f, 0f), (-310f, 50f));
            Assert.That(again.Ok, Is.False);
        }

        [Test]
        public void TwoBanksWithoutWaterBetweenThemHaveNoWay()
        {
            // Two ponds, each with a pier, and land between them.
            float Ponds(float x, float z) => Math.Abs(x + 1000f) < 200f || Math.Abs(x - 1000f) < 200f ? 6f : -1f;
            FerryRoute r = Plan(Catamaran, Ponds, (-790f, 0f), (790f, 0f));
            Assert.That(r.Ok, Is.False);
            Assert.That(r.Problem, Is.EqualTo("No way over water deep enough for this ferry between these piers."));
            Assert.That(r.ProblemAt, Is.EqualTo(0));
        }

        [Test]
        public void ALowBridgeStopsATallFerry()
        {
            // A river along Z with a bridge across it at z = 0, 12 m above the water: the catamaran (9 m) passes, the ro-pax (24 m) does not.
            float Headroom(float x, float z) => Math.Abs(z) < 15f ? 12f : float.PositiveInfinity;
            var piers = new[] { (-310f, -600f), (-310f, 600f) };
            Assert.That(FerryRoute.Plan(Catamaran, piers, River, Headroom).Ok, Is.True);
            FerryRoute tall = FerryRoute.Plan(RoPax, piers, River, Headroom);
            Assert.That(tall.Ok, Is.False);
            Assert.That(tall.Problem, Is.EqualTo("No way over water deep enough for this ferry between these piers."));
        }

        [Test]
        public void ABridgeDeckTooLowClosesTheRiverToTallFerries()
        {
            // A road bridge across the river at z = 10 (a deck on a slant, so the grid's cells are not lined up with it), 15 m above the water.
            var bridges = new List<FerryBridge> { new FerryBridge(-320f, -5f, 320f, 25f, 15f) };
            var piers = new[] { (-310f, -600f), (-310f, 600f) };
            Assert.That(bridges[0].Blocks(RoPax), Is.True);
            Assert.That(bridges[0].Blocks(Catamaran), Is.False, "9 m and a metre's margin fit under 15 m");

            FerryRoute low = FerryRoute.Plan(Catamaran, piers, River, null, bridges);
            Assert.That(low.Ok, Is.True, low.Problem);
            FerryRoute tall = FerryRoute.Plan(RoPax, piers, River, null, bridges);
            Assert.That(tall.Ok, Is.False);
            Assert.That(tall.Problem, Is.EqualTo("No way over water deep enough for this ferry between these piers."));

            // The same bridge opening to 40 m (a bascule): the car ferry passes, and its way crosses the deck's line once.
            var movable = new List<FerryBridge> { new FerryBridge(-320f, -5f, 320f, 25f, 40f) };
            FerryRoute open = FerryRoute.Plan(RoPax, piers, River, null, movable);
            Assert.That(open.Ok, Is.True, open.Problem);
            Assert.That(open.Metres, Is.EqualTo(FerryRoute.Plan(RoPax, piers, River).Metres).Within(0.01f), "as if there were no bridge");

            // A bridge only part of the way across leaves a gap the ferry goes through.
            var half = new List<FerryBridge> { new FerryBridge(-320f, 0f, 100f, 0f, 5f) };
            FerryRoute round = FerryRoute.Plan(RoPax, piers, River, null, half);
            Assert.That(round.Ok, Is.True, round.Problem);
            bool east = false;
            foreach ((float x, float z) p in round.Points)
            {
                if (p.x > 100f && Math.Abs(p.z) < 60f) east = true;
            }

            Assert.That(east, Is.True, "through the gap east of the deck's end");
        }

        [Test]
        public void TheRouteAsBuiltReadsBackTheSame()
        {
            FerryRoute planned = Plan(Catamaran, River, (-310f, -400f), (310f, 0f), (-310f, 600f));
            Assert.That(planned.Ok, Is.True, planned.Problem);
            var pier = new List<bool>();
            var set = new HashSet<int>(planned.PierPoints);
            for (int i = 0; i < planned.Points.Count; i++) pier.Add(set.Contains(i));
            FerryRoute built = FerryRoute.Of(planned.Points, pier);
            Assert.That(built.PierPoints, Is.EqualTo(planned.PierPoints));
            Assert.That(built.SectionMetres.Count, Is.EqualTo(2));
            for (int s = 0; s < 2; s++)
            {
                Assert.That(built.SectionMetres[s], Is.EqualTo(planned.SectionMetres[s]).Within(0.01f));
            }
        }

        [Test]
        public void TheLineIsATwoWayFerryLineOfTheTransitModel()
        {
            var keys = new List<long>();
            for (int p = 0; p < 3; p++) keys.Add(PeopleMovers.StationKey(PeopleMoverKind.Ferry, 2, p));
            var sections = new List<float> { 1200f, 900f };
            int id = PeopleMovers.LineId(PeopleMoverKind.Ferry, 2);
            TransitGraph.Line line = FerryService.GraphLine(id, Catamaran, keys, sections, 900);
            Assert.That(line.Mode, Is.EqualTo(TransitMode.Ferry));
            Assert.That(line.Shape, Is.EqualTo(LineShape.TwoWay));
            Assert.That(line.Round, Is.EqualTo(new List<long> { keys[0], keys[1], keys[2], keys[1] }));
            Assert.That(line.LegMetres, Is.EqualTo(new List<float> { 1200f, 900f, 900f, 1200f }));
            Assert.That(line.LegSeconds[0], Is.EqualTo(1200f / Catamaran.CruiseSpeed + Catamaran.ManoeuvreSeconds + Catamaran.BerthSeconds).Within(1e-3f));
            Assert.That(PeopleMovers.KindOf(id), Is.EqualTo(PeopleMoverKind.Ferry));
            Assert.That(PeopleMovers.NumberOf(id), Is.EqualTo(2));
            Assert.That(TransitModes.GuidewayOf(TransitMode.Ferry), Is.EqualTo(Guideway.Water));
        }

        [Test]
        public void TheJourneyPlannerTakesTheFerryAcrossTheRiver()
        {
            FerryRoute route = Plan(Catamaran, River, (-310f, 0f), (310f, 0f));
            var keys = new List<long> { PeopleMovers.StationKey(PeopleMoverKind.Ferry, 1, 0), PeopleMovers.StationKey(PeopleMoverKind.Ferry, 1, 1) };
            var g = new TransitGraph();
            g.AddStop(keys[0], -310f, 0f);
            g.AddStop(keys[1], 310f, 0f);
            int id = PeopleMovers.LineId(PeopleMoverKind.Ferry, 1);
            g.AddLine(FerryService.GraphLine(id, Catamaran, keys, route.SectionMetres, 1200));

            Journey journey = new JourneyPlanner(g).Plan(-500f, 0f, 500f, 0f);
            Assert.That(journey, Is.Not.Null);
            Assert.That(journey.Legs.Count, Is.EqualTo(1));
            Assert.That(journey.Legs[0].Line, Is.EqualTo(id));
            Assert.That(journey.WaitSeconds, Is.EqualTo(600f), "half the 20-minute headway");

            // Mode choice weighs it like any public transport journey: across a river without a bridge, without a car, the ferry wins.
            var options = new TripOptions { Metres = 1000f, CarAvailable = false, Transit = journey, FareCents = 150, NoOwnBike = true, NoBikeRoute = true };
            ModeChoiceResult choice = ModeChoice.Choose(options, new ModeChoiceParams { MaxWalkMetres = 500f }, 0.5);
            Assert.That(choice.Mode, Is.EqualTo(TripMode.PublicTransport));
            Assert.That(choice.PTransit, Is.EqualTo(1f).Within(1e-5f));
        }

        [Test]
        public void TheTimetableSetsTheFleetAndTheRunningCosts()
        {
            var sections = new List<float> { 3000f };
            Timetable t = FerryService.DefaultTimetable(Catamaran);
            Assert.That(t.PeakHeadwaySeconds, Is.EqualTo(15 * 60));
            Assert.That(t.HeadwayAt(ServiceDay.Weekday, 8 * 60), Is.EqualTo(15 * 60));
            Assert.That(t.HeadwayAt(ServiceDay.Weekday, 12 * 60), Is.EqualTo(30 * 60));
            Assert.That(t.HeadwayAt(ServiceDay.Weekday, 3 * 60), Is.EqualTo(0), "no ferries at night");

            ServicePlan plan = FerryService.Plan(Catamaran, sections);
            float oneWay = 3000f / Catamaran.CruiseSpeed + Catamaran.ManoeuvreSeconds + Catamaran.BerthSeconds;
            Assert.That(plan.RunningSeconds, Is.EqualTo(2f * oneWay).Within(1e-2f));
            Assert.That(plan.LayoverSeconds, Is.EqualTo(TransitModes.MinLayoverSeconds(TransitMode.Ferry)), "a ferry rests ten minutes at each end");
            int vessels = FerryService.Vessels(Catamaran, sections, t);
            Assert.That(vessels, Is.EqualTo((int)Math.Ceiling(plan.CycleSeconds / (15 * 60.0) - 1e-4)));

            Timetable often = Timetable.Every(10 * 60);
            Assert.That(FerryService.Vessels(Catamaran, sections, often), Is.GreaterThan(vessels));
            Assert.That(FerryService.YearCents(Catamaran, sections, often), Is.GreaterThan(FerryService.YearCents(Catamaran, sections, t)));

            long fixedCents = 2 * Catamaran.PierUpkeepYearCents + vessels * Catamaran.CostPerYearCents;
            Assert.That(FerryService.YearCents(Catamaran, sections, t), Is.GreaterThan(fixedCents));
            Assert.That(FerryService.BuildCents(Catamaran, 2), Is.EqualTo(2 * Catamaran.PierCents));
            Assert.That(FerryService.PassengersPerHour(Catamaran, 15 * 60), Is.EqualTo(Catamaran.Passengers * 4));
            Assert.That(FerryService.CarsPerHour(Catamaran, 15 * 60), Is.EqualTo(0));
            Assert.That(FerryService.CarsPerHour(RoPax, 30 * 60), Is.EqualTo(2 * RoPax.Cars * 2));
        }

        [Test]
        public void OnlyCarFerriesOfferCarCrossings()
        {
            var piers = new List<(float x, float z)> { (-310f, 0f), (310f, 0f), (-310f, 900f) };
            var sections = new List<float> { 640f, 1100f };
            var crossings = new List<FerryCarCrossing>();
            FerryService.CarCrossings(1, Catamaran, piers, sections, 1800, crossings);
            Assert.That(crossings, Is.Empty);

            FerryService.CarCrossings(1, RoPax, piers, sections, 1800, crossings);
            Assert.That(crossings.Count, Is.EqualTo(6), "every pier to every other, both ways");
            FerryCarCrossing first = crossings[0];
            Assert.That(first.CrossingSeconds, Is.EqualTo(FerryService.SectionSeconds(RoPax, 640f)).Within(1e-3f));
            Assert.That(first.Seconds, Is.EqualTo(RoPax.CarCheckInSeconds + 900f + first.CrossingSeconds).Within(1e-3f));
            Assert.That(first.FareCents, Is.EqualTo(RoPax.CarFareCents));
            FerryCarCrossing longest = crossings.Find(c => c.FromZ == 0f && c.FromX == -310f && c.ToZ == 900f);
            Assert.That(longest.CrossingSeconds, Is.EqualTo(FerryService.SectionSeconds(RoPax, 640f) + FerryService.SectionSeconds(RoPax, 1100f)).Within(1e-2f));
            Assert.That(longest.FromBerth, Is.EqualTo(0L), "piers of the line's own");

            // Piers at a port's linkspans (issue #213): each crossing knows the berths it leaves from and arrives at, and so does a quote.
            var atPorts = new List<FerryCarCrossing>();
            FerryService.CarCrossings(1, RoPax, piers, sections, 1800, atPorts, new List<long> { 0x100, 0, 0x300 });
            FerryCarCrossing toThird = atPorts.Find(c => c.FromX == -310f && c.FromZ == 0f && c.ToZ == 900f);
            Assert.That(toThird.FromBerth, Is.EqualTo(0x100L));
            Assert.That(toThird.ToBerth, Is.EqualTo(0x300L));
            FerryCarQuote q = FerryService.BestCarTrip(new[] { toThird }, -320f, 0f, -320f, 910f, (ax, az, bx, bz) => 10f, 1_000);
            Assert.That(q.Ok, Is.True);
            Assert.That(q.FromBerth, Is.EqualTo(0x100L));
            Assert.That(q.ToBerth, Is.EqualTo(0x300L));
        }

        [Test]
        public void ADriverTakesTheFerryWhenItBeatsTheRoadOrThereIsNoRoad()
        {
            var piers = new List<(float x, float z)> { (-310f, 0f), (310f, 0f) };
            var crossings = new List<FerryCarCrossing>();
            FerryService.CarCrossings(3, RoPax, piers, new List<float> { 640f }, 1800, crossings);

            // Roads on each bank only: 10 m/s along them, none across the river.
            float Drive(float ax, float az, float bx, float bz)
            {
                if (Math.Sign(ax) != Math.Sign(bx)) return -1f;
                return (Math.Abs(ax - bx) + Math.Abs(az - bz)) / 10f;
            }

            FerryCarQuote q = FerryService.BestCarTrip(crossings, -800f, 200f, 800f, -200f, Drive, 1_000);
            Assert.That(q.Ok, Is.True);
            Assert.That(q.Line, Is.EqualTo(3));
            Assert.That(crossings[q.Crossing].FromX, Is.EqualTo(-310f), "from the west bank's pier");
            float expected = (490f + 200f) / 10f + crossings[q.Crossing].Seconds + (490f + 200f) / 10f;
            Assert.That(q.Seconds, Is.EqualTo(expected).Within(1e-2f));
            Assert.That(q.FareCents, Is.EqualTo(RoPax.CarFareCents));
            Assert.That(q.GeneralisedSeconds, Is.EqualTo(expected + RoPax.CarFareCents / (1_000 / 3600f)).Within(0.5f));

            Assert.That(FerryService.BeatsRoad(q, 0f, 0, 1_000), Is.True, "no road across");
            Assert.That(FerryService.BeatsRoad(q, q.GeneralisedSeconds + 60f, 0, 1_000), Is.True, "a long way round by a bridge");
            Assert.That(FerryService.BeatsRoad(q, 300f, 0, 1_000), Is.False, "a bridge close by");

            // Not running (at night): no crossing.
            var night = new List<FerryCarCrossing>();
            foreach (FerryCarCrossing c in crossings)
            {
                FerryCarCrossing n = c;
                n.HeadwaySeconds = 0;
                night.Add(n);
            }

            Assert.That(FerryService.BestCarTrip(night, -800f, 200f, 800f, -200f, Drive, 1_000).Ok, Is.False);
            Assert.That(FerryService.BeatsRoad(FerryService.BestCarTrip(night, -800f, 200f, 800f, -200f, Drive, 1_000), 0f, 0, 1_000), Is.False);
        }

        [Test]
        public void VesselsSailPierToPierAndRestAtTheEnds()
        {
            FerryRoute route = Plan(Catamaran, River, (-310f, 0f), (310f, 0f));
            Assert.That(route.Ok, Is.True, route.Problem);
            ServicePlan plan = FerryService.Plan(Catamaran, route.SectionMetres);

            // Berthed, it lies alongside the pier's face (the pier's point here): half its beam and the fenders' gap out, heading along the face.
            float off = Catamaran.Beam * 0.5f + FerryService.BerthGapMetres;
            Assert.That(FerryService.VesselAt(Catamaran, route, 0, 1, 0.0, out float x, out float z, out float yaw), Is.True);
            Assert.That(x, Is.EqualTo(-310f + off).Within(1f), "it lies at the first pier");
            Assert.That(Math.Abs(Math.Sin(yaw)), Is.LessThan(0.05), "alongside: across the way out");

            // Leaving, it turns from the berth to the way east.
            FerryService.VesselAt(Catamaran, route, 0, 1, Catamaran.ManoeuvreSeconds * 0.5 + 30.0, out _, out _, out yaw);
            Assert.That(yaw, Is.EqualTo((float)(Math.PI / 2)).Within(0.05f), "heading east once away");

            float span = FerryService.SectionSeconds(Catamaran, route.SectionMetres[0]);
            FerryService.VesselAt(Catamaran, route, 0, 1, (span - Catamaran.BerthSeconds) * 0.5, out x, out z, out _);
            Assert.That(x, Is.EqualTo(0f).Within(30f), "half way over");

            FerryService.VesselAt(Catamaran, route, 0, 1, span + plan.LayoverSeconds * 0.5, out x, out _, out _);
            Assert.That(x, Is.EqualTo(310f - off).Within(1f), "resting at the far pier");

            // No jump: just before and just after it berths it is within a metre of the berth.
            FerryService.VesselAt(Catamaran, route, 0, 1, span - Catamaran.BerthSeconds - 0.5, out float before, out _, out _);
            FerryService.VesselAt(Catamaran, route, 0, 1, span - Catamaran.BerthSeconds + 0.5, out float after, out _, out _);
            Assert.That(before, Is.EqualTo(after).Within(1f));

            FerryService.VesselAt(Catamaran, route, 0, 1, span + plan.LayoverSeconds + (span - Catamaran.BerthSeconds) * 0.25, out x, out _, out yaw);
            Assert.That(x, Is.GreaterThan(0f), "on the way back, a quarter over");
            Assert.That(Math.Cos(yaw - (float)(-Math.PI / 2)), Is.GreaterThan(0.95), "heading west");

            // Two vessels are half a cycle apart; the same time gives the same place.
            FerryService.VesselAt(Catamaran, route, 1, 2, 0.0, out float x1, out _, out _);
            FerryService.VesselAt(Catamaran, route, 0, 2, plan.CycleSeconds * 0.5, out float x0, out _, out _);
            Assert.That(x1, Is.EqualTo(x0).Within(1e-3f));
            Assert.That(FerryService.VesselAt(Catamaran, null, 0, 1, 0.0, out _, out _, out _), Is.False);
        }

        /// <summary>
        /// A berthed ferry lies at its pier's berthing face as the view draws
        /// it: a catamaran alongside, a car ferry stern-to with its bow out,
        /// each the fenders' gap off the face; the way in and out eases to it.
        /// </summary>
        [Test]
        public void BerthedFerriesLieAtTheirPiersFaces()
        {
            // A way east from a pier at the origin to one 1 km off.
            FerryRoute route = FerryRoute.Of(new[] { (0f, 0f), (200f, 0f), (600f, 0f), (1000f, 0f) }, new[] { true, false, false, true });
            var faces = new List<(float x, float z)> { (25f, 0f), (980f, 0f) };

            FerryService.BerthPose(RoPax, route, 0, faces[0], out float x, out float z, out float yaw);
            Assert.That(x, Is.EqualTo(25f + RoPax.LengthMetres * 0.5f + FerryService.BerthGapMetres).Within(1e-3f), "stern on the face, the ship out over the water");
            Assert.That(z, Is.EqualTo(0f).Within(1e-3f));
            Assert.That(yaw, Is.EqualTo((float)(Math.PI / 2)).Within(1e-3f), "bow out");

            FerryService.BerthPose(Catamaran, route, 0, faces[0], out x, out z, out yaw);
            Assert.That(x, Is.EqualTo(25f + Catamaran.Beam * 0.5f + FerryService.BerthGapMetres).Within(1e-3f), "its side on the face");
            Assert.That(Math.Abs(Math.Sin(yaw)), Is.LessThan(1e-3), "alongside the face");

            FerryService.BerthPose(Catamaran, route, 1, faces[1], out x, out _, out _);
            Assert.That(x, Is.EqualTo(980f - Catamaran.Beam * 0.5f - FerryService.BerthGapMetres).Within(1e-3f), "the far pier faces west");

            // The vessels lie there, and the same moment always gives the same place.
            Assert.That(FerryService.VesselAt(RoPax, route, faces, 0, 1, 0.0, out float vx, out float vz, out float vyaw), Is.True);
            FerryService.BerthPose(RoPax, route, 0, faces[0], out x, out z, out yaw);
            Assert.That(vx, Is.EqualTo(x).Within(1e-3f));
            Assert.That(vz, Is.EqualTo(z).Within(1e-3f));
            Assert.That(vyaw, Is.EqualTo(yaw).Within(1e-3f));
            FerryService.VesselAt(RoPax, route, faces, 0, 1, 1234.5, out float ax, out float az, out _);
            FerryService.VesselAt(RoPax, route, faces, 0, 1, 1234.5, out float bx, out float bz, out _);
            Assert.That((ax, az), Is.EqualTo((bx, bz)));

            // Through the whole round no step jumps more than a ship's speed allows.
            ServicePlan plan = FerryService.Plan(RoPax, route.SectionMetres);
            FerryService.VesselAt(RoPax, route, faces, 0, 1, 0.0, out float px, out float pz, out _);
            for (double t = 1.0; t < plan.CycleSeconds; t += 1.0)
            {
                FerryService.VesselAt(RoPax, route, faces, 0, 1, t, out float qx, out float qz, out _);
                double step = Math.Sqrt((qx - px) * (qx - px) + (qz - pz) * (qz - pz));
                Assert.That(step, Is.LessThan(RoPax.CruiseSpeed * 3.0), $"at {t} s");
                px = qx;
                pz = qz;
            }
        }

        [Test]
        public void EveryFerryTypeIsWhole()
        {
            Assert.That(FerryCatalog.Types.Count, Is.GreaterThanOrEqualTo(2));
            var ids = new HashSet<string>();
            foreach (FerryType t in FerryCatalog.Types)
            {
                Assert.That(ids.Add(t.Id), Is.True, t.Id);
                Assert.That(t.Passengers, Is.GreaterThan(0), t.Id);
                Assert.That(t.CruiseSpeed, Is.GreaterThan(0f), t.Id);
                Assert.That(t.DraughtMetres, Is.GreaterThan(0f), t.Id);
                Assert.That(t.AirDraughtMetres, Is.GreaterThan(t.DraughtMetres), t.Id);
                Assert.That(t.PierCents, Is.GreaterThan(0), t.Id);
                Assert.That(t.AssetId, Does.Contain("/"), t.Id);
                Assert.That(t.CarFareCents > 0, Is.EqualTo(t.CarriesCars), t.Id);
            }

            Assert.That(RoPax.CarriesCars, Is.True);
            Assert.That(Catamaran.CarriesCars, Is.False);
            Assert.That(FerryCatalog.Type("ferry.none"), Is.Null);
        }
    }
}
