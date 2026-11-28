using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;
using Lanes = OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Tests
{
    /// <summary>Traffic on lanes built from roads by the road code, and kept through road edits.</summary>
    public class TrafficOnRoadsTests
    {
        // A junction at the origin with arms 100 m long, east, north, west and south.
        static Lanes.NetworkInput Junction(int arms, string preset = Lanes.RoadPresets.Avenue)
        {
            var input = new Lanes.NetworkInput();
            input.Nodes.Add(new Lanes.NetworkInput.Node { Position = float3.zero });
            float3[] ends = { new float3(100, 0, 0), new float3(0, 0, 100), new float3(-100, 0, 0), new float3(0, 0, -100) };
            for (int i = 0; i < arms; i++)
            {
                input.Nodes.Add(new Lanes.NetworkInput.Node { Position = ends[i] });
                input.Segments.Add(new Lanes.NetworkInput.Segment
                {
                    Key = (ulong)(i + 1),
                    Start = 0,
                    End = i + 1,
                    Curve = Bezier3.Line(float3.zero, ends[i]),
                    Section = Lanes.RoadPresets.Get(preset),
                });
            }

            input.ShapeJunctions();
            return input;
        }

        static TrafficNetwork Traffic(Lanes.NetworkInput input) =>
            Lanes.TrafficNetworkAdapter.Build(Lanes.LaneNetworkBuilder.Build(input)).Network;

        static void AddTrips(TrafficSim sim, int count, uint seed)
        {
            var random = new Random(seed);
            var driving = new List<int>();
            var walking = new List<int>();
            foreach (Lane lane in sim.Network.Lanes)
            {
                if (lane.IsWalkway)
                {
                    walking.Add(lane.Id);
                }
                else if (TrafficNetwork.Allows(lane.Kind, TravelMode.Car))
                {
                    driving.Add(lane.Id);
                }
            }

            for (int i = 0; i < count; i++)
            {
                bool walk = i % 3 == 2;
                List<int> lanes = walk ? walking : driving;
                int a = lanes[random.NextInt(lanes.Count)];
                int b = lanes[random.NextInt(lanes.Count)];
                sim.AddTrip(walk ? TravelMode.Walk : TravelMode.Car, a, random.NextFloat(0.2f, 0.8f) * sim.Network.Lanes[a].Length,
                    b, random.NextFloat(0.2f, 0.8f) * sim.Network.Lanes[b].Length, (ulong)random.NextInt(0, 30 * SimConstants.TicksPerSecond));
            }
        }

        static ulong Run(TrafficSim sim, ulong tick, int ticks)
        {
            for (int i = 0; i < ticks && (sim.ActiveCount > 0 || sim.PendingCount > 0); i++)
            {
                sim.Step(++tick);
                foreach (Turn turn in sim.Network.Turns)
                {
                    if (sim.UsersOf(turn.Id) == 0)
                    {
                        continue;
                    }

                    foreach (int other in turn.Conflicts)
                    {
                        Assert.That(sim.UsersOf(other), Is.EqualTo(0), $"conflicting turns {turn.Id} and {other} at tick {tick}");
                    }
                }
            }

            return tick;
        }

        [Test]
        public void TripsCrossAJunctionBuiltFromRoads()
        {
            var sim = new TrafficSim(Traffic(Junction(4)));
            AddTrips(sim, 60, 5);
            Run(sim, 0, 20 * 60 * SimConstants.TicksPerSecond);
            TrafficStats stats = sim.Stats;
            Assert.That(stats.Spawned, Is.GreaterThan(30));
            Assert.That(sim.ActiveCount + sim.PendingCount, Is.EqualTo(0));
            Assert.That(stats.Arrived, Is.GreaterThan((stats.TripsAdded - stats.NoRoute) * 9 / 10));
        }

        [Test]
        public void RebuildingTheSameRoadsKeepsEveryAgentInPlace()
        {
            Lanes.NetworkInput input = Junction(4);
            var sim = new TrafficSim(Traffic(input));
            AddTrips(sim, 60, 9);
            ulong tick = Run(sim, 0, 20 * SimConstants.TicksPerSecond);
            int active = sim.ActiveCount;
            int pending = sim.PendingCount;
            Assert.That(active, Is.GreaterThan(0));
            var before = new Dictionary<int, float3>();
            foreach (int id in sim.Active)
            {
                sim.GetPose(sim.Agents[id], out float3 p, out _);
                before[id] = p;
            }

            TrafficSim rebuilt = TrafficSim.Rebuild(sim, Traffic(input));
            Assert.That(rebuilt.Predecessor, Is.SameAs(sim));
            Assert.That(rebuilt.Stats.EditRemovals, Is.EqualTo(0));
            Assert.That(rebuilt.ActiveCount, Is.EqualTo(active));
            Assert.That(rebuilt.PendingCount, Is.EqualTo(pending));
            foreach (int id in rebuilt.Active)
            {
                rebuilt.GetPose(rebuilt.Agents[id], out float3 p, out _);
                Assert.That(math.distance(p, before[id]), Is.LessThan(12f), $"agent {id} moved when the same roads were rebuilt");
            }

            Run(rebuilt, tick, 20 * 60 * SimConstants.TicksPerSecond);
            Assert.That(rebuilt.ActiveCount + rebuilt.PendingCount, Is.EqualTo(0));
        }

        [Test]
        public void RemovingARoadDropsOnlyTheTripsThatNeededIt()
        {
            var sim = new TrafficSim(Traffic(Junction(4)));
            AddTrips(sim, 90, 13);
            ulong tick = Run(sim, 0, 15 * SimConstants.TicksPerSecond);
            int live = sim.ActiveCount + sim.PendingCount;

            TrafficSim rebuilt = TrafficSim.Rebuild(sim, Traffic(Junction(3)));
            int kept = rebuilt.ActiveCount + rebuilt.PendingCount;
            Assert.That(rebuilt.Stats.EditRemovals, Is.GreaterThan(0), "trips to or from the south arm are gone");
            Assert.That(kept + rebuilt.Stats.EditRemovals, Is.EqualTo(live));
            foreach (int id in rebuilt.Active)
            {
                Assert.That(rebuilt.Agents[id].Finished, Is.False);
            }

            Run(rebuilt, tick, 20 * 60 * SimConstants.TicksPerSecond);
            Assert.That(rebuilt.ActiveCount + rebuilt.PendingCount, Is.EqualTo(0));
        }

        [Test]
        public void FreightFollowsItsTruckAcrossARoadEdit()
        {
            Lanes.NetworkInput input = Junction(4);
            TrafficSim sim = new TrafficSim(Traffic(input));
            ulong tick = 0;
            TrafficSim current = sim;
            var carrier = new TrafficFreightCarrier(() => current, () => tick);
            carrier.Dispatch(new Core.Economy.Shipment { Id = 7, From = new Core.Economy.MapPoint(90, -4), To = new Core.Economy.MapPoint(-90, 4),
                Mode = Core.Economy.TransportMode.Road });
            Assert.That(carrier.TrucksOnTheRoad, Is.EqualTo(1));
            for (int i = 0; i < 5 * SimConstants.TicksPerSecond; i++)
            {
                current.Step(++tick);
            }

            current = TrafficSim.Rebuild(current, Traffic(input));
            var delivered = new List<long>();
            carrier.CollectDelivered(0, delivered);
            Assert.That(delivered, Is.Empty, "the truck is still driving");
            Assert.That(carrier.TrucksOnTheRoad, Is.EqualTo(1));
            while (delivered.Count == 0 && tick < 10 * 60 * SimConstants.TicksPerSecond)
            {
                current.Step(++tick);
                carrier.CollectDelivered(0, delivered);
            }

            Assert.That(delivered, Is.EqualTo(new[] { 7L }));
        }

        [Test]
        public void FreightKeepsItsKerbStandsRightAfterARoadEdit()
        {
            Lanes.NetworkInput input = Junction(4);
            ulong tick = 0;
            TrafficSim current = new TrafficSim(Traffic(input));
            var carrier = new TrafficFreightCarrier(() => current, () => tick);
            carrier.Dispatch(new Core.Economy.Shipment { Id = 8, From = new Core.Economy.MapPoint(90, -4), To = new Core.Economy.MapPoint(-90, 4),
                Mode = Core.Economy.TransportMode.Road });
            Assert.That(current.StandAtEnd, Is.Not.Null, "the carrier answers where its vans stand");
            for (int i = 0; i < 5 * SimConstants.TicksPerSecond; i++)
            {
                current.Step(++tick);
            }

            // A road edit mid-trip: the traffic follows the roads, and the carrier follows the traffic at once (#540),
            // not at its next hourly dispatch.
            TrafficSim before = current;
            current = TrafficSim.Rebuild(current, Traffic(input));
            carrier.FollowTraffic();
            Assert.That(current.StandAtEnd, Is.Not.Null, "vans arriving now still stand at the kerb, use bays and keep delivery windows");
            Assert.That(before.StandAtEnd, Is.Null, "the old traffic is let go");
            Assert.That(carrier.TrucksOnTheRoad, Is.EqualTo(1), "the van drives on");
        }
    }
}
