using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    public class TrafficTests
    {
        // 3 by 3 grid, 100 m blocks. Node id = x * 3 + z, at (x * 100, 0, z * 100).
        const int South = 3;   // (100, 0)
        const int West = 1;    // (0, 100)
        const int Centre = 4;  // (100, 100)
        const int North = 5;   // (100, 200)
        const int East = 7;    // (200, 100)

        static TrafficNetwork Grid(IntersectionControl fourWay = IntersectionControl.Signal) =>
            GridNetwork.Build(new GridNetwork.Options { FourWayControl = fourWay });

        static ulong Run(TrafficSim sim, ulong from, int maxTicks, System.Action<TrafficSim> eachTick = null)
        {
            ulong tick = from;
            for (int i = 0; i < maxTicks; i++)
            {
                sim.Step(++tick);
                eachTick?.Invoke(sim);
                if (sim.ActiveCount == 0 && sim.PendingCount == 0)
                {
                    break;
                }
            }

            return tick;
        }

        static void AssertJunctionsSafe(TrafficSim sim)
        {
            TrafficNetwork network = sim.Network;
            foreach (Turn turn in network.Turns)
            {
                if (sim.UsersOf(turn.Id) <= 0)
                {
                    continue;
                }

                foreach (int other in turn.Conflicts)
                {
                    Assert.That(sim.UsersOf(other), Is.EqualTo(0),
                        $"Conflicting turns {turn.Id} ({turn.Kind}) and {other} ({network.Turns[other].Kind}) in use at once, tick {sim.Tick}");
                }
            }

            foreach (Lane lane in network.Lanes)
            {
                Assert.That(sim.ReservedOn(lane.Id), Is.LessThanOrEqualTo(lane.Length + AgentProfile.Bus.Footprint),
                    $"Lane {lane.Id} over-reserved at tick {sim.Tick}");
            }
        }

        // ------------------------------------------------------------ geometry and network

        [Test]
        public void PolylineMeasuresAndSamples()
        {
            var line = new Polyline(new float3(0, 0, 0), new float3(10, 0, 0), new float3(10, 0, 5));
            Assert.That(line.Length, Is.EqualTo(15f).Within(1e-4f));
            Assert.That(line.PointAt(12f).z, Is.EqualTo(2f).Within(1e-4f));
            Assert.That(line.PointAt(-3f).x, Is.EqualTo(0f));
            Assert.That(line.PointAt(99f).z, Is.EqualTo(5f));
            Assert.That(line.Reversed().Start.z, Is.EqualTo(5f));
        }

        [Test]
        public void PolylinesCrossButDoNotCrossAtSharedEnds()
        {
            var a = new Polyline(new float3(-5, 0, 0), new float3(5, 0, 0));
            var b = new Polyline(new float3(0, 0, -5), new float3(0, 0, 5));
            var c = new Polyline(new float3(5, 0, 0), new float3(5, 0, 9));
            Assert.That(Polyline.Crosses(a, b), Is.True);
            Assert.That(Polyline.Crosses(a, c), Is.False);
        }

        [Test]
        public void TurnsAreClassifiedFromHeadings()
        {
            var north = new float2(0, 1);
            Assert.That(TrafficNetworkBuilder.Classify(north, north), Is.EqualTo(TurnKind.Straight));
            Assert.That(TrafficNetworkBuilder.Classify(north, new float2(-1, 0)), Is.EqualTo(TurnKind.Left));
            Assert.That(TrafficNetworkBuilder.Classify(north, new float2(1, 0)), Is.EqualTo(TurnKind.Right));
            Assert.That(TrafficNetworkBuilder.Classify(north, -north), Is.EqualTo(TurnKind.UTurn));
        }

        [Test]
        public void GridHasLanesTurnsAndConflicts()
        {
            TrafficNetwork network = Grid();
            Assert.That(network.Lanes.Count, Is.EqualTo(12 * 4), "12 roads, 2 driving lanes and 2 sidewalks each");

            int northIn = GridNetwork.DrivingLane(network, South, Centre);
            int northOut = GridNetwork.DrivingLane(network, Centre, North);
            int westIn = GridNetwork.DrivingLane(network, East, Centre);
            int westOut = GridNetwork.DrivingLane(network, Centre, West);
            Turn northStraight = TurnBetween(network, northIn, northOut);
            Turn westStraight = TurnBetween(network, westIn, westOut);
            Turn northRight = TurnBetween(network, northIn, GridNetwork.DrivingLane(network, Centre, East));
            Assert.That(northStraight.Kind, Is.EqualTo(TurnKind.Straight));
            Assert.That(northRight.Kind, Is.EqualTo(TurnKind.Right), "on the right-hand side, turning east from northbound is a right turn");
            Assert.That(northStraight.ConflictsWith(westStraight.Id), Is.True, "crossing straight movements conflict");
            Assert.That(northStraight.ConflictsWith(northRight.Id), Is.False, "movements from the same lane don't");

            int crosswalks = 0;
            foreach (int id in network.Intersections[Centre].Turns)
            {
                Turn turn = network.Turns[id];
                if (turn.Kind == TurnKind.Crosswalk)
                {
                    crosswalks++;
                    Assert.That(turn.Conflicts.Count, Is.GreaterThan(0), "a crosswalk crosses traffic");
                }
                else if (turn.Kind == TurnKind.SidewalkCorner)
                {
                    Assert.That(turn.Conflicts.Count, Is.EqualTo(0));
                }
            }

            Assert.That(crosswalks, Is.EqualTo(4));
            Assert.That(network.Intersections[Centre].Control, Is.EqualTo(IntersectionControl.Signal));
            Assert.That(network.Intersections[0].Control, Is.EqualTo(IntersectionControl.Uncontrolled), "corners have two roads");
        }

        [Test]
        public void DefaultSignalPlanNeverGreensConflictingProtectedMovements()
        {
            TrafficNetwork network = Grid();
            SignalPlan plan = network.Intersections[Centre].Signals;
            Assert.That(plan.Stages.Count, Is.EqualTo(2));
            foreach (SignalStage stage in plan.Stages)
            {
                foreach (int a in stage.Protected)
                {
                    foreach (int b in stage.Protected)
                    {
                        Assert.That(network.Turns[a].ConflictsWith(b), Is.False, $"turns {a} and {b} both protected");
                    }
                }
            }

            (int s0, SignalPhase p0, _) = plan.StateAt(0);
            Assert.That((s0, p0), Is.EqualTo((0, SignalPhase.Green)));
            (int s1, SignalPhase p1, _) = plan.StateAt((ulong)(plan.Stages[0].GreenTicks + plan.AmberTicks + plan.AllRedTicks));
            Assert.That((s1, p1), Is.EqualTo((1, SignalPhase.Green)));
            Assert.That(plan.StateAt((ulong)plan.CycleTicks).stage, Is.EqualTo(0));
        }

        static Turn TurnBetween(TrafficNetwork network, int from, int to)
        {
            foreach (int id in network.Lanes[from].TurnsAtEnd)
            {
                if (network.Turns[id].ToLane == to)
                {
                    return network.Turns[id];
                }
            }

            Assert.Fail($"No turn from lane {from} to {to}");
            return null;
        }

        // ------------------------------------------------------------ pathfinding

        [Test]
        public void CarRouteAlternatesLanesAndTurnsOnDrivingLanesOnly()
        {
            TrafficNetwork network = Grid();
            var finder = new Pathfinder(network);
            int start = GridNetwork.DrivingLane(network, 0, 1);
            int end = GridNetwork.DrivingLane(network, 7, 8);
            Route route = finder.Find(TravelMode.Car, 16f, start, 10f, end, 40f);
            Assert.That(route, Is.Not.Null);
            Assert.That(route.Steps[0].Traversable, Is.EqualTo(start));
            Assert.That(route.Steps[route.Steps.Count - 1].Traversable, Is.EqualTo(end));
            for (int i = 0; i < route.Steps.Count; i++)
            {
                int trav = route.Steps[i].Traversable;
                Assert.That(network.IsTurnTraversable(trav), Is.EqualTo(i % 2 == 1));
                if (!network.IsTurnTraversable(trav))
                {
                    Assert.That(network.Lanes[trav].Kind, Is.EqualTo(LaneKind.Driving));
                }
            }

            Route again = finder.Find(TravelMode.Car, 16f, start, 10f, end, 40f);
            Assert.That(again.Steps, Is.EqualTo(route.Steps), "same query, same route");
        }

        [Test]
        public void CarOnTheSameLaneBehindItsDestinationDrivesRoundTheBlock()
        {
            TrafficNetwork network = Grid();
            var finder = new Pathfinder(network);
            int lane = GridNetwork.DrivingLane(network, South, Centre);
            Route ahead = finder.Find(TravelMode.Car, 16f, lane, 10f, lane, 50f);
            Assert.That(ahead.Steps.Count, Is.EqualTo(1));
            Route behind = finder.Find(TravelMode.Car, 16f, lane, 50f, lane, 10f);
            Assert.That(behind, Is.Not.Null);
            Assert.That(behind.Steps.Count, Is.GreaterThan(4));
        }

        [Test]
        public void PedestriansWalkSidewalksEitherWayAndCrossAtCrosswalks()
        {
            TrafficNetwork network = Grid();
            var finder = new Pathfinder(network);
            int start = GridNetwork.Sidewalk(network, South, Centre);
            int end = GridNetwork.Sidewalk(network, Centre, East);
            Route route = finder.Find(TravelMode.Walk, 1.4f, start, 40f, end, 40f);
            Assert.That(route, Is.Not.Null);
            foreach (RouteStep step in route.Steps)
            {
                if (network.IsTurnTraversable(step.Traversable))
                {
                    Assert.That(network.Turns[network.TurnOf(step.Traversable)].IsWalking, Is.True);
                }
                else
                {
                    Assert.That(network.Lanes[step.Traversable].Kind, Is.EqualTo(LaneKind.Sidewalk));
                }
            }

            Route back = finder.Find(TravelMode.Walk, 1.4f, start, 40f, start, 10f);
            Assert.That(back.Steps.Count, Is.EqualTo(1));
            Assert.That(back.Steps[0].Forward, Is.False, "walks back along the same sidewalk");
            Assert.That(finder.Find(TravelMode.Car, 16f, start, 10f, end, 10f), Is.Null, "cars don't use sidewalks");
        }

        [Test]
        public void BannedTurnsAreAvoided()
        {
            TrafficNetwork network = Grid();
            var finder = new Pathfinder(network);
            int start = GridNetwork.DrivingLane(network, South, Centre);
            int end = GridNetwork.DrivingLane(network, Centre, North);
            Route direct = finder.Find(TravelMode.Car, 16f, start, 10f, end, 50f);
            int straight = network.TurnOf(direct.Steps[1].Traversable);
            Route around = finder.Find(TravelMode.Car, 16f, start, 10f, end, 50f, new[] { straight });
            Assert.That(around, Is.Not.Null);
            foreach (RouteStep step in around.Steps)
            {
                Assert.That(step.Traversable, Is.Not.EqualTo(network.TurnTraversable(straight)));
            }
        }

        // ------------------------------------------------------------ movement

        [TestCase(DetailMode.Everything)]
        [TestCase(DetailMode.Nothing)]
        public void SingleCarArrivesInAboutFreeFlowTime(DetailMode detail)
        {
            TrafficNetwork network = Grid(IntersectionControl.Uncontrolled);
            var sim = new TrafficSim(network);
            sim.SetDetail(detail, default);
            int start = GridNetwork.DrivingLane(network, South, Centre);
            int end = GridNetwork.DrivingLane(network, Centre, North);
            int id = sim.AddTrip(TravelMode.Car, start, 0f, end, 80f, 0);
            Run(sim, 0, 60 * SimConstants.TicksPerSecond);

            TrafficAgent car = sim.Agents[id];
            Assert.That(car.Finished, Is.True);
            Assert.That(sim.Stats.Arrived, Is.EqualTo(1));
            double expected = car.Route.Seconds;
            Assert.That(sim.Stats.TripSeconds, Is.InRange(expected * 0.6, expected * 1.6), "about the free-flow estimate");
        }

        // Heavy rain: the weather's own factors, so this follows WeatherEffects if it is retuned.
        static readonly WeatherState HeavyRain = new() { Condition = WeatherCondition.HeavyRain, PrecipitationRate = 8f, Temperature = 12f, Visibility = 5000f, GroundWetness = 1f };

        // Long blocks, so a car has room to reach its free speed before the junction.
        static TrafficNetwork LongGrid() =>
            GridNetwork.Build(new GridNetwork.Options { BlockSize = 400f, FourWayControl = IntersectionControl.Uncontrolled });

        static (float topSpeed, double seconds) DriveOneCar(bool heavyRain)
        {
            TrafficNetwork network = LongGrid();
            var sim = new TrafficSim(network);
            if (heavyRain)
            {
                sim.SetWeather(WeatherEffects.TrafficSpeedFactor(HeavyRain), WeatherEffects.TrafficHeadwayFactor(HeavyRain));
            }

            int start = GridNetwork.DrivingLane(network, South, Centre);
            int end = GridNetwork.DrivingLane(network, Centre, North);
            int id = sim.AddTrip(TravelMode.Car, start, 0f, end, 80f, 0);
            float top = 0f;
            Run(sim, 0, 120 * SimConstants.TicksPerSecond, s => top = math.max(top, s.Agents[id].Speed));
            Assert.That(sim.Agents[id].Finished, Is.True);
            return (top, sim.Stats.TripSeconds);
        }

        [Test]
        public void HeavyRainLowersACarsFreeSpeed()
        {
            float factor = WeatherEffects.TrafficSpeedFactor(HeavyRain);
            Assert.That(factor, Is.LessThan(0.9f));

            TrafficNetwork network = LongGrid();
            float limit = network.SpeedLimitOf(GridNetwork.DrivingLane(network, South, Centre), TravelMode.Car);
            (float dryTop, double drySeconds) = DriveOneCar(false);
            (float wetTop, double wetSeconds) = DriveOneCar(true);

            Assert.That(dryTop, Is.GreaterThan(limit * factor + 0.5f), "on dry roads it gets past the wet-weather speed");
            Assert.That(wetTop, Is.LessThanOrEqualTo(limit * factor + 0.01f), "in heavy rain it keeps under the lowered free speed");
            Assert.That(wetSeconds, Is.GreaterThan(drySeconds), "and the trip takes longer");
        }

        [Test]
        public void BadWeatherLengthensTheGapAndOutlastsARoadEdit()
        {
            var sim = new TrafficSim(Grid());
            Assert.That(sim.WeatherSpeedFactor, Is.EqualTo(1f));
            Assert.That(sim.WeatherHeadwayFactor, Is.EqualTo(1f));
            sim.SetWeather(WeatherEffects.TrafficSpeedFactor(HeavyRain), WeatherEffects.TrafficHeadwayFactor(HeavyRain));
            Assert.That(sim.WeatherHeadwayFactor, Is.GreaterThan(1.2f));

            // Kept across a road edit.
            TrafficSim rebuilt = TrafficSim.Rebuild(sim, Grid());
            Assert.That(rebuilt.WeatherSpeedFactor, Is.EqualTo(sim.WeatherSpeedFactor));
            Assert.That(rebuilt.WeatherHeadwayFactor, Is.EqualTo(sim.WeatherHeadwayFactor));
        }

        [Test]
        public void CarsQueueWithoutOverlapping()
        {
            TrafficNetwork network = Grid();
            var sim = new TrafficSim(network);
            int start = GridNetwork.DrivingLane(network, South, Centre);
            int end = GridNetwork.DrivingLane(network, Centre, North);
            for (int i = 0; i < 8; i++)
            {
                sim.AddTrip(TravelMode.Car, start, 5f, end, 80f, (ulong)(i * 20));
            }

            Run(sim, 0, 5 * 60 * SimConstants.TicksPerSecond, s =>
            {
                AssertJunctionsSafe(s);
                IReadOnlyList<int> queue = s.QueueOf(start);
                for (int i = 1; i < queue.Count; i++)
                {
                    TrafficAgent leader = s.Agents[queue[i - 1]];
                    TrafficAgent follower = s.Agents[queue[i]];
                    Assert.That(s.CurrentDistance(follower), Is.LessThanOrEqualTo(s.CurrentDistance(leader) - leader.Profile.Length + 0.01f),
                        $"overlap at tick {s.Tick}");
                }
            });

            Assert.That(sim.Stats.Arrived, Is.EqualTo(8));
        }

        [Test]
        public void SignalsHoldTrafficOnRed()
        {
            TrafficNetwork network = Grid();
            var sim = new TrafficSim(network);
            SignalPlan plan = network.Intersections[Centre].Signals;
            int start = GridNetwork.DrivingLane(network, South, Centre);
            int end = GridNetwork.DrivingLane(network, Centre, North);
            Turn straight = TurnBetween(network, start, end);
            int stage = plan.Stages[0].Protected.Contains(straight.Id) ? 0 : 1;
            bool sawRed = false;

            // Arrive while the other stage is green.
            ulong otherGreen = (ulong)(stage == 0 ? plan.Stages[0].GreenTicks + plan.AmberTicks + plan.AllRedTicks : 0);
            sim.AddTrip(TravelMode.Car, start, 70f, end, 80f, otherGreen);
            Run(sim, 0, 3 * 60 * SimConstants.TicksPerSecond, s =>
            {
                foreach (int id in s.Active)
                {
                    TrafficAgent car = s.Agents[id];
                    sawRed |= car.Waiting == WaitReason.Signal;
                    if (network.IsTurnTraversable(car.CurrentStep.Traversable))
                    {
                        (int now, SignalPhase phase, _) = plan.StateAt(s.Tick);
                        Assert.That(now == stage || phase != SignalPhase.Green, Is.True, "entered on the other stage's green");
                    }
                }
            });

            Assert.That(sawRed, Is.True);
            Assert.That(sim.Stats.Arrived, Is.EqualTo(1));
        }

        [Test]
        public void PriorityToTheRightAtUncontrolledJunctions()
        {
            TrafficNetwork network = Grid(IntersectionControl.Uncontrolled);
            var sim = new TrafficSim(network);
            int northbound = sim.AddTrip(TravelMode.Car, GridNetwork.DrivingLane(network, South, Centre), 60f,
                GridNetwork.DrivingLane(network, Centre, North), 60f, 0);
            int westbound = sim.AddTrip(TravelMode.Car, GridNetwork.DrivingLane(network, East, Centre), 60f,
                GridNetwork.DrivingLane(network, Centre, West), 60f, 0);
            ulong northEntered = 0;
            ulong westEntered = 0;
            Run(sim, 0, 60 * SimConstants.TicksPerSecond, s =>
            {
                AssertJunctionsSafe(s);
                if (northEntered == 0 && s.Agents[northbound].Step >= 1)
                {
                    northEntered = s.Tick;
                }

                if (westEntered == 0 && s.Agents[westbound].Step >= 1)
                {
                    westEntered = s.Tick;
                }
            });

            Assert.That(westEntered, Is.GreaterThan(0ul));
            Assert.That(westEntered, Is.LessThan(northEntered), "the car from the right goes first");
            Assert.That(sim.Stats.Arrived, Is.EqualTo(2));
        }

        [Test]
        public void StopSignsMakeVehiclesStop()
        {
            TrafficNetwork network = Grid(IntersectionControl.StopSign);
            var sim = new TrafficSim(network);
            int id = sim.AddTrip(TravelMode.Car, GridNetwork.DrivingLane(network, South, Centre), 40f,
                GridNetwork.DrivingLane(network, Centre, North), 60f, 0);
            bool stopped = false;
            Run(sim, 0, 60 * SimConstants.TicksPerSecond, s =>
            {
                TrafficAgent car = s.Agents[id];
                if (!car.Finished && car.Step == 0 && car.Waiting == WaitReason.StopSign)
                {
                    stopped |= car.Speed < 0.1f;
                }
            });

            Assert.That(stopped, Is.True);
            Assert.That(sim.Stats.Arrived, Is.EqualTo(1));
        }

        [Test]
        public void PedestriansCrossAndArrive()
        {
            TrafficNetwork network = Grid();
            var sim = new TrafficSim(network);
            int id = sim.AddTrip(TravelMode.Walk, GridNetwork.Sidewalk(network, South, Centre), 70f,
                GridNetwork.Sidewalk(network, West, Centre), 70f, 0);
            Assert.That(id, Is.GreaterThanOrEqualTo(0));
            Run(sim, 0, 10 * 60 * SimConstants.TicksPerSecond, AssertJunctionsSafe);
            Assert.That(sim.Agents[id].Finished, Is.True);
            Assert.That(sim.Stats.Arrived, Is.EqualTo(1));
        }

        static TrafficSim BusyGrid(DetailMode detail, float4 area, uint seed)
        {
            TrafficNetwork network = Grid();
            var sim = new TrafficSim(network);
            sim.SetDetail(detail, area);
            var random = new Random(seed);
            var driving = new List<int>();
            var sidewalks = new List<int>();
            foreach (Lane lane in network.Lanes)
            {
                (lane.Kind == LaneKind.Driving ? driving : sidewalks).Add(lane.Id);
            }

            for (int i = 0; i < 120; i++)
            {
                bool walk = i % 4 == 3;
                List<int> lanes = walk ? sidewalks : driving;
                int a = lanes[random.NextInt(lanes.Count)];
                int b = lanes[random.NextInt(lanes.Count)];
                sim.AddTrip(walk ? TravelMode.Walk : TravelMode.Car, a, random.NextFloat(5f, 60f), b, random.NextFloat(5f, 60f),
                    (ulong)random.NextInt(0, 60 * SimConstants.TicksPerSecond));
            }

            return sim;
        }

        [TestCase(DetailMode.Everything)]
        [TestCase(DetailMode.Nothing)]
        [TestCase(DetailMode.Area)]
        public void BusyGridIsSafeAndEveryTripEnds(DetailMode detail)
        {
            TrafficSim sim = BusyGrid(detail, new float4(-50, -50, 120, 120), 7);
            Run(sim, 0, 30 * 60 * SimConstants.TicksPerSecond, AssertJunctionsSafe);
            TrafficStats stats = sim.Stats;
            Assert.That(sim.ActiveCount + sim.PendingCount, Is.EqualTo(0), "every trip ends");
            Assert.That(stats.Arrived + stats.GridlockRemovals + stats.StuckRemovals, Is.EqualTo(stats.TripsAdded - stats.NoRoute));
            Assert.That(stats.Arrived, Is.GreaterThan((stats.TripsAdded - stats.NoRoute) * 9 / 10),
                $"nearly all arrive: {stats.TripsAdded} trips, {stats.NoRoute} without a route, {stats.GridlocksFound} gridlocks, " +
                $"{stats.Reroutes} rerouted, {stats.GridlockRemovals} removed in gridlock, {stats.StuckRemovals} removed when stuck");
        }

        [Test]
        public void SameTripsGiveTheSameRun()
        {
            TrafficSim a = BusyGrid(DetailMode.Area, new float4(-50, -50, 120, 120), 11);
            TrafficSim b = BusyGrid(DetailMode.Area, new float4(-50, -50, 120, 120), 11);
            for (ulong tick = 1; tick <= 4 * 60 * SimConstants.TicksPerSecond; tick++)
            {
                a.Step(tick);
                b.Step(tick);
            }

            Assert.That(a.Stats.Arrived, Is.EqualTo(b.Stats.Arrived));
            Assert.That(a.Active, Is.EqualTo(b.Active));
            foreach (int id in a.Active)
            {
                a.GetPose(a.Agents[id], out float3 pa, out _);
                b.GetPose(b.Agents[id], out float3 pb, out _);
                Assert.That(pa, Is.EqualTo(pb));
            }
        }

        [Test]
        public void MovingTheDetailAreaKeepsEveryAgent()
        {
            TrafficSim sim = BusyGrid(DetailMode.Nothing, default, 3);
            ulong tick = 0;
            for (int round = 0; round < 6; round++)
            {
                tick = Run(sim, tick, 30 * SimConstants.TicksPerSecond, AssertJunctionsSafe);
                var positions = new Dictionary<int, float3>();
                foreach (int id in sim.Active)
                {
                    sim.GetPose(sim.Agents[id], out float3 p, out _);
                    positions[id] = p;
                }

                float x = round * 40f - 50f;
                sim.SetDetail(round % 2 == 0 ? DetailMode.Area : DetailMode.Everything, new float4(x, -50, x + 120, 250));
                foreach (int id in sim.Active)
                {
                    sim.GetPose(sim.Agents[id], out float3 p, out _);
                    Assert.That(math.distance(p, positions[id]), Is.LessThan(0.5f), $"agent {id} jumped when the detail area moved");
                }
            }

            Run(sim, tick, 30 * 60 * SimConstants.TicksPerSecond, AssertJunctionsSafe);
            Assert.That(sim.ActiveCount + sim.PendingCount, Is.EqualTo(0));
        }

        [TestCase(DetailMode.Everything)]
        [TestCase(DetailMode.Nothing)]
        public void GridlockOnARingIsFoundAndBroken(DetailMode detail)
        {
            TrafficSim sim = GridlockedRing(detail);
            Run(sim, 0, 20 * 60 * SimConstants.TicksPerSecond, AssertJunctionsSafe);
            TrafficStats stats = sim.Stats;
            Assert.That(stats.Spawned, Is.EqualTo(16), "a retry is the same trip, not a new one");
            Assert.That(stats.GridlocksFound, Is.GreaterThan(0));
            Assert.That(stats.GridlockRetries + stats.GridlockRemovals, Is.GreaterThan(0), "no other way round: a car is taken off");
            Assert.That(sim.ActiveCount + sim.PendingCount, Is.EqualTo(0), "every retry has run");
            Assert.That(stats.Arrived + stats.GridlockRemovals + stats.StuckRemovals, Is.EqualTo(16));
            Assert.That(stats.Arrived, Is.GreaterThan(8));
        }

        [TestCase(DetailMode.Everything)]
        [TestCase(DetailMode.Nothing)]
        public void CarsTakenOffInAGridlockTryAgainAndTheirTripEndsOnce(DetailMode detail)
        {
            TrafficSim sim = GridlockedRing(detail);
            var ended = new Dictionary<int, int>();
            sim.TripEnded += agent => ended[agent.Id] = ended.TryGetValue(agent.Id, out int n) ? n + 1 : 1;
            int firstRetried = -1;
            ulong takenOffAt = 0;
            Run(sim, 0, 20 * 60 * SimConstants.TicksPerSecond, s =>
            {
                if (firstRetried < 0 && s.Stats.GridlockRetries > 0)
                {
                    foreach (TrafficAgent a in s.Agents)
                    {
                        if (a.GridlockRetries > 0)
                        {
                            firstRetried = a.Id;
                            takenOffAt = s.Tick;
                            Assert.That(a.Finished, Is.False, "queued to go again, not ended");
                            Assert.That(a.Spawned, Is.False);
                            Assert.That(a.DepartTick, Is.EqualTo(s.Tick + GridlockLog.RetryDelay(1)));
                            Assert.That(ended.ContainsKey(a.Id), Is.False, "nobody is told the trip ended");
                            break;
                        }
                    }
                }
            });

            Assert.That(firstRetried, Is.GreaterThanOrEqualTo(0), "a car was taken off and queued");
            TrafficAgent retried = sim.Agents[firstRetried];
            Assert.That(retried.Finished, Is.True);
            Assert.That(retried.Arrived, Is.True, "it went again after the gridlock cleared and got there");
            Assert.That(retried.SpawnTick, Is.LessThan(takenOffAt), "its trip time counts from when it first set off");
            Assert.That(ended.Count, Is.EqualTo(16));
            foreach (KeyValuePair<int, int> e in ended)
            {
                Assert.That(e.Value, Is.EqualTo(1), $"agent {e.Key}'s trip ended once");
            }

            // The ring's corners are marked, close to where it locked.
            Assert.That(sim.Gridlocks.Count, Is.GreaterThan(0));
            foreach (GridlockSpot spot in sim.Gridlocks.Spots)
            {
                Assert.That(spot.X, Is.InRange(-1f, 41f));
                Assert.That(spot.Z, Is.InRange(-1f, 41f));
                Assert.That(spot.TakenOff, Is.GreaterThan(0));
            }
        }

        [Test]
        public void GridlockRetriesAreLimitedAndGivenUpTripsCounted()
        {
            // However often the ring locks again, no trip goes more than MaxRetries times,
            // every trip ends, and the spots count every trip given up.
            TrafficSim sim = GridlockedRing(DetailMode.Everything);
            Run(sim, 0, 60 * 60 * SimConstants.TicksPerSecond, AssertJunctionsSafe);
            foreach (TrafficAgent a in sim.Agents)
            {
                Assert.That(a.GridlockRetries, Is.LessThanOrEqualTo(GridlockLog.MaxRetries));
                if (!a.Arrived)
                {
                    Assert.That(a.Finished, Is.True);
                }
            }

            int givenUp = 0;
            foreach (GridlockSpot spot in sim.Gridlocks.Spots) givenUp += spot.GivenUp;
            Assert.That(givenUp, Is.EqualTo(sim.Stats.GridlockRemovals));
        }

        [Test]
        public void SameGridlockGivesTheSameRetriesAndBytes()
        {
            byte[] Bytes(TrafficSim s)
            {
                using var stream = new System.IO.MemoryStream();
                using (var w = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    s.WriteState(w);
                }

                return stream.ToArray();
            }

            TrafficSim a = GridlockedRing(DetailMode.Nothing);
            TrafficSim b = GridlockedRing(DetailMode.Nothing);
            ulong tick = 0;
            while (a.Stats.GridlockRetries == 0 && tick < 10 * 60 * SimConstants.TicksPerSecond)
            {
                a.Step(++tick);
                b.Step(tick);
            }

            Assert.That(a.Stats.GridlockRetries, Is.GreaterThan(0));
            Assert.That(a.PendingCount, Is.GreaterThan(0), "a trip waits to go again");
            byte[] saved = Bytes(a);
            Assert.That(Bytes(b), Is.EqualTo(saved), "the same city gives the same bytes");

            using var read = new System.IO.BinaryReader(new System.IO.MemoryStream(saved));
            TrafficSim back = TrafficSim.ReadState(read, a.Network);
            Assert.That(back.LoadedExactly, Is.True);
            Assert.That(Bytes(back), Is.EqualTo(saved), "read back, it writes the same bytes");
            Assert.That(back.Stats.GridlockRetries, Is.EqualTo(a.Stats.GridlockRetries));
            Assert.That(back.Gridlocks.Count, Is.EqualTo(a.Gridlocks.Count));
            for (int i = 0; i < a.Agents.Count; i++)
            {
                Assert.That(back.Agents[i].GridlockRetries, Is.EqualTo(a.Agents[i].GridlockRetries));
            }

            for (int i = 0; i < 5 * 60 * SimConstants.TicksPerSecond; i++)
            {
                a.Step(++tick);
                back.Step(tick);
            }

            Assert.That(Bytes(back), Is.EqualTo(Bytes(a)), "and goes on exactly as the saved one");
        }

        /// <summary>Issue #145: the detail area follows the players' views, sent as commands, kept in the state and saved.</summary>
        [Test]
        public void PlayersViewsDetailTheirLanesAndAreSaved()
        {
            byte[] Bytes(TrafficSim s)
            {
                using var stream = new System.IO.MemoryStream();
                using (var w = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    s.WriteState(w);
                }

                return stream.ToArray();
            }

            TrafficSim a = BusyGrid(DetailMode.Views, default, 13);
            TrafficSim b = BusyGrid(DetailMode.Views, default, 13);
            int count = a.Network.TraversableCount;
            for (int t = 0; t < count; t++)
            {
                Assert.That(a.IsDetailed(t), Is.False, "no views yet: nothing detailed");
            }

            var one = new DetailRect(-50, -50, 60, 60);
            var two = new DetailRect(100, 100, 400, 400);
            ulong tick = Run(a, 0, 20 * SimConstants.TicksPerSecond);
            Run(b, 0, 20 * SimConstants.TicksPerSecond);
            foreach (TrafficSim s in new[] { a, b })
            {
                s.SetView(1, new[] { one });
                s.SetView(2, new[] { two });
            }

            int detailed = 0;
            for (int t = 0; t < count; t++)
            {
                float3 mid = a.Network.PathOf(t).PointAt(a.Network.PathOf(t).Length * 0.5f);
                bool inside = one.Contains(mid.x, mid.z) || two.Contains(mid.x, mid.z);
                Assert.That(a.IsDetailed(t), Is.EqualTo(inside), $"lane or turn {t}: detailed in the union of both players' views");
                detailed += inside ? 1 : 0;
            }

            Assert.That(detailed, Is.GreaterThan(0).And.LessThan(count));

            // Saved and read back, the views and the detailed lanes are the same, and it goes on as the saved one.
            byte[] saved = Bytes(a);
            using var read = new System.IO.BinaryReader(new System.IO.MemoryStream(saved));
            TrafficSim back = TrafficSim.ReadState(read, a.Network);
            Assert.That(back.Detail, Is.EqualTo(DetailMode.Views));
            Assert.That(back.Views.Of(1), Is.EqualTo(a.Views.Of(1)));
            Assert.That(back.Views.Of(2), Is.EqualTo(a.Views.Of(2)));
            Assert.That(Bytes(back), Is.EqualTo(saved));
            for (int t = 0; t < count; t++)
            {
                Assert.That(back.IsDetailed(t), Is.EqualTo(a.IsDetailed(t)));
            }

            // A player looking away moves only their own view; the same commands give the same run.
            for (int i = 0; i < 60 * SimConstants.TicksPerSecond; i++)
            {
                if (i == 600)
                {
                    a.SetView(2, null);
                    b.SetView(2, null);
                    back.SetView(2, null);
                }

                a.Step(++tick);
                b.Step(tick);
                back.Step(tick);
            }

            Assert.That(a.Views.Count, Is.EqualTo(1));
            Assert.That(Bytes(b), Is.EqualTo(Bytes(a)));
            Assert.That(Bytes(back), Is.EqualTo(Bytes(a)));
        }

        [Test]
        public void ATrafficSaveOfVersionOneStillReads()
        {
            TrafficSim sim = GridlockedRing(DetailMode.Everything);
            Run(sim, 0, 5 * SimConstants.TicksPerSecond);
            using var stream = new System.IO.MemoryStream();
            using (var w = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                sim.WriteState(w, 4); // agents in the layout before version 5 (every id, no finish ticks)
            }

            // Version 1 ended after the events: cut the version 2 tail (retries count, no retried trips, no spots)
            // and the version 3 tail (no measure yet: its tick and no slowed lanes), and the version 4 tail
            // (no lane changes on single lanes: two counts and no changed agents).
            byte[] v3 = stream.ToArray();
            Assert.That(sim.Stats.GridlockRetries, Is.EqualTo(0));
            Assert.That(sim.Congestion.SlowedLanes, Is.EqualTo(0));
            byte[] v1 = new byte[v3.Length - 12 - 12 - 12];
            System.Array.Copy(v3, v1, v1.Length);
            using var r = new System.IO.BinaryReader(new System.IO.MemoryStream(v1));
            TrafficSim back = TrafficSim.ReadState(r, sim.Network, 1);
            Assert.That(r.BaseStream.Position, Is.EqualTo(v1.Length));
            Assert.That(back.LoadedExactly, Is.True);
            Assert.That(back.ActiveCount, Is.EqualTo(sim.ActiveCount));
            Assert.That(back.Gridlocks.Count, Is.EqualTo(0));
        }

        // ------------------------------------------------------------ live congestion in route costs

        [Test]
        public void ATrafficSaveOfVersionTwoReadsWithFreeFlowCosts()
        {
            TrafficSim sim = GridlockedRing(DetailMode.Everything);
            Run(sim, 0, 5 * SimConstants.TicksPerSecond);
            using var stream = new System.IO.MemoryStream();
            using (var w = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                sim.WriteState(w, 4); // agents in the layout before version 5 (every id, no finish ticks)
            }

            byte[] v3 = stream.ToArray();
            byte[] v2 = new byte[v3.Length - 12 - 12]; // less the version 3 and 4 tails
            System.Array.Copy(v3, v2, v2.Length);
            using var r = new System.IO.BinaryReader(new System.IO.MemoryStream(v2));
            TrafficSim back = TrafficSim.ReadState(r, sim.Network, 2);
            Assert.That(r.BaseStream.Position, Is.EqualTo(v2.Length));
            Assert.That(back.ActiveCount, Is.EqualTo(sim.ActiveCount));
            Assert.That(back.Congestion.SlowedLanes, Is.EqualTo(0));
        }

        [Test]
        public void StandingTrafficIsMeasuredAtFixedTicksAndSaved()
        {
            TrafficSim sim = GridlockedRing(DetailMode.Everything);
            ulong tick = Run(sim, 0, LaneCongestion.IntervalTicks - 1);
            Assert.That(sim.Congestion.MeasuredTick, Is.EqualTo(0ul), "nothing measured between the fixed ticks");
            tick = Run(sim, tick, 1);
            Assert.That(sim.Congestion.MeasuredTick, Is.EqualTo((ulong)LaneCongestion.IntervalTicks));
            Assert.That(sim.Congestion.SlowedLanes, Is.GreaterThan(0), "a ring of standing cars is slow");
            Assert.That(sim.Congestion.ShareOf(sim.Network.Turns[0].FromLane), Is.LessThan(1f));

            using var stream = new System.IO.MemoryStream();
            using (var w = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                sim.WriteState(w);
            }

            stream.Position = 0;
            using var r = new System.IO.BinaryReader(stream);
            TrafficSim back = TrafficSim.ReadState(r, sim.Network);
            Assert.That(back.Congestion.MeasuredTick, Is.EqualTo(sim.Congestion.MeasuredTick));
            for (int l = 0; l < sim.Network.Lanes.Count; l++)
            {
                Assert.That(back.Congestion.ShareOf(l), Is.EqualTo(sim.Congestion.ShareOf(l)));
            }
        }

        [Test]
        public void RoutesGoRoundAMeasuredJam()
        {
            TrafficNetwork network = LongGrid();
            var sim = new TrafficSim(network);
            int start = GridNetwork.DrivingLane(network, West, Centre);
            int jam = GridNetwork.DrivingLane(network, Centre, East);
            int end = GridNetwork.DrivingLane(network, East, 8);
            float speed = AgentProfile.For(TravelMode.Car).MaxSpeed;

            Route free = sim.Pathfinder.Find(TravelMode.Car, speed, start, 100f, end, 50f);
            Assert.That(free.Steps.Exists(s => s.Traversable == jam), Is.True, "the free-flow way goes straight on");

            sim.Congestion.SetShare(jam, 0f);
            Route round = sim.Pathfinder.Find(TravelMode.Car, speed, start, 100f, end, 50f);
            Assert.That(round.Steps.Exists(s => s.Traversable == jam), Is.False, "the jammed lane is left out");
            Assert.That(round.Seconds, Is.GreaterThan(free.Seconds));
            Assert.That(sim.Pathfinder.SecondsAhead(TravelMode.Car, speed, free, 0, 100f), Is.GreaterThan(round.Seconds),
                "the way straight on costs more than the way round now");

            sim.Pathfinder.Congestion = null;
            Route ignoring = sim.Pathfinder.Find(TravelMode.Car, speed, start, 100f, end, 50f);
            Assert.That(ignoring.Seconds, Is.EqualTo(free.Seconds).Within(1e-3f), "without measures the costs are free-flow");
        }

        [TestCase(DetailMode.Everything)]
        [TestCase(DetailMode.Nothing)]
        public void DriversFacingAJamTakeAnotherWayAndArrive(DetailMode detail)
        {
            TrafficNetwork network = LongGrid();
            var sim = new TrafficSim(network);
            sim.SetDetail(detail, default);
            int start = GridNetwork.DrivingLane(network, West, Centre);
            int jam = GridNetwork.DrivingLane(network, Centre, East);
            int end = GridNetwork.DrivingLane(network, East, 8);
            int id = sim.AddTrip(TravelMode.Car, start, network.Lanes[start].Length - 60f, end, 50f, 0);
            Assert.That(sim.Agents[id].Route.Steps.Exists(s => s.Traversable == jam), Is.True);

            // A jam that stays: the lane is held slow every tick, as a queue on it would keep it.
            Run(sim, 0, 3 * 60 * SimConstants.TicksPerSecond, s => s.Congestion.SetShare(jam, 0f));
            TrafficAgent car = sim.Agents[id];
            Assert.That(sim.JamReroutes, Is.EqualTo(1));
            Assert.That(car.Route.Steps.Exists(s => s.Traversable == jam), Is.False);
            Assert.That(car.Arrived, Is.True);
        }

        [Test]
        public void JamReroutesAreTheSameAfterASave()
        {
            static byte[] Bytes(TrafficSim s)
            {
                using var stream = new System.IO.MemoryStream();
                using (var w = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    s.WriteState(w);
                }

                return stream.ToArray();
            }

            TrafficNetwork network = LongGrid();
            var a = new TrafficSim(network);
            int start = GridNetwork.DrivingLane(network, West, Centre);
            int straightOn = GridNetwork.DrivingLane(network, Centre, East);
            int end = GridNetwork.DrivingLane(network, East, 8);
            for (int i = 0; i < 12; i++)
            {
                a.AddTrip(TravelMode.Car, start, 20f + i * 25f, end, 50f, (ulong)(i * 15));
            }

            // Cars starting together on the lane straight on, so the measure finds traffic there.
            for (int i = 0; i < 6; i++)
            {
                a.AddTrip(TravelMode.Car, straightOn, 10f + i * 12f, end, 50f, 0);
            }

            ulong tick = 0;
            for (int i = 0; i < LaneCongestion.IntervalTicks + 30; i++)
            {
                a.Step(++tick);
            }

            byte[] saved = Bytes(a);
            using var read = new System.IO.BinaryReader(new System.IO.MemoryStream(saved));
            TrafficSim back = TrafficSim.ReadState(read, network);
            for (int i = 0; i < 3 * LaneCongestion.IntervalTicks; i++)
            {
                a.Step(++tick);
                back.Step(tick);
            }

            Assert.That(Bytes(back), Is.EqualTo(Bytes(a)), "measures and reroutes go on exactly as the saved traffic");
            Assert.That(back.Congestion.MeasuredTick, Is.EqualTo(a.Congestion.MeasuredTick));
        }

        /// <summary>
        /// Four one-way lanes round a square, 30 m each, every lane full of cars
        /// that want the lane after next: each front car waits for room that
        /// never comes, and there is no other way round.
        /// </summary>
        static TrafficSim GridlockedRing(DetailMode detail)
        {
            var builder = new TrafficNetworkBuilder();
            var corners = new[] { new float3(0, 0, 0), new float3(40, 0, 0), new float3(40, 0, 40), new float3(0, 0, 40) };
            var nodes = new int[4];
            for (int i = 0; i < 4; i++)
            {
                nodes[i] = builder.AddIntersection(corners[i]);
            }

            var lanes = new int[4];
            for (int i = 0; i < 4; i++)
            {
                float3 a = corners[i];
                float3 b = corners[(i + 1) % 4];
                float3 h = math.normalize(b - a);
                lanes[i] = builder.AddLane(LaneKind.Driving, nodes[i], nodes[(i + 1) % 4], new Polyline(a + h * 5f, b - h * 5f), 13.9f);
            }

            for (int i = 0; i < 4; i++)
            {
                builder.AddTurn(lanes[i], lanes[(i + 1) % 4]);
            }

            TrafficNetwork network = builder.Build();
            var sim = new TrafficSim(network);
            sim.SetDetail(detail, default);
            for (int i = 0; i < 4; i++)
            {
                foreach (float d in new[] { 28f, 21f, 14f, 7f })
                {
                    sim.AddTrip(TravelMode.Car, lanes[i], d, lanes[(i + 2) % 4], 10f, 0);
                }
            }

            return sim;
        }

        [Test]
        public void GridlockedCarsRerouteWhenThereIsAnotherWay()
        {
            // The same ring, plus a bypass from corner 0 to corner 2 through a fifth node.
            var builder = new TrafficNetworkBuilder();
            var corners = new[] { new float3(0, 0, 0), new float3(40, 0, 0), new float3(40, 0, 40), new float3(0, 0, 40) };
            var nodes = new int[4];
            for (int i = 0; i < 4; i++)
            {
                nodes[i] = builder.AddIntersection(corners[i]);
            }

            int bypassNode = builder.AddIntersection(new float3(-60, 0, -60));
            var lanes = new int[4];
            for (int i = 0; i < 4; i++)
            {
                float3 a = corners[i];
                float3 b = corners[(i + 1) % 4];
                float3 h = math.normalize(b - a);
                lanes[i] = builder.AddLane(LaneKind.Driving, nodes[i], nodes[(i + 1) % 4], new Polyline(a + h * 5f, b - h * 5f), 13.9f);
            }

            int out1 = builder.AddLane(LaneKind.Driving, nodes[0], bypassNode, new Polyline(new float3(-4, 0, -4), new float3(-56, 0, -56)), 13.9f);
            int back1 = builder.AddLane(LaneKind.Driving, bypassNode, nodes[1], new Polyline(new float3(-56, 0, -58), new float3(36, 0, -2)), 13.9f);
            for (int i = 0; i < 4; i++)
            {
                builder.AddTurn(lanes[i], lanes[(i + 1) % 4]);
            }

            // Only the cars at the front of lane 3 can take the bypass, to lane 1.
            builder.AddTurn(lanes[3], out1);
            builder.AddTurn(out1, back1);
            builder.AddTurn(back1, lanes[1]);

            TrafficNetwork network = builder.Build();
            var sim = new TrafficSim(network);
            for (int i = 0; i < 4; i++)
            {
                foreach (float d in new[] { 28f, 21f, 14f, 7f })
                {
                    sim.AddTrip(TravelMode.Car, lanes[i], d, lanes[(i + 2) % 4], 10f, 0);
                }
            }

            Run(sim, 0, 20 * 60 * SimConstants.TicksPerSecond, AssertJunctionsSafe);
            Assert.That(sim.Stats.GridlocksFound, Is.GreaterThan(0));
            Assert.That(sim.Stats.Reroutes, Is.GreaterThan(0));
            Assert.That(sim.ActiveCount, Is.EqualTo(0));
        }

        // ------------------------------------------------------------ economy seams

        [Test]
        public void FreightGoesByTruckAndIsDeliveredOnArrival()
        {
            TrafficSim sim = new TrafficSim(Grid());
            ulong tick = 0;
            var carrier = new TrafficFreightCarrier(() => sim, () => tick);
            carrier.Dispatch(new Shipment { Id = 42, From = new MapPoint(3, 50), To = new MapPoint(197, 150), Mode = TransportMode.Road });
            Assert.That(carrier.TrucksOnTheRoad, Is.EqualTo(1));
            var delivered = new List<long>();
            while (tick < 10 * 60 * SimConstants.TicksPerSecond && delivered.Count == 0)
            {
                sim.Step(++tick);
                carrier.CollectDelivered(0, delivered);
            }

            Assert.That(delivered, Is.EqualTo(new[] { 42L }));
            Assert.That(tick, Is.GreaterThan((ulong)(20 * SimConstants.TicksPerSecond)), "a truck takes time to drive 300 m");
            Assert.That(carrier.TrucksOnTheRoad, Is.EqualTo(0));
        }

        [Test]
        public void KerbsideDeliveriesUseLoadingZonesAndDoubleParkWhenTheyAreFull()
        {
            // Three vans for a shop at the far corner, sent together: one loading bay there takes
            // one van at a time, three take all three. The sender has no zone, so at its frontage
            // the second and third van double-park while the first loads.
            FreightStats one = DeliverToALoadingZone(1);
            Assert.That(one.AtLoadingZones, Is.EqualTo(3));
            Assert.That(one.NoLoadingZone, Is.EqualTo(3));
            FreightStats three = DeliverToALoadingZone(3);
            Assert.That(three.AtLoadingZones, Is.EqualTo(3));
            Assert.That(three.DoubleParked, Is.EqualTo(2), "only at the sender's frontage");

            // With one bay, at least one van also double-parks at the shop. How many depends on
            // when they arrive, which the vans standing in the lane at the sender change (#182).
            Assert.That(one.DoubleParked, Is.InRange(3, 4));
        }

        static FreightStats DeliverToALoadingZone(int bays)
        {
            TrafficSim sim = new TrafficSim(Grid());
            ulong tick = 0;
            var supply = new ParkingSupply();
            ParkingPlace zone = supply.Add(ParkingPlaceKind.Kerb, ParkingSupply.KerbKey(1, 0), 190, 150, bays);
            zone.Use = BayUse.Loading;
            zone.DriveLane = 0;
            var carrier = new TrafficFreightCarrier(() => sim, () => tick) { Parking = () => supply };
            for (int i = 1; i <= 3; i++)
            {
                carrier.Dispatch(new Shipment { Id = i, FromFirm = -1, ToFirm = -1, LinkId = -1, MassKg = 500, From = new MapPoint(3, 50), To = new MapPoint(197, 150), Mode = TransportMode.Road });
            }

            var delivered = new List<long>();
            while (tick < 60 * 60 * SimConstants.TicksPerSecond && delivered.Count < 3)
            {
                sim.Step(++tick);
                carrier.CollectDelivered(0, delivered);
            }

            Assert.That(delivered.Count, Is.EqualTo(3));
            return carrier.Stats;
        }

        [Test]
        public void FreightWithoutANetworkArrivesAfterAnEstimate()
        {
            ulong tick = 0;
            var carrier = new TrafficFreightCarrier(() => null, () => tick);
            carrier.Dispatch(new Shipment { Id = 1, From = new MapPoint(0, 0), To = new MapPoint(10000, 0), Mode = TransportMode.Road });
            carrier.Dispatch(new Shipment { Id = 2, From = new MapPoint(0, 0), To = new MapPoint(1000, 0), Mode = TransportMode.Rail });
            var delivered = new List<long>();
            carrier.CollectDelivered(0, delivered);
            Assert.That(delivered, Is.Empty);
            tick = 2 * 60 * 60 * SimConstants.TicksPerSecond;
            carrier.CollectDelivered(0, delivered);
            Assert.That(delivered, Is.EqualTo(new[] { 2L, 1L }), "in arrival order");
        }

        [Test]
        public void CommuteTimesComeFromTheNetwork()
        {
            TrafficSim sim = new TrafficSim(Grid());
            var times = new TrafficTravelTimes(() => sim);
            int near = times.CommuteSeconds(new MapPoint(3, 30), new MapPoint(3, 70));
            int far = times.CommuteSeconds(new MapPoint(3, 30), new MapPoint(197, 170));
            Assert.That(near, Is.GreaterThan(0));
            Assert.That(far, Is.GreaterThan(near));
            Assert.That(times.CommuteSeconds(new MapPoint(50000, 0), new MapPoint(3, 30)), Is.EqualTo(-1), "too far from any road");
            Assert.That(new TrafficTravelTimes(() => null).CommuteSeconds(new MapPoint(0, 0), new MapPoint(1000, 0)), Is.GreaterThan(0));
        }

        [Test]
        public void LaneLocatorFindsTheNearestAllowedLane()
        {
            TrafficNetwork network = Grid();
            var locator = new LaneLocator(network);
            Assert.That(locator.TryNearest(new float2(100f + 1.75f, 50f), TravelMode.Car, 100f, out int lane, out float along, out float away), Is.True);
            Assert.That(network.Lanes[lane].Kind, Is.EqualTo(LaneKind.Driving));
            Assert.That(away, Is.LessThan(0.01f));
            Assert.That(along, Is.EqualTo(42f).Within(0.5f));
            Assert.That(locator.TryNearest(new float2(100f + 1.75f, 50f), TravelMode.Walk, 100f, out lane, out _, out away), Is.True);
            Assert.That(network.Lanes[lane].Kind, Is.EqualTo(LaneKind.Sidewalk));
            Assert.That(away, Is.EqualTo(3.25f).Within(0.01f));
        }
    }

    /// <summary>Finished agents are kept an hour, then forgotten; ids are never reused (issue #143).</summary>
    public class TrafficAgentKeepingTests
    {
        static byte[] SavedBytes(TrafficSim s)
        {
            using var stream = new System.IO.MemoryStream();
            using (var w = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                s.WriteState(w);
            }

            return stream.ToArray();
        }

        [Test]
        public void FinishedAgentsAreForgottenAnHourOnAndSavesStayTheSame()
        {
            var sim = new TrafficSim(GridNetwork.Build(new GridNetwork.Options()));
            var lanes = new List<int>();
            foreach (Lane lane in sim.Network.Lanes)
            {
                if (lane.Kind == LaneKind.Driving && lane.Length > 30f) lanes.Add(lane.Id);
            }

            var ended = new List<int>();
            sim.TripEnded += a => ended.Add(a.Id);
            ulong tick = 0;
            int trips = 0;

            // A trip every minute for 80 minutes of the movement clock.
            int first = -1;
            for (int minute = 0; minute < 80; minute++)
            {
                int from = lanes[(minute * 5) % lanes.Count], to = lanes[(minute * 7 + 3) % lanes.Count];
                if (from == to) to = lanes[(minute * 7 + 4) % lanes.Count];
                int id = sim.AddTrip(TravelMode.Car, from, 10f, to, 10f, tick + 1);
                Assert.That(id, Is.EqualTo(sim.Agents.Count - 1), "ids are handed out in order, never reused");
                trips++;
                if (first < 0) first = id;
                for (int i = 0; i < 60 * SimConstants.TicksPerSecond; i++)
                {
                    sim.Step(++tick);
                }

                if (minute == 5)
                {
                    Assert.That(ended, Has.Member(first), "the first trip has ended");
                    Assert.That(sim.Agents[first].Arrived, Is.True, "and is still kept");
                    Assert.That(sim.Agents[first].Route, Is.Not.Null);
                }
            }

            Assert.That(ended.Count, Is.GreaterThan(70), "nearly every trip got there");
            Assert.That(sim.Agents.Count, Is.EqualTo(trips));
            TrafficAgent gone = sim.Agents[first];
            Assert.That(gone.Finished, Is.True, "a forgotten trip still reads as finished");
            Assert.That(gone.Route, Is.Null, "but nothing else of it is kept");
            Assert.That(gone.Id, Is.EqualTo(first));
            Assert.That(sim.KeptCount, Is.LessThan(70), "only the last hour's trips are kept");
            Assert.That(sim.KeptCount, Is.GreaterThan(50));
            int recent = ended[ended.Count - 1];
            Assert.That(sim.Agents[recent].Arrived, Is.True, "trips that ended lately are kept");

            // Read back, the same bytes; and both go on to forget the same trips at the same ticks.
            byte[] saved = SavedBytes(sim);
            using var read = new System.IO.BinaryReader(new System.IO.MemoryStream(saved));
            TrafficSim back = TrafficSim.ReadState(read, sim.Network);
            Assert.That(back.LoadedExactly, Is.True);
            Assert.That(SavedBytes(back), Is.EqualTo(saved), "read back, it writes the same bytes");
            Assert.That(back.Agents.Count, Is.EqualTo(sim.Agents.Count), "ids handed out are kept");
            Assert.That(back.KeptCount, Is.EqualTo(sim.KeptCount));
            for (int minute = 0; minute < 20; minute++)
            {
                int from = lanes[(minute * 3) % lanes.Count], to = lanes[(minute * 11 + 1) % lanes.Count];
                if (from == to) to = lanes[(minute * 11 + 2) % lanes.Count];
                Assert.That(back.AddTrip(TravelMode.Car, from, 10f, to, 10f, tick + 1), Is.EqualTo(sim.AddTrip(TravelMode.Car, from, 10f, to, 10f, tick + 1)));
                for (int i = 0; i < 60 * SimConstants.TicksPerSecond; i++)
                {
                    tick++;
                    sim.Step(tick);
                    back.Step(tick);
                }
            }

            Assert.That(back.KeptCount, Is.EqualTo(sim.KeptCount));
            Assert.That(SavedBytes(back), Is.EqualTo(SavedBytes(sim)), "the loaded game goes on as the saved one");

            // After a road edit (the same roads), kept and forgotten agents stay as they were.
            TrafficSim rebuilt = TrafficSim.Rebuild(sim, GridNetwork.Build(new GridNetwork.Options()));
            Assert.That(rebuilt.Agents.Count, Is.EqualTo(sim.Agents.Count));
            Assert.That(rebuilt.KeptCount, Is.EqualTo(sim.KeptCount));
            Assert.That(rebuilt.Agents[first].Finished, Is.True);
        }
    }
}
