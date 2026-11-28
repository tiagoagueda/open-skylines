using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using Lanes = OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Tests
{
    /// <summary>A world with roads, traffic and transport, ticked by hand (no map: flat ground at 0 m).</summary>
    sealed class TrafficTestWorld : System.IDisposable
    {
        public readonly World World;
        public readonly LaneNetworkSystem Lanes;
        public readonly TrafficSystem Traffic;
        public readonly TransportSystem Transport;
        public EntityManager Em => World.EntityManager;

        public TrafficTestWorld(string name)
        {
            World = new World(name);
            Entity clock = Em.CreateEntity(typeof(SimClock));
            Em.SetComponentData(clock, SimClock.Create(7, GameCalendar.ToMilliseconds(2027, 4, 14, 12)));
            Lanes = World.CreateSystemManaged<LaneNetworkSystem>();
            Traffic = World.CreateSystemManaged<TrafficSystem>();
            Transport = World.CreateSystemManaged<TransportSystem>();
        }

        public ulong Tick
        {
            get
            {
                using EntityQuery q = Em.CreateEntityQuery(typeof(SimClock));
                return q.GetSingleton<SimClock>().Tick;
            }
        }

        /// <summary>One tick: the clock moves on, then the lanes, traffic and transport run, as in the game.</summary>
        public void Step()
        {
            using EntityQuery q = Em.CreateEntityQuery(typeof(SimClock));
            Entity e = q.GetSingletonEntity();
            SimClock c = Em.GetComponentData<SimClock>(e);
            c.Tick++;
            Em.SetComponentData(e, c);
            Lanes.Update();
            Traffic.Update();
            Transport.Update();
        }

        /// <summary>Applies a command; roads it builds open at once (their works, #152, are not what these tests are about).</summary>
        public void Apply(ISimCommand command)
        {
            command.Apply(Em, Tick);
            RoadWorksSystem.FinishAll(Em);
        }

        public List<SaveChunk> Save()
        {
            var warnings = new List<string>();
            List<SaveChunk> chunks = WorldSaver.Capture(Em, SaveRegistry.Sections, warnings);
            Assert.That(warnings, Is.Empty);
            return chunks;
        }

        /// <summary>A fresh world with the same systems, loaded from <paramref name="chunks"/>.</summary>
        public static TrafficTestWorld Load(List<SaveChunk> chunks, string name)
        {
            var loaded = new TrafficTestWorld(name);
            var warnings = new List<string>();
            WorldSaver.Restore(loaded.Em, chunks, SaveRegistry.Sections, warnings);
            Assert.That(warnings, Is.Empty);
            return loaded;
        }

        public void Dispose() => World.Dispose();
    }

    /// <summary>Vehicles, pedestrians, parked cars and electric cars' charge in saved games (#66).</summary>
    public class TrafficSaveTests
    {
        [SetUp]
        [TearDown]
        public void Reset()
        {
            TransportRules.Current = null;
            ChargingGrid.Clear();
        }

        /// <summary>A street west to east along z = 0 with parking on both kerbs and two 22 kW charging bays per 100 m.</summary>
        static void ChargingStreet(TrafficTestWorld w)
        {
            Lanes.CrossSection section = Lanes.RoadPresets.Get(Lanes.RoadPresets.LocalStreetParking);
            KerbParking kerb = KerbParking.Of(ParkingLayout.Parallel).With(BayUse.EvCharging, 2);
            kerb.Charger = ChargerKind.AcFast;
            section.Kerb = kerb;
            w.Apply(new BuildRoadCommand(Bezier3.Line(new float3(-300, 0, 0), new float3(300, 0, 0)), section));
        }

        static int MovingCar(TrafficSim sim)
        {
            foreach (int id in sim.Active)
            {
                TrafficAgent a = sim.Agents[id];
                if (a.Mode == TravelMode.Car && a.Spawned && !a.Finished && a.Speed > 0.5f)
                {
                    return id;
                }
            }

            return -1;
        }

        [Test]
        public void CarsMidTripParkedCarsAndBatteriesComeBackAndDriveOnAsBefore()
        {
            using var a = new TrafficTestWorld("Original");
            ChargingStreet(a);
            a.Step();
            Assert.That(a.Transport.Parking.Supply.BaysFor(BayUse.EvCharging), Is.GreaterThan(0));

            // Ordinary trips, and an electric car low enough to plug in where it goes.
            a.Apply(new AddRandomTripsCommand(80));
            ParkingTraffic parking = a.Transport.Parking;
            EvCar car = parking.Fleet.Add(TransportRules.Default());
            car.ChargeWh = car.CapacityWh * 300 / 1000;
            car.State = EvState.Driving;
            Assert.That(parking.AddCarTrip(new float2(-280, 0), new float2(200, 15), a.Tick + 1, 60UL * 60 * SimConstants.TicksPerSecond, car),
                Is.GreaterThanOrEqualTo(0));

            // Until cars are parked, one is on the move and the electric one is on charge.
            for (int i = 0; i < 15 * 60 * SimConstants.TicksPerSecond; i++)
            {
                a.Step();
                if (parking.Supply.Parked > 0 && MovingCar(a.Traffic.Sim) >= 0 && car.State == EvState.Charging)
                {
                    break;
                }
            }

            int moving = MovingCar(a.Traffic.Sim);
            Assert.That(moving, Is.GreaterThanOrEqualTo(0), "a car is on its way");
            Assert.That(parking.Supply.Parked, Is.GreaterThan(0), "cars are parked");
            Assert.That(car.State, Is.EqualTo(EvState.Charging), "the electric car is plugged in");

            List<SaveChunk> chunks = a.Save();
            ulong hash = WorldSaver.StateHash(a.Em);
            using TrafficTestWorld b = TrafficTestWorld.Load(chunks, "Loaded");
            Assert.That(WorldSaver.StateHash(b.Em), Is.EqualTo(hash), "the loaded world is the saved one");

            // The car mid-trip, where it was.
            TrafficSim before = a.Traffic.Sim, after = b.Traffic.Sim;
            Assert.That(after, Is.Not.Null);
            Assert.That(after.LoadedExactly, Is.True, "the lanes came back numbered as before");
            Assert.That(after.Active, Is.EqualTo(before.Active));
            Assert.That(after.PendingCount, Is.EqualTo(before.PendingCount));
            TrafficAgent was = before.Agents[moving], now = after.Agents[moving];
            Assert.That(now.Step, Is.EqualTo(was.Step));
            Assert.That(now.Distance, Is.EqualTo(was.Distance));
            Assert.That(now.Speed, Is.EqualTo(was.Speed));
            Assert.That(now.Route.Steps.Count, Is.EqualTo(was.Route.Steps.Count));
            Assert.That(now.CurrentStep.Traversable, Is.EqualTo(was.CurrentStep.Traversable));

            // The parked cars in their bays, and the electric car's charge.
            ParkingTraffic loaded = b.Transport.Parking;
            Assert.That(loaded.Supply.Parked, Is.EqualTo(parking.Supply.Parked));
            Assert.That(loaded.Supply.Reserved, Is.EqualTo(parking.Supply.Reserved), "cars on their way hold their bays again");
            Assert.That(loaded.CarsCharging, Is.EqualTo(parking.CarsCharging));
            EvCar back = loaded.Fleet[car.Id];
            Assert.That(back.ChargeWh, Is.EqualTo(car.ChargeWh));
            Assert.That(back.State, Is.EqualTo(EvState.Charging));
            Assert.That(loaded.Fleet.Cars.Count, Is.EqualTo(parking.Fleet.Cars.Count));

            // Both go on alike: cars arrive and park, the battery charges, the same as never saved.
            for (int i = 0; i < 90 * 60 * SimConstants.TicksPerSecond / 4; i++)
            {
                a.Step();
                b.Step();
            }

            Assert.That(after.Stats.Arrived, Is.EqualTo(before.Stats.Arrived));
            Assert.That(b.Traffic.Sim.Active, Is.EqualTo(a.Traffic.Sim.Active));
            Assert.That(loaded.Stats.Parked, Is.EqualTo(parking.Stats.Parked));
            Assert.That(loaded.Fleet[car.Id].ChargeWh, Is.EqualTo(car.ChargeWh));
            Assert.That(WorldSaver.StateHash(b.Em), Is.EqualTo(WorldSaver.StateHash(a.Em)), "the loaded game went on exactly like the original");
        }

        [Test]
        public void TrafficWhoseLanesAreGoneIsDroppedAndTheRestFindsItsWay()
        {
            using var a = new TrafficTestWorld("Original");
            a.Apply(new BuildRoadCommand(Bezier3.Line(new float3(-300, 0, 0), new float3(300, 0, 0)),
                Lanes.RoadPresets.Get(Lanes.RoadPresets.LocalStreetParking)));
            a.Step();
            a.Apply(new AddRandomTripsCommand(40));
            for (int i = 0; i < 60 * SimConstants.TicksPerSecond; i++)
            {
                a.Step();
            }

            Assert.That(a.Traffic.Sim.ActiveCount + a.Traffic.Sim.PendingCount, Is.GreaterThan(0));
            using var block = new System.IO.MemoryStream();
            using (var w = new System.IO.BinaryWriter(block, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                a.Traffic.Sim.WriteState(w);
            }

            // The same traffic read onto a network with another street only: none of its lanes are there
            // (the street built with the same ids as the saved one is bulldozed again).
            using var other = new TrafficTestWorld("Other");
            other.Apply(new BuildRoadCommand(Bezier3.Line(new float3(-300, 0, -500), new float3(300, 0, -500)),
                Lanes.RoadPresets.Get(Lanes.RoadPresets.LocalStreetParking)));
            other.Apply(new BuildRoadCommand(Bezier3.Line(new float3(-300, 0, 500), new float3(300, 0, 500)),
                Lanes.RoadPresets.Get(Lanes.RoadPresets.LocalStreetParking)));
            other.Apply(new BulldozeRoadCommand(new float3(0, 0, -500)));
            other.Step();
            Assert.That(other.Traffic.Sim, Is.Not.Null);
            block.Position = 0;
            using var r = new System.IO.BinaryReader(block);
            TrafficSim back = TrafficSim.ReadState(r, other.Traffic.Sim.Network);
            Assert.That(back.LoadedExactly, Is.False);
            Assert.That(back.Agents.Count, Is.EqualTo(a.Traffic.Sim.Agents.Count), "agents keep their ids");
            Assert.That(back.ActiveCount + back.PendingCount, Is.Zero, "every trip on a lane that has gone is dropped");
            Assert.That(back.Stats.EditRemovals, Is.EqualTo(a.Traffic.Sim.Stats.EditRemovals + a.Traffic.Sim.ActiveCount + a.Traffic.Sim.PendingCount));
        }
    }

    /// <summary>Buses on their rounds, their riders and the people waiting at stops in saved games (#67).</summary>
    public class TransitSaveTests
    {
        [SetUp]
        [TearDown]
        public void Reset() => TransportRules.Current = null;

        static Entity Place(TrafficTestWorld w, string type, float3 at, float yaw = 0f)
        {
            var c = new PlaceTransportFacilityCommand(type, at, yaw, 0, editor: false);
            w.Apply(c);
            Assert.That(c.Placed, Is.Not.EqualTo(Entity.Null), c.Reason);
            return c.Placed;
        }

        static float3 At(TrafficTestWorld w, Entity e) => w.Em.GetComponentData<TransportFacility>(e).Position;

        static void AddRiders(BusService buses, ulong tick, int first)
        {
            for (int i = 0; i < 4; i++)
            {
                var there = new Rider { TripId = (ulong)(first + i) };
                there.Legs.Add(new TransitLeg(1, 0, 1));
                buses.AddRider(there, tick);
                var back = new Rider { TripId = (ulong)(first + 100 + i) };
                back.Legs.Add(new TransitLeg(1, 1, 0));
                buses.AddRider(back, tick);
            }
        }

        [Test]
        public void ABusMidRunWithRidersAndPeopleWaitingComeBackAndRunOnAsBefore()
        {
            using var a = new TrafficTestWorld("Original");
            a.Apply(new BuildRoadCommand(Bezier3.Line(new float3(-300, 0, 0), new float3(300, 0, 0)),
                Lanes.RoadPresets.Get(Lanes.RoadPresets.LocalStreetParking)));
            Entity depot = Place(a, "bus.depot", new float3(150, 0, 60), math.PI);
            float3 stopA = At(a, Place(a, "bus.stop", new float3(-150, 0, 15)));
            float3 stopB = At(a, Place(a, "bus.stop", new float3(150, 0, -15)));
            var add = new AddBusLineCommand(At(a, depot), new[] { stopA, stopB }, 2);
            a.Apply(add);
            Assert.That(add.Number, Is.EqualTo(1), add.Reason);
            a.Step();
            BusService buses = a.Transport.Buses;
            Assert.That(buses.Lines.Count, Is.EqualTo(1));

            // People keep coming to both stops, until a bus is between them with riders and others wait.
            BusService.Run moving = null;
            for (int i = 0; i < 30 * 60 * SimConstants.TicksPerSecond && moving == null; i++)
            {
                if (i % (60 * SimConstants.TicksPerSecond) == 0)
                {
                    AddRiders(buses, a.Tick, i);
                }

                a.Step();
                foreach (BusService.Run run in buses.Lines[0].Runs)
                {
                    if (run.Agent >= 0 && run.Load.Passengers > 0 && buses.Queues.WaitingFor(1) > 0 && a.Traffic.Sim.Agents[run.Agent].Spawned)
                    {
                        moving = run;
                    }
                }
            }

            Assert.That(moving, Is.Not.Null, "a bus is on its way with riders, and people wait");
            int index = buses.Lines[0].Runs.IndexOf(moving);
            int waiting = buses.Queues.WaitingFor(1);

            List<SaveChunk> chunks = a.Save();
            ulong hash = WorldSaver.StateHash(a.Em);
            TrafficSim simA = a.Traffic.Sim;
            using TrafficTestWorld b = TrafficTestWorld.Load(chunks, "Loaded");
            Assert.That(WorldSaver.StateHash(b.Em), Is.EqualTo(hash), "the loaded world is the saved one");

            BusService loaded = b.Transport.Buses;
            Assert.That(loaded.Lines.Count, Is.EqualTo(1));
            BusService.Run run2 = loaded.Lines[0].Runs[index];
            Assert.That(run2.Agent, Is.EqualTo(moving.Agent), "the same trip of the traffic");
            Assert.That(run2.At, Is.EqualTo(moving.At));
            Assert.That(run2.Load.Passengers, Is.EqualTo(moving.Load.Passengers));
            Assert.That(loaded.LineOf(run2.Agent), Is.EqualTo(1));
            Assert.That(loaded.Queues.WaitingFor(1), Is.EqualTo(waiting));
            Assert.That(loaded.Running, Is.EqualTo(buses.Running));
            Assert.That(b.Traffic.Sim.Agents[run2.Agent].Profile, Is.SameAs(loaded.Lines[0].Profile), "the bus keeps to its line's lanes again");
            Assert.That(loaded.Lines[0].LegSeconds, Is.EqualTo(buses.Lines[0].LegSeconds));

            // Both go on alike: the riders get off where they were going, the waiting ones get on.
            int finishedA = 0, finishedB = 0;
            for (int i = 0; i < 10 * 60 * SimConstants.TicksPerSecond; i++)
            {
                a.Step();
                b.Step();
                finishedA += buses.TakeFinished().Count;
                finishedB += loaded.TakeFinished().Count;
            }

            Assert.That(a.Traffic.Sim, Is.SameAs(simA), "loading a game beside it (shared street-lift version) did not rebuild the original's traffic");
            Assert.That(finishedA, Is.GreaterThan(0));
            Assert.That(finishedB, Is.EqualTo(finishedA));
            Assert.That(loaded.Stats.RidersArrived, Is.EqualTo(buses.Stats.RidersArrived));
            Assert.That(loaded.Stats.StopCalls, Is.EqualTo(buses.Stats.StopCalls));
            Assert.That(WorldSaver.StateHash(b.Em), Is.EqualTo(WorldSaver.StateHash(a.Em)), "the loaded game went on exactly like the original");
        }

        /// <summary>One bus line between two stops on a street, run until a bus is on its way with riders and people wait.</summary>
        static void LineWithRiders(TrafficTestWorld a)
        {
            a.Apply(new BuildRoadCommand(Bezier3.Line(new float3(-300, 0, 0), new float3(300, 0, 0)),
                Lanes.RoadPresets.Get(Lanes.RoadPresets.LocalStreetParking)));
            Entity depot = Place(a, "bus.depot", new float3(150, 0, 60), math.PI);
            float3 stopA = At(a, Place(a, "bus.stop", new float3(-150, 0, 15)));
            float3 stopB = At(a, Place(a, "bus.stop", new float3(150, 0, -15)));
            var add = new AddBusLineCommand(At(a, depot), new[] { stopA, stopB }, 2);
            a.Apply(add);
            Assert.That(add.Number, Is.EqualTo(1), add.Reason);
            a.Step();
            BusService buses = a.Transport.Buses;
            bool ready = false;
            for (int i = 0; i < 30 * 60 * SimConstants.TicksPerSecond && !ready; i++)
            {
                if (i % (60 * SimConstants.TicksPerSecond) == 0) AddRiders(buses, a.Tick, i);
                a.Step();
                ready = buses.Lines[0].OnBoard > 0 && buses.Queues.WaitingFor(1) > 0;
            }

            Assert.That(ready, Is.True, "riders aboard and people waiting");
        }

        static int Aboard(BusService buses)
        {
            int n = 0;
            foreach (BusService.Line l in buses.Lines) n += l.OnBoard;
            return n;
        }

        /// <summary>
        /// A save loaded into the game being played (a load from the menu, a multiplayer resync)
        /// ends as the same save loaded in a fresh process: the riders of the game before it are
        /// gone, not kept with the saved ones queued behind them (#534). A save without
        /// <c>transport.runs</c> opens with nobody waiting or aboard either way.
        /// </summary>
        [Test]
        public void ALoadIntoTheRunningGameKeepsOnlyTheSavedRiders()
        {
            using var a = new TrafficTestWorld("Original");
            LineWithRiders(a);
            BusService buses = a.Transport.Buses;
            List<SaveChunk> chunks = a.Save();
            using TrafficTestWorld fresh = TrafficTestWorld.Load(chunks, "Fresh");
            BusService loaded = fresh.Transport.Buses;
            int waiting = loaded.Queues.WaitingFor(1);
            Assert.That(waiting, Is.GreaterThan(0));

            // The original plays on: more people come to the stops.
            for (int i = 0; i < 3 * 60 * SimConstants.TicksPerSecond; i++)
            {
                if (i % (60 * SimConstants.TicksPerSecond) == 0) AddRiders(buses, a.Tick, 10000 + i);
                a.Step();
            }

            Assert.That(buses.Queues.WaitingFor(1) + Aboard(buses), Is.GreaterThan(0));

            // The save loaded into it: what was waiting and aboard is the save's, as in the fresh world.
            var warnings = new List<string>();
            WorldSaver.Restore(a.Em, chunks, SaveRegistry.Sections, warnings);
            Assert.That(warnings, Is.Empty);
            Assert.That(buses.Queues.WaitingFor(1), Is.EqualTo(waiting), "the saved riders only, nobody of the game before the load");
            Assert.That(Aboard(buses), Is.EqualTo(Aboard(loaded)));
            Assert.That(buses.TakeFinished().Count, Is.EqualTo(loaded.TakeFinished().Count), "nobody of the game before the load is reported home");
            Assert.That(WorldSaver.StateHash(a.Em), Is.EqualTo(WorldSaver.StateHash(fresh.Em)));

            for (int i = 0; i < 5 * 60 * SimConstants.TicksPerSecond; i++)
            {
                a.Step();
                fresh.Step();
            }

            Assert.That(buses.Stats.RidersArrived, Is.EqualTo(loaded.Stats.RidersArrived));
            Assert.That(buses.Queues.WaitingFor(1), Is.EqualTo(loaded.Queues.WaitingFor(1)));
            Assert.That(WorldSaver.StateHash(a.Em), Is.EqualTo(WorldSaver.StateHash(fresh.Em)), "both went on alike");

            // A save without the section: nobody waiting or aboard after it.
            AddRiders(buses, a.Tick, 20000);
            var without = chunks.FindAll(c => c.Id != "transport.runs");
            WorldSaver.Restore(a.Em, without, SaveRegistry.Sections, warnings);
            Assert.That(warnings, Is.Empty);
            Assert.That(buses.Queues.WaitingFor(1), Is.Zero);
            Assert.That(Aboard(buses), Is.Zero);
        }
    }
}
