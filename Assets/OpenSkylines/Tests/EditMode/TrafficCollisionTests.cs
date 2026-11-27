using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Vehicles never drive into each other: on a lane, across steps, or in a junction (docs/design/TRAFFIC.md, "Collisions").</summary>
    public class TrafficCollisionTests
    {
        // 3 by 3 grid, 100 m blocks. Node id = x * 3 + z, at (x * 100, 0, z * 100).
        const int South = 3;   // (100, 0)
        const int West = 1;    // (0, 100)
        const int Centre = 4;  // (100, 100)
        const int North = 5;   // (100, 200)
        const int East = 7;    // (200, 100)

        static TrafficNetwork Grid(IntersectionControl fourWay) =>
            GridNetwork.Build(new GridNetwork.Options { FourWayControl = fourWay });

        static void Run(TrafficSim sim, int maxTicks, System.Action<TrafficSim> eachTick)
        {
            ulong tick = 0;
            for (int i = 0; i < maxTicks; i++)
            {
                sim.Step(++tick);
                eachTick(sim);
                if (sim.ActiveCount == 0 && sim.PendingCount == 0)
                {
                    break;
                }
            }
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

        /// <summary>No vehicle overlaps the one ahead of it in a queue, and no turn is used while one it conflicts with still has a tail on it.</summary>
        static void AssertNoCollisions(TrafficSim sim)
        {
            TrafficNetwork network = sim.Network;
            for (int t = 0; t < network.TraversableCount; t++)
            {
                IReadOnlyList<int> queue = sim.QueueOf(t);
                for (int i = 1; i < queue.Count; i++)
                {
                    TrafficAgent leader = sim.Agents[queue[i - 1]];
                    TrafficAgent follower = sim.Agents[queue[i]];
                    Assert.That(sim.CurrentDistance(follower), Is.LessThanOrEqualTo(sim.CurrentDistance(leader) - leader.Profile.Length + 0.01f),
                        $"vehicle {follower.Id} ran into {leader.Id} on traversable {t} at tick {sim.Tick}");
                }
            }

            foreach (Turn turn in network.Turns)
            {
                if (!sim.TailOnTurn(turn.Id))
                {
                    continue;
                }

                foreach (int other in turn.Conflicts)
                {
                    Assert.That(sim.UsersOf(other), Is.EqualTo(0),
                        $"turn {other} in use while a tail is still on turn {turn.Id}, tick {sim.Tick}");
                }
            }
        }

        [Test]
        public void ACarThatAppearsCloseBehindAStoppedOneStopsShortOfIt()
        {
            TrafficNetwork network = Grid(IntersectionControl.Signal);
            var sim = new TrafficSim(network);
            sim.SetDetail(DetailMode.Everything, default);
            SignalPlan plan = network.Intersections[Centre].Signals;
            int start = GridNetwork.DrivingLane(network, South, Centre);
            int end = GridNetwork.DrivingLane(network, Centre, North);
            Turn straight = TurnBetween(network, start, end);
            int stage = plan.Stages[0].Protected.Contains(straight.Id) ? 0 : 1;

            // The first car arrives on red and stops at the line.
            ulong otherGreen = (ulong)(stage == 0 ? plan.Stages[0].GreenTicks + plan.AmberTicks + plan.AllRedTicks : 0);
            int first = sim.AddTrip(TravelMode.Car, start, 70f, end, 80f, otherGreen);
            int second = -1;
            bool emergencyStop = false;
            Run(sim, 3 * 60 * SimConstants.TicksPerSecond, s =>
            {
                TrafficAgent a = s.Agents[first];
                if (second < 0 && a.Spawned && !a.Finished && a.Step == 0 && a.Waiting == WaitReason.Signal && a.Speed < 0.1f)
                {
                    // The second appears as close behind as spawning allows, at half its top speed:
                    // 2 m short of a stopped car, too close for the car-following model to stop in.
                    second = s.AddTrip(TravelMode.Car, start, a.Distance - a.Profile.Footprint - 0.01f, end, 80f, s.Tick + 1);
                }

                if (second >= 0)
                {
                    TrafficAgent b = s.Agents[second];
                    if (b.Spawned && !b.Finished)
                    {
                        float gap = s.GapToVehicleAhead(b);
                        Assert.That(gap, Is.GreaterThanOrEqualTo(TrafficSim.CollisionMargin - 0.01f), $"ran into the car ahead at tick {s.Tick}");
                        emergencyStop |= b.Speed < 0.01f && gap < 1f;
                    }
                }

                AssertNoCollisions(s);
            });

            Assert.That(second, Is.GreaterThanOrEqualTo(0), "the first car stopped at the red light");
            Assert.That(emergencyStop, Is.True, "the second stopped closer than it would choose to, but did not hit it");
            Assert.That(sim.Stats.Arrived, Is.EqualTo(2));
        }

        [Test]
        public void TheTailOfALorryHoldsTheJunctionUntilItHasCleared()
        {
            TrafficNetwork network = Grid(IntersectionControl.Uncontrolled);
            var sim = new TrafficSim(network);
            sim.SetDetail(DetailMode.Everything, default);
            int northIn = GridNetwork.DrivingLane(network, South, Centre);
            int northOut = GridNetwork.DrivingLane(network, Centre, North);
            int westIn = GridNetwork.DrivingLane(network, East, Centre);
            int westOut = GridNetwork.DrivingLane(network, Centre, West);
            Turn lorryTurn = TurnBetween(network, northIn, northOut);
            Assert.That(lorryTurn.ConflictsWith(TurnBetween(network, westIn, westOut).Id), Is.True);

            int lorry = sim.AddTrip(TravelMode.Car, northIn, 60f, northOut, 80f, 0, AgentProfile.Truck);
            Assert.That(lorry, Is.GreaterThanOrEqualTo(0));
            for (int i = 0; i < 6; i++)
            {
                sim.AddTrip(TravelMode.Car, westIn, 40f, westOut, 60f, (ulong)(i * 2 * SimConstants.TicksPerSecond));
            }

            bool sawTail = false;
            Run(sim, 3 * 60 * SimConstants.TicksPerSecond, s =>
            {
                AssertNoCollisions(s);
                sawTail |= s.TailOnTurn(lorryTurn.Id);
            });

            Assert.That(sawTail, Is.True, "the lorry's tail was in the junction for a while after its front left it");
            Assert.That(sim.Stats.Arrived, Is.EqualTo(7));
        }

        [Test]
        public void BusyGridOfCarsAndLorriesNeverCollides()
        {
            TrafficNetwork network = Grid(IntersectionControl.Signal);
            var sim = new TrafficSim(network);
            sim.SetDetail(DetailMode.Everything, default);
            var random = new Random(11);
            var driving = new List<int>();
            foreach (Lane lane in network.Lanes)
            {
                if (lane.Kind == LaneKind.Driving)
                {
                    driving.Add(lane.Id);
                }
            }

            for (int i = 0; i < 100; i++)
            {
                int a = driving[random.NextInt(driving.Count)];
                int b = driving[random.NextInt(driving.Count)];
                sim.AddTrip(TravelMode.Car, a, random.NextFloat(5f, 60f), b, random.NextFloat(5f, 60f),
                    (ulong)random.NextInt(0, 60 * SimConstants.TicksPerSecond), i % 5 == 0 ? AgentProfile.Truck : null);
            }

            Run(sim, 30 * 60 * SimConstants.TicksPerSecond, AssertNoCollisions);
            TrafficStats stats = sim.Stats;
            Assert.That(sim.ActiveCount + sim.PendingCount, Is.EqualTo(0), "every trip ends");
            Assert.That(stats.Arrived, Is.GreaterThan((stats.TripsAdded - stats.NoRoute) * 9 / 10),
                $"nearly all arrive: {stats.TripsAdded} trips, {stats.NoRoute} without a route, {stats.GridlocksFound} gridlocks, " +
                $"{stats.GridlockRemovals} removed in gridlock, {stats.StuckRemovals} removed when stuck");
        }
    }
}
