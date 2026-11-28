using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Vehicles changing lanes on streets of several lanes the same way (#141).</summary>
    public class LaneChangeTests
    {
        /// <summary>
        /// A two-lane street east from A to junction B, 200 m: lane 0 on the right goes on
        /// straight to C, lane 1 on the left turns left (north) to D. A car on lane 0 that
        /// wants D has to change lanes before B.
        /// </summary>
        sealed class Fork
        {
            public TrafficNetwork Network;
            public int Right, Left, Straight, North;
        }

        static Fork BuildFork(bool noChange = false, float length = 200f)
        {
            var b = new TrafficNetworkBuilder();
            int a = b.AddIntersection(new float3(0, 0, 0));
            int j = b.AddIntersection(new float3(length, 0, 0));
            int c = b.AddIntersection(new float3(length + 200f, 0, 0));
            int d = b.AddIntersection(new float3(length, 0, 200));
            var f = new Fork
            {
                Right = b.AddLane(LaneKind.Driving, a, j, new Polyline(new float3(0, 0, -1.75f), new float3(length, 0, -1.75f)), 14f, 1),
                Left = b.AddLane(LaneKind.Driving, a, j, new Polyline(new float3(0, 0, 1.75f), new float3(length, 0, 1.75f)), 14f, 2),
            };
            f.Straight = b.AddLane(LaneKind.Driving, j, c, new Polyline(new float3(length, 0, -1.75f), new float3(length + 200f, 0, -1.75f)), 14f, 3);
            f.North = b.AddLane(LaneKind.Driving, j, d, new Polyline(new float3(length + 1.75f, 0, 0), new float3(length + 1.75f, 0, 200)), 14f, 4);
            b.AddTurn(f.Right, f.Straight);
            b.AddTurn(f.Left, f.North);
            if (noChange)
            {
                b.SetNoLaneChange(f.Right);
            }

            f.Network = b.Build();
            return f;
        }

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

        static byte[] Bytes(TrafficSim sim)
        {
            using var stream = new System.IO.MemoryStream();
            using (var w = new System.IO.BinaryWriter(stream))
            {
                sim.WriteState(w);
            }

            return stream.ToArray();
        }

        [Test]
        public void LanesSideBySideAreNeighbours()
        {
            Fork f = BuildFork();
            Assert.That(f.Network.HasLaneChanges, Is.True);
            Assert.That(f.Network.Lanes[f.Right].LeftLane, Is.EqualTo(f.Left));
            Assert.That(f.Network.Lanes[f.Left].RightLane, Is.EqualTo(f.Right));
            Assert.That(f.Network.Lanes[f.Right].RightLane, Is.EqualTo(-1));
            Assert.That(f.Network.Lanes[f.Straight].LeftLane, Is.EqualTo(-1));
            Assert.That(f.Network.ChangeToward(f.Right, f.Left, TravelMode.Car), Is.EqualTo(f.Left));
            Assert.That(f.Network.ChangeToward(f.Right, f.Left, TravelMode.Tram), Is.EqualTo(-1), "trams keep to their track");
            Assert.That(GridNetwork.Build(new GridNetwork.Options()).HasLaneChanges, Is.False, "one lane each way: nothing to change into");
        }

        [Test]
        public void RoutesPlanALaneChangeToReachTheTurn()
        {
            Fork f = BuildFork();
            var finder = new Pathfinder(f.Network);
            Route route = finder.Find(TravelMode.Car, 16f, f.Right, 10f, f.North, 100f);
            Assert.That(route, Is.Not.Null);
            Assert.That(route.Steps.Count, Is.EqualTo(3), "lane, turn, lane: the change is not a step of its own");
            Assert.That(route.Steps[0].Traversable, Is.EqualTo(f.Right), "it starts where it is");
            Turn turn = f.Network.Turns[f.Network.TurnOf(route.Steps[1].Traversable)];
            Assert.That(turn.FromLane, Is.EqualTo(f.Left), "and turns from the left lane");

            Route straight = finder.Find(TravelMode.Car, 16f, f.Right, 10f, f.Straight, 100f);
            Assert.That(f.Network.Turns[f.Network.TurnOf(straight.Steps[1].Traversable)].FromLane, Is.EqualTo(f.Right), "no change when none is needed");

            Route beside = finder.Find(TravelMode.Car, 16f, f.Right, 10f, f.Left, 150f);
            Assert.That(beside.Steps.Count, Is.EqualTo(1), "a destination on the lane beside, further on");
            Assert.That(finder.Find(TravelMode.Car, 16f, f.Right, 150f, f.Left, 10f), Is.Null, "never back along the lane beside");
        }

        [Test]
        public void ASolidLineForbidsTheChange()
        {
            Fork f = BuildFork(noChange: true);
            Assert.That(f.Network.MayChange(f.Right, f.Left, TravelMode.Car), Is.False);
            var sim = new TrafficSim(f.Network);
            Assert.That(sim.AddTrip(TravelMode.Car, f.Right, 10f, f.North, 100f, 0), Is.EqualTo(-1), "no way to the left turn");
        }

        [TestCase(DetailMode.Everything)]
        [TestCase(DetailMode.Nothing)]
        public void ACarChangesLanesForItsTurnAndArrives(DetailMode detail)
        {
            Fork f = BuildFork();
            var sim = new TrafficSim(f.Network);
            sim.SetDetail(detail, default);
            int id = sim.AddTrip(TravelMode.Car, f.Right, 10f, f.North, 100f, 0);
            Assert.That(id, Is.GreaterThanOrEqualTo(0));
            int lastLane = -1;
            Run(sim, 0, 120 * SimConstants.TicksPerSecond, s =>
            {
                TrafficAgent a = s.Agents[id];
                if (!a.Finished && !s.Network.IsTurnTraversable(a.CurrentStep.Traversable))
                {
                    lastLane = a.CurrentStep.Traversable;
                }
                else if (!a.Finished && s.Network.IsTurnTraversable(a.CurrentStep.Traversable))
                {
                    Assert.That(lastLane, Is.EqualTo(f.Left), "it entered the turn from the left lane");
                }
            });

            TrafficAgent car = sim.Agents[id];
            Assert.That(car.Arrived, Is.True);
            Assert.That(sim.Stats.LaneChanges, Is.EqualTo(1));
            Assert.That(car.LaneChangedFrom, Is.EqualTo(f.Right));
        }

        [Test]
        public void ChangingCarsFindGapsInBusyTrafficAndNobodyOverlaps()
        {
            // Twenty cars, half going straight from the left lane and half turning left from the right:
            // each has to cross the other's lane.
            Fork f = BuildFork(length: 400f);
            var sim = new TrafficSim(f.Network);
            var ids = new List<int>();
            for (int i = 0; i < 10; i++)
            {
                ids.Add(sim.AddTrip(TravelMode.Car, f.Right, 5f, f.North, 150f, (ulong)(i * 2 * SimConstants.TicksPerSecond)));
                ids.Add(sim.AddTrip(TravelMode.Car, f.Left, 5f, f.Straight, 150f, (ulong)(i * 2 * SimConstants.TicksPerSecond + 5)));
            }

            Run(sim, 0, 600 * SimConstants.TicksPerSecond, s =>
            {
                foreach (int lane in new[] { f.Right, f.Left })
                {
                    IReadOnlyList<int> queue = s.QueueOf(lane);
                    for (int i = 1; i < queue.Count; i++)
                    {
                        TrafficAgent ahead = s.Agents[queue[i - 1]];
                        TrafficAgent behind = s.Agents[queue[i]];
                        Assert.That(s.CurrentDistance(behind), Is.LessThanOrEqualTo(s.CurrentDistance(ahead) - ahead.Profile.Length + 0.01f),
                            $"lane {lane} out of order or overlapping at tick {s.Tick}");
                    }

                    Assert.That(s.ReservedOn(lane), Is.LessThanOrEqualTo(f.Network.Lanes[lane].Length + AgentProfile.Car.Footprint));
                }
            });

            foreach (int id in ids)
            {
                Assert.That(sim.Agents[id].Arrived, Is.True, $"car {id} arrived");
            }

            Assert.That(sim.Stats.LaneChanges, Is.GreaterThanOrEqualTo(20), "every car changed lanes");
        }

        [Test]
        public void ACarOvertakesASlowLorryAndComesBackToItsLane()
        {
            // One long street, the destination far along the right lane; a slow lorry ahead of a car.
            var b = new TrafficNetworkBuilder();
            int a = b.AddIntersection(new float3(0, 0, 0));
            int z = b.AddIntersection(new float3(1500, 0, 0));
            int right = b.AddLane(LaneKind.Driving, a, z, new Polyline(new float3(0, 0, -1.75f), new float3(1500, 0, -1.75f)), 20f, 1);
            b.AddLane(LaneKind.Driving, a, z, new Polyline(new float3(0, 0, 1.75f), new float3(1500, 0, 1.75f)), 20f, 2);
            TrafficNetwork network = b.Build();
            var sim = new TrafficSim(network);
            AgentProfile slow = AgentProfile.Truck.Clone();
            slow.MaxSpeed = 6f;
            int lorry = sim.AddTrip(TravelMode.Car, right, 60f, right, 1450f, 0, slow);
            int car = sim.AddTrip(TravelMode.Car, right, 5f, right, 1440f, 0);
            bool passedOnTheLeft = false;
            bool carFirst = false;
            Run(sim, 0, 600 * SimConstants.TicksPerSecond, s =>
            {
                TrafficAgent c = s.Agents[car];
                passedOnTheLeft |= !c.Finished && c.CurrentStep.Traversable != right;
                carFirst |= c.Arrived && !s.Agents[lorry].Finished;
            });

            Assert.That(passedOnTheLeft, Is.True);
            Assert.That(sim.Agents[car].Arrived && sim.Agents[lorry].Arrived, Is.True);
            Assert.That(sim.Agents[car].LaneChangedFrom, Is.Not.EqualTo(right), "it came back to the right lane");
            Assert.That(sim.Stats.LaneChanges, Is.GreaterThanOrEqualTo(2));
            Assert.That(carFirst, Is.True, "the car did not crawl behind the lorry");
        }

        [Test]
        public void LaneChangesAreSavedAndALoadedGameGoesOnTheSame()
        {
            Fork f = BuildFork(length: 400f);
            var sim = new TrafficSim(f.Network);
            for (int i = 0; i < 6; i++)
            {
                sim.AddTrip(TravelMode.Car, f.Right, 5f, f.North, 150f, (ulong)(i * 3 * SimConstants.TicksPerSecond));
                sim.AddTrip(TravelMode.Car, f.Left, 5f, f.Straight, 150f, (ulong)(i * 3 * SimConstants.TicksPerSecond + 7));
            }

            ulong tick = 0;
            while (sim.Stats.LaneChanges < 3 && tick < 300 * (ulong)SimConstants.TicksPerSecond)
            {
                sim.Step(++tick);
            }

            Assert.That(sim.Stats.LaneChanges, Is.GreaterThanOrEqualTo(3));
            byte[] saved = Bytes(sim);
            using var r = new System.IO.BinaryReader(new System.IO.MemoryStream(saved));
            TrafficSim back = TrafficSim.ReadState(r, f.Network);
            Assert.That(r.BaseStream.Position, Is.EqualTo(saved.Length));
            Assert.That(back.LoadedExactly, Is.True);
            Assert.That(Bytes(back), Is.EqualTo(saved));

            Run(sim, tick, 120 * SimConstants.TicksPerSecond);
            Run(back, tick, 120 * SimConstants.TicksPerSecond);
            Assert.That(Bytes(back), Is.EqualTo(Bytes(sim)), "and goes on exactly as the saved one");
        }

        static TrafficNetwork MotorwayTraffic(bool tunnel)
        {
            var input = new Core.Roads.Lanes.NetworkInput();
            input.Nodes.Add(new Core.Roads.Lanes.NetworkInput.Node { Position = float3.zero });
            input.Nodes.Add(new Core.Roads.Lanes.NetworkInput.Node { Position = new float3(500, 0, 0) });
            input.Segments.Add(new Core.Roads.Lanes.NetworkInput.Segment
            {
                Key = 1, Start = 0, End = 1, Curve = Core.Roads.Bezier3.Line(float3.zero, new float3(500, 0, 0)),
                Section = Core.Roads.Lanes.RoadPresets.Get(Core.Roads.Lanes.RoadPresets.Motorway), Tunnel = tunnel,
            });
            input.ShapeJunctions();
            return Core.Roads.Lanes.TrafficNetworkAdapter.Build(Core.Roads.Lanes.LaneNetworkBuilder.Build(input)).Network;
        }

        [Test]
        public void TunnelLanesKeepTheirLaneAndLongerGaps()
        {
            Core.Underground.TunnelRules saved = Core.Underground.TunnelRules.Current;
            try
            {
                Core.Underground.TunnelRules.Current = new Core.Underground.TunnelRules { HeadwayBp = 15_000 };
                TrafficNetwork open = MotorwayTraffic(false);
                TrafficNetwork tunnel = MotorwayTraffic(true);
                int driving = 0;
                for (int i = 0; i < tunnel.Lanes.Count; i++)
                {
                    if (tunnel.Lanes[i].Kind != LaneKind.Driving)
                    {
                        continue;
                    }

                    driving++;
                    Assert.That(tunnel.Lanes[i].NoLaneChange, Is.True, "a solid line in the tunnel");
                    Assert.That(tunnel.Lanes[i].HeadwayFactor, Is.EqualTo(1.5f).Within(1e-4f));
                    Assert.That(open.Lanes[i].NoLaneChange, Is.False);
                    Assert.That(open.Lanes[i].HeadwayFactor, Is.EqualTo(1f));
                    if (tunnel.Lanes[i].LeftLane >= 0)
                    {
                        Assert.That(tunnel.MayChange(i, tunnel.Lanes[i].LeftLane, TravelMode.Car), Is.False);
                        Assert.That(open.MayChange(i, open.Lanes[i].LeftLane, TravelMode.Car), Is.True);
                    }
                }

                Assert.That(driving, Is.GreaterThanOrEqualTo(4), "a motorway, two lanes or more each way");
                if (tunnel.Turns.Count > 0)
                {
                    Assert.That(tunnel.HeadwayFactorOf(tunnel.TurnTraversable(0)), Is.EqualTo(1f), "turns keep the open-road gap");
                }

                Core.Underground.TunnelRules.Current = new Core.Underground.TunnelRules { NoLaneChanges = false };
                TrafficNetwork allowed = MotorwayTraffic(true);
                for (int i = 0; i < allowed.Lanes.Count; i++)
                {
                    Assert.That(allowed.Lanes[i].NoLaneChange, Is.False, "the ruleset allows changing lanes in tunnels");
                }
            }
            finally
            {
                Core.Underground.TunnelRules.Current = saved;
            }
        }

        [Test]
        public void ABanOnOneSideClosesOnlyThatSide()
        {
            Fork f = BuildForkWithBan(Core.Roads.Lanes.LaneChangeBan.Left);
            Assert.That(f.Network.Lanes[f.Right].LeftLane, Is.EqualTo(f.Left), "the test's lanes are neighbours");
            Assert.That(f.Network.MayChange(f.Right, f.Left, TravelMode.Car), Is.False, "a solid line on its left");
            Assert.That(f.Network.MayChange(f.Left, f.Right, TravelMode.Car), Is.True, "the lane beside it may still change into it");

            Fork right = BuildForkWithBan(Core.Roads.Lanes.LaneChangeBan.Right);
            Assert.That(right.Network.MayChange(right.Right, right.Left, TravelMode.Car), Is.True, "a ban on the other side");
        }

        static Fork BuildForkWithBan(Core.Roads.Lanes.LaneChangeBan ban)
        {
            var b = new TrafficNetworkBuilder();
            int a = b.AddIntersection(new float3(0, 0, 0));
            int j = b.AddIntersection(new float3(200, 0, 0));
            var f = new Fork
            {
                Right = b.AddLane(LaneKind.Driving, a, j, new Polyline(new float3(0, 0, -1.75f), new float3(200, 0, -1.75f)), 14f, 1),
                Left = b.AddLane(LaneKind.Driving, a, j, new Polyline(new float3(0, 0, 1.75f), new float3(200, 0, 1.75f)), 14f, 2),
            };
            b.SetChangeBan(f.Right, ban);
            f.Network = b.Build();
            return f;
        }

        /// <summary>OSM's change:lanes (issue #566) reaches the traffic: the middle of three lanes may not change to its left.</summary>
        [Test]
        public void ChangeLanesFromOsmReachTheTraffic()
        {
            var tags = new Dictionary<string, string>
            {
                ["highway"] = "primary", ["oneway"] = "yes", ["lanes"] = "3", ["change:lanes"] = "yes|not_left|yes", ["sidewalk"] = "no",
            };
            Core.Roads.Osm.OsmStreetProfile profile = Core.Roads.Osm.OsmStreetTags.Read(tags);
            var input = new Core.Roads.Lanes.NetworkInput();
            input.Nodes.Add(new Core.Roads.Lanes.NetworkInput.Node { Position = float3.zero });
            input.Nodes.Add(new Core.Roads.Lanes.NetworkInput.Node { Position = new float3(300, 0, 0) });
            input.Segments.Add(new Core.Roads.Lanes.NetworkInput.Segment
            {
                Key = 1, Start = 0, End = 1, Curve = Core.Roads.Bezier3.Line(float3.zero, new float3(300, 0, 0)),
                Section = Core.Roads.Osm.OsmStreetSections.Make(profile),
            });
            input.ShapeJunctions();
            TrafficNetwork network = Core.Roads.Lanes.TrafficNetworkAdapter.Build(Core.Roads.Lanes.LaneNetworkBuilder.Build(input)).Network;

            int banned = 0;
            for (int i = 0; i < network.Lanes.Count; i++)
            {
                Lane lane = network.Lanes[i];
                if (lane.Kind != LaneKind.Driving || lane.ChangeBan == Core.Roads.Lanes.LaneChangeBan.None) continue;
                banned++;
                Assert.That(lane.ChangeBan, Is.EqualTo(Core.Roads.Lanes.LaneChangeBan.Left));
                Assert.That(lane.LeftLane, Is.GreaterThanOrEqualTo(0), "the middle lane");
                Assert.That(lane.RightLane, Is.GreaterThanOrEqualTo(0), "the middle lane");
                Assert.That(network.MayChange(i, lane.LeftLane, TravelMode.Car), Is.False);
                Assert.That(network.MayChange(i, lane.RightLane, TravelMode.Car), Is.True);
                Assert.That(network.MayChange(lane.LeftLane, i, TravelMode.Car), Is.True, "its neighbour has no ban");
            }

            Assert.That(banned, Is.EqualTo(1));
        }

        static float GapBehindLorry(float headwayFactor)
        {
            var b = new TrafficNetworkBuilder();
            int a = b.AddIntersection(new float3(0, 0, 0));
            int z = b.AddIntersection(new float3(1500, 0, 0));
            int lane = b.AddLane(LaneKind.Driving, a, z, new Polyline(new float3(0, 0, 0), new float3(1500, 0, 0)), 20f, 1);
            b.SetHeadwayFactor(lane, headwayFactor);
            var sim = new TrafficSim(b.Build());
            AgentProfile slow = AgentProfile.Truck.Clone();
            slow.MaxSpeed = 10f;
            int lorry = sim.AddTrip(TravelMode.Car, lane, 60f, lane, 1450f, 0, slow);
            int car = sim.AddTrip(TravelMode.Car, lane, 5f, lane, 1440f, 0);
            Run(sim, 0, 100 * SimConstants.TicksPerSecond);
            TrafficAgent l = sim.Agents[lorry];
            TrafficAgent c = sim.Agents[car];
            Assert.That(l.Finished || c.Finished, Is.False, "both still on their way");
            return sim.CurrentDistance(l) - l.Profile.Length - sim.CurrentDistance(c);
        }

        [Test]
        public void CarsFollowFurtherBackInATunnel()
        {
            float open = GapBehindLorry(1f);
            float tunnel = GapBehindLorry(1.5f);
            // About 2 m + 10 m/s x 1.2 s against 2 m + 10 m/s x 1.8 s.
            Assert.That(tunnel, Is.GreaterThan(open + 3f), $"{tunnel:0.0} m in the tunnel against {open:0.0} m outside");
            Assert.That(GapBehindLorry(1.5f), Is.EqualTo(tunnel), "deterministic");
        }
    }
}
