using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using SimConstants = OpenSkylines.Core.SimConstants;
using LaneKind = OpenSkylines.Core.Traffic.LaneKind;
using TrafficNetwork = OpenSkylines.Core.Traffic.TrafficNetwork;
using TravelMode = OpenSkylines.Core.Traffic.TravelMode;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Railways and tram track as their own networks on the road network's segments and junctions.</summary>
    public class TrackNetworkTests
    {
        static string Commuter => RailPresets.DefaultId(RailKind.Commuter, 2, Electrification.Overhead, RailRules.Current);

        /// <summary>Arms from a junction at the origin, one per (direction, preset).</summary>
        static NetworkInput Junction(params (float3 direction, string preset)[] arms)
        {
            var input = new NetworkInput();
            input.Nodes.Add(new NetworkInput.Node { Position = float3.zero });
            for (int i = 0; i < arms.Length; i++)
            {
                float3 end = math.normalize(arms[i].direction) * 200f;
                input.Nodes.Add(new NetworkInput.Node { Position = end });
                input.Segments.Add(new NetworkInput.Segment
                {
                    Key = (ulong)(i + 1), Start = 0, End = i + 1, Curve = Bezier3.Line(float3.zero, end), Section = RoadPresets.Get(arms[i].preset),
                });
            }

            input.ShapeJunctions();
            return input;
        }

        [Test]
        public void EverySectionKnowsItsNetwork()
        {
            Assert.That(RoadPresets.Get(RoadPresets.LocalStreet).Network, Is.EqualTo(TrackNetwork.Road));
            Assert.That(RoadPresets.Get(RoadPresets.TramStreet).Network, Is.EqualTo(TrackNetwork.Road), "a street with tram track is a road trams share");
            Assert.That(RoadPresets.Get(RoadPresets.TramTrack).Network, Is.EqualTo(TrackNetwork.Tram));
            Assert.That(RoadPresets.Get(RoadPresets.TramTrackBallast).Network, Is.EqualTo(TrackNetwork.Tram));

            CrossSection rail = RoadPresets.Get(Commuter);
            Assert.That(rail, Is.Not.Null, "railway presets are found by their id");
            Assert.That(rail.Network, Is.EqualTo(TrackNetwork.Rail));
            Assert.That(rail.Validate(), Is.Empty);
            Assert.That(rail.Lanes.Count(l => l.Type == LaneType.Rail), Is.EqualTo(2));
            Assert.That(rail.TrackGaugeMm, Is.EqualTo(RailPresets.Get(Commuter).GaugeMm));
            Assert.That(rail.Overhead & OverheadWires.RailCatenary, Is.Not.EqualTo(OverheadWires.None));
            Assert.That(RailSections.RailOf(rail).Kind, Is.EqualTo(RailKind.Commuter));
            Assert.That(RailSections.RailOf(RoadPresets.Get(RoadPresets.TramTrack)), Is.Null);
        }

        [Test]
        public void ARailwayIsPricedAndOwnedByTheRailRules()
        {
            CrossSection rail = RoadPresets.Get(Commuter);
            RoadCostEstimate km = RoadCosts.Build(rail, 1000);
            Assert.That(km[RoadCostItem.Railway], Is.EqualTo(RailRules.Current.CostPerMetreCents(RailPresets.Get(Commuter)) * 1000).Within(1000));
            Assert.That(km[RoadCostItem.Paving], Is.Zero, "no paving to pay for");
            Assert.That(RoadCosts.UpkeepPerYear(rail, 1000)[RoadCostItem.Railway], Is.GreaterThan(0));
            Assert.That(RoadCosts.OwnerOf(rail), Is.EqualTo(RailRules.Current.OwnerOf(RailKind.Commuter)));
        }

        /// <summary>Which side of the centre line the track carrying trains forwards lies on: +1 right, -1 left.</summary>
        static int ForwardTrackSide(CrossSection s, LaneType type)
        {
            for (int i = 0; i < s.Lanes.Count; i++)
            {
                if (s.Lanes[i].Type == type && s.Lanes[i].Direction == LaneDirection.Forward)
                {
                    return System.Math.Sign(s.LaneOffset(i));
                }
            }

            return 0;
        }

        [Test]
        public void ARailwayLaidFromTheMenuKeepsItsOwnSideNotTheRoads()
        {
            var sides = Core.Setup.TrafficSides.Default; // cars on the right, heavy rail on the left track
            int right = ForwardTrackSide(RoadPresets.Get(Commuter), LaneType.Rail);
            Assume.That(right, Is.Not.Zero);
            Assert.That(ForwardTrackSide(RoadPresets.Get(Commuter, sides), LaneType.Rail), Is.EqualTo(-right),
                "commuter rail runs on the heavy-rail side, the left track, while cars keep right");

            sides.HeavyRail = Core.Setup.TrafficSide.Right;
            Assert.That(ForwardTrackSide(RoadPresets.Get(Commuter, sides), LaneType.Rail), Is.EqualTo(right));

            // The road's side does not move the railway.
            sides.Road = Core.Setup.TrafficSide.Left;
            Assert.That(ForwardTrackSide(RoadPresets.Get(Commuter, sides), LaneType.Rail), Is.EqualTo(right));
        }

        [Test]
        public void TramTrackIsLaidForTheRoadSideAndTurnedByTheLaneNetworkOnce()
        {
            var sides = Core.Setup.TrafficSides.Default;
            sides.Tram = Core.Setup.TrafficSide.Left;
            // Not mirrored for the trams here: the lane network turns tram tracks to their side.
            Assert.That(ForwardTrackSide(RoadPresets.Get(RoadPresets.TramTrack, sides), LaneType.LightRail),
                Is.EqualTo(ForwardTrackSide(RoadPresets.Get(RoadPresets.TramTrack), LaneType.LightRail)));
        }

        [Test]
        public void WhereARailwayCrossesARoadTheRoadGivesWay()
        {
            NetworkInput input = Junction(
                (new float3(1, 0, 0), Commuter), (new float3(-1, 0, 0), Commuter),
                (new float3(0, 0, 1), RoadPresets.LocalStreet), (new float3(0, 0, -1), RoadPresets.LocalStreet));
            LaneNetwork network = LaneNetworkBuilder.Build(input);
            NetJunction j = network.Junctions[0];
            Assert.That(j.Control, Is.EqualTo(IntersectionControl.Priority), "a level crossing");
            for (int a = 0; a < j.ArmCount; a++)
            {
                NetArm arm = network.Arms[j.ArmStart + a];
                bool rail = input.Segments[arm.Segment].Section.Network == TrackNetwork.Rail;
                Assert.That(arm.Rule, Is.EqualTo(rail ? ApproachRule.Major : ApproachRule.Yield));
            }

            // Trains go straight over; nothing turns from the railway into the road or back.
            foreach (NetTurn t in network.Turns.Where(t => t.Junction == 0))
            {
                Assert.That(network.Lanes[t.From].Type == LaneType.Rail, Is.EqualTo(network.Lanes[t.To].Type == LaneType.Rail));
            }

            int railTracks = network.Lanes.Count(l => l.Type == LaneType.Rail && input.Segments[l.Segment].Key == 1);
            Assert.That(network.Turns.Count(t => t.Junction == 0 && network.Lanes[t.From].Type == LaneType.Rail), Is.EqualTo(railTracks),
                "each track runs on across the road");
        }

        [Test]
        public void TrainsFindTheirWayOverALevelCrossing()
        {
            NetworkInput input = Junction(
                (new float3(1, 0, 0), Commuter), (new float3(-1, 0, 0), Commuter),
                (new float3(0, 0, 1), RoadPresets.LocalStreet), (new float3(0, 0, -1), RoadPresets.LocalStreet));
            TrafficNetwork traffic = TrafficNetworkAdapter.Build(LaneNetworkBuilder.Build(input)).Network;
            var finder = new Pathfinder(traffic);
            var rails = traffic.Lanes.Where(l => l.Kind == LaneKind.Rail).ToList();
            Assert.That(rails.Count, Is.EqualTo(4), "two tracks each side");
            foreach (Core.Traffic.Lane from in rails.Where(l => math.length(l.Path.PointAt(l.Length).xz) < math.length(l.Path.PointAt(0f).xz)))
            {
                // Each track coming in runs on to the track going out on the far side.
                float side = math.sign(from.Path.PointAt(0f).x);
                bool any = rails.Any(to => math.sign(to.Path.PointAt(to.Length).x) == -side &&
                    finder.Find(TravelMode.Train, 20f, from.Id, 0f, to.Id, to.Length - 1f) != null);
                Assert.That(any, Is.True, $"a train on lane {from.Id} gets across");
            }
        }

        /// <summary>A straight double-track railway from x = -300 to +300 through a node at the origin, ending at buffers both ends.</summary>
        static TrafficNetwork StraightRailway(string preset = null)
        {
            preset ??= Commuter;
            var input = new NetworkInput();
            float3[] at = { new float3(-300, 0, 0), float3.zero, new float3(300, 0, 0) };
            foreach (float3 p in at) input.Nodes.Add(new NetworkInput.Node { Position = p });
            for (int i = 0; i < 2; i++)
            {
                input.Segments.Add(new NetworkInput.Segment
                {
                    Key = (ulong)(i + 1), Start = i, End = i + 1, Curve = Bezier3.Line(at[i], at[i + 1]), Section = RoadPresets.Get(preset),
                });
            }

            input.ShapeJunctions();
            return TrafficNetworkAdapter.Build(LaneNetworkBuilder.Build(input)).Network;
        }

        [Test]
        public void ASingleTrackIsWorkedBothWays()
        {
            string single = RailPresets.DefaultId(RailKind.Commuter, 1, Electrification.Overhead, RailRules.Current);
            CrossSection section = RoadPresets.Get(single);
            Assert.That(section.Validate(), Is.Empty);
            Assert.That(section.Lanes.Count(l => l.Type == LaneType.Rail), Is.EqualTo(1));

            TrafficNetwork network = StraightRailway(single);
            Assert.That(network.Lanes.Count(l => l.Kind == LaneKind.Rail), Is.EqualTo(4), "one track per segment, a traffic lane each way");

            var sim = new TrafficSim(network);
            var line = new BusLineInput
            {
                Number = 1, Shape = LineShape.Loop, Timetable = Timetable.Every(120), VehicleType = "commuter.emu4",
                Depot = (1, new float2(-280, 6)), Buses = 1, Powered = true,
            };
            line.Stops.Add((2, new float2(-150, 6)));
            line.Stops.Add((3, new float2(250, 6)));
            Assert.That(BusService.Reachable(sim, line, out long from, out long to), Is.True, $"cut from {from} to {to}");

            var trains = new BusService();
            trains.Rebuild(sim, new[] { line }, 0);
            ulong tick = 0;
            for (int i = 0; i < 20 * 60 * SimConstants.TicksPerSecond && trains.Stats.StopCalls < 3; i++)
            {
                sim.Step(++tick);
                trains.Update(tick, GameCalendar.ToMilliseconds(2027, 4, 14, 12));
            }

            Assert.That(trains.Stats.NoRoute, Is.Zero);
            Assert.That(trains.Stats.StopCalls, Is.GreaterThanOrEqualTo(3), "out and back on the one track");
        }

        [Test]
        public void AFreightTrainTakesGoodsFromTheYardOutOfTheMap()
        {
            // Issue #207: a freight service from a yard at x = -150 to the railway's end at x = +300.
            TrafficNetwork network = StraightRailway();
            var sim = new TrafficSim(network);
            int number = RailFreight.LineNumberBase;
            long edge = CoachLinks.EdgeKey(number);
            var line = new BusLineInput
            {
                Number = number, Shape = LineShape.TwoWay, Timetable = RailFreight.Timetable(), VehicleType = RailFreight.TypeId, Operator = "freight",
                Depot = (2, new float2(-150, 6)), Buses = 1, Powered = true, Outside = (edge, new float2(295, 6)), OutsideKm = RailFreight.OutsideKm,
            };
            line.Stops.Add((2, new float2(-150, 6)));
            Assert.That(BusService.Reachable(sim, line, out long from, out long to), Is.True, $"cut from {from} to {to}");

            var book = new RailFreightBook();
            var trains = new BusService { FreightBook = book };
            trains.Rebuild(sim, new[] { line }, 0);
            Assert.That(trains.Lines[0].Freight, Is.True);
            Assert.That(book.Routes.Count, Is.EqualTo(1), "the service is published to the goods");
            Assert.That(trains.Graph.Lines, Is.Empty, "nobody plans a journey on a freight train");
            book.Consign(new Consignment { Shipment = 9, MassKg = 50_000, ToFirm = -1, Line = number, BoardKey = 2, AlightKey = edge });

            var off = new System.Collections.Generic.List<FreightUnloaded>();
            ulong tick = 0;
            for (int i = 0; i < 40 * 60 * SimConstants.TicksPerSecond && off.Count == 0; i++)
            {
                sim.Step(++tick);
                trains.Update(tick, GameCalendar.ToMilliseconds(2027, 4, 14, 3));
                book.TakeUnloaded(off, null);
            }

            Assert.That(trains.Stats.NoRoute, Is.Zero);
            Assert.That(off.Count, Is.EqualTo(1), "loaded at the yard, unloaded at the map edge, at night too");
            Assert.That(off[0].Goods.Shipment, Is.EqualTo(9));
            Assert.That(off[0].Released, Is.False);
            Assert.That(book.Stats.KgCarried, Is.EqualTo(50_000));
        }

        [Test]
        public void TrainsKeepToABlockEachAndNeverShareAPlatform()
        {
            TrafficNetwork network = StraightRailway();
            var sim = new TrafficSim(network);
            var line = new BusLineInput
            {
                Number = 1, Shape = LineShape.Loop, Timetable = Timetable.Every(60), VehicleType = "commuter.emu4",
                Depot = (1, new float2(-280, 12)), Buses = 3, Powered = true,
            };
            line.Stops.Add((2, new float2(-150, 12)));
            line.Stops.Add((3, new float2(250, 12)));

            var trains = new BusService();
            trains.Rebuild(sim, new[] { line }, 0);
            ulong tick = 0;
            for (int i = 0; i < 25 * 60 * SimConstants.TicksPerSecond; i++)
            {
                sim.Step(++tick);
                trains.Update(tick, GameCalendar.ToMilliseconds(2027, 4, 14, 12));

                // Every train in a block of its own: standing at its platform, or on the lane it runs on.
                var blocks = new System.Collections.Generic.HashSet<long>();
                foreach (BusService.Run run in trains.Lines[0].Runs)
                {
                    int lane = run.Agent >= 0 ? (sim.Network.IsTurnTraversable(sim.Agents[run.Agent].CurrentStep.Traversable) ? -1 : sim.Agents[run.Agent].CurrentStep.Traversable)
                        : run.At >= 0 ? run.Lane : -1;
                    if (lane < 0 || (run.Agent >= 0 && sim.Agents[run.Agent].Finished)) continue;
                    if (!blocks.Add(BusService.BlockOf(sim.Network.Lanes[lane])))
                    {
                        string state = string.Join("; ", trains.Lines[0].Runs.Select(r =>
                            $"agent {r.Agent} at {r.At} lane {r.Lane} blocks [{string.Join(",", r.Blocks)}] step {(r.Agent >= 0 ? sim.Agents[r.Agent].Step : -1)} " +
                            $"lanes [{(r.Agent >= 0 ? string.Join(",", sim.Agents[r.Agent].Route.Steps.Select(st => st.Traversable)) : "")}]"));
                        Assert.Fail($"two trains in one block at tick {tick}; held {trains.HeldBlocks}: {state}; lane count {sim.Network.Lanes.Count}; lane 1 kind {sim.Network.Lanes[1].Kind} road {sim.Network.Lanes[1].RoadId} block {BusService.BlockOf(sim.Network.Lanes[1])} travel {trains.Lines[0].Travel} powered {trains.Lines[0].Powered}");
                    }
                }
            }

            Assert.That(trains.Stats.StopCalls, Is.GreaterThanOrEqualTo(4), "the trains still go round, one after another");
            Assert.That(trains.Stats.NoRoute, Is.Zero);
        }

        [Test]
        public void ASkewedLevelCrossingClosesForTheTrainAndHoldsTheRoad()
        {
            // The road crosses the railway at 60 degrees.
            float3 skew = new float3(math.cos(math.radians(60f)), 0f, math.sin(math.radians(60f)));
            NetworkInput input = Junction(
                (new float3(1, 0, 0), Commuter), (new float3(-1, 0, 0), Commuter),
                (skew, RoadPresets.LocalStreet), (-skew, RoadPresets.LocalStreet));
            TrafficNetwork network = TrafficNetworkAdapter.Build(LaneNetworkBuilder.Build(input)).Network;
            var crossings = BusService.LevelCrossings(network);
            Assert.That(crossings.Count, Is.EqualTo(1), "one level crossing");
            int crossing = crossings.First();

            var sim = new TrafficSim(network);
            var line = new BusLineInput
            {
                Number = 1, Shape = LineShape.Loop, Timetable = Timetable.Every(300), VehicleType = "commuter.emu4",
                Depot = (1, new float2(-185, 10)), Buses = 1, Powered = true,
            };
            line.Stops.Add((2, new float2(-120, 10)));
            line.Stops.Add((3, new float2(150, 10)));
            Assert.That(BusService.Reachable(sim, line, out long from, out long to), Is.True, $"cut from {from} to {to}");
            var trains = new BusService();
            trains.Rebuild(sim, new[] { line }, 0);

            // A car along the road, across the crossing.
            Core.Traffic.Lane carFrom = network.Lanes.First(l => l.Kind == LaneKind.Driving && math.dot(l.Path.PointAt(0f).xz, skew.xz) < -50f &&
                                                             math.dot(l.Path.PointAt(l.Length).xz, skew.xz) > math.dot(l.Path.PointAt(0f).xz, skew.xz));
            Core.Traffic.Lane carTo = network.Lanes.First(l => l.Kind == LaneKind.Driving && math.dot(l.Path.PointAt(l.Length).xz, skew.xz) > 50f &&
                                                           math.dot(l.Path.PointAt(l.Length).xz, skew.xz) > math.dot(l.Path.PointAt(0f).xz, skew.xz));

            bool closedOnce = false, openedAfter = false, carHeld = false;
            ulong tick = 0;
            int carsAdded = 0;
            for (int i = 0; i < 12 * 60 * SimConstants.TicksPerSecond && !openedAfter; i++)
            {
                sim.Step(++tick);
                trains.Update(tick, GameCalendar.ToMilliseconds(2027, 4, 14, 12));
                bool closed = sim.IsCrossingClosed(crossing);
                if (closed && carsAdded < 6 && tick % (ulong)(3 * SimConstants.TicksPerSecond) == 0)
                {
                    // While the barriers are down, send cars at the crossing from just short of it.
                    sim.AddTrip(TravelMode.Car, carFrom.Id, math.max(1f, carFrom.Length - 30f), carTo.Id, carTo.Length - 1f, tick);
                    carsAdded++;
                }

                closedOnce |= closed;
                openedAfter |= closedOnce && !closed && trains.Stats.StopCalls >= 2;
                foreach (int id in sim.Active)
                {
                    carHeld |= sim.Agents[id].Mode == TravelMode.Car && sim.Agents[id].Waiting == WaitReason.Barrier;
                }
            }

            Assert.That(closedOnce, Is.True, "the barriers came down for the train");
            Assert.That(openedAfter, Is.True, "and went up once it had passed");
            Assert.That(carHeld, Is.True, "a car waited at the barrier");
        }

        [Test]
        public void TrainsSlowForCurvesTooTightForTheLineSpeed()
        {
            // A circle of 400 m radius has the radius it should.
            Bezier3 arc = Bezier3.FromQuadratic(new float3(0, 0, 0), new float3(400, 0, 0), new float3(400, 0, 400));
            Assert.That(RailSections.MinRadius(Bezier3.Line(float3.zero, new float3(100, 0, 0))), Is.EqualTo(float.PositiveInfinity));
            Assert.That(RailSections.MinRadius(arc), Is.InRange(250f, 500f));

            // On a 300 m curve a 160 km/h commuter line is run slower; on the straight at line speed.
            var input = new NetworkInput();
            input.Nodes.Add(new NetworkInput.Node { Position = float3.zero });
            input.Nodes.Add(new NetworkInput.Node { Position = new float3(300, 0, 300) });
            input.Nodes.Add(new NetworkInput.Node { Position = new float3(-300, 0, 0) });
            input.Segments.Add(new NetworkInput.Segment { Key = 1, Start = 0, End = 1, Curve = Bezier3.FromQuadratic(float3.zero, new float3(300, 0, 0), new float3(300, 0, 300)), Section = RoadPresets.Get(Commuter) });
            input.Segments.Add(new NetworkInput.Segment { Key = 2, Start = 2, End = 0, Curve = Bezier3.Line(new float3(-300, 0, 0), float3.zero), Section = RoadPresets.Get(Commuter) });
            input.ShapeJunctions();
            TrafficNetwork network = TrafficNetworkAdapter.Build(LaneNetworkBuilder.Build(input)).Network;
            float line = RoadPresets.Get(Commuter).SpeedLimit;
            float curved = network.Lanes.Where(l => l.Kind == LaneKind.Rail && l.Path.PointAt(l.Length * 0.5f).z > 30f).Min(l => l.SpeedLimit);
            float straight = network.Lanes.Where(l => l.Kind == LaneKind.Rail && l.Path.PointAt(l.Length * 0.5f).x < -30f).Min(l => l.SpeedLimit);
            Assert.That(straight, Is.EqualTo(line).Within(0.01f));
            Assert.That(curved, Is.LessThan(line - 1f), "slower round the curve");
        }

        [Test]
        public void TrainsChangeEndsToComeBackAlongADoubleTrack()
        {
            var sim = new TrafficSim(StraightRailway());
            // Depot at the west end, stations near each end: there and back needs the trains to change ends at the east station.
            var line = new BusLineInput
            {
                Number = 1, Shape = LineShape.Loop, Timetable = Timetable.Every(120), VehicleType = "commuter.emu4",
                Depot = (1, new float2(-280, 12)), Buses = 1, Powered = true,
            };
            line.Stops.Add((2, new float2(-150, 12)));
            line.Stops.Add((3, new float2(250, 12)));
            Assert.That(BusService.Reachable(sim, line, out long from, out long to), Is.True, $"cut from {from} to {to}");

            var trains = new BusService();
            trains.Rebuild(sim, new[] { line }, 0);
            ulong tick = 0;
            for (int i = 0; i < 20 * 60 * SimConstants.TicksPerSecond && trains.Stats.StopCalls < 3; i++)
            {
                sim.Step(++tick);
                trains.Update(tick, GameCalendar.ToMilliseconds(2027, 4, 14, 12));
            }

            Assert.That(trains.Stats.NoRoute, Is.Zero, "every leg found its way");
            Assert.That(trains.Stats.StopCalls, Is.GreaterThanOrEqualTo(3), "out to the far station and back again");
        }

        [Test]
        public void RailwaysBranchThroughSwitchesNotRoundCorners()
        {
            int Turns(LaneNetwork n, float3 from, float3 to) => n.Turns.Count(t =>
                n.Lanes[t.From].Type == LaneType.Rail && math.dot(math.normalize(n.Lanes[t.From].Curve.A.xz - n.Lanes[t.From].Curve.D.xz), math.normalize(from.xz)) > 0.9f &&
                math.dot(math.normalize(n.Lanes[t.To].Curve.D.xz - n.Lanes[t.To].Curve.A.xz), math.normalize(to.xz)) > 0.9f);

            float3 west = new float3(-1, 0, 0), east = new float3(1, 0, 0);
            float3 shallow = new float3(math.cos(math.radians(20f)), 0, math.sin(math.radians(20f)));
            float3 square = new float3(0, 0, 1);
            LaneNetwork branch = LaneNetworkBuilder.Build(Junction((west, Commuter), (east, Commuter), (shallow, Commuter)));
            Assert.That(Turns(branch, west, east), Is.GreaterThan(0), "straight through");
            Assert.That(Turns(branch, west, shallow), Is.GreaterThan(0), "and onto a branch leaving at 20°");

            LaneNetwork corner = LaneNetworkBuilder.Build(Junction((west, Commuter), (east, Commuter), (square, Commuter)));
            Assert.That(Turns(corner, west, square), Is.Zero, "no train turns a right angle");
        }

        [Test]
        public void TramTrackRunsOnIntoAStreetWithTramTrack()
        {
            LaneNetwork network = LaneNetworkBuilder.Build(Junction((new float3(-1, 0, 0), RoadPresets.TramTrack), (new float3(1, 0, 0), RoadPresets.TramStreet)));
            Assert.That(network.Turns.Any(t => network.Lanes[t.From].Type == LaneType.LightRail && network.Lanes[t.To].Type == LaneType.LightRail &&
                network.Lanes[t.From].Segment != network.Lanes[t.To].Segment), Is.True, "trams leave their own track for the street");
            Assert.That(network.Turns.Any(t => network.Lanes[t.From].Type == LaneType.Driving && network.Lanes[t.To].Type == LaneType.LightRail), Is.False,
                "cars do not drive onto the tram track");
        }

        [Test]
        public void TramTrackEndingWhereTheStreetGoesOnEndsInATurningLoop()
        {
            // #193: the tram street meets two plain streets; its track ends here, so trams come round onto the other track.
            // Only the junction (node 0) counts: the far ends of the arms are dead ends, where everyone may U-turn.
            float3 west = new float3(-1, 0, 0), east = new float3(1, 0, 0), north = new float3(0, 0, 1);
            LaneNetwork end = LaneNetworkBuilder.Build(Junction((west, RoadPresets.TramStreet), (east, RoadPresets.LocalStreet), (north, RoadPresets.LocalStreet)));
            Assert.That(end.Turns.Count(t => t.Junction == 0 && t.Type == TurnType.UTurn && end.Lanes[t.From].Type == LaneType.LightRail && end.Lanes[t.To].Type == LaneType.LightRail),
                Is.EqualTo(1), "a turning loop from the arriving track onto the leaving one");
            Assert.That(end.Turns.Any(t => t.Junction == 0 && t.Type == TurnType.UTurn && end.Lanes[t.From].Type == LaneType.Driving), Is.False, "cars still do not U-turn at a junction");

            // Where the track goes on, trams go on too: no loop.
            LaneNetwork through = LaneNetworkBuilder.Build(Junction((west, RoadPresets.TramStreet), (east, RoadPresets.TramStreet), (north, RoadPresets.LocalStreet)));
            Assert.That(through.Turns.Any(t => t.Junction == 0 && t.Type == TurnType.UTurn && through.Lanes[t.From].Type == LaneType.LightRail), Is.False);
        }

        [Test]
        public void TheRailEditorKeepsMetroTrackOffTheMainLine()
        {
            using var world = new Unity.Entities.World("systems apart");
            Unity.Entities.EntityManager em = world.EntityManager;
            CrossSection commuter = RoadPresets.Get(Commuter);
            CrossSection heavy = RoadPresets.Get(RailPresets.DefaultId(RailKind.Heavy, 2, Electrification.Overhead, RailRules.Current));
            CrossSection metro = RoadPresets.Get(RailPresets.DefaultId(RailKind.Metro, 2, Electrification.ThirdRail, RailRules.Current));
            Assert.That(OpenSkylines.Simulation.Roads.RoadNetworkEditor.BuildRoad(em, Bezier3.Line(new float3(0, 0, 0), new float3(400, 0, 0)), commuter,
                Core.Terrain.TerraformContext.ScenarioEditor, out _), Is.GreaterThan(0));

            OpenSkylines.Simulation.Roads.RoadPlan Plan(Bezier3 curve, CrossSection section) =>
                OpenSkylines.Simulation.Roads.RoadNetworkEditor.Plan(em, curve, section, RoadVerticalMode.FollowTerrain, Core.Terrain.TerraformContext.ScenarioEditor);

            // A metro ending on the commuter line's end, or on its middle, or crossing it on the level: refused, with the kinds.
            Bezier3 fromTheEnd = Bezier3.Line(new float3(400, 0, 0), new float3(800, 0, 0));
            OpenSkylines.Simulation.Roads.RoadPlan end = Plan(fromTheEnd, metro);
            Assert.That(end.Issue, Is.EqualTo(OpenSkylines.Simulation.Roads.RoadPlan.Problem.SystemsApart));
            Assert.That(end.ApartKinds, Is.EqualTo((RailKind.Metro, RailKind.Commuter)));
            Assert.That(Plan(Bezier3.Line(new float3(200, 0, 0), new float3(200, 0, 400)), metro).Issue,
                Is.EqualTo(OpenSkylines.Simulation.Roads.RoadPlan.Problem.SystemsApart));
            Assert.That(Plan(Bezier3.Line(new float3(200, 0, -300), new float3(200, 0, 300)), metro).Issue,
                Is.EqualTo(OpenSkylines.Simulation.Roads.RoadPlan.Problem.SystemsApart));
            Assert.That(OpenSkylines.Simulation.Roads.RoadNetworkEditor.BuildRoad(em, fromTheEnd, metro, Core.Terrain.TerraformContext.ScenarioEditor, out _),
                Is.EqualTo(0), "the build refuses what the plan does");

            // The main line joins it (a train runs on both), and so does metro track where the rules name an interchange.
            Assert.That(Plan(fromTheEnd, heavy).Issue, Is.EqualTo(OpenSkylines.Simulation.Roads.RoadPlan.Problem.None));
            RailRules before = RailRules.Current;
            try
            {
                RailRules link = RailRules.Default();
                link.Kind(RailKind.Metro).JoinsWith = new[] { RailKind.Commuter };
                RailRules.Current = link;
                Assert.That(Plan(fromTheEnd, metro).Issue, Is.Not.EqualTo(OpenSkylines.Simulation.Roads.RoadPlan.Problem.SystemsApart));
            }
            finally
            {
                RailRules.Current = before;
            }
        }
    }
}
