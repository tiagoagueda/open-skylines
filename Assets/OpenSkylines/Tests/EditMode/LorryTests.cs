using NUnit.Framework;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Lorries as their own class of road vehicle (issue #166): lanes closed to them, routes, lane changes and saves.</summary>
    public class LorryTests
    {
        [TearDown]
        public void Reset() => LorryRules.Current = null;

        /// <summary>
        /// Two lanes east from A to junction B, 200 m: the right one goes on straight to C, the
        /// left one turns north to D. With <paramref name="leftClosedToLorries"/> the left lane is
        /// closed to lorries, so a lorry can only go straight on.
        /// </summary>
        static (TrafficNetwork network, int right, int left, int straight, int north) Fork(bool leftClosedToLorries)
        {
            var b = new TrafficNetworkBuilder();
            int a = b.AddIntersection(new float3(0, 0, 0));
            int j = b.AddIntersection(new float3(200, 0, 0));
            int c = b.AddIntersection(new float3(400, 0, 0));
            int d = b.AddIntersection(new float3(200, 0, 200));
            int right = b.AddLane(LaneKind.Driving, a, j, new Polyline(new float3(0, 0, -1.75f), new float3(200, 0, -1.75f)), 14f, 1);
            int left = b.AddLane(LaneKind.Driving, a, j, new Polyline(new float3(0, 0, 1.75f), new float3(200, 0, 1.75f)), 14f, 2);
            int straight = b.AddLane(LaneKind.Driving, j, c, new Polyline(new float3(200, 0, -1.75f), new float3(400, 0, -1.75f)), 14f, 3);
            int north = b.AddLane(LaneKind.Driving, j, d, new Polyline(new float3(201.75f, 0, 0), new float3(201.75f, 0, 200)), 14f, 4);
            b.AddTurn(right, straight);
            b.AddTurn(left, north);
            if (leftClosedToLorries)
            {
                b.SetLaneClosedTo(left, VehicleClasses.Lorry);
            }

            return (b.Build(), right, left, straight, north);
        }

        [Test]
        public void LorriesAreTheirOwnClass()
        {
            Assert.That(AgentProfile.Truck.ClassFor(TravelMode.Car), Is.EqualTo(VehicleClasses.Lorry));
            Assert.That(TrafficFreightCarrier.Articulated.ClassFor(TravelMode.Car), Is.EqualTo(VehicleClasses.Lorry));
            Assert.That(TrafficFreightCarrier.Van.ClassFor(TravelMode.Car), Is.EqualTo(VehicleClasses.Car));
            Assert.That(AgentProfile.Car.ClassFor(TravelMode.Car), Is.EqualTo(VehicleClasses.Car));
            Assert.That(AgentProfile.Bus.ClassFor(TravelMode.Bus), Is.EqualTo(VehicleClasses.Bus));

            // A profile that names its class wins over its length; one that does not is told by length, as before.
            var shortLorry = new AgentProfile { Length = 6f, MaxSpeed = 20f, Accel = 1f, Decel = 2f, Class = VehicleClasses.Lorry };
            Assert.That(shortLorry.ClassFor(TravelMode.Car), Is.EqualTo(VehicleClasses.Lorry));
            Assert.That(shortLorry.IsHeavy(TravelMode.Car), Is.True, "heavy: the lorries' speed limit, road wear and noise");
            var longCar = new AgentProfile { Length = 9f };
            Assert.That(longCar.ClassFor(TravelMode.Car), Is.EqualTo(VehicleClasses.Lorry));
            Assert.That(TrafficFreightCarrier.Van.IsHeavy(TravelMode.Car), Is.False);
        }

        [Test]
        public void ALaneClosedToLorriesKeepsThemOutAndLetsCarsIn()
        {
            (TrafficNetwork network, int right, int left, int straight, int north) = Fork(true);
            Assert.That(network.Lanes[left].ClosedTo, Is.EqualTo(VehicleClasses.Lorry));
            Assert.That(network.ClosedClasses, Is.EqualTo(VehicleClasses.Lorry));
            Assert.That(network.MayChange(right, left, TravelMode.Car), Is.True, "cars may change into it");
            Assert.That(network.MayChange(right, left, TravelMode.Car, VehicleClasses.Lorry), Is.False, "lorries may not");
            Assert.That(network.ChangeToward(right, left, TravelMode.Car, VehicleClasses.Lorry), Is.EqualTo(-1));
            Assert.That(network.MayChange(left, right, TravelMode.Car, VehicleClasses.Lorry), Is.True, "a lorry on it may leave it");

            var finder = new Pathfinder(network);
            Assert.That(finder.Find(TravelMode.Car, 16f, right, 10f, north, 100f), Is.Not.Null, "a car changes lanes to turn north");
            Assert.That(finder.Find(TravelMode.Car, 16f, right, 10f, north, 100f, null, null, VehicleClasses.Lorry), Is.Null,
                "a lorry cannot reach the turn from the closed lane");
            Assert.That(finder.Find(TravelMode.Car, 16f, right, 10f, straight, 100f, null, null, VehicleClasses.Lorry), Is.Not.Null);

            var sim = new TrafficSim(network);
            Assert.That(sim.AddTrip(TravelMode.Car, right, 10f, north, 100f, 0, AgentProfile.Truck), Is.EqualTo(-1));
            Assert.That(sim.AddTrip(TravelMode.Car, right, 10f, north, 100f, 0, AgentProfile.Car), Is.GreaterThanOrEqualTo(0));
        }

        [Test]
        public void ALorryNeverChangesIntoALaneClosedToIt()
        {
            (TrafficNetwork network, int right, int left, int straight, _) = Fork(true);
            var sim = new TrafficSim(network);
            // A slow car ahead on the right lane: a lorry behind it would overtake on the left if it could.
            var crawler = new AgentProfile { Length = 4.5f, MaxSpeed = 3f, Accel = 1f, Decel = 2.5f, MinGap = 2f, Headway = 1.2f };
            int slow = sim.AddTrip(TravelMode.Car, right, 30f, straight, 150f, 0, crawler);
            int lorry = sim.AddTrip(TravelMode.Car, right, 0f, straight, 150f, 0, AgentProfile.Truck);
            Assert.That(slow, Is.GreaterThanOrEqualTo(0));
            Assert.That(lorry, Is.GreaterThanOrEqualTo(0));
            for (ulong tick = 1; tick < 200 * (ulong)Core.SimConstants.TicksPerSecond; tick++)
            {
                sim.Step(tick);
                TrafficAgent a = sim.Agents[lorry];
                if (a.Spawned && !a.Finished)
                {
                    Assert.That(a.CurrentStep.Traversable, Is.Not.EqualTo(left), "the lorry stays out of the closed lane");
                }

                if (sim.ActiveCount == 0 && sim.PendingCount == 0)
                {
                    break;
                }
            }

            Assert.That(sim.Agents[lorry].Arrived, Is.True);
        }

        [Test]
        public void AMotorwayWithEnoughLanesClosesItsOvertakingLaneToLorries()
        {
            var input = new NetworkInput();
            input.Nodes.Add(new NetworkInput.Node { Position = float3.zero });
            input.Nodes.Add(new NetworkInput.Node { Position = new float3(300, 0, 0) });
            input.Segments.Add(new NetworkInput.Segment
            {
                Key = 1,
                Start = 0,
                End = 1,
                Curve = Bezier3.Line(float3.zero, new float3(300, 0, 0)),
                Section = RoadPresets.Get(RoadPresets.Motorway),
            });
            input.ShapeJunctions();

            // No rules: every driving lane takes lorries.
            Assert.That(ClosedLanes(input), Is.EqualTo(0));

            // Two lanes each way and a ban from three: still none.
            LorryRules.Current = LorryRules.From(c => c == RoadClass.Motorway ? 3 : (int?)null);
            Assert.That(ClosedLanes(input), Is.EqualTo(0));

            // A ban from two: the lane by the median each way (the drivers' left, traffic keeping right).
            LorryRules.Current = LorryRules.From(c => c == RoadClass.Motorway ? 2 : (int?)null);
            LaneNetwork lanes = LaneNetworkBuilder.Build(input);
            foreach (NetLane lane in lanes.Lanes)
            {
                if (lane.Type != LaneType.Driving)
                {
                    continue;
                }

                // Motorway preset: shoulder, B, B, shoulder, median, shoulder, F, F, shoulder.
                bool byMedian = lane.Index == 2 || lane.Index == 6;
                Assert.That((lane.Allowed & VehicleMask.Lorry) == 0, Is.EqualTo(byMedian), $"lane {lane.Index}");
                Assert.That((lane.Allowed & VehicleMask.Car) != 0, Is.True);
            }

            TrafficNetworkAdapter.Result built = TrafficNetworkAdapter.Build(lanes);
            Assert.That(ClosedLanes(built.Network), Is.EqualTo(2));
            Assert.That(built.Network.ClosedClasses, Is.EqualTo(VehicleClasses.Lorry), "bicycles keep to NoBikes");
        }

        static int ClosedLanes(NetworkInput input) => ClosedLanes(TrafficNetworkAdapter.Build(LaneNetworkBuilder.Build(input)).Network);

        static int ClosedLanes(TrafficNetwork network)
        {
            int closed = 0;
            foreach (Lane lane in network.Lanes)
            {
                if ((lane.ClosedTo & VehicleClasses.Lorry) != 0)
                {
                    Assert.That(lane.Kind, Is.EqualTo(LaneKind.Driving));
                    closed++;
                }
            }

            return closed;
        }

        [Test]
        public void ALorrysClassIsSavedAndOldSavesTellItByLength()
        {
            (TrafficNetwork network, int right, _, int straight, _) = Fork(false);
            var sim = new TrafficSim(network);
            var shortLorry = new AgentProfile { Length = 6f, MaxSpeed = 20f, Accel = 1f, Decel = 2f, MinGap = 2f, Headway = 1.5f, Class = VehicleClasses.Lorry };
            int id = sim.AddTrip(TravelMode.Car, right, 10f, straight, 100f, 50, shortLorry);
            Assert.That(id, Is.GreaterThanOrEqualTo(0));

            byte[] now = Bytes(sim, TrafficSim.StateVersion);
            using (var r = new System.IO.BinaryReader(new System.IO.MemoryStream(now)))
            {
                TrafficSim back = TrafficSim.ReadState(r, network);
                Assert.That(back.Agents[id].Profile.Class, Is.EqualTo(VehicleClasses.Lorry));
                Assert.That(back.Agents[id].Profile.ClassFor(TravelMode.Car), Is.EqualTo(VehicleClasses.Lorry));
                Assert.That(Bytes(back, TrafficSim.StateVersion), Is.EqualTo(now), "read back, it writes the same bytes");
            }

            // A version 8 save had no class: a 6 m vehicle reads as a car, as it drove then.
            using (var r = new System.IO.BinaryReader(new System.IO.MemoryStream(Bytes(sim, 8))))
            {
                TrafficSim old = TrafficSim.ReadState(r, network, 8);
                Assert.That(old.Agents[id].Profile.Class, Is.EqualTo(VehicleClasses.None));
                Assert.That(old.Agents[id].Profile.ClassFor(TravelMode.Car), Is.EqualTo(VehicleClasses.Car));
            }
        }

        static byte[] Bytes(TrafficSim sim, int layout)
        {
            using var stream = new System.IO.MemoryStream();
            using (var w = new System.IO.BinaryWriter(stream))
            {
                sim.WriteState(w, layout);
            }

            return stream.ToArray();
        }
    }
}
