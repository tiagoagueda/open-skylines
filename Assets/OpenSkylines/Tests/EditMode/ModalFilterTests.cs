using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Modal filters (issue #168) through the lane network builder, the traffic network, the pathfinder, the editor and the save.</summary>
    public class ModalFilterTests
    {
        // A junction at the origin with four local streets 100 m long: east, north, west, south (segment i starts at node 0, ends at node i + 1).
        static NetworkInput Junction(VehicleMask southFilter, bool atFarEnd = false)
        {
            var input = new NetworkInput();
            input.Nodes.Add(new NetworkInput.Node { Position = float3.zero });
            float3[] ends = { new float3(100, 0, 0), new float3(0, 0, 100), new float3(-100, 0, 0), new float3(0, 0, -100) };
            for (int i = 0; i < ends.Length; i++)
            {
                input.Nodes.Add(new NetworkInput.Node { Position = ends[i] });
                input.Segments.Add(new NetworkInput.Segment
                {
                    Key = (ulong)(i + 1),
                    Start = 0,
                    End = i + 1,
                    Curve = Bezier3.Line(float3.zero, ends[i]),
                    Section = RoadPresets.Get(RoadPresets.LocalStreet),
                    FilterAtStart = i == South && !atFarEnd ? southFilter : VehicleMask.None,
                    FilterAtEnd = i == South && atFarEnd ? southFilter : VehicleMask.None,
                });
            }

            input.ShapeJunctions();
            return input;
        }

        const int East = 0, North = 1, West = 2, South = 3;

        /// <summary>The vehicle turns at the centre junction, with the roads they join.</summary>
        static List<(NetTurn Turn, int From, int To)> CentreTurns(LaneNetwork lanes)
        {
            var result = new List<(NetTurn, int, int)>();
            NetJunction junction = lanes.Junctions[0];
            for (int t = junction.TurnStart; t < junction.TurnStart + junction.TurnCount; t++)
            {
                NetTurn turn = lanes.Turns[t];
                if (!turn.Type.IsPedestrian())
                {
                    result.Add((turn, lanes.Lanes[turn.From].Segment, lanes.Lanes[turn.To].Segment));
                }
            }

            return result;
        }

        [Test]
        public void BollardsStopMotorTrafficThroughAndTurnItBack()
        {
            LaneNetwork lanes = LaneNetworkBuilder.Build(Junction(ModalFilters.Bollards));
            int through = 0, uTurns = 0, others = 0;
            foreach ((NetTurn turn, int from, int to) in CentreTurns(lanes))
            {
                if (from == South && to == South)
                {
                    Assert.That(turn.Type, Is.EqualTo(TurnType.UTurn));
                    Assert.That(turn.Allowed & VehicleMask.Car, Is.EqualTo(VehicleMask.Car), "cars turn back at the bollards");
                    Assert.That(turn.Allowed & VehicleMask.Bike, Is.EqualTo(VehicleMask.None), "bicycles ride on through");
                    uTurns++;
                }
                else if (from == South || to == South)
                {
                    Assert.That(turn.Allowed & (VehicleMask.Car | VehicleMask.Lorry | VehicleMask.Bus), Is.EqualTo(VehicleMask.None), $"{from} -> {to}");
                    Assert.That(turn.Allowed & VehicleMask.Bike, Is.EqualTo(VehicleMask.Bike), $"{from} -> {to}");
                    through++;
                }
                else
                {
                    Assert.That(turn.Allowed & VehicleMask.Car, Is.EqualTo(VehicleMask.Car), $"{from} -> {to} is not filtered");
                    others++;
                }
            }

            Assert.That(through, Is.GreaterThan(0));
            Assert.That(uTurns, Is.GreaterThan(0));
            Assert.That(others, Is.GreaterThan(0));

            // The traffic network closes the turns past the bollards to cars, lorries and buses.
            TrafficNetworkAdapter.Result built = TrafficNetworkAdapter.Build(lanes);
            Assert.That(built.Network.ClosedClasses & (VehicleClasses.Car | VehicleClasses.Lorry | VehicleClasses.Bus),
                Is.EqualTo(VehicleClasses.Car | VehicleClasses.Lorry | VehicleClasses.Bus));
        }

        [Test]
        public void ABusGateLetsBusesThroughAndNotCars()
        {
            LaneNetwork lanes = LaneNetworkBuilder.Build(Junction(ModalFilters.BusGate));
            int through = 0;
            foreach ((NetTurn turn, int from, int to) in CentreTurns(lanes))
            {
                if (from != to && (from == South || to == South))
                {
                    Assert.That(turn.Allowed & VehicleMask.Bus, Is.EqualTo(VehicleMask.Bus), $"{from} -> {to}");
                    Assert.That(turn.Allowed & (VehicleMask.Car | VehicleMask.Lorry), Is.EqualTo(VehicleMask.None), $"{from} -> {to}");
                    through++;
                }
            }

            Assert.That(through, Is.GreaterThan(0));
        }

        [Test]
        public void AClosureTakesTheTurnsAwayAndEveryVehicleTurnsBack()
        {
            LaneNetwork lanes = LaneNetworkBuilder.Build(Junction(ModalFilters.Closed));
            bool uTurn = false;
            foreach ((NetTurn turn, int from, int to) in CentreTurns(lanes))
            {
                Assert.That(from != to && (from == South || to == South), Is.False, $"{from} -> {to} crosses the closure");
                uTurn |= from == South && to == South;
            }

            Assert.That(uTurn, Is.True);
        }

        [Test]
        public void AFilterAtTheFarEndLeavesThisJunctionAlone()
        {
            List<(NetTurn Turn, int From, int To)> plain = CentreTurns(LaneNetworkBuilder.Build(Junction(VehicleMask.None)));
            List<(NetTurn Turn, int From, int To)> far = CentreTurns(LaneNetworkBuilder.Build(Junction(ModalFilters.Bollards, atFarEnd: true)));
            Assert.That(far.Count, Is.EqualTo(plain.Count));
            for (int i = 0; i < plain.Count; i++)
            {
                Assert.That(far[i].Turn.Allowed, Is.EqualTo(plain[i].Turn.Allowed));
                Assert.That(far[i].Turn.Key, Is.EqualTo(plain[i].Turn.Key));
            }
        }

        [Test]
        public void ThePathfinderSendsCarsRoundAndBusesThroughABusGate()
        {
            LaneNetwork lanes = LaneNetworkBuilder.Build(Junction(ModalFilters.BusGate));
            TrafficNetworkAdapter.Result built = TrafficNetworkAdapter.Build(lanes);
            int start = -1, end = -1, back = -1;
            for (int i = 0; i < lanes.Lanes.Length; i++)
            {
                NetLane lane = lanes.Lanes[i];
                if (lane.Type != LaneType.Driving || lane.Pocket || built.TrafficLane[i] < 0)
                {
                    continue;
                }

                if (lane.Segment == West && lane.ToJunction == 0 && start < 0) start = built.TrafficLane[i];
                if (lane.Segment == South && lane.FromJunction == 0 && end < 0) end = built.TrafficLane[i];
                if (lane.Segment == South && lane.ToJunction == 0 && back < 0) back = built.TrafficLane[i];
            }

            Assert.That(start, Is.GreaterThanOrEqualTo(0));
            Assert.That(end, Is.GreaterThanOrEqualTo(0));
            Assert.That(back, Is.GreaterThanOrEqualTo(0));

            var finder = new Pathfinder(built.Network);
            Assert.That(finder.Find(TravelMode.Car, 13f, start, 10f, end, 50f), Is.Null, "no way for cars past the bus gate");
            Assert.That(finder.Find(TravelMode.Bus, 13f, start, 10f, end, 50f), Is.Not.Null, "buses pass");
            Assert.That(finder.Find(TravelMode.Car, 13f, back, 10f, end, 50f), Is.Not.Null, "cars on the filtered road turn back at the gate");
        }

        // ---------------------------------------------------------------- in the world

        World m_World;
        GameSetup m_Setup;
        EntityManager Em => m_World.EntityManager;

        [SetUp]
        public void SetUp()
        {
            m_Setup = GameSetup.Current;
            GameSetup.Current = new GameSetup();
            m_World = new World("Modal Filter Test World");
            Entity clock = Em.CreateEntity(typeof(SimClock));
            Em.SetComponentData(clock, SimClock.Create(7, GameCalendar.ToMilliseconds(2027, 3, 1, 8)));
        }

        [TearDown]
        public void TearDown()
        {
            m_World.Dispose();
            GameSetup.Current = m_Setup;
        }

        void Road(float3 a, float3 b, string preset = null) =>
            RoadNetworkEditor.BuildRoad(Em, Bezier3.Line(a, b), RoadPresets.Get(preset ?? RoadPresets.LocalStreet), TerraformContext.ScenarioEditor, out _);

        [Test]
        public void TheCommandPutsAFilterOnTheRoadAndItIsSavedAndSurvivesASplit()
        {
            Road(new float3(-100, 0, 0), new float3(100, 0, 0));
            Road(float3.zero, new float3(0, 0, 100));
            Entity node = RoadNetworkEditor.FindNode(Em, float3.zero, 2f);
            Assert.That(node, Is.Not.EqualTo(Entity.Null));

            var command = new SetModalFilterCommand(float3.zero, new float3(0, 0, 20), ModalFilterKind.Bollards);
            command.Apply(Em, 0);
            Assert.That(command.Applied, Is.True, command.Refusal);
            Entity north = RoadNetworkEditor.FindSegment(Em, new float3(0, 0, 20), 5f, out _);
            Assert.That(ModalFilterEditor.KindAt(Em, node, north), Is.EqualTo(ModalFilterKind.Bollards));
            Assert.That(ModalFilterEditor.All(Em), Has.Count.EqualTo(1));

            // The lane network has it: no car turns into the road at the junction.
            LaneNetworkSingleton lanes = LaneNetworkSystem.Rebuild(Em);
            int n = System.Array.IndexOf(lanes.Nodes, node), s = System.Array.IndexOf(lanes.Segments, north);
            NetJunction junction = lanes.Network.Junctions[n];
            int checkedTurns = 0;
            for (int t = junction.TurnStart; t < junction.TurnStart + junction.TurnCount; t++)
            {
                NetTurn turn = lanes.Network.Turns[t];
                bool into = lanes.Network.Lanes[turn.To].Segment == s, outOf = lanes.Network.Lanes[turn.From].Segment == s;
                if (!turn.Type.IsPedestrian() && into != outOf)
                {
                    Assert.That(turn.Allowed & VehicleMask.Car, Is.EqualTo(VehicleMask.None));
                    checkedTurns++;
                }
            }

            Assert.That(checkedTurns, Is.GreaterThan(0));

            // Saved and read back.
            var sections = new SaveSection[] { new RoadSaveSection(), new ModalFilterSaveSection() };
            List<SaveChunk> chunks = WorldSaver.Capture(Em, sections, new List<string>());
            using (var other = new World("Modal Filter Load World"))
            {
                var warnings = new List<string>();
                WorldSaver.Restore(other.EntityManager, chunks, sections, warnings);
                Assert.That(warnings, Is.Empty);
                List<(Entity Segment, Entity Node, VehicleMask Stopped)> loaded = ModalFilterEditor.All(other.EntityManager);
                Assert.That(loaded, Has.Count.EqualTo(1));
                Assert.That(loaded[0].Stopped, Is.EqualTo(ModalFilters.Bollards));
                Assert.That(math.distance(other.EntityManager.GetComponentData<RoadNode>(loaded[0].Node).Position, float3.zero), Is.LessThan(1f));
            }

            // A road across it splits it: the piece at the junction keeps the bollards, the new node has none.
            Road(new float3(-50, 0, 50), new float3(50, 0, 50));
            Entity piece = RoadNetworkEditor.FindSegment(Em, new float3(0, 0, 20), 5f, out _);
            Assert.That(ModalFilterEditor.KindAt(Em, node, piece), Is.EqualTo(ModalFilterKind.Bollards));
            Assert.That(ModalFilterEditor.All(Em), Has.Count.EqualTo(1));

            // Taken away again.
            var remove = new SetModalFilterCommand(float3.zero, new float3(0, 0, 20), ModalFilterKind.None);
            remove.Apply(Em, 0);
            Assert.That(remove.Applied, Is.True);
            Assert.That(ModalFilterEditor.All(Em), Is.Empty);
        }

        [Test]
        public void AOneWayRoadCannotBeFiltered()
        {
            Road(new float3(-100, 0, 0), new float3(100, 0, 0));
            Road(float3.zero, new float3(0, 0, 100), RoadPresets.OneWayStreet);
            var command = new SetModalFilterCommand(float3.zero, new float3(0, 0, 20), ModalFilterKind.BusGate);
            command.Apply(Em, 0);
            Assert.That(command.Applied, Is.False);
            Assert.That(command.Refusal, Is.Not.Null);
            Assert.That(ModalFilterEditor.All(Em), Is.Empty);
        }
    }
}
